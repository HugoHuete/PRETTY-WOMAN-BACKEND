using Microsoft.EntityFrameworkCore;
using PrettyWoman.Application.Common.Calculations;
using PrettyWoman.Application.Common.Extensions;
using PrettyWoman.Application.DTOs.DeliveryAgencyReconciliations;
using PrettyWoman.Application.Exceptions;
using PrettyWoman.Application.Interfaces;
using PrettyWoman.Domain.Entities;
using PrettyWoman.Domain.Enums;

namespace PrettyWoman.Application.Services;

public class DeliveryAgencyReconciliationService(IApplicationDbContext context, ICurrentUserService currentUserService) : IDeliveryAgencyReconciliationService
{
    private readonly IApplicationDbContext _context = context;
    private readonly ICurrentUserService _currentUserService = currentUserService;

    public async Task<IEnumerable<PendingReconciliationDeliveryDTO>> GetPendingDeliveriesAsync(int? deliveryAgencyId = null)
    {
        var query = _context.SaleDeliveries
            .AsNoTracking()
            .Include(item => item.DeliveryAgency)
            .Include(item => item.DeliveryStatus)
            .Include(item => item.Client)
            .Include(item => item.Sale)
            .Where(item =>
                !item.DeliveryAgencyReconciliationId.HasValue &&
                (item.DeliveryStatusId == (int)DeliveryStatusCode.Sent ||
                 item.DeliveryStatusId == (int)DeliveryStatusCode.Completed ||
                 item.DeliveryStatusId == (int)DeliveryStatusCode.Failed) &&
                !_context.ProductHolds.Any(hold =>
                    hold.SaleId == item.SaleId &&
                    hold.ProductHoldStatusId == (int)ProductHoldStatusOption.Active));

        if (deliveryAgencyId.HasValue)
        {
            query = query.Where(item => item.DeliveryAgencyId == deliveryAgencyId.Value);
        }

        var deliveries = await query
            .OrderBy(item => item.DeliveryAgency!.Name)
            .ThenBy(item => item.CreatedAt)
            .ThenBy(item => item.Id)
            .ToListAsync();

        return deliveries.Select(item => new PendingReconciliationDeliveryDTO
        {
            SaleDeliveryId = item.Id,
            Code = item.Code,
            DeliveryDate = item.DeliveryDate,
            CreatedAt = item.CreatedAt,
            DeliveryStatusId = item.DeliveryStatusId,
            DeliveryStatusName = item.DeliveryStatus?.Name,
            DeliveryAgencyId = item.DeliveryAgencyId,
            DeliveryAgencyName = item.DeliveryAgency?.Name,
            SaleId = item.SaleId,
            SaleTotal = item.Sale?.Total ?? 0,
            ClientId = item.ClientId,
            ClientName = item.Client?.Name,
            DeliveryAddress = item.DeliveryAddress,
            AmountToCollect = item.AmountToCollect,
            ShippingChargedToClient = item.ShippingChargedToClient
        }).ToList();
    }

    public async Task<IEnumerable<PendingPostSaleDeliveryDTO>> GetPendingPostSaleDeliveriesAsync(int? deliveryAgencyId = null)
    {
        var query = _context.PostSaleDeliveries
            .AsNoTracking()
            .Include(item => item.DeliveryAgency)
            .Include(item => item.SaleReturn).ThenInclude(item => item!.OriginalSale).ThenInclude(sale => sale!.Client)
            .Include(item => item.SaleExchange).ThenInclude(item => item!.OriginalSale).ThenInclude(sale => sale!.Client)
            .Where(item => !item.DeliveryAgencyReconciliationId.HasValue &&
                (item.StatusId == (int)PostSaleDeliveryStatusOption.InTransit || item.StatusId == (int)PostSaleDeliveryStatusOption.Completed));

        if (deliveryAgencyId.HasValue)
            query = query.Where(item => item.DeliveryAgencyId == deliveryAgencyId.Value);

        var deliveries = await query
            .OrderBy(item => item.DeliveryAgency!.Name)
            .ThenBy(item => item.CreatedAt)
            .ThenBy(item => item.Id)
            .ToListAsync();

        return deliveries.Select(item => new PendingPostSaleDeliveryDTO
        {
            Id = item.Id,
            SaleReturnId = item.SaleReturnId,
            SaleExchangeId = item.SaleExchangeId,
            SaleId = item.SaleReturn?.OriginalSaleId ?? item.SaleExchange!.OriginalSaleId,
            DeliveryAgencyId = item.DeliveryAgencyId,
            DeliveryAgencyName = item.DeliveryAgency?.Name,
            StatusId = item.StatusId,
            StatusName = ((PostSaleDeliveryStatusOption)item.StatusId).ToString(),
            Code = item.Code,
            ClientName = item.SaleReturn?.OriginalSale?.Client?.Name ?? item.SaleExchange?.OriginalSale?.Client?.Name,
            ShippingChargedToClient = item.ShippingChargedToClient,
            ShippingPaidToAgency = item.ShippingPaidToAgency,
            AmountToCollect = item.AmountToCollect,
            CreatedAt = item.CreatedAt
        }).ToList();
    }

    public async Task<int> CreateAsync(CreateDeliveryAgencyReconciliationDTO request)
    {
        NormalizeAndValidateRequest(request);
        EnsureDistinctDeliveryIds(request.Deliveries);
        request.PostSaleDeliveries ??= [];
        if (request.PostSaleDeliveries.Select(item => item.PostSaleDeliveryId).Distinct().Count() != request.PostSaleDeliveries.Count)
            throw new AppBadRequestException("No se puede incluir el mismo envio postventa mas de una vez en una conciliacion.");

        var agency = await _context.DeliveryAgencies
            .FirstOrDefaultAsync(item => item.Id == request.DeliveryAgencyId)
            ?? throw new AppNotFoundException($"La agencia de envio con id {request.DeliveryAgencyId} no existe.");

        var deliveryIds = request.Deliveries.Select(item => item.SaleDeliveryId).ToList();
        var postSaleDeliveryIds = request.PostSaleDeliveries.Select(item => item.PostSaleDeliveryId).ToList();
        var deliverySaleIds = await _context.SaleDeliveries.AsNoTracking()
            .Where(item => deliveryIds.Contains(item.Id))
            .Select(item => item.SaleId)
            .Distinct()
            .OrderBy(id => id)
            .ToListAsync();
        var postSaleSaleIds = await _context.PostSaleDeliveries.AsNoTracking()
            .Where(item => postSaleDeliveryIds.Contains(item.Id))
            .Select(item => item.SaleReturn != null ? item.SaleReturn.OriginalSaleId : item.SaleExchange!.OriginalSaleId)
            .Distinct()
            .ToListAsync();
        var saleIds = deliverySaleIds.Concat(postSaleSaleIds).Distinct().OrderBy(id => id).ToList();
        await using var transaction = saleIds.Count > 0
            ? await _context.BeginSalePaymentTransactionAsync(saleIds[0])
            : null;
        foreach (var saleId in saleIds.Skip(1))
            await _context.BeginSalePaymentTransactionAsync(saleId);
        // Se cargan los pagos existentes para calcular el saldo real al momento de conciliar,
        // no el monto que tenia el envio cuando fue creado.
        var deliveries = await _context.SaleDeliveries
            .Include(item => item.Sale)
                .ThenInclude(sale => sale!.PaymentMovements)
            .Include(item => item.Sale)
                .ThenInclude(sale => sale!.ProductHolds)
            .Where(item => deliveryIds.Contains(item.Id))
            .ToListAsync();

        if (deliveries.Count != deliveryIds.Count)
            throw new AppNotFoundException("Uno o mas envios indicados no existen.");

        var postSaleDeliveries = await _context.PostSaleDeliveries
            .Include(item => item.SaleReturn)
            .Include(item => item.SaleExchange)
            .Where(item => postSaleDeliveryIds.Contains(item.Id))
            .ToListAsync();
        if (postSaleDeliveries.Count != postSaleDeliveryIds.Count)
            throw new AppNotFoundException("Uno o mas envios postventa indicados no existen.");
        foreach (var postSaleDelivery in postSaleDeliveries)
        {
            if (postSaleDelivery.DeliveryAgencyId != agency.Id)
                throw new AppBadRequestException("Todos los envios postventa de una conciliacion deben pertenecer a la misma agencia.");
            if (postSaleDelivery.DeliveryAgencyReconciliationId.HasValue)
                throw new AppBadRequestException("Un envio postventa no puede incluirse en mas de una conciliacion.");
            if (postSaleDelivery.StatusId is not ((int)PostSaleDeliveryStatusOption.InTransit or (int)PostSaleDeliveryStatusOption.Completed))
                throw new AppBadRequestException("Solo se pueden conciliar envios postventa recogidos o completados.");
        }

        var postSaleDeliveryRequests = request.PostSaleDeliveries.ToDictionary(item => item.PostSaleDeliveryId);
        var postSaleTenders = new Dictionary<int, AgencyCollectionTender>();
        foreach (var delivery in postSaleDeliveries)
        {
            var deliveryRequest = postSaleDeliveryRequests[delivery.Id];
            ValidatePostSaleDeliveryAmounts(deliveryRequest);
            var tender = ResolveAgencyCollectionTender(deliveryRequest);
            var allowedDifference = tender.AmountReceivedUsd > 0 && delivery.AmountToCollect > 0 && tender.CollectedAmount > 0
                ? SalePaymentMovementRules.UsdConversionToleranceNio : 0m;
            if (delivery.SaleExchangeId.HasValue && Math.Abs(tender.CollectedAmount - delivery.AmountToCollect) > allowedDifference)
                throw new AppBadRequestException("La agencia debe recaudar el monto total indicado para el cambio.");
            if (!delivery.SaleExchangeId.HasValue && tender.CollectedAmount != 0)
                throw new AppBadRequestException("Un retorno postventa no puede registrar un cobro de la clienta.");
            if (tender.CollectedAmount > delivery.AmountToCollect + allowedDifference)
                throw new AppBadRequestException("El monto cobrado no puede exceder el monto pendiente del envio postventa.");
            postSaleTenders.Add(delivery.Id, tender);
        }

        var reconciliation = new DeliveryAgencyReconciliation
        {
            DeliveryAgencyId = agency.Id,
            ReconciliationDate = request.ReconciliationDate ?? DateTime.UtcNow,
            SettlementExchangeRate = Math.Round(request.SettlementExchangeRate, 4, MidpointRounding.AwayFromZero),
            AmountReceivedNio = request.Deliveries.Sum(item => RoundMoney(item.AmountCollectedNio)) + request.PostSaleDeliveries.Sum(item => RoundMoney(item.AmountCollectedNio)),
            AmountReceivedUsd = request.Deliveries.Sum(item => RoundMoney(item.AmountCollectedUsd)) + request.PostSaleDeliveries.Sum(item => RoundMoney(item.AmountCollectedUsd)),
            AmountPaidToAgencyNio = request.Deliveries.Sum(item => RoundMoney(item.ChangeGivenNio) + RoundMoney(item.ShippingPaidToAgency)) +
                                    request.PostSaleDeliveries.Sum(item => RoundMoney(item.ChangeGivenNio) + RoundMoney(item.ShippingPaidToAgency)),
            Comments = request.Comments
        };

        var deliveryRequests = request.Deliveries.ToDictionary(item => item.SaleDeliveryId);
        var salesWithNewPayments = new Dictionary<int, Sale>();
        // Los cobros de agencia se registran como pagos de la venta, pero el efectivo solo
        // entra o sale de caja mediante los movimientos financieros de la conciliacion.
        foreach (var delivery in deliveries)
        {
            var deliveryRequest = deliveryRequests[delivery.Id];
            var tender = ResolveAgencyCollectionTender(deliveryRequest);
            var collectedAmount = tender.CollectedAmount;
            ValidateDeliveryForReconciliation(delivery, deliveryRequest, agency.Id, collectedAmount);
            ApplyDeliveryCollection(delivery, deliveryRequest, tender, reconciliation);

            if (delivery.DeliveryStatusId is (int)DeliveryStatusCode.Sent or (int)DeliveryStatusCode.Completed && collectedAmount > 0)
            {
                var payment = CreateAgencyCollectionPayment(delivery.Sale!, delivery, tender, reconciliation, ResolveUserId());
                delivery.Sale!.PaymentMovements.Add(payment);
                salesWithNewPayments[delivery.SaleId] = delivery.Sale;
            }
        }

        foreach (var sale in salesWithNewPayments.Values)
        {
            var productPaymentTotal = SalePaymentMovementRules.CalculateProductTotal(sale.PaymentMovements);
            SalePaymentMovementRules.EnsureAllowedProductTotal(
                sale.SaleChannelId,
                sale.Total,
                productPaymentTotal,
                allowOverpayment: sale.SalePaymentStatusId == (int)SalePaymentStatusOption.RefundPending);
            sale.SalePaymentStatusId = SalePaymentMovementRules.ResolveStatus(sale.Total, productPaymentTotal);
        }

        foreach (var delivery in deliveries.Where(item => item.DeliveryStatusId == (int)DeliveryStatusCode.Sent))
        {
            // Para COD, la conciliación que registra el cobro completo es la que confirma la entrega.
            delivery.DeliveryStatusId = (int)DeliveryStatusCode.Completed;
            delivery.Sale!.SaleStatusId = (int)SaleStatusOption.Completed;
        }

        foreach (var delivery in deliveries)
        {
            delivery.DeliveryAgencyReconciliation = reconciliation;
        }
        foreach (var postSaleDelivery in postSaleDeliveries)
        {
            var tender = postSaleTenders[postSaleDelivery.Id];
            postSaleDelivery.AmountCollectedNio = tender.AmountReceivedNio;
            postSaleDelivery.AmountCollectedUsd = tender.AmountReceivedUsd;
            postSaleDelivery.ChangeGivenNio = tender.ChangeGivenNio;
            postSaleDelivery.CollectionExchangeRate = tender.ExchangeRate;
            postSaleDelivery.ShippingPaidToAgency = RoundMoney(postSaleDeliveryRequests[postSaleDelivery.Id].ShippingPaidToAgency);
            postSaleDelivery.DeliveryAgencyReconciliation = reconciliation;
            if (postSaleDelivery.SaleReturn is not null)
            {
                postSaleDelivery.SaleReturn.ReturnShippingPaidToAgency = postSaleDelivery.ShippingPaidToAgency;
                postSaleDelivery.SaleReturn.DeliveryAgencyReconciliation = reconciliation;
            }
        }
        reconciliation.PostSaleDeliveries.AddRange(postSaleDeliveries);

        await _context.DeliveryAgencyReconciliations.AddAsync(reconciliation);
        // Una liquidacion puede tener remesa, pago a la agencia, ambos, o ninguno.
        await AddFinancialMovementsAsync(reconciliation, agency.Name);
        await _context.SaveChangesAsync();
        if (transaction is not null) await transaction.CommitAsync();

        return reconciliation.Id;
    }

    private async Task AddFinancialMovementsAsync(DeliveryAgencyReconciliation reconciliation, string agencyName)
    {
        // La tasa de liquidacion es historica y puede diferir de la tasa aplicada al cliente.
        var amountReceivedNio = Math.Round(
            reconciliation.AmountReceivedNio + reconciliation.AmountReceivedUsd * reconciliation.SettlementExchangeRate,
            2);
        var amountPaidNio = Math.Round(
            reconciliation.AmountPaidToAgencyNio,
            2);

        if (amountReceivedNio > 0)
        {
            await _context.FinancialMovements.AddAsync(new FinancialMovement
            {
                Description = $"Remesa recibida de {agencyName}",
                MovementDate = reconciliation.ReconciliationDate,
                MovementDirectionId = (int)MovementDirectionOptions.In,
                FinancialMovementTypeId = (int)FinancialMovementTypeOption.DeliveryAgencyReconciliation,
                DeliveryAgencyReconciliation = reconciliation,
                Amount = amountReceivedNio,
                ExchangeRate = reconciliation.SettlementExchangeRate,
                Comments = reconciliation.Comments
            });
        }

        if (amountPaidNio > 0)
        {
            await _context.FinancialMovements.AddAsync(new FinancialMovement
            {
                Description = $"Liquidacion pagada a {agencyName}",
                MovementDate = reconciliation.ReconciliationDate,
                MovementDirectionId = (int)MovementDirectionOptions.Out,
                FinancialMovementTypeId = (int)FinancialMovementTypeOption.DeliveryAgencyReconciliation,
                DeliveryAgencyReconciliation = reconciliation,
                Amount = amountPaidNio,
                ExchangeRate = reconciliation.SettlementExchangeRate,
                Comments = reconciliation.Comments
            });
        }
    }

    private static SalePaymentMovement CreateAgencyCollectionPayment(
        Sale sale,
        SaleDelivery delivery,
        AgencyCollectionTender tender,
        DeliveryAgencyReconciliation reconciliation,
        string userId)
    {
        var collectedAmount = tender.CollectedAmount;
        var outstandingProductAmount = Math.Max(0, sale.Total - SalePaymentMovementRules.CalculateProductTotal(sale.PaymentMovements));
        var outstandingShippingAmount = Math.Max(0, delivery.ShippingChargedToClient - SalePaymentMovementRules.CalculateShippingTotal(sale.PaymentMovements, delivery.Id));
        var outstandingTotal = outstandingProductAmount + outstandingShippingAmount;
        var appliedAmount = delivery.DeliveryStatusId == (int)DeliveryStatusCode.Sent ? outstandingTotal : collectedAmount;
        if (appliedAmount > outstandingTotal)
            throw new AppBadRequestException("El monto recolectado no puede exceder el saldo pendiente de la venta y su envio.");

        // El cobro contra entrega cubre primero productos y luego el envio pendiente.
        var productAmount = Math.Min(appliedAmount, outstandingProductAmount);
        var shippingAmount = appliedAmount - productAmount;

        return new SalePaymentMovement
        {
            MovementDate = reconciliation.ReconciliationDate,
            SaleId = sale.Id,
            MovementDirectionId = (int)MovementDirectionOptions.In,
            PaymentMethodId = (int)PaymentMethodOption.Transfer,
            GrossAmount = appliedAmount,
            ProductAmount = productAmount,
            ShippingAmount = shippingAmount,
            SaleDeliveryId = shippingAmount > 0 ? delivery.Id : null,
            DeliveryAgencyReconciliation = reconciliation,
            NetReceivedAmount = appliedAmount,
            AmountReceivedNio = tender.AmountReceivedNio,
            AmountReceivedUsd = tender.AmountReceivedUsd,
            ChangeGivenNio = tender.ChangeGivenNio,
            ExchangeRate = tender.ExchangeRate,
            ExchangeDifferenceNio = collectedAmount - appliedAmount,
            UserId = userId
        };
    }

    private static void ApplyDeliveryCollection(
        SaleDelivery delivery,
        ReconcileSaleDeliveryDTO request,
        AgencyCollectionTender tender,
        DeliveryAgencyReconciliation reconciliation)
    {
        delivery.AmountCollectedNio = tender.AmountReceivedNio;
        delivery.AmountCollectedUsd = tender.AmountReceivedUsd;
        delivery.ChangeGivenNio = tender.ChangeGivenNio;
        delivery.CollectionExchangeRate = tender.ExchangeRate;
        delivery.ShippingPaidToAgency = RoundMoney(request.ShippingPaidToAgency);
        delivery.DeliveryAgencyReconciliation = reconciliation;
    }

    private static void ValidateDeliveryForReconciliation(
        SaleDelivery delivery,
        ReconcileSaleDeliveryDTO request,
        int deliveryAgencyId,
        decimal collectedAmount)
    {
        if (delivery.DeliveryAgencyId != deliveryAgencyId)
            throw new AppBadRequestException("Todos los envios de una conciliacion deben pertenecer a la misma agencia.");
        if (delivery.DeliveryAgencyReconciliationId.HasValue)
            throw new AppBadRequestException("Un envio no puede incluirse en mas de una conciliacion.");
        if (delivery.DeliveryStatusId is not ((int)DeliveryStatusCode.Sent or (int)DeliveryStatusCode.Completed or (int)DeliveryStatusCode.Failed))
            throw new AppBadRequestException("Solo se pueden conciliar envios enviados, completados o fallidos.");
        if (delivery.Sale!.ProductHolds.Any(hold => hold.ProductHoldStatusId == (int)ProductHoldStatusOption.Active))
            throw new AppBadRequestException("No se puede conciliar un envio con prendas enviadas para seleccion sin resolver.");

        ValidateDeliveryAmounts(request);
        if (delivery.DeliveryStatusId == (int)DeliveryStatusCode.Failed && collectedAmount != 0)
            throw new AppBadRequestException("Un envio fallido no puede registrar cobros de la clienta.");
        var allowedDifference = delivery.DeliveryStatusId == (int)DeliveryStatusCode.Sent &&
                                request.AmountCollectedUsd > 0 && delivery.AmountToCollect > 0 && collectedAmount > 0
            ? SalePaymentMovementRules.UsdConversionToleranceNio : 0m;
        if (collectedAmount > delivery.AmountToCollect + allowedDifference)
            throw new AppBadRequestException("El monto recolectado no puede exceder el monto indicado para cobrar en el envio.");

        if (delivery.DeliveryStatusId == (int)DeliveryStatusCode.Sent)
        {
            var outstandingProductAmount = Math.Max(0, delivery.Sale!.Total - SalePaymentMovementRules.CalculateProductTotal(delivery.Sale.PaymentMovements));
            var outstandingShippingAmount = Math.Max(0, delivery.ShippingChargedToClient - SalePaymentMovementRules.CalculateShippingTotal(delivery.Sale.PaymentMovements, delivery.Id));
            var outstandingTotal = Math.Round(outstandingProductAmount + outstandingShippingAmount, 2);
            if (Math.Abs(collectedAmount - outstandingTotal) > allowedDifference)
            {
                throw new AppBadRequestException("Un envio enviado solo puede completarse si la clienta paga el saldo total.");
            }
        }
    }

    // El monto neto recaudado excluye el vuelto entregado en cordobas y conserva
    // las monedas originales para que el pago de la venta sea auditable.
    private static AgencyCollectionTender ResolveAgencyCollectionTender(ReconcileSaleDeliveryDTO request)
    {
        var amountReceivedNio = RoundMoney(request.AmountCollectedNio);
        var amountReceivedUsd = RoundMoney(request.AmountCollectedUsd);
        var changeGivenNio = RoundMoney(request.ChangeGivenNio);
        var exchangeRate = request.CollectionExchangeRate.HasValue
            ? Math.Round(request.CollectionExchangeRate.Value, 4, MidpointRounding.AwayFromZero)
            : (decimal?)null;
        var convertedNetAmount = amountReceivedNio + amountReceivedUsd * (exchangeRate ?? 0) - changeGivenNio;
        var collectedAmount = RoundMoney(convertedNetAmount);

        return new AgencyCollectionTender(
            amountReceivedNio,
            amountReceivedUsd,
            changeGivenNio,
            exchangeRate,
            // GrossAmount ya es el total convertido y redondeado de este mismo tender.
            0,
            collectedAmount);
    }

    private static AgencyCollectionTender ResolveAgencyCollectionTender(ReconcilePostSaleDeliveryDTO request)
    {
        var amountReceivedNio = RoundMoney(request.AmountCollectedNio);
        var amountReceivedUsd = RoundMoney(request.AmountCollectedUsd);
        var changeGivenNio = RoundMoney(request.ChangeGivenNio);
        var exchangeRate = request.CollectionExchangeRate.HasValue
            ? Math.Round(request.CollectionExchangeRate.Value, 4, MidpointRounding.AwayFromZero)
            : (decimal?)null;
        var collectedAmount = RoundMoney(amountReceivedNio + amountReceivedUsd * (exchangeRate ?? 0) - changeGivenNio);
        return new AgencyCollectionTender(amountReceivedNio, amountReceivedUsd, changeGivenNio, exchangeRate, 0, collectedAmount);
    }

    private static decimal RoundMoney(decimal amount)
        => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    private static void NormalizeAndValidateRequest(CreateDeliveryAgencyReconciliationDTO request)
    {
        request.Comments = request.Comments.NormalizeOptional();
        request.Deliveries ??= [];
        request.PostSaleDeliveries ??= [];
        if (request.Deliveries.Count == 0 && request.PostSaleDeliveries.Count == 0)
            throw new AppBadRequestException("Debe indicar al menos un envío o devolución para conciliar.");
        if (request.SettlementExchangeRate <= 0)
            throw new AppBadRequestException("La tasa de cambio usada para la liquidacion debe ser mayor que cero.");
    }

    private static void EnsureDistinctDeliveryIds(IEnumerable<ReconcileSaleDeliveryDTO> deliveries)
    {
        if (deliveries.Select(item => item.SaleDeliveryId).Distinct().Count() != deliveries.Count())
            throw new AppBadRequestException("No se puede incluir el mismo envio mas de una vez en una conciliacion.");
    }

    private string ResolveUserId() => _currentUserService.UserId ?? "system";

    private sealed record AgencyCollectionTender(
        decimal AmountReceivedNio,
        decimal AmountReceivedUsd,
        decimal ChangeGivenNio,
        decimal? ExchangeRate,
        decimal ExchangeDifferenceNio,
        decimal CollectedAmount);

    private static void ValidateDeliveryAmounts(ReconcileSaleDeliveryDTO request)
    {
        if (request.AmountCollectedNio < 0 || request.AmountCollectedUsd < 0 ||
            request.ChangeGivenNio < 0 || request.ShippingPaidToAgency < 0)
        {
            throw new AppBadRequestException("Los montos del envio no pueden ser negativos.");
        }

        var tender = ResolveAgencyCollectionTender(request);
        if (tender.AmountReceivedUsd == 0 && tender.ExchangeRate.HasValue)
            throw new AppBadRequestException("La tasa de cambio del cobro solo debe indicarse cuando se recolecten dolares.");
        if (tender.AmountReceivedUsd > 0 && (!tender.ExchangeRate.HasValue || tender.ExchangeRate <= 0))
            throw new AppBadRequestException("Los cobros en dolares deben indicar la tasa de cambio aplicada por la agencia.");
        if (tender.ChangeGivenNio > tender.AmountReceivedNio + tender.AmountReceivedUsd * (tender.ExchangeRate ?? 0))
            throw new AppBadRequestException("El vuelto entregado no puede exceder el monto recibido de la clienta.");
    }

    private static void ValidatePostSaleDeliveryAmounts(ReconcilePostSaleDeliveryDTO request)
    {
        if (request.AmountCollectedNio < 0 || request.AmountCollectedUsd < 0 || request.ChangeGivenNio < 0 || request.ShippingPaidToAgency < 0)
            throw new AppBadRequestException("Los montos del envio postventa no pueden ser negativos.");

        var tender = ResolveAgencyCollectionTender(request);
        if (tender.AmountReceivedUsd == 0 && tender.ExchangeRate.HasValue)
            throw new AppBadRequestException("La tasa de cambio solo debe indicarse cuando se recolecten dolares.");
        if (tender.AmountReceivedUsd > 0 && (!tender.ExchangeRate.HasValue || tender.ExchangeRate <= 0))
            throw new AppBadRequestException("Los cobros en dolares deben indicar la tasa de cambio aplicada por la agencia.");
        if (tender.ChangeGivenNio > tender.AmountReceivedNio + tender.AmountReceivedUsd * (tender.ExchangeRate ?? 0))
            throw new AppBadRequestException("El vuelto entregado no puede exceder el monto recibido de la clienta.");
    }
}

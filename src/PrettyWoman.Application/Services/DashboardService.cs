using Microsoft.EntityFrameworkCore;
using PrettyWoman.Application.DTOs.Dashboard;
using PrettyWoman.Application.Exceptions;
using PrettyWoman.Application.Interfaces;
using PrettyWoman.Domain.Enums;

namespace PrettyWoman.Application.Services;

public class DashboardService(IApplicationDbContext context, IFinancialService financialService) : IDashboardService
{
    private static readonly TimeZoneInfo NicaraguaTimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Managua");
    private readonly IApplicationDbContext _context = context;

    public async Task<DashboardPeriodDTO> GetPeriodAsync(DateOnly? date, bool monthly, CancellationToken cancellationToken)
    {
        var selected = date ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, NicaraguaTimeZone));
        var from = monthly ? new DateOnly(selected.Year, selected.Month, 1) : selected;
        var to = monthly ? new DateOnly(selected.Year, selected.Month, DateTime.DaysInMonth(selected.Year, selected.Month)) : selected;
        var (_, _, fromUtc, toUtc) = ResolvePeriod(new DashboardSummaryQueryDTO { FromDate = from, ToDate = to });

        var sales = await _context.Sales.AsNoTracking()
            .Where(sale => sale.SaleDate >= fromUtc && sale.SaleDate < toUtc &&
                sale.SaleStatusId != (int)SaleStatusOption.Cancelled)
            .GroupBy(sale => sale.SaleChannelId == (int)SaleChannelOption.InStoreSale
                ? "Tienda física"
                : sale.SaleChannel == null ? "Sin canal" : sale.SaleChannel.Name)
            .Select(group => new { Name = group.Key, Count = group.Count(), Total = group.Sum(sale => sale.Total) })
            .ToListAsync(cancellationToken);

        var shipments = _context.SaleDeliveries.AsNoTracking()
            .Where(delivery => delivery.DeliveryDate >= from && delivery.DeliveryDate <= to &&
                delivery.DeliveryStatusId != (int)DeliveryStatusCode.Cancelled &&
                delivery.DeliveryStatusId != (int)DeliveryStatusCode.Pending);
        var byAgency = await shipments
            .GroupBy(delivery => delivery.DeliveryAgency == null ? "Sin agencia" : delivery.DeliveryAgency.Name)
            .Select(group => new
            {
                Name = group.Key,
                Count = group.Count(),
                Failed = group.Count(delivery => delivery.DeliveryStatusId == (int)DeliveryStatusCode.Failed)
            })
            .ToListAsync(cancellationToken);

        var postSaleByAgency = await _context.PostSaleDeliveries.AsNoTracking()
            .Where(delivery => (delivery.PickedUpAt ?? delivery.CreatedAt) >= fromUtc &&
                (delivery.PickedUpAt ?? delivery.CreatedAt) < toUtc &&
                delivery.StatusId != (int)PostSaleDeliveryStatusOption.Pending &&
                delivery.StatusId != (int)PostSaleDeliveryStatusOption.Cancelled)
            .GroupBy(delivery => delivery.DeliveryAgency == null ? "Sin agencia" : delivery.DeliveryAgency.Name)
            .Select(group => new
            {
                Name = group.Key,
                Count = group.Count(),
                Failed = group.Count(delivery => delivery.StatusId == (int)PostSaleDeliveryStatusOption.Failed)
            })
            .ToListAsync(cancellationToken);
        var shipmentTotals = byAgency.Concat(postSaleByAgency)
            .GroupBy(agency => agency.Name)
            .Select(group => new
            {
                Name = group.Key,
                Count = group.Sum(agency => agency.Count),
                Failed = group.Sum(agency => agency.Failed)
            })
            .OrderByDescending(agency => agency.Count).ThenBy(agency => agency.Name)
            .ToList();

        var finances = await financialService.GetDashboardPeriodFinancialAsync(fromUtc, toUtc, monthly, cancellationToken);
        DashboardMonthDetailsDTO? month = null;
        if (monthly)
        {
            var exchanges = await _context.SaleExchanges.CountAsync(exchange =>
                exchange.StatusId == (int)SaleExchangeStatusOption.Completed &&
                exchange.CompletedAt >= fromUtc && exchange.CompletedAt < toUtc, cancellationToken);
            var returns = await _context.SaleReturns.CountAsync(item =>
                item.StatusId != (int)SaleReturnStatusOption.Cancelled &&
                item.ReceivedAt >= fromUtc && item.ReceivedAt < toUtc, cancellationToken);
            month = new DashboardMonthDetailsDTO(finances.ExpensesNio, finances.ExpensesByCategory,
                exchanges, returns, shipmentTotals.Sum(agency => agency.Failed));
        }

        return new DashboardPeriodDTO(sales.Sum(channel => channel.Total), finances.GrossProfitNio,
            sales.Sum(channel => channel.Count), shipmentTotals.Sum(agency => agency.Count),
            sales.OrderByDescending(channel => channel.Count).ThenBy(channel => channel.Name)
                .Select(channel => new DashboardChannelSalesDTO(channel.Name, channel.Count, channel.Total)).ToList(),
            shipmentTotals.Select(agency => new DashboardCountDTO(agency.Name, agency.Count)).ToList(), month);
    }

    public async Task<DashboardSummaryDTO> GetSummaryAsync(
        DashboardSummaryQueryDTO query,
        bool includeFinancialSummary,
        CancellationToken cancellationToken = default)
    {
        var (fromDate, toDate, fromUtc, toUtc) = ResolvePeriod(query);

        var sales = await _context.Sales
            .AsNoTracking()
            .Where(sale => sale.SaleDate >= fromUtc && sale.SaleDate < toUtc)
            .Where(sale => sale.SaleStatusId != (int)SaleStatusOption.Cancelled)
            .Select(sale => new
            {
                sale.Total,
                NetPaid = sale.PaymentMovements.Sum(payment =>
                    payment.MovementDirectionId == (int)MovementDirectionOptions.In
                        ? payment.GrossAmount
                        : -payment.GrossAmount)
            })
            .ToListAsync(cancellationToken);

        var paymentMethods = await _context.SalePaymentMovements
            .AsNoTracking()
            .Where(payment => payment.MovementDate >= fromUtc && payment.MovementDate < toUtc)
            .Where(payment => payment.MovementDirectionId == (int)MovementDirectionOptions.In)
            .GroupBy(payment => new { payment.PaymentMethodId, PaymentMethodName = payment.PaymentMethod!.Name })
            .Select(group => new DashboardPaymentMethodSummaryDTO
            {
                PaymentMethodId = group.Key.PaymentMethodId,
                PaymentMethodName = group.Key.PaymentMethodName,
                // Cobros representa el ingreso financiero real; GrossAmount permanece
                // reservado para el saldo comercial aplicado a la venta.
                CollectedNio = group.Sum(payment => payment.NetReceivedAmount + payment.ExchangeDifferenceNio)
            })
            .OrderBy(summary => summary.PaymentMethodName)
            .ToListAsync(cancellationToken);

        var activeReservations = await _context.ProductHolds
            .AsNoTracking()
            .Where(hold => hold.HoldDate >= fromUtc && hold.HoldDate < toUtc)
            .Where(hold => hold.ProductHoldStatusId == (int)ProductHoldStatusOption.Active)
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Count = group.Count(),
                Units = group.Sum(hold => hold.Quantity)
            })
            .FirstOrDefaultAsync(cancellationToken);

        var deliveries = await _context.SaleDeliveries
            .AsNoTracking()
            .Where(delivery => delivery.CreatedAt >= fromUtc && delivery.CreatedAt < toUtc)
            .GroupBy(delivery => new { delivery.DeliveryStatusId, DeliveryStatusName = delivery.DeliveryStatus!.Name })
            .Select(group => new DashboardDeliveryStatusSummaryDTO
            {
                DeliveryStatusId = group.Key.DeliveryStatusId,
                DeliveryStatusName = group.Key.DeliveryStatusName,
                Count = group.Count()
            })
            .OrderBy(summary => summary.DeliveryStatusId)
            .ToListAsync(cancellationToken);

        var openIssues = await _context.ProductInventoryIssues
            .AsNoTracking()
            .Where(issue => issue.IssueDate >= fromUtc && issue.IssueDate < toUtc)
            .Where(issue => issue.ProductInventoryIssueStatusId == (int)ProductInventoryIssueStatusOption.Open)
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Count = group.Count(),
                Units = group.Sum(issue => issue.Quantity)
            })
            .FirstOrDefaultAsync(cancellationToken);

        var result = new DashboardSummaryDTO
        {
            FromDate = fromDate,
            ToDate = toDate,
            Sales = new DashboardSalesSummaryDTO
            {
                Count = sales.Count,
                TotalNio = sales.Sum(sale => sale.Total),
                PendingCollectionNio = sales.Sum(sale => Math.Max(0, sale.Total - sale.NetPaid))
            },
            Payments = new DashboardPaymentsSummaryDTO
            {
                CollectedNio = paymentMethods.Sum(payment => payment.CollectedNio),
                ByPaymentMethod = paymentMethods
            },
            Operations = new DashboardOperationalSummaryDTO
            {
                ActiveReservationCount = activeReservations?.Count ?? 0,
                ActiveReservedUnitCount = activeReservations?.Units ?? 0,
                DeliveriesByStatus = deliveries,
                OpenInventoryIssueCount = openIssues?.Count ?? 0,
                OpenInventoryIssueUnitCount = openIssues?.Units ?? 0
            }
        };

        if (includeFinancialSummary)
        {
            var financial = await _context.FinancialMovements
                .AsNoTracking()
                .Where(movement => movement.MovementDate >= fromUtc && movement.MovementDate < toUtc)
                .GroupBy(_ => 1)
                .Select(group => new DashboardFinancialSummaryDTO
                {
                    IncomeNio = group
                        .Where(movement => movement.MovementDirectionId == (int)MovementDirectionOptions.In)
                        .Sum(movement => movement.Amount),
                    ExpenseNio = group
                        .Where(movement => movement.MovementDirectionId == (int)MovementDirectionOptions.Out)
                        .Sum(movement => movement.Amount)
                })
                .FirstOrDefaultAsync(cancellationToken) ?? new DashboardFinancialSummaryDTO();

            financial.BalanceNio = financial.IncomeNio - financial.ExpenseNio;
            result.Financial = financial;
        }

        return result;
    }

    private static (DateOnly FromDate, DateOnly ToDate, DateTime FromUtc, DateTime ToUtc) ResolvePeriod(DashboardSummaryQueryDTO query)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, NicaraguaTimeZone));
        var fromDate = query.FromDate ?? today;
        var toDate = query.ToDate ?? today;

        if (fromDate > toDate)
        {
            throw new AppBadRequestException("La fecha inicial no puede ser mayor que la fecha final.");
        }

        if (toDate == DateOnly.MaxValue)
        {
            throw new AppBadRequestException("La fecha final no puede ser 9999-12-31.");
        }

        var fromUtc = TimeZoneInfo.ConvertTimeToUtc(fromDate.ToDateTime(TimeOnly.MinValue), NicaraguaTimeZone);
        var toUtc = TimeZoneInfo.ConvertTimeToUtc(toDate.AddDays(1).ToDateTime(TimeOnly.MinValue), NicaraguaTimeZone);
        return (fromDate, toDate, fromUtc, toUtc);
    }
}

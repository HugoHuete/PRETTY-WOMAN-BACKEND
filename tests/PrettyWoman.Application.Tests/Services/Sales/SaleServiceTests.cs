using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using PrettyWoman.Application.DTOs.DeliveryAgencyReconciliations;
using PrettyWoman.Application.DTOs.Sales;
using PrettyWoman.Application.Exceptions;
using PrettyWoman.Application.Interfaces;
using PrettyWoman.Application.Services;
using PrettyWoman.Domain.Entities;
using PrettyWoman.Domain.Enums;
using PrettyWoman.Infrastructure.Persistence;

namespace PrettyWoman.Application.Tests.Services.Sales;

public class SaleServiceTests
{
    [Fact]
    public async Task GetPostSaleAsync_RejectsStatusWithoutRequestType()
    {
        await using var context = CreateContext();
        var query = new SalePostSaleQueryDTO { StatusId = 3 };

        await Assert.ThrowsAsync<AppBadRequestException>(() => CreateService(context).GetPostSaleAsync(query));
    }

    [Fact]
    public async Task GetPostSaleAsync_ListsPendingReceiptsAcrossSalesAndFiltersHistory()
    {
        await using var context = CreateContext();
        var client = new Client { Name = "Ana Pérez" };
        var sale = new Sale { UserId = "test-user", Client = client };
        var otherSale = new Sale { UserId = "test-user" };
        var exchange = new SaleExchange
        {
            OriginalSale = sale,
            StatusId = (int)SaleExchangeStatusOption.AwaitingReturn,
            ReturnItems = [new ExchangeReturnItem { StatusId = (int)ExchangeReturnItemStatusOption.AwaitingReturn }]
        };
        var pendingReturn = new SaleReturn
        {
            OriginalSale = otherSale,
            MethodId = (int)SaleReturnMethodOption.DeliveryAgency,
            StatusId = (int)SaleReturnStatusOption.PickedUpAndRefunded
        };
        var receivedReturn = new SaleReturn
        {
            OriginalSale = sale,
            StatusId = (int)SaleReturnStatusOption.Received
        };
        context.AddRange(exchange, pendingReturn, receivedReturn);
        await context.SaveChangesAsync();
        var service = CreateService(context);

        var pending = await service.GetPostSaleAsync(new SalePostSaleQueryDTO());
        Assert.Equal(2, pending.TotalCount);
        Assert.Contains(pending.Items, item => item.IsExchange && item.Id == exchange.Id);
        Assert.Contains(pending.Items, item => !item.IsExchange && item.Id == pendingReturn.Id && item.ClientName == null);

        var byClient = await service.GetPostSaleAsync(new SalePostSaleQueryDTO { Search = " PÉREZ " });
        Assert.Equal(exchange.Id, Assert.Single(byClient.Items).Id);

        var history = await service.GetPostSaleAsync(new SalePostSaleQueryDTO { Search = $"#{sale.Id}", History = true });
        var received = Assert.Single(history.Items);
        Assert.False(received.IsExchange);
        Assert.Equal(receivedReturn.Id, received.Id);

        var byStatus = await service.GetPostSaleAsync(new SalePostSaleQueryDTO
        {
            IsExchange = false,
            StatusId = (int)SaleReturnStatusOption.Received
        });
        Assert.Equal(receivedReturn.Id, Assert.Single(byStatus.Items).Id);

        var all = await service.GetPostSaleAsync(new SalePostSaleQueryDTO { IncludeAll = true });
        Assert.Equal(3, all.TotalCount);
    }

    [Theory]
    [InlineData(SaleStatusOption.Pending)]
    [InlineData(SaleStatusOption.Reserved)]
    public async Task CompleteStorePickupAsync_CompletesPaidSaleAndMovesInventory(SaleStatusOption status)
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var product = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)status,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Transfer, ProductAmount = 500m }]
        });

        await service.CompleteStorePickupAsync(saleId);

        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        Assert.Equal((int)SaleStatusOption.Completed, sale.SaleStatusId);
        Assert.Equal((int)SaleChannelOption.Whatsapp, sale.SaleChannelId);
        Assert.Equal(1, product.AvailableQuantity);
        Assert.Equal(0, product.ReservedQuantity);
        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CompleteStorePickupAsync(saleId));
    }

    [Fact]
    public async Task CompleteStorePickupAsync_DoesNotDeductSelectedItemsTwice()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var regular = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var selected = await AddProductAsync(context, availableQuantity: 1, salePrice: 300m, unitCostNio: 100m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = regular.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            SelectionProducts = [new CreateSaleSelectionProductDTO { ProductId = selected.Id, Quantity = 1 }]
        });
        var holdId = (await context.ProductHolds.SingleAsync(hold => hold.SaleId == saleId)).Id;
        await service.ResolveSelectionHoldAsync(saleId, holdId, new ResolveSelectionHoldDTO { Selected = true });
        await service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Transfer, ProductAmount = 800m });

        await service.CompleteStorePickupAsync(saleId);

        Assert.Equal((int)SaleStatusOption.Completed, (await context.Sales.SingleAsync(sale => sale.Id == saleId)).SaleStatusId);
        Assert.Equal(0, regular.AvailableQuantity);
        Assert.Equal(0, selected.AvailableQuantity);
        Assert.Equal(1, await context.InventoryMovements.CountAsync(movement => movement.ProductId == selected.Id && movement.ToStockBucketId == (int)InventoryStockBucketOption.OutOfInventory));
    }

    [Fact]
    public async Task CompleteStorePickupAsync_RejectsUnpaidSale()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var product = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CompleteStorePickupAsync(saleId));
        Assert.Equal(2, product.AvailableQuantity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompleteStorePickupAsync_RejectsActiveDeliveryOrSelection(bool activeDelivery)
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var product = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Transfer, ProductAmount = 500m }]
        });
        if (activeDelivery)
            context.SaleDeliveries.Add(new SaleDelivery { SaleId = saleId, DeliveryStatusId = (int)DeliveryStatusCode.Pending, Code = "TEST", UserId = "seller" });
        else
            context.ProductHolds.Add(new ProductHold { SaleId = saleId, ProductId = product.Id, Quantity = 1, HoldReason = "Seleccion", ProductHoldStatusId = (int)ProductHoldStatusOption.Active });
        await context.SaveChangesAsync();

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CompleteStorePickupAsync(saleId));
        Assert.Equal((int)SaleStatusOption.Pending, (await context.Sales.SingleAsync(sale => sale.Id == saleId)).SaleStatusId);
    }

    [Theory]
    [InlineData(550, 550, 0)]
    [InlineData(450, 500, 50)]
    public async Task CreateMigrationAsync_UsesChargedPriceWithoutChangingCatalog(decimal charged, decimal original, decimal discount)
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var product = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var request = new CreateMigrationSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            FinalUnitPrices = [charged],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Cash, ProductAmount = charged }]
        };

        var id = await CreateService(context).CreateMigrationAsync(request);

        var sale = await context.Sales.Include(item => item.ProductVariants).SingleAsync(item => item.Id == id);
        var line = Assert.Single(sale.ProductVariants);
        Assert.Equal(original, line.OriginalUnitPrice);
        Assert.Equal(discount, line.DiscountAmount);
        Assert.Equal(charged, line.FinalUnitPrice);
        Assert.Equal(charged, sale.Total);
        Assert.Equal(500m, product.SalePrice);
        Assert.Equal(1, product.AvailableQuantity);
    }

    [Fact]
    public async Task CreateMigrationAsync_CompletesPaidOnlineSaleWithoutDeliveryAndMovesInventory()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var product = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var request = new CreateMigrationSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            FinalUnitPrices = [500m],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Cash, ProductAmount = 500m }]
        };

        var id = await CreateService(context).CreateMigrationAsync(request);

        Assert.Equal((int)SaleStatusOption.Completed, (await context.Sales.SingleAsync(item => item.Id == id)).SaleStatusId);
        Assert.Equal(1, product.AvailableQuantity);
    }

    [Fact]
    public async Task CreateMigrationAsync_PaidDeliveryCanBeSentAndReconciledWithoutDuplicatePayment()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var product = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateMigrationAsync(new CreateMigrationSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            FinalUnitPrices = [550m],
            Delivery = new CreateSaleDeliveryDTO { Code = "HIST-1", MunicipalityId = 1, DeliveryAgencyId = 1, ShippingChargedToClient = 50m },
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Cash, ProductAmount = 550m, ShippingAmount = 50m }]
        });
        var delivery = await context.SaleDeliveries.SingleAsync(item => item.SaleId == saleId);
        await service.MarkDeliveryAsSentAsync(saleId, delivery.Id);
        var reconciliation = await new DeliveryAgencyReconciliationService(context, new TestCurrentUserService()).CreateAsync(new CreateDeliveryAgencyReconciliationDTO
        {
            DeliveryAgencyId = 1,
            SettlementExchangeRate = 37.1m,
            Deliveries = [new ReconcileSaleDeliveryDTO { SaleDeliveryId = delivery.Id, ShippingPaidToAgency = 50m }]
        });
        var sale = await context.Sales.Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        Assert.Equal((int)SaleStatusOption.Completed, sale.SaleStatusId);
        Assert.Equal((int)DeliveryStatusCode.Completed, delivery.DeliveryStatusId);
        Assert.Single(sale.PaymentMovements);
        Assert.Equal(1, product.AvailableQuantity);
        var expense = await context.FinancialMovements.SingleAsync(item => item.DeliveryAgencyReconciliationId == reconciliation);
        Assert.Equal(50m, expense.Amount);
        Assert.Equal((int)MovementDirectionOptions.Out, expense.MovementDirectionId);
    }

    [Fact]
    public async Task CreateMigrationAsync_RejectsMissingPriceBeforeCreatingSale()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var request = new CreateMigrationSaleDTO { ProductVariants = [new CreateSaleProductDTO { ProductId = 1, Quantity = 1 }] };
        await Assert.ThrowsAsync<AppBadRequestException>(() => CreateService(context).CreateMigrationAsync(request));
        Assert.Empty(await context.Sales.ToListAsync());
    }

    [Fact]
    public async Task CreateAsync_CreatesDeliveryAndAppliesCombinedPayment()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var product = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var request = new CreateSaleDTO
        {
            SaleDate = new DateTime(2026, 12, 17, 2, 0, 0, DateTimeKind.Utc),
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            Delivery = new CreateSaleDeliveryDTO { Code = "SALE-DELIVERY", MunicipalityId = 1, DeliveryAgencyId = 1, ShippingChargedToClient = 50m },
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Transfer, ProductAmount = 500m, ShippingAmount = 50m }]
        };

        var saleId = await CreateService(context).CreateAsync(request);

        var sale = await context.Sales.Include(item => item.Deliveries).Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        var delivery = Assert.Single(sale.Deliveries);
        var payment = Assert.Single(sale.PaymentMovements);
        Assert.Equal((int)SaleStatusOption.ReadyForDelivery, sale.SaleStatusId);
        Assert.Equal(new DateOnly(2026, 12, 16), delivery.DeliveryDate);
        Assert.Equal(0m, delivery.AmountToCollect);
        Assert.Equal(delivery.Id, payment.SaleDeliveryId);
        Assert.Equal(550m, payment.GrossAmount);
        Assert.Equal(550m, (await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == payment.Id)).Amount);
    }

    [Fact]
    public async Task CreateAsync_RejectsExistingDeliveryIdForNewDeliveryBeforeCreatingSale()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var service = CreateService(context);
        var request = new CreateSaleDTO
        {
            Delivery = new CreateSaleDeliveryDTO { Code = "NEW" },
            PaymentMovements = [new CreateSalePaymentMovementDTO { SaleDeliveryId = 9 }]
        };

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CreateAsync(request));
        Assert.Empty(await context.Sales.ToListAsync());
    }

    [Fact]
    public async Task GetAllAsync_PaginatesAndFiltersSales()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Sales.AddRange(
            new Sale { SaleDate = new DateTime(2026, 7, 10, 0, 0, 0, DateTimeKind.Utc), SaleChannelId = (int)SaleChannelOption.Whatsapp, SaleStatusId = (int)SaleStatusOption.Pending, SalePaymentStatusId = (int)SalePaymentStatusOption.Unpaid, UserId = "seller", Subtotal = 100m, Total = 100m },
            new Sale { SaleDate = new DateTime(2026, 7, 11, 0, 0, 0, DateTimeKind.Utc), SaleChannelId = (int)SaleChannelOption.Whatsapp, SaleStatusId = (int)SaleStatusOption.Reserved, SalePaymentStatusId = (int)SalePaymentStatusOption.PartiallyPaid, UserId = "seller", Subtotal = 200m, Total = 200m },
            new Sale { SaleDate = new DateTime(2026, 7, 12, 0, 0, 0, DateTimeKind.Utc), SaleChannelId = (int)SaleChannelOption.InStoreSale, SaleStatusId = (int)SaleStatusOption.Completed, SalePaymentStatusId = (int)SalePaymentStatusOption.Paid, UserId = "seller", Subtotal = 300m, Total = 300m });
        await context.SaveChangesAsync();

        var service = CreateService(context);
        var filtered = await service.GetAllAsync(new SaleQueryDTO
        {
            SaleStatusId = (int)SaleStatusOption.Completed,
            SalePaymentStatusId = (int)SalePaymentStatusOption.Paid,
            SaleChannelId = (int)SaleChannelOption.InStoreSale
        });
        var paged = await service.GetAllAsync(new SaleQueryDTO { Page = 2, PageSize = 1 });

        Assert.Single(filtered.Items);
        Assert.Equal(300m, filtered.Items.Single().Total);
        Assert.Equal(3, paged.TotalCount);
        Assert.Single(paged.Items);
        Assert.Equal(200m, paged.Items.Single().Total);
    }

    [Fact]
    public async Task GetAllAsync_FiltersPendingSelectionsBeforePagination()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var saleDate = new DateTime(2026, 12, 24, 18, 0, 0, DateTimeKind.Utc);
        var pending = new Sale { UserId = "seller", SaleDate = saleDate, SaleChannelId = (int)SaleChannelOption.InStoreSale };
        var resolved = new Sale { UserId = "seller", SaleDate = saleDate.AddMinutes(1), SaleChannelId = (int)SaleChannelOption.InStoreSale };
        context.Sales.AddRange(pending, resolved);
        context.ProductHolds.AddRange(
            new ProductHold { Sale = pending, HoldReason = "Selección activa", Quantity = 1 },
            new ProductHold
            {
                Sale = resolved,
                HoldReason = "Selección resuelta",
                Quantity = 1,
                ProductHoldStatusId = (int)ProductHoldStatusOption.NotSelected
            });
        await context.SaveChangesAsync();

        var page = await CreateService(context).GetAllAsync(new SaleQueryDTO { HasPendingSelection = true, PageSize = 1 });

        Assert.Equal(1, page.TotalCount);
        var sale = Assert.Single(page.Items);
        Assert.Equal(pending.Id, sale.Id);
        Assert.True(sale.HasPendingSelection);
    }

    [Fact]
    public async Task GetAllAsync_FiltersByProductCodeAndClientContactBeforePagination()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Products.Add(new Product { Id = 1, Code = 7857, Name = "Zapato", SupplierProductCode = "SKU" });
        var variant = await AddProductAsync(context, 5, 500m, 200m);
        var client = new Client
        {
            Name = "Diana Morgan", PhoneNumber = "87860777",
            InstagramUser = "Diana.Morgan", MessengerUser = "Diana Morgan NI"
        };
        var target = new Sale
        {
            SaleDate = new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc),
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            UserId = "seller-1",
            Client = client,
            ProductVariants = [new SaleProduct { ProductVariant = variant, Quantity = 1 }]
        };
        context.Sales.AddRange(target,
            new Sale { SaleDate = target.SaleDate.AddDays(1), SaleChannelId = target.SaleChannelId, UserId = "seller-2",
                Client = new Client { Name = "Diana Morgan", PhoneNumber = "87860777", InstagramUser = "otra.cuenta", MessengerUser = "Otra cuenta" },
                ProductVariants = [new SaleProduct { ProductVariant = variant, Quantity = 1 }] },
            new Sale { SaleDate = target.SaleDate.AddDays(2), SaleChannelId = target.SaleChannelId, UserId = "seller-1" });
        await context.SaveChangesAsync();

        var service = CreateService(context);
        var query = new SaleQueryDTO { ProductCode = 7857, ClientName = " MORGAN ", ClientPhone = "8786-07", ClientInstagramUser = " @DIANA.MORGAN ", ClientMessengerUser = "MORGAN NI", PageSize = 1 };
        var result = await service.GetAllAsync(query);

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(target.Id, Assert.Single(result.Items).Id);
        query.ProductCode = 785;
        Assert.Empty((await service.GetAllAsync(query)).Items);
        query.ProductCode = 7857;
        query.ClientName = "Otro nombre";
        Assert.Empty((await service.GetAllAsync(query)).Items);
        query.ClientName = "Diana";
        query.ClientPhone = "1234";
        Assert.Empty((await service.GetAllAsync(query)).Items);
        query.ClientPhone = "8786";
        query.ClientInstagramUser = "otra.cuenta";
        Assert.Empty((await service.GetAllAsync(query)).Items);
        query.ClientInstagramUser = "morgan";
        query.ClientMessengerUser = "otra cuenta";
        Assert.Empty((await service.GetAllAsync(query)).Items);
    }

    [Fact]
    public async Task GetAllAsync_FiltersByTheMostRecentlyCreatedDeliveryStatus()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var latestPendingSale = new Sale
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.ReadyForDelivery,
            SalePaymentStatusId = (int)SalePaymentStatusOption.Unpaid,
            UserId = "seller",
            Subtotal = 100m,
            Total = 100m
        };
        var latestFailedSale = new Sale
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.ReadyForDelivery,
            SalePaymentStatusId = (int)SalePaymentStatusOption.Unpaid,
            UserId = "seller",
            Subtotal = 200m,
            Total = 200m
        };
        var saleWithoutDeliveries = new Sale
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Pending,
            SalePaymentStatusId = (int)SalePaymentStatusOption.Unpaid,
            UserId = "seller",
            Subtotal = 300m,
            Total = 300m
        };
        context.Sales.AddRange(latestPendingSale, latestFailedSale, saleWithoutDeliveries);
        await context.SaveChangesAsync();

        var olderDate = new DateTime(2026, 7, 10, 0, 0, 0, DateTimeKind.Utc);
        var newerDate = olderDate.AddDays(1);
        context.SaleDeliveries.AddRange(
            new SaleDelivery
            {
                CreatedAt = olderDate, Code = "OLD-FAILED", SaleId = latestPendingSale.Id,
                MunicipalityId = 1, DeliveryAgencyId = 1, ShippingChargedToClient = 5m,
                DeliveryStatusId = (int)DeliveryStatusCode.Failed, UserId = "seller"
            },
            new SaleDelivery
            {
                CreatedAt = newerDate, Code = "LATEST-PENDING", SaleId = latestPendingSale.Id,
                MunicipalityId = 1, DeliveryAgencyId = 1, ShippingChargedToClient = 15m,
                DeliveryStatusId = (int)DeliveryStatusCode.Pending, UserId = "seller"
            },
            new SaleDelivery
            {
                CreatedAt = olderDate.AddDays(-1), Code = "OLD-CANCELLED", SaleId = latestPendingSale.Id,
                MunicipalityId = 1, DeliveryAgencyId = 1, ShippingChargedToClient = 100m,
                DeliveryStatusId = (int)DeliveryStatusCode.Cancelled, UserId = "seller"
            },
            new SaleDelivery
            {
                CreatedAt = olderDate, Code = "OLD-PENDING", SaleId = latestFailedSale.Id,
                MunicipalityId = 1, DeliveryAgencyId = 1,
                DeliveryStatusId = (int)DeliveryStatusCode.Pending, UserId = "seller"
            },
            new SaleDelivery
            {
                CreatedAt = newerDate, Code = "LATEST-FAILED", SaleId = latestFailedSale.Id,
                MunicipalityId = 1, DeliveryAgencyId = 1,
                DeliveryStatusId = (int)DeliveryStatusCode.Failed, UserId = "seller"
            });
        await context.SaveChangesAsync();

        var result = await CreateService(context).GetAllAsync(new SaleQueryDTO
        {
            DeliveryStatusId = (int)DeliveryStatusCode.Pending
        });

        var sale = Assert.Single(result.Items);
        Assert.Equal(latestPendingSale.Id, sale.Id);
        Assert.Equal((int)DeliveryStatusCode.Pending, sale.LatestDeliveryStatusId);
        Assert.Equal(nameof(DeliveryStatusCode.Pending), sale.LatestDeliveryStatusName);
        Assert.Equal(20m, sale.TotalShippingChargedToClient);
        Assert.Equal(1, result.TotalCount);
    }

    [Fact]
    public async Task GetAllAsync_ReturnsNullLatestDeliveryStatusForSalesWithoutDeliveries()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Sales.Add(new Sale
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            SaleStatusId = (int)SaleStatusOption.Completed,
            SalePaymentStatusId = (int)SalePaymentStatusOption.Paid,
            UserId = "seller",
            Subtotal = 100m,
            Total = 100m
        });
        await context.SaveChangesAsync();

        var sale = Assert.Single((await CreateService(context).GetAllAsync(new SaleQueryDTO())).Items);

        Assert.Null(sale.LatestDeliveryStatusId);
        Assert.Null(sale.LatestDeliveryStatusName);
    }

    [Fact]
    public async Task GetByIdAsync_IncludesDeliveryDataNeededByTheOperationsScreen()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        var sale = new Sale
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.SentForDelivery,
            SalePaymentStatusId = (int)SalePaymentStatusOption.PartiallyPaid,
            UserId = "seller",
            Subtotal = 100m,
            Total = 100m
        };
        context.Sales.Add(sale);
        await context.SaveChangesAsync();

        context.SaleDeliveries.Add(new SaleDelivery
        {
            Code = "ENV-001",
            SaleId = sale.Id,
            MunicipalityId = 1,
            DeliveryAgencyId = 1,
            DeliveryStatusId = (int)DeliveryStatusCode.Sent,
            AmountToCollect = 110m,
            ShippingChargedToClient = 10m,
            DeliveryAddress = "Barrio Centro",
            UserId = "seller"
        });
        await context.SaveChangesAsync();

        var result = await CreateService(context).GetByIdAsync(sale.Id);

        var delivery = Assert.Single(result.Deliveries);
        Assert.Equal("ENV-001", delivery.Code);
        Assert.Equal((int)DeliveryStatusCode.Sent, delivery.DeliveryStatusId);
        Assert.Equal("Agencia COD", delivery.DeliveryAgencyName);
        Assert.True(delivery.DeliveryAgencyCanCollectCashOnDelivery);
        Assert.Equal("Managua", delivery.MunicipalityName);
        Assert.Equal(110m, delivery.AmountToCollect);
    }

    [Fact]
    public async Task CreateAsync_CreatesInStoreSaleWithMultipleFullPayments()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 3, salePrice: 1000m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleDate = new DateTime(2026, 7, 10, 10, 0, 0, DateTimeKind.Utc),
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    MovementDate = new DateTime(2026, 7, 10, 10, 1, 0, DateTimeKind.Utc),
                    PaymentMethodId = 1,
                    ProductAmount = 500m
                },
                new CreateSalePaymentMovementDTO
                {
                    MovementDate = new DateTime(2026, 7, 10, 10, 2, 0, DateTimeKind.Utc),
                    PaymentMethodId = (int)PaymentMethodOption.Card,
                    PaymentTerminalId = 1,
                    ProductAmount = 500m
                }
            ]
        });

        var sale = await context.Sales
            .Include(item => item.ProductVariants)
            .Include(item => item.PaymentMovements)
            .SingleAsync(item => item.Id == saleId);
        var updatedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        var movements = await context.FinancialMovements.OrderBy(item => item.Id).ToListAsync();

        Assert.Equal((int)SalePaymentStatusOption.Paid, sale.SalePaymentStatusId);
        Assert.Equal((int)SaleStatusOption.Completed, sale.SaleStatusId);
        Assert.Equal(1000m, sale.Subtotal);
        Assert.Equal(1000m, sale.Total);
        Assert.Equal(2, updatedProduct.AvailableQuantity);
        Assert.Equal(2, sale.PaymentMovements.Count);
        Assert.Equal(2, movements.Count);
        Assert.Equal(500m, movements[0].Amount);
        Assert.Equal(470.25m, movements[1].Amount);
    }

    [Fact]
    public async Task CreateAsync_AllowsPartiallyPaidInStoreSaleWithoutAffectingInventory()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 3, salePrice: 1000m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 500m
                }
            ]
        });

        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        var updatedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);

        Assert.Equal((int)SalePaymentStatusOption.PartiallyPaid, sale.SalePaymentStatusId);
        Assert.Equal((int)SaleStatusOption.Pending, sale.SaleStatusId);
        Assert.Equal(3, updatedProduct.AvailableQuantity);
        Assert.Empty(await context.InventoryMovements.ToListAsync());
    }

    [Fact]
    public async Task CreateAsync_RejectsSelectionProductsForInStoreSale()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            SelectionProducts = [new CreateSaleSelectionProductDTO { ProductId = productVariant.Id, Quantity = 1 }]
        }));

        Assert.Contains("ventas en local", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await context.Sales.ToListAsync());
        Assert.Empty(await context.ProductHolds.ToListAsync());
        Assert.Equal(2, (await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id)).AvailableQuantity);
    }

    [Fact]
    public async Task CreateAsync_AllowsSelectionProductsForDeliverySale()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SelectionProducts = [new CreateSaleSelectionProductDTO { ProductId = productVariant.Id, Quantity = 1 }]
        });

        var hold = await context.ProductHolds.SingleAsync(item => item.SaleId == saleId);
        var updatedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        Assert.Equal((int)ProductHoldStatusOption.Active, hold.ProductHoldStatusId);
        Assert.Equal(1, updatedProduct.AvailableQuantity);
        Assert.Equal(1, updatedProduct.UnavailableQuantity);
    }

    [Fact]
    public async Task AddSelectionHoldsAsync_RejectsInStoreSale()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => service.AddSelectionHoldsAsync(
            saleId,
            [new CreateSaleSelectionProductDTO { ProductId = productVariant.Id, Quantity = 1 }]));

        Assert.Contains("ventas en local", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await context.ProductHolds.Where(item => item.SaleId == saleId).ToListAsync());
    }

    [Fact]
    public async Task PatchHeaderAsync_RejectsChangingSaleWithSelectionHistoryToInStoreSale()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SelectionProducts = [new CreateSaleSelectionProductDTO { ProductId = productVariant.Id, Quantity = 1 }]
        });
        var holdId = await context.ProductHolds
            .Where(item => item.SaleId == saleId)
            .Select(item => item.Id)
            .SingleAsync();
        await service.ResolveSelectionHoldAsync(saleId, holdId, new ResolveSelectionHoldDTO { Selected = false });
        await service.MarkSelectionHoldAsReturnedAsync(saleId, holdId);

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => service.PatchHeaderAsync(
            saleId,
            new PatchSaleHeaderDTO { SaleChannelId = (int)SaleChannelOption.InStoreSale }));

        Assert.Contains("ventas en local", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            (int)ProductHoldStatusOption.NotSelected,
            (await context.ProductHolds.SingleAsync(item => item.Id == holdId)).ProductHoldStatusId);
        Assert.Equal(
            (int)SaleChannelOption.Whatsapp,
            (await context.Sales.SingleAsync(item => item.Id == saleId)).SaleChannelId);
    }

    [Fact]
    public async Task CreateAsync_RecordsUsdCashPaymentAsPaidWithoutRefundPending()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 800m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 800m,
                    AmountReceivedUsd = 21.85m,
                    ExchangeRate = 36.62m
                }
            ]
        });

        var sale = await context.Sales.Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        var payment = Assert.Single(sale.PaymentMovements);
        var movement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == payment.Id);

        Assert.Equal((int)SalePaymentStatusOption.Paid, sale.SalePaymentStatusId);
        Assert.Equal((int)SaleStatusOption.Completed, sale.SaleStatusId);
        Assert.Equal(21.85m, payment.AmountReceivedUsd);
        Assert.Equal(36.62m, payment.ExchangeRate);
        Assert.Equal(0.15m, payment.ExchangeDifferenceNio);
        Assert.Equal(800.15m, movement.Amount);
        Assert.Equal(36.62m, movement.ExchangeRate);

        var balance = await new FinancialService(context).GetCurrentBalanceAsync();
        Assert.Equal(800.15m, balance.IncomeTotalNio);
        Assert.Equal(800.15m, balance.BalanceNio);
    }

    [Fact]
    public async Task CreateAsync_AcceptsUsdTransferAndRecordsConvertedFinancialAmount()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 800m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Transfer,
                    ProductAmount = 800m,
                    AmountReceivedUsd = 21.85m,
                    ExchangeRate = 36.62m
                }
            ]
        });

        var sale = await context.Sales.Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        var payment = Assert.Single(sale.PaymentMovements);
        var movement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == payment.Id);

        Assert.Equal((int)SalePaymentStatusOption.Paid, sale.SalePaymentStatusId);
        Assert.Equal((int)PaymentMethodOption.Transfer, payment.PaymentMethodId);
        Assert.Equal(21.85m, payment.AmountReceivedUsd);
        Assert.Equal(0.15m, payment.ExchangeDifferenceNio);
        Assert.Equal(800.15m, movement.Amount);
    }

    [Fact]
    public async Task CreateAsync_RejectsUsdCardPayment()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 800m, unitCostNio: 400m);
        var service = CreateService(context);

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Card,
                    PaymentTerminalId = 1,
                    ProductAmount = 800m,
                    AmountReceivedUsd = 21.85m,
                    ExchangeRate = 36.62m
                }
            ]
        }));
    }

    [Fact]
    public async Task CreateAsync_AcceptsSmallNegativeUsdExchangeDifferenceWithoutLeavingBalance()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 800m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 800m,
                    AmountReceivedUsd = 21.84m,
                    ExchangeRate = 36.62m
                }
            ]
        });

        var sale = await context.Sales.Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        var payment = Assert.Single(sale.PaymentMovements);

        Assert.Equal((int)SalePaymentStatusOption.Paid, sale.SalePaymentStatusId);
        Assert.Equal(-0.22m, payment.ExchangeDifferenceNio);
    }

    [Fact]
    public async Task CreateAsync_NormalizesUsdTenderToPersistedPrecisionBeforeCalculatingDifference()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 800m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 800m,
                    AmountReceivedUsd = 21.845m,
                    ExchangeRate = 36.61999m
                }
            ]
        });

        var payment = await context.SalePaymentMovements.SingleAsync(item => item.SaleId == saleId);

        Assert.Equal(21.85m, payment.AmountReceivedUsd);
        Assert.Equal(36.6200m, payment.ExchangeRate);
        Assert.Equal(0.15m, payment.ExchangeDifferenceNio);
    }

    [Fact]
    public async Task CreateAsync_RoundsConvertedUsdTotalBeforeDerivingExchangeDifference()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 730.37m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 730.37m,
                    AmountReceivedUsd = 20.01m,
                    ExchangeRate = 36.5m
                }
            ]
        });

        var payment = await context.SalePaymentMovements.SingleAsync(item => item.SaleId == saleId);
        var movement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == payment.Id);

        Assert.Equal(0m, payment.ExchangeDifferenceNio);
        Assert.Equal(730.37m, movement.Amount);

        var refundId = await service.RefundPaymentMovementAsync(saleId, payment.Id, new RefundSalePaymentMovementDTO());
        var refundMovement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == refundId);
        Assert.Equal(730.37m, refundMovement.Amount);
    }

    [Fact]
    public async Task CreateAsync_RejectsUsdExchangeDifferenceOutsideTolerance()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 800m, unitCostNio: 400m);
        var service = CreateService(context);

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 800m,
                    AmountReceivedUsd = 21.83m,
                    ExchangeRate = 36.62m
                }
            ]
        }));
    }

    [Fact]
    public async Task CreateAsync_RejectsUsdTenderWhoseConvertedFinancialAmountRoundsToZero()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 0.10m, unitCostNio: 0.05m);
        var service = CreateService(context);

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 0.10m,
                    AmountReceivedUsd = 0.01m,
                    ExchangeRate = 0.10m
                }
            ]
        }));

        Assert.Contains("movimiento financiero mayor que cero", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RefundPaymentMovementAsync_FullyReversesUsdTenderAtOriginalRate()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 800m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 800m,
                    AmountReceivedUsd = 21.85m,
                    ExchangeRate = 36.62m
                }
            ]
        });
        var paymentId = await context.SalePaymentMovements.Where(item => item.SaleId == saleId).Select(item => item.Id).SingleAsync();

        var refundId = await service.RefundPaymentMovementAsync(saleId, paymentId, new RefundSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Cash,
            ProductAmount = 800m,
            ShippingAmount = 0m
        });

        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        var refund = await context.SalePaymentMovements.SingleAsync(item => item.Id == refundId);
        var financialMovement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == refundId);
        Assert.Equal((int)SalePaymentStatusOption.Unpaid, sale.SalePaymentStatusId);
        Assert.Equal(21.85m, refund.AmountReceivedUsd);
        Assert.Equal(36.62m, refund.ExchangeRate);
        Assert.Equal(0.15m, refund.ExchangeDifferenceNio);
        Assert.Equal(800.15m, financialMovement.Amount);
        Assert.Equal(36.62m, financialMovement.ExchangeRate);

        var balance = await new FinancialService(context).GetCurrentBalanceAsync();
        Assert.Equal(800.15m, balance.IncomeTotalNio);
        Assert.Equal(800.15m, balance.ExpenseTotalNio);
        Assert.Equal(0m, balance.BalanceNio);
    }

    [Fact]
    public async Task RefundPaymentMovementAsync_ReopensCompletedInStoreSaleAndAllowsCancellation()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Cash, ProductAmount = 500m }]
        });
        var paymentMovementId = await context.SalePaymentMovements
            .Where(item => item.SaleId == saleId && item.MovementDirectionId == (int)MovementDirectionOptions.In)
            .Select(item => item.Id)
            .SingleAsync();

        await service.RefundPaymentMovementAsync(saleId, paymentMovementId, new RefundSalePaymentMovementDTO());

        var reopenedSale = await context.Sales.SingleAsync(item => item.Id == saleId);
        Assert.Equal((int)SalePaymentStatusOption.Unpaid, reopenedSale.SalePaymentStatusId);
        Assert.Equal((int)SaleStatusOption.Reserved, reopenedSale.SaleStatusId);
        Assert.Equal(0, (await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id)).AvailableQuantity);

        await service.CancelAsync(saleId);

        var cancelledSale = await context.Sales.SingleAsync(item => item.Id == saleId);
        Assert.Equal((int)SaleStatusOption.Cancelled, cancelledSale.SaleStatusId);
        Assert.Equal(1, (await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id)).AvailableQuantity);
    }

    [Fact]
    public async Task PatchHeaderAsync_UpdatesHeaderWithoutReplacingProductsOrInventoryMovements()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        var originalSaleProductId = await context.SaleProducts
            .Where(item => item.SaleId == saleId)
            .Select(item => item.Id)
            .SingleAsync();
        var originalInventoryMovementId = await context.InventoryMovements
            .Where(item => item.SaleProductId == originalSaleProductId)
            .Select(item => item.Id)
            .SingleAsync();

        await service.PatchHeaderAsync(saleId, new PatchSaleHeaderDTO
        {
            SaleDate = new DateTime(2026, 7, 11, 12, 0, 0, DateTimeKind.Utc),
            Comments = "Cliente pidio envolver para regalo"
        });

        var sale = await context.Sales.Include(item => item.ProductVariants).SingleAsync(item => item.Id == saleId);
        var updatedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        var inventoryMovement = await context.InventoryMovements.SingleAsync(item => item.Id == originalInventoryMovementId);

        Assert.Equal(new DateTime(2026, 7, 11, 12, 0, 0, DateTimeKind.Utc), sale.SaleDate);
        Assert.Equal("Cliente pidio envolver para regalo", sale.Comments);
        Assert.Equal(originalSaleProductId, sale.ProductVariants.Single().Id);
        Assert.Equal(originalSaleProductId, inventoryMovement.SaleProductId);
        Assert.Equal(new DateTime(2026, 7, 11, 12, 0, 0, DateTimeKind.Utc), inventoryMovement.MovementDate);
        Assert.Equal(2, updatedProduct.AvailableQuantity);
    }

    [Fact]
    public async Task PatchHeaderAsync_PreservesDatesOfReturnMovementsLinkedToSaleProduct()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var originalSaleDate = new DateTime(2026, 7, 10, 10, 0, 0, DateTimeKind.Utc);
        var returnReceivedAt = new DateTime(2026, 7, 12, 11, 0, 0, DateTimeKind.Utc);
        var exchangeReceivedAt = new DateTime(2026, 7, 13, 12, 0, 0, DateTimeKind.Utc);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleDate = originalSaleDate,
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });
        var saleProductId = await context.SaleProducts
            .Where(item => item.SaleId == saleId)
            .Select(item => item.Id)
            .SingleAsync();

        var customerReturn = new InventoryMovement
        {
            ProductId = productVariant.Id,
            SaleProductId = saleProductId,
            InventoryMovementTypeId = (int)InventoryMovementTypeOption.CustomerReturn,
            FromStockBucketId = (int)InventoryStockBucketOption.OutOfInventory,
            ToStockBucketId = (int)InventoryStockBucketOption.Available,
            Quantity = 1,
            MovementDate = returnReceivedAt
        };
        var exchangeReturn = new InventoryMovement
        {
            ProductId = productVariant.Id,
            SaleProductId = saleProductId,
            InventoryMovementTypeId = (int)InventoryMovementTypeOption.ExchangeReturnReceivedByAgency,
            FromStockBucketId = (int)InventoryStockBucketOption.OutOfInventory,
            ToStockBucketId = (int)InventoryStockBucketOption.Available,
            Quantity = 1,
            MovementDate = exchangeReceivedAt
        };
        context.InventoryMovements.AddRange(customerReturn, exchangeReturn);
        await context.SaveChangesAsync();

        var correctedSaleDate = new DateTime(2026, 7, 11, 14, 0, 0, DateTimeKind.Utc);
        await service.PatchHeaderAsync(saleId, new PatchSaleHeaderDTO { SaleDate = correctedSaleDate });

        var originalReservation = await context.InventoryMovements.SingleAsync(item =>
            item.SaleProductId == saleProductId &&
            item.InventoryMovementTypeId == (int)InventoryMovementTypeOption.ReservationCreated);
        Assert.Equal(correctedSaleDate, originalReservation.MovementDate);
        Assert.Equal(returnReceivedAt, customerReturn.MovementDate);
        Assert.Equal(exchangeReceivedAt, exchangeReturn.MovementDate);
    }

    [Fact]
    public async Task PatchHeaderAsync_AllowsClearingNullableHeaderFields()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        context.Clients.Add(new Client { Id = 1, Name = "Cliente prueba" });
        await context.SaveChangesAsync();
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Pending,
            ClientId = 1,
            Comments = "Entregar por la tarde",
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        var patch = JsonSerializer.Deserialize<PatchSaleHeaderDTO>(
            """
            {
              "ClientId": null,
              "MunicipalityId": null,
              "Comments": null
            }
            """)!;

        await service.PatchHeaderAsync(saleId, patch);

        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);

        Assert.Null(sale.ClientId);
        Assert.Null(sale.Comments);
    }

    [Fact]
    public async Task ReplaceProductsAsync_ReplacesProductsAndRecalculatesInventoryAndTotals()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var firstProduct = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var secondProduct = await AddProductAsync(context, availableQuantity: 4, salePrice: 300m, unitCostNio: 100m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = firstProduct.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        await service.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO
                {
                    ProductId = secondProduct.Id,
                    Quantity = 2,
                    DiscountSourceId = (int)DiscountSourceOption.Manual,
                    DiscountAmount = 25m
                }
            ]
        });

        var sale = await context.Sales.Include(item => item.ProductVariants).SingleAsync(item => item.Id == saleId);
        var reloadedFirstProduct = await context.ProductVariants.SingleAsync(item => item.Id == firstProduct.Id);
        var reloadedSecondProduct = await context.ProductVariants.SingleAsync(item => item.Id == secondProduct.Id);
        var movements = await context.InventoryMovements.ToListAsync();

        Assert.Equal(600m, sale.Subtotal);
        Assert.Equal(50m, sale.TotalDiscount);
        Assert.Equal(550m, sale.Total);
        Assert.Equal(firstProduct.Quantity, reloadedFirstProduct.AvailableQuantity);
        Assert.Equal(2, reloadedSecondProduct.AvailableQuantity);
        Assert.Single(sale.ProductVariants);
        Assert.Equal(secondProduct.Id, sale.ProductVariants.Single().ProductId);
        Assert.Single(movements);
        Assert.Equal(sale.ProductVariants.Single().Id, movements.Single().SaleProductId);
    }
    [Fact]
    public async Task ReplaceProductsAsync_AllowsPaidSaleWithPendingDeliveryAndMarksRefundPendingWhenOverpaid()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var firstProduct = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var secondProduct = await AddProductAsync(context, availableQuantity: 4, salePrice: 300m, unitCostNio: 100m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.ReadyForDelivery,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = firstProduct.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = 1,
                    ProductAmount = 500m
                }
            ]
        });

        context.SaleDeliveries.Add(new SaleDelivery
        {
            Code = "DEL-001",
            SaleId = saleId,
            MunicipalityId = 1,
            DeliveryAgencyId = 1,
            DeliveryStatusId = (int)DeliveryStatusCode.Pending,
            AmountToCollect = 0,
            ShippingChargedToClient = 0,
            ShippingPaidToAgency = 0,
            UserId = "test-user"
        });
        await context.SaveChangesAsync();

        await service.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO
                {
                    ProductId = secondProduct.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        var sale = await context.Sales.Include(item => item.ProductVariants).SingleAsync(item => item.Id == saleId);
        var reloadedFirstProduct = await context.ProductVariants.SingleAsync(item => item.Id == firstProduct.Id);
        var reloadedSecondProduct = await context.ProductVariants.SingleAsync(item => item.Id == secondProduct.Id);

        Assert.Equal(300m, sale.Total);
        Assert.Equal((int)SalePaymentStatusOption.RefundPending, sale.SalePaymentStatusId);
        Assert.Equal(firstProduct.Quantity, reloadedFirstProduct.AvailableQuantity);
        Assert.Equal(3, reloadedSecondProduct.AvailableQuantity);
        Assert.Single(sale.ProductVariants);
        Assert.Equal(secondProduct.Id, sale.ProductVariants.Single().ProductId);
    }

    [Fact]
    public async Task ReplaceProductsAsync_AddsProductWithoutRecreatingUnchangedLinesOrMovements()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var firstProduct = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var secondProduct = await AddProductAsync(context, availableQuantity: 3, salePrice: 300m, unitCostNio: 100m);
        var addedProduct = await AddProductAsync(context, availableQuantity: 3, salePrice: 200m, unitCostNio: 80m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants =
            [
                new CreateSaleProductDTO { ProductId = firstProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None },
                new CreateSaleProductDTO { ProductId = secondProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }
            ]
        });
        var originalLines = await context.SaleProducts.Where(line => line.SaleId == saleId).ToListAsync();
        var firstLine = originalLines.Single(line => line.ProductId == firstProduct.Id);
        var secondLine = originalLines.Single(line => line.ProductId == secondProduct.Id);
        var originalMovementIds = await context.InventoryMovements
            .Where(movement => movement.SaleProductId == firstLine.Id || movement.SaleProductId == secondLine.Id)
            .Select(movement => movement.Id)
            .ToListAsync();

        firstProduct.SalePrice = 900m;
        firstProduct.UnitCostNio = 450m;
        secondProduct.SalePrice = 700m;
        secondProduct.UnitCostNio = 350m;
        await context.SaveChangesAsync();

        await service.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO { SaleProductId = firstLine.Id, ProductId = firstProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None },
                new ReplaceSaleProductDTO { SaleProductId = secondLine.Id, ProductId = secondProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None },
                new ReplaceSaleProductDTO { ProductId = addedProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }
            ]
        });

        var updatedLines = await context.SaleProducts.Where(line => line.SaleId == saleId).ToListAsync();
        var movements = await context.InventoryMovements.OrderBy(movement => movement.Id).ToListAsync();

        Assert.Contains(updatedLines, line => line.Id == firstLine.Id && line.OriginalUnitPrice == 500m && line.UnitCostAtSale == 200m);
        Assert.Contains(updatedLines, line => line.Id == secondLine.Id && line.OriginalUnitPrice == 300m && line.UnitCostAtSale == 100m);
        Assert.Equal(3, movements.Count);
        Assert.All(originalMovementIds, movementId => Assert.Contains(movements, movement => movement.Id == movementId));
        Assert.Single(movements, movement => movement.ProductId == addedProduct.Id && movement.Quantity == 1);
    }

    [Fact]
    public async Task ReplaceProductsAsync_RemovesProductWithoutRecreatingRetainedLine()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var retainedProduct = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var removedProduct = await AddProductAsync(context, availableQuantity: 3, salePrice: 300m, unitCostNio: 100m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants =
            [
                new CreateSaleProductDTO { ProductId = retainedProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None },
                new CreateSaleProductDTO { ProductId = removedProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }
            ]
        });
        var lines = await context.SaleProducts.Where(line => line.SaleId == saleId).ToListAsync();
        var retainedLine = lines.Single(line => line.ProductId == retainedProduct.Id);
        var retainedMovementId = await context.InventoryMovements
            .Where(movement => movement.SaleProductId == retainedLine.Id)
            .Select(movement => movement.Id)
            .SingleAsync();

        await service.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO
                {
                    SaleProductId = retainedLine.Id,
                    ProductId = retainedProduct.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        var updatedLine = await context.SaleProducts.SingleAsync(line => line.SaleId == saleId);
        var movement = await context.InventoryMovements.SingleAsync();
        var updatedRetainedProduct = await context.ProductVariants.SingleAsync(productVariant => productVariant.Id == retainedProduct.Id);
        var updatedRemovedProduct = await context.ProductVariants.SingleAsync(productVariant => productVariant.Id == removedProduct.Id);

        Assert.Equal(retainedLine.Id, updatedLine.Id);
        Assert.Equal(retainedMovementId, movement.Id);
        Assert.Equal(2, updatedRetainedProduct.AvailableQuantity);
        Assert.Equal(3, updatedRemovedProduct.AvailableQuantity);
    }

    [Fact]
    public async Task ReplaceProductsAsync_ChangesOnlyQuantityDeltaAndPreservesFrozenValues()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 4, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var line = await context.SaleProducts.SingleAsync(item => item.SaleId == saleId);
        var originalMovementId = await context.InventoryMovements.Select(movement => movement.Id).SingleAsync();

        productVariant.SalePrice = 900m;
        productVariant.UnitCostNio = 450m;
        await context.SaveChangesAsync();

        await service.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO
                {
                    SaleProductId = line.Id,
                    ProductId = productVariant.Id,
                    Quantity = 2,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        var increasedLine = await context.SaleProducts.SingleAsync(item => item.SaleId == saleId);
        var increasedMovements = await context.InventoryMovements.OrderBy(movement => movement.Id).ToListAsync();
        Assert.Equal(line.Id, increasedLine.Id);
        Assert.Equal(500m, increasedLine.OriginalUnitPrice);
        Assert.Equal(200m, increasedLine.UnitCostAtSale);
        Assert.Equal(2, increasedLine.Quantity);
        Assert.Equal(2, increasedMovements.Count);
        Assert.Contains(increasedMovements, movement => movement.Id == originalMovementId);
        Assert.Contains(increasedMovements, movement => movement.Quantity == 1 && movement.Comments == "Cantidad de la linea de venta aumentada.");
        Assert.Equal(2, (await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id)).AvailableQuantity);

        await service.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO
                {
                    SaleProductId = line.Id,
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        Assert.Equal(3, (await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id)).AvailableQuantity);
        Assert.Contains(await context.InventoryMovements.ToListAsync(), movement =>
            movement.InventoryMovementTypeId == (int)InventoryMovementTypeOption.ReservationReleased && movement.Quantity == 1);

        await service.CancelAsync(saleId);

        Assert.Equal(4, (await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id)).AvailableQuantity);
    }

    [Fact]
    public async Task ReplaceProductsAsync_RejectsQuantityBelowActiveReturnAfterDeliveryFails()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        var productVariant = await AddProductAsync(context, availableQuantity: 5, salePrice: 500m, unitCostNio: 200m);
        var saleService = CreateService(context);
        var saleId = await saleService.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 3, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var line = await context.SaleProducts.SingleAsync(item => item.SaleId == saleId);
        var deliveryId = await saleService.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-RETURN",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });
        await saleService.MarkDeliveryAsSentAsync(saleId, deliveryId);
        var returnService = CreateReturnService(context);
        var returnId = await returnService.CreateAsync(saleId, new CreateSaleReturnDTO
        {
            ReasonId = (int)SaleReturnReasonOption.CustomerPreference,
            MethodId = (int)SaleReturnMethodOption.InStore,
            Items =
            [
                new CreateSaleReturnItemDTO
                {
                    OriginalSaleProductId = line.Id,
                    Quantity = 2,
                    RecognizedUnitAmount = 0m
                }
            ]
        });
        var returnItemId = await context.SaleReturnItems
            .Where(item => item.SaleReturnId == returnId)
            .Select(item => item.Id)
            .SingleAsync();
        await returnService.ReceiveAsync(saleId, returnId, new ReceiveSaleReturnDTO
        {
            Items = [new ReceiveSaleReturnItemDTO { SaleReturnItemId = returnItemId }]
        });
        await saleService.MarkDeliveryAsFailedAsync(saleId, deliveryId);

        await saleService.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO
                {
                    SaleProductId = line.Id,
                    ProductId = productVariant.Id,
                    Quantity = 3,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        var inventoryAfterPriceOnlyReplacement = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        Assert.Equal(4, inventoryAfterPriceOnlyReplacement.AvailableQuantity);
        Assert.Equal(1, inventoryAfterPriceOnlyReplacement.ReservedQuantity);

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => saleService.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO
                {
                    SaleProductId = line.Id,
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        }));

        Assert.Contains("2 unidades", exception.Message, StringComparison.OrdinalIgnoreCase);
        var unchangedLine = await context.SaleProducts.SingleAsync(item => item.Id == line.Id);
        Assert.Equal(3, unchangedLine.Quantity);
        Assert.Equal(500m, unchangedLine.FinalUnitPrice);
    }

    [Fact]
    public async Task ReplaceProductsAsync_RejectsPriceBelowActiveExchangeRecognitionAfterDeliveryFails()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        var originalProduct = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var replacementProduct = await AddProductAsync(context, availableQuantity: 2, salePrice: 600m, unitCostNio: 250m);
        var saleService = CreateService(context);
        var saleId = await saleService.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = originalProduct.Id, Quantity = 2, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var line = await context.SaleProducts.SingleAsync(item => item.SaleId == saleId);
        var deliveryId = await saleService.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-EXCHANGE",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });
        await saleService.MarkDeliveryAsSentAsync(saleId, deliveryId);
        var exchangeService = CreateExchangeService(context);
        var exchangeId = await exchangeService.CreateAsync(saleId, new CreateSaleExchangeDTO
        {
            ReturnItems =
            [
                new CreateExchangeReturnItemDTO
                {
                    OriginalSaleProductId = line.Id,
                    Quantity = 1,
                    RecognizedUnitAmount = 450m
                }
            ],
            OutboundItems =
            [
                new CreateExchangeOutboundItemDTO
                {
                    ProductId = replacementProduct.Id,
                    Quantity = 1,
                    ItemTypeId = (int)ExchangeOutboundItemTypeOption.Replacement
                }
            ]
        });
        await exchangeService.CompleteHandoverAsync(saleId, exchangeId);
        await saleService.MarkDeliveryAsFailedAsync(saleId, deliveryId);

        await saleService.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO
                {
                    SaleProductId = line.Id,
                    ProductId = originalProduct.Id,
                    Quantity = 2,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        var inventoryAfterPriceOnlyReplacement = await context.ProductVariants.SingleAsync(item => item.Id == originalProduct.Id);
        Assert.Equal(2, inventoryAfterPriceOnlyReplacement.AvailableQuantity);
        Assert.Equal(1, inventoryAfterPriceOnlyReplacement.ReservedQuantity);

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => saleService.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants =
            [
                new ReplaceSaleProductDTO
                {
                    SaleProductId = line.Id,
                    ProductId = originalProduct.Id,
                    Quantity = 2,
                    DiscountAmount = 100m,
                    DiscountSourceId = (int)DiscountSourceOption.Manual
                }
            ]
        }));

        Assert.Contains("monto unitario", exception.Message, StringComparison.OrdinalIgnoreCase);
        var unchangedLine = await context.SaleProducts.SingleAsync(item => item.Id == line.Id);
        Assert.Equal(0m, unchangedLine.DiscountAmount);
        Assert.Equal(500m, unchangedLine.FinalUnitPrice);
    }

    [Fact]
    public async Task AddPaymentMovementAsync_AddsPaymentAndFinancialMovement()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ]
        });

        var paymentId = await service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO
        {
            MovementDate = new DateTime(2026, 7, 10, 11, 0, 0, DateTimeKind.Utc),
            PaymentMethodId = (int)PaymentMethodOption.Cash,
            ProductAmount = 200m
        });

        var sale = await context.Sales.Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        var movement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == paymentId);

        Assert.Equal((int)SalePaymentStatusOption.PartiallyPaid, sale.SalePaymentStatusId);
        Assert.Single(sale.PaymentMovements);
        Assert.Equal(200m, movement.Amount);
        Assert.Equal((int)MovementDirectionOptions.In, movement.MovementDirectionId);
        Assert.Equal((int)FinancialMovementTypeOption.SalePayment, movement.FinancialMovementTypeId);
    }

    [Fact]
    public async Task UpdatePaymentMovementAsync_UpdatesPaymentAndFinancialMovement()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 200m
                }
            ]
        });
        var paymentId = await context.SalePaymentMovements
            .Where(item => item.SaleId == saleId)
            .Select(item => item.Id)
            .SingleAsync();

        await service.UpdatePaymentMovementAsync(saleId, paymentId, new UpdateSalePaymentMovementDTO
        {
            MovementDate = new DateTime(2026, 7, 10, 12, 0, 0, DateTimeKind.Utc),
            PaymentMethodId = (int)PaymentMethodOption.Transfer,
            ProductAmount = 500m
        });

        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        var payment = await context.SalePaymentMovements.SingleAsync(item => item.Id == paymentId);
        var movement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == paymentId);

        Assert.Equal((int)SalePaymentStatusOption.Paid, sale.SalePaymentStatusId);
        Assert.Equal((int)PaymentMethodOption.Transfer, payment.PaymentMethodId);
        Assert.Equal(500m, payment.GrossAmount);
        Assert.Equal(new DateTime(2026, 7, 10, 12, 0, 0, DateTimeKind.Utc), movement.MovementDate);
        Assert.Equal(500m, movement.Amount);
    }

    [Fact]
    public async Task RefundPaymentMovementAsync_AllowsPartialCashRefundAndUpdatesPaymentStatus()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 500m
                }
            ]
        });
        var paymentId = await context.SalePaymentMovements
            .Where(item => item.SaleId == saleId)
            .Select(item => item.Id)
            .SingleAsync();

        var refundId = await service.RefundPaymentMovementAsync(saleId, paymentId, new RefundSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Transfer,
            ProductAmount = 200m
        });

        var sale = await context.Sales.Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        var refund = await context.SalePaymentMovements.SingleAsync(item => item.Id == refundId);
        var movement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == refundId);

        Assert.Equal((int)SalePaymentStatusOption.PartiallyPaid, sale.SalePaymentStatusId);
        Assert.Equal((int)MovementDirectionOptions.Out, refund.MovementDirectionId);
        Assert.Equal(paymentId, refund.ReversedSalePaymentMovementId);
        Assert.Equal(200m, refund.GrossAmount);
        Assert.Equal((int)FinancialMovementTypeOption.CustomerRefund, movement.FinancialMovementTypeId);
        Assert.Equal((int)MovementDirectionOptions.Out, movement.MovementDirectionId);
    }

    [Fact]
    public async Task RefundPaymentMovementAsync_RequiresFullRefundForCardPayments()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 3, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants =
            [
                new CreateSaleProductDTO
                {
                    ProductId = productVariant.Id,
                    Quantity = 1,
                    DiscountSourceId = (int)DiscountSourceOption.None
                }
            ],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Card,
                    PaymentTerminalId = 1,
                    ProductAmount = 500m
                }
            ]
        });
        var paymentId = await context.SalePaymentMovements
            .Where(item => item.SaleId == saleId)
            .Select(item => item.Id)
            .SingleAsync();

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.RefundPaymentMovementAsync(saleId, paymentId, new RefundSalePaymentMovementDTO
        {
            ProductAmount = 200m
        }));

        var refundId = await service.RefundPaymentMovementAsync(saleId, paymentId, new RefundSalePaymentMovementDTO());
        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        var originalPayment = await context.SalePaymentMovements.SingleAsync(item => item.Id == paymentId);
        var refund = await context.SalePaymentMovements.SingleAsync(item => item.Id == refundId);
        var movement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == refundId);

        Assert.Equal((int)SalePaymentStatusOption.Unpaid, sale.SalePaymentStatusId);
        Assert.Equal(originalPayment.GrossAmount, refund.GrossAmount);
        Assert.Equal(originalPayment.CommissionAmount, refund.CommissionAmount);
        Assert.Equal(originalPayment.IncomeTaxAmount, refund.IncomeTaxAmount);
        Assert.Equal(originalPayment.NetReceivedAmount, movement.Amount);
        Assert.Equal((int)FinancialMovementTypeOption.CustomerRefund, movement.FinancialMovementTypeId);
    }
    [Fact]
    public async Task UpdatePaymentMovementAsync_PatchesOnlyTheSpecifiedFields()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants =
            [
                new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }
            ],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    MovementDate = new DateTime(2026, 7, 10, 10, 0, 0, DateTimeKind.Utc),
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 200m
                }
            ]
        });
        var paymentId = await context.SalePaymentMovements.Where(item => item.SaleId == saleId).Select(item => item.Id).SingleAsync();

        await service.UpdatePaymentMovementAsync(saleId, paymentId, new UpdateSalePaymentMovementDTO { ProductAmount = 250m });

        var payment = await context.SalePaymentMovements.SingleAsync(item => item.Id == paymentId);
        Assert.Equal((int)PaymentMethodOption.Cash, payment.PaymentMethodId);
        Assert.Equal(new DateTime(2026, 7, 10, 10, 0, 0, DateTimeKind.Utc), payment.MovementDate);
        Assert.Equal(250m, payment.GrossAmount);
    }

    [Fact]
    public async Task UpdatePaymentMovementAsync_PreservesNioTenderWhenOnlyDateChanges()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 800m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 800m,
                    AmountReceivedNio = 1000m,
                    ChangeGivenNio = 200m
                }
            ]
        });
        var paymentId = await context.SalePaymentMovements.Where(item => item.SaleId == saleId).Select(item => item.Id).SingleAsync();
        var newMovementDate = new DateTime(2026, 7, 11, 10, 0, 0, DateTimeKind.Utc);

        await service.UpdatePaymentMovementAsync(
            saleId,
            paymentId,
            new UpdateSalePaymentMovementDTO { MovementDate = newMovementDate });

        var payment = await context.SalePaymentMovements.SingleAsync(item => item.Id == paymentId);
        Assert.Equal(newMovementDate, payment.MovementDate);
        Assert.Equal(1000m, payment.AmountReceivedNio);
        Assert.Equal(200m, payment.ChangeGivenNio);
    }

    [Fact]
    public async Task UpdatePaymentMovementAsync_RejectsAllocationChangeWhenCashChangeWasRecorded()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 800m, unitCostNio: 400m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.InStoreSale,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO
                {
                    PaymentMethodId = (int)PaymentMethodOption.Cash,
                    ProductAmount = 800m,
                    AmountReceivedNio = 1000m,
                    ChangeGivenNio = 200m
                }
            ]
        });
        var paymentId = await context.SalePaymentMovements.Where(item => item.SaleId == saleId).Select(item => item.Id).SingleAsync();

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.UpdatePaymentMovementAsync(
            saleId,
            paymentId,
            new UpdateSalePaymentMovementDTO { ProductAmount = 700m }));

        var payment = await context.SalePaymentMovements.SingleAsync(item => item.Id == paymentId);
        Assert.Equal(800m, payment.GrossAmount);
        Assert.Equal(1000m, payment.AmountReceivedNio);
        Assert.Equal(200m, payment.ChangeGivenNio);
    }

    [Fact]
    public async Task CreateAsync_RequiresATerminalForCardPayments()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants =
            [
                new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }
            ],
            PaymentMovements =
            [
                new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Card, ProductAmount = 500m }
            ]
        }));
    }

    [Fact]
    public async Task CreateDeliveryAsync_CreatesCodDeliveryMarksSaleReadyAndCanBeSent()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleDate = new DateTime(2026, 12, 17, 2, 0, 0, DateTimeKind.Utc),
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });

        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-001",
            MunicipalityId = 1,
            DeliveryAgencyId = 1,
            ShippingChargedToClient = 50m,
            DeliveryAddress = "De la rotonda 2 cuadras al norte"
        });

        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        var reservedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        Assert.Equal(new DateOnly(2026, 12, 16), delivery.DeliveryDate);
        Assert.Equal(550m, delivery.AmountToCollect);
        Assert.Equal("De la rotonda 2 cuadras al norte", delivery.DeliveryAddress);
        Assert.Equal((int)SaleStatusOption.ReadyForDelivery, sale.SaleStatusId);
        Assert.Equal(0, reservedProduct.AvailableQuantity);
        Assert.Equal(1, reservedProduct.ReservedQuantity);

        await service.MarkDeliveryAsSentAsync(saleId, deliveryId);

        delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        var sentProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        Assert.Equal((int)DeliveryStatusCode.Sent, delivery.DeliveryStatusId);
        Assert.Equal((int)SaleStatusOption.SentForDelivery, sale.SaleStatusId);
        Assert.Equal(0, sentProduct.ReservedQuantity);

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-004",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        }));
        Assert.Contains("envio activo", exception.Message, StringComparison.OrdinalIgnoreCase);
    }


    [Fact]
    public async Task CancelDeliveryAsync_RefundsShippingWhileProductRefundIsPending()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var expensive = await AddProductAsync(context, 1, 500m, 200m);
        var cheaper = await AddProductAsync(context, 1, 300m, 120m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = expensive.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Transfer, ProductAmount = 500m }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "REFUND-PENDING", MunicipalityId = 1, DeliveryAgencyId = 1, ShippingChargedToClient = 50m
        });
        var paymentId = await service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Transfer, ShippingAmount = 50m, SaleDeliveryId = deliveryId
        });
        await service.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants = [new ReplaceSaleProductDTO { ProductId = cheaper.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });

        await service.CancelDeliveryAsync(saleId, deliveryId);

        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        var refund = await context.SalePaymentMovements.SingleAsync(item => item.ReversedSalePaymentMovementId == paymentId);
        Assert.Equal((int)SalePaymentStatusOption.RefundPending, sale.SalePaymentStatusId);
        Assert.Equal((int)DeliveryStatusCode.Cancelled, delivery.DeliveryStatusId);
        Assert.Equal(0m, delivery.AmountToCollect);
        Assert.Equal(0m, refund.ProductAmount);
        Assert.Equal(50m, refund.ShippingAmount);
        Assert.True(await context.FinancialMovements.AnyAsync(item => item.SalePaymentMovementId == refund.Id));
    }

    [Fact]
    public async Task CancelDeliveryAsync_ClearsOutstandingCollectionAmount()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var product = await AddProductAsync(context, 1, 500m, 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "CLEAR-COLLECTION", MunicipalityId = 1, DeliveryAgencyId = 1, ShippingChargedToClient = 50m
        });
        Assert.True((await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId)).AmountToCollect > 0);

        await service.CancelDeliveryAsync(saleId, deliveryId);

        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        Assert.Equal((int)DeliveryStatusCode.Cancelled, delivery.DeliveryStatusId);
        Assert.Equal(0m, delivery.AmountToCollect);
    }

    [Fact]
    public async Task DeliveryTransitions_CancelFailAndCompleteFollowTheirExpectedFlow()
    {
        await using var context = CreateContext(ignoreTransactionWarnings: true);
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Transfer, ProductAmount = 500m }]
        });

        var pendingDeliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-CANCELLED",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });
        await Assert.ThrowsAsync<AppBadRequestException>(() => service.MarkDeliveryAsCompletedAsync(saleId, pendingDeliveryId));
        await service.CancelDeliveryAsync(saleId, pendingDeliveryId);

        var failedDeliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-FAILED",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });
        await service.MarkDeliveryAsSentAsync(saleId, failedDeliveryId);
        await service.MarkDeliveryAsFailedAsync(saleId, failedDeliveryId);

        var failedDelivery = await context.SaleDeliveries.SingleAsync(item => item.Id == failedDeliveryId);
        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        Assert.Equal((int)DeliveryStatusCode.Failed, failedDelivery.DeliveryStatusId);
        Assert.Equal((int)SaleStatusOption.ReadyForDelivery, sale.SaleStatusId);

        var completedDeliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-COMPLETED",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });
        await service.MarkDeliveryAsSentAsync(saleId, completedDeliveryId);
        await service.MarkDeliveryAsCompletedAsync(saleId, completedDeliveryId);

        var completedDelivery = await context.SaleDeliveries.SingleAsync(item => item.Id == completedDeliveryId);
        sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        Assert.Equal((int)DeliveryStatusCode.Completed, completedDelivery.DeliveryStatusId);
        Assert.Equal((int)SaleStatusOption.Completed, sale.SaleStatusId);
    }

    [Fact]
    public async Task MarkDeliveryAsFailedAsync_ReservesOnlyUnitsStillOutAfterReceivedReturn()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var saleService = CreateService(context);
        var saleId = await saleService.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Pending,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 2, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var saleProduct = await context.SaleProducts.SingleAsync(item => item.SaleId == saleId);
        var deliveryId = await saleService.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-PARTIAL-RETURN",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });
        await saleService.MarkDeliveryAsSentAsync(saleId, deliveryId);

        var returnService = CreateReturnService(context);
        var returnId = await returnService.CreateAsync(saleId, new CreateSaleReturnDTO
        {
            ReasonId = (int)SaleReturnReasonOption.CustomerPreference,
            MethodId = (int)SaleReturnMethodOption.InStore,
            Items =
            [
                new CreateSaleReturnItemDTO
                {
                    OriginalSaleProductId = saleProduct.Id,
                    Quantity = 1,
                    RecognizedUnitAmount = 0
                }
            ]
        });
        var returnItemId = await context.SaleReturnItems
            .Where(item => item.SaleReturnId == returnId)
            .Select(item => item.Id)
            .SingleAsync();
        await returnService.ReceiveAsync(saleId, returnId, new ReceiveSaleReturnDTO
        {
            Items = [new ReceiveSaleReturnItemDTO { SaleReturnItemId = returnItemId, IsDamaged = false }]
        });

        await saleService.MarkDeliveryAsFailedAsync(saleId, deliveryId);

        var updatedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        Assert.Equal(1, updatedProduct.AvailableQuantity);
        Assert.Equal(1, updatedProduct.ReservedQuantity);
        var failedReservation = await context.InventoryMovements.SingleAsync(item =>
            item.Comments == "Entrega fallida; productos reservados para un nuevo intento.");
        Assert.Equal(1, failedReservation.Quantity);
        Assert.Equal((int)InventoryStockBucketOption.OutOfInventory, failedReservation.FromStockBucketId);
        Assert.Equal((int)InventoryStockBucketOption.Reserved, failedReservation.ToStockBucketId);
    }

    [Theory]
    [InlineData((int)SaleReturnStatusOption.Requested)]
    [InlineData((int)SaleReturnStatusOption.PickedUpAndRefunded)]
    public async Task MarkDeliveryAsFailedAsync_RejectsReturnPendingPhysicalReceipt(int returnStatusId)
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var saleService = CreateService(context);
        var saleId = await saleService.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var saleProductId = await context.SaleProducts
            .Where(item => item.SaleId == saleId)
            .Select(item => item.Id)
            .SingleAsync();
        var deliveryId = await saleService.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = $"DEL-PENDING-RETURN-{returnStatusId}",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });
        await saleService.MarkDeliveryAsSentAsync(saleId, deliveryId);
        var returnId = await CreateReturnService(context).CreateAsync(saleId, new CreateSaleReturnDTO
        {
            ReasonId = (int)SaleReturnReasonOption.CustomerPreference,
            MethodId = (int)SaleReturnMethodOption.InStore,
            Items =
            [
                new CreateSaleReturnItemDTO
                {
                    OriginalSaleProductId = saleProductId,
                    Quantity = 1,
                    RecognizedUnitAmount = 0m
                }
            ]
        });
        if (returnStatusId != (int)SaleReturnStatusOption.Requested)
        {
            var saleReturn = await context.SaleReturns.SingleAsync(item => item.Id == returnId);
            saleReturn.StatusId = returnStatusId;
            await context.SaveChangesAsync();
        }

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() =>
            saleService.MarkDeliveryAsFailedAsync(saleId, deliveryId));

        Assert.Contains("devoluciones pendientes", exception.Message, StringComparison.OrdinalIgnoreCase);
        var unchangedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        var unchangedDelivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        var unchangedSale = await context.Sales.SingleAsync(item => item.Id == saleId);
        Assert.Equal(0, unchangedProduct.AvailableQuantity);
        Assert.Equal(0, unchangedProduct.ReservedQuantity);
        Assert.Equal((int)DeliveryStatusCode.Sent, unchangedDelivery.DeliveryStatusId);
        Assert.Equal((int)SaleStatusOption.SentForDelivery, unchangedSale.SaleStatusId);
    }

    [Fact]
    public async Task MarkDeliveryAsFailedAsync_RejectsExchangePendingPhysicalHandover()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var originalProduct = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var replacementProduct = await AddProductAsync(context, availableQuantity: 1, salePrice: 600m, unitCostNio: 250m);
        var saleService = CreateService(context);
        var saleId = await saleService.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = originalProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var saleProductId = await context.SaleProducts
            .Where(item => item.SaleId == saleId)
            .Select(item => item.Id)
            .SingleAsync();
        var deliveryId = await saleService.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-PENDING-EXCHANGE",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });
        await saleService.MarkDeliveryAsSentAsync(saleId, deliveryId);
        await CreateExchangeService(context).CreateAsync(saleId, new CreateSaleExchangeDTO
        {
            ReturnItems =
            [
                new CreateExchangeReturnItemDTO
                {
                    OriginalSaleProductId = saleProductId,
                    Quantity = 1,
                    RecognizedUnitAmount = 500m
                }
            ],
            OutboundItems =
            [
                new CreateExchangeOutboundItemDTO
                {
                    ProductId = replacementProduct.Id,
                    Quantity = 1,
                    ItemTypeId = (int)ExchangeOutboundItemTypeOption.Replacement
                }
            ]
        });

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() =>
            saleService.MarkDeliveryAsFailedAsync(saleId, deliveryId));

        Assert.Contains("cambios pendientes", exception.Message, StringComparison.OrdinalIgnoreCase);
        var unchangedOriginal = await context.ProductVariants.SingleAsync(item => item.Id == originalProduct.Id);
        var unchangedDelivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        var unchangedSale = await context.Sales.SingleAsync(item => item.Id == saleId);
        Assert.Equal(0, unchangedOriginal.AvailableQuantity);
        Assert.Equal(0, unchangedOriginal.ReservedQuantity);
        Assert.Equal((int)DeliveryStatusCode.Sent, unchangedDelivery.DeliveryStatusId);
        Assert.Equal((int)SaleStatusOption.SentForDelivery, unchangedSale.SaleStatusId);
    }

    [Fact]
    public async Task CancelAsync_CancelsSaleAndPendingDeliveryAndRestoresInventory()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-SALE-CANCELLED",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });

        await service.CancelAsync(saleId);

        var sale = await context.Sales.Include(item => item.ProductVariants).SingleAsync(item => item.Id == saleId);
        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        var updatedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        var inventoryMovement = await context.InventoryMovements.SingleAsync(item =>
            item.SaleProductId == sale.ProductVariants.Single().Id &&
            item.InventoryMovementTypeId == (int)InventoryMovementTypeOption.ReservationReleased);

        Assert.Equal((int)SaleStatusOption.Cancelled, sale.SaleStatusId);
        Assert.Equal((int)DeliveryStatusCode.Cancelled, delivery.DeliveryStatusId);
        Assert.Equal(2, updatedProduct.AvailableQuantity);
        Assert.Equal((int)InventoryStockBucketOption.Reserved, inventoryMovement.FromStockBucketId);
        Assert.Equal((int)InventoryStockBucketOption.Available, inventoryMovement.ToStockBucketId);
    }

    [Fact]
    public async Task CancelAsync_ReleasesReservationCreatedForPendingSaleDelivery()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Pending,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-PENDING-SALE-CANCELLED",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });

        await service.CancelAsync(saleId);

        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        var updatedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);

        Assert.Equal((int)SaleStatusOption.Cancelled, sale.SaleStatusId);
        Assert.Equal((int)DeliveryStatusCode.Cancelled, delivery.DeliveryStatusId);
        Assert.Equal(1, updatedProduct.AvailableQuantity);
        var movements = await context.InventoryMovements.OrderBy(item => item.Id).ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.Equal((int)InventoryMovementTypeOption.ReservationCreated, movements[0].InventoryMovementTypeId);
        Assert.Equal((int)InventoryMovementTypeOption.ReservationReleased, movements[1].InventoryMovementTypeId);
    }

    [Fact]
    public async Task CancelAsync_ReleasesActiveSelectionHoldsAndRestoresInventory()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);

        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            SelectionProducts = [new CreateSaleSelectionProductDTO { ProductId = productVariant.Id, Quantity = 1 }]
        });

        await service.CancelAsync(saleId);

        var hold = await context.ProductHolds.SingleAsync(item => item.SaleId == saleId);
        var updatedProduct = await context.ProductVariants.SingleAsync(item => item.Id == productVariant.Id);
        var movement = await context.InventoryMovements.SingleAsync(item => item.ProductHoldId == hold.Id &&
            item.Comments == "Seleccion liberada por cancelacion de venta.");

        Assert.Equal((int)ProductHoldStatusOption.NotSelected, hold.ProductHoldStatusId);
        Assert.NotNull(hold.ResolvedAt);
        Assert.Equal(2, updatedProduct.AvailableQuantity);
        Assert.Equal(0, updatedProduct.UnavailableQuantity);
        Assert.Equal((int)InventoryStockBucketOption.Unavailable, movement.FromStockBucketId);
        Assert.Equal((int)InventoryStockBucketOption.Available, movement.ToStockBucketId);
    }

    [Fact]
    public async Task CancelAsync_RejectsSaleWithPaymentsPendingRefund()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Cash, ProductAmount = 500m }]
        });

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => service.CancelAsync(saleId));

        Assert.Contains("reembolso", exception.Message, StringComparison.OrdinalIgnoreCase);
        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        Assert.Equal((int)SaleStatusOption.Reserved, sale.SaleStatusId);
    }

    [Fact]
    public async Task CreateDeliveryAsync_AllowsSinglePaymentBeforeSendingWithAgencyThatCannotCollectCash()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        context.DeliveryAgencies.Add(new DeliveryAgency { Id = 2, Name = "Agencia prepago", PhoneNumber = "88881111", CanCollectCashOnDelivery = false });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });

        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-002",
            MunicipalityId = 1,
            DeliveryAgencyId = 2,
            ShippingChargedToClient = 50m
        });
        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        Assert.Equal(0m, delivery.AmountToCollect);
        await Assert.ThrowsAsync<AppBadRequestException>(() => service.MarkDeliveryAsSentAsync(saleId, deliveryId));

        var paymentId = await service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Cash,
            ProductAmount = 500m,
            ShippingAmount = 50m,
            SaleDeliveryId = deliveryId
        });
        await service.MarkDeliveryAsSentAsync(saleId, deliveryId);

        Assert.Equal(550m, (await context.SalePaymentMovements.SingleAsync(item => item.Id == paymentId)).GrossAmount);
        Assert.Equal((int)DeliveryStatusCode.Sent, delivery.DeliveryStatusId);
    }

    [Fact]
    public async Task AddPaymentMovementAsync_UpdatesAmountToCollectForActiveDelivery()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-003",
            MunicipalityId = 1,
            DeliveryAgencyId = 1,
            ShippingChargedToClient = 50m,
            DeliveryAddress = "De la rotonda 2 cuadras al norte"
        });

        await service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Cash,
            ProductAmount = 200m
        });

        var delivery = await context.SaleDeliveries.SingleAsync(item => item.SaleId == saleId);
        Assert.Equal(350m, delivery.AmountToCollect);
    }
    [Fact]
    public async Task ReplaceProductsAsync_RejectsStaleSelectionTargetAfterHoldIsResolved()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.ProductHoldStatuses.AddRange(
            new ProductHoldStatus { Id = (int)ProductHoldStatusOption.Active, Name = nameof(ProductHoldStatusOption.Active) },
            new ProductHoldStatus { Id = (int)ProductHoldStatusOption.AwaitingReturn, Name = nameof(ProductHoldStatusOption.AwaitingReturn) });
        await context.SaveChangesAsync();
        var sold = await AddProductAsync(context, availableQuantity: 1, salePrice: 900m, unitCostNio: 200m);
        var selection = await AddProductAsync(context, availableQuantity: 1, salePrice: 990m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = sold.Id, Quantity = 1 }]
        });
        var original = await service.GetByIdAsync(saleId);
        var lineId = original.ProductVariants.Single().Id;
        var request = new ReplaceSaleProductsDTO
        {
            ProductVariants = [new ReplaceSaleProductDTO { SaleProductId = lineId, ProductId = sold.Id, Quantity = 1 }],
            SelectionVersion = original.SelectionVersion,
            SelectionTargets = [new CreateSaleSelectionProductDTO { ProductId = selection.Id, Quantity = 1 }]
        };

        await service.ReplaceProductsAsync(saleId, request);
        await Assert.ThrowsAsync<AppCustomException>(() => service.ReplaceProductsAsync(saleId, request));

        var hold = await context.ProductHolds.SingleAsync(item => item.SaleId == saleId);
        await service.ResolveSelectionHoldAsync(saleId, hold.Id, new ResolveSelectionHoldDTO { Selected = false });

        var conflict = await Assert.ThrowsAsync<AppCustomException>(() => service.ReplaceProductsAsync(saleId, request));
        Assert.Contains("La selección cambió", conflict.Message);

        var sale = await service.GetByIdAsync(saleId);
        Assert.Equal(lineId, Assert.Single(sale.ProductVariants).Id);
        Assert.Equal(900m, sale.Total);
        Assert.Equal(hold.Id, (await context.ProductHolds.SingleAsync(item => item.SaleId == saleId)).Id);
        Assert.Equal((int)ProductHoldStatusOption.AwaitingReturn, hold.ProductHoldStatusId);
        Assert.Equal(1, selection.AvailableQuantity);
        Assert.Equal(0, selection.UnavailableQuantity);
    }

    [Fact]
    public async Task ReplaceProductsAsync_PreservesInventoryAndHistoryOfConfirmedSelection()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.ProductHoldStatuses.AddRange(
            new ProductHoldStatus { Id = (int)ProductHoldStatusOption.Active, Name = nameof(ProductHoldStatusOption.Active) },
            new ProductHoldStatus { Id = (int)ProductHoldStatusOption.ConvertedToSale, Name = nameof(ProductHoldStatusOption.ConvertedToSale) });
        await context.SaveChangesAsync();
        var product = await AddProductAsync(context, availableQuantity: 2, salePrice: 990m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            SelectionProducts = [new CreateSaleSelectionProductDTO { ProductId = product.Id, Quantity = 1 }]
        });
        var hold = await context.ProductHolds.SingleAsync(item => item.SaleId == saleId);
        await service.ResolveSelectionHoldAsync(saleId, hold.Id, new ResolveSelectionHoldDTO { Selected = true });
        var sale = await service.GetByIdAsync(saleId);
        var line = Assert.Single(sale.ProductVariants);

        var error = await Assert.ThrowsAsync<AppBadRequestException>(() => service.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            SelectionVersion = sale.SelectionVersion,
            SelectionTargets = [new CreateSaleSelectionProductDTO { ProductId = product.Id, Quantity = 1 }]
        }));
        Assert.Contains("Deshacer decisión", error.Message);

        await service.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants = [new ReplaceSaleProductDTO { SaleProductId = line.Id, ProductId = product.Id, Quantity = 1 }]
        });
        Assert.Equal(1, product.AvailableQuantity);
        Assert.Equal(0, product.ReservedQuantity);
        Assert.Equal(0, product.UnavailableQuantity);
        Assert.Equal((int)ProductHoldStatusOption.ConvertedToSale, hold.ProductHoldStatusId);
        Assert.Equal(line.Id, (await context.InventoryMovements.SingleAsync(movement =>
            movement.ProductHoldId == hold.Id &&
            movement.InventoryMovementTypeId == (int)InventoryMovementTypeOption.SelectionConvertedToSale)).SaleProductId);

        await service.UndoSelectionHoldResolutionAsync(saleId, hold.Id);
        Assert.Equal((int)ProductHoldStatusOption.Active, hold.ProductHoldStatusId);
        Assert.Equal(1, product.UnavailableQuantity);
    }

    [Fact]
    public async Task MoveProductToSelectionAsync_ReusesReservedStockAndRecalculatesPaidSale()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.ProductHoldStatuses.Add(new ProductHoldStatus
        {
            Id = (int)ProductHoldStatusOption.Active,
            Name = nameof(ProductHoldStatusOption.Active)
        });
        await context.SaveChangesAsync();
        var product = await AddProductAsync(context, availableQuantity: 2, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 2 }],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Cash, ProductAmount = 1000m }]
        });
        var lineId = (await service.GetByIdAsync(saleId)).ProductVariants.Single().Id;
        var request = new MoveSaleProductToSelectionDTO { Quantity = 1, ExpectedQuantity = 2 };

        await service.MoveProductToSelectionAsync(saleId, lineId, request);

        var partial = await service.GetByIdAsync(saleId);
        Assert.Equal(1, Assert.Single(partial.ProductVariants).Quantity);
        Assert.Equal(1, Assert.Single(partial.SelectionHolds).Quantity);
        Assert.Equal(500m, partial.Total);
        Assert.Equal((int)SalePaymentStatusOption.RefundPending, partial.SalePaymentStatusId);
        Assert.Equal(0, product.AvailableQuantity);
        Assert.Equal(1, product.ReservedQuantity);
        Assert.Equal(1, product.UnavailableQuantity);

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.MoveProductToSelectionAsync(saleId, lineId, request));
        await service.MoveProductToSelectionAsync(saleId, lineId, new MoveSaleProductToSelectionDTO { Quantity = 1, ExpectedQuantity = 1 });

        var converted = await service.GetByIdAsync(saleId);
        Assert.Empty(converted.ProductVariants);
        Assert.Equal(2, converted.SelectionHolds.Sum(hold => hold.Quantity));
        Assert.Equal(0m, converted.Total);
        Assert.Equal(0, product.AvailableQuantity);
        Assert.Equal(0, product.ReservedQuantity);
        Assert.Equal(2, product.UnavailableQuantity);
    }

    [Fact]
    public async Task UpdateDeliveryAsync_UpdatesAllowedFieldsAndRecalculatesAmountToCollect()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.AddRange(
            new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 },
            new Municipality { Id = 2, Name = "Tipitapa", DepartmentId = 1 });
        context.Clients.Add(new Client { Id = 1, Name = "Cliente original" });
        context.Clients.Add(new Client { Id = 2, Name = "Cliente actualizado" });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-005",
            DeliveryDate = new DateOnly(2026, 12, 17),
            MunicipalityId = 1,
            DeliveryAgencyId = 1,
            ClientId = 1,
            ShippingChargedToClient = 50m,
            DeliveryAddress = "Direccion original"
        });

        var created = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        var createdAt = created.CreatedAt;
        Assert.Equal(new DateOnly(2026, 12, 17), created.DeliveryDate);

        await service.UpdateDeliveryAsync(saleId, deliveryId, new PatchSaleDeliveryDTO
        {
            Code = " DEL-005-UPDATED ",
            DeliveryDate = new DateOnly(2026, 12, 18),
            MunicipalityId = 2,
            ClientId = 2,
            DeliveryAddress = " Nueva direccion ",
            ShippingChargedToClient = 75m
        });

        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        Assert.Equal("DEL-005-UPDATED", delivery.Code);
        Assert.Equal(new DateOnly(2026, 12, 18), delivery.DeliveryDate);
        Assert.Equal(createdAt, delivery.CreatedAt);

        var deliveryService = new SaleDeliveryService(context, new TestCurrentUserService(), new InventoryService(context));
        var previousDay = await deliveryService.GetAllAsync(new SaleDeliveryQueryDTO { Date = new DateOnly(2026, 12, 17) });
        var scheduledDay = await deliveryService.GetAllAsync(new SaleDeliveryQueryDTO { Date = new DateOnly(2026, 12, 18) });
        Assert.Empty(previousDay.Items);
        Assert.Equal(deliveryId, Assert.Single(scheduledDay.Items).Id);
        Assert.Equal(2, delivery.MunicipalityId);
        Assert.Equal(2, delivery.ClientId);
        Assert.Equal("Nueva direccion", delivery.DeliveryAddress);
        Assert.Equal(75m, delivery.ShippingChargedToClient);
        Assert.Equal(575m, delivery.AmountToCollect);
    }

    [Fact]
    public async Task UpdateDeliveryAsync_AllowsAgencyWithoutCashCollectionWhenSaleIsNotFullyPaid()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        context.DeliveryAgencies.Add(new DeliveryAgency { Id = 2, Name = "Agencia prepago", PhoneNumber = "88881111", CanCollectCashOnDelivery = false });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-006",
            MunicipalityId = 1,
            DeliveryAgencyId = 1
        });

        await service.UpdateDeliveryAsync(saleId, deliveryId, new PatchSaleDeliveryDTO
        {
            DeliveryAgencyId = 2
        });

        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        Assert.Equal(2, delivery.DeliveryAgencyId);
        Assert.Equal(0m, delivery.AmountToCollect);
        await Assert.ThrowsAsync<AppBadRequestException>(() => service.MarkDeliveryAsSentAsync(saleId, deliveryId));
    }
    [Fact]
    public async Task AddPaymentMovementAsync_AppliesPaymentToProductsAndShippingAndClearsAmountToCollect()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-ALLOC-001",
            MunicipalityId = 1,
            DeliveryAgencyId = 1,
            ShippingChargedToClient = 90m
        });

        var paymentId = await service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Transfer,
            ProductAmount = 500m,
            ShippingAmount = 90m,
            SaleDeliveryId = deliveryId
        });

        var payment = await context.SalePaymentMovements.SingleAsync(item => item.Id == paymentId);
        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        var financialMovement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == paymentId);

        Assert.Equal(590m, payment.GrossAmount);
        Assert.Equal(500m, payment.ProductAmount);
        Assert.Equal(90m, payment.ShippingAmount);
        Assert.Equal(deliveryId, payment.SaleDeliveryId);
        Assert.Equal((int)SalePaymentStatusOption.Paid, sale.SalePaymentStatusId);
        Assert.Equal(0m, delivery.AmountToCollect);
        Assert.Equal(590m, financialMovement.Amount);
    }

    [Fact]
    public async Task AddPaymentMovementAsync_RejectsShippingPaymentGreaterThanShippingCharge()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-ALLOC-002",
            MunicipalityId = 1,
            DeliveryAgencyId = 1,
            ShippingChargedToClient = 90m
        });

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Transfer,
            ProductAmount = 500m,
            ShippingAmount = 100m,
            SaleDeliveryId = deliveryId
        }));

        Assert.Contains("envio", exception.Message, StringComparison.OrdinalIgnoreCase);
    }
    [Theory]
    [InlineData(199.87, true, 0, true)]
    [InlineData(199.50, true, 0, true)]
    [InlineData(199.49, true, 0, false)]
    [InlineData(199.87, true, -0.38, false)]
    [InlineData(199.87, false, 0, false)]
    public async Task MarkDeliveryAsSentAsync_AllowsOnlyUsdShippingShortfallsWithinTolerance(decimal shippingPaid, bool usd, decimal usdDifference, bool allowed)
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        context.DeliveryAgencies.Add(new DeliveryAgency { Id = 2, Name = "Agencia prepago", PhoneNumber = "88881111", CanCollectCashOnDelivery = false });
        await context.SaveChangesAsync();
        var product = await AddProductAsync(context, availableQuantity: 1, salePrice: 950m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "USD-SHORTFALL", MunicipalityId = 1, DeliveryAgencyId = 2, ShippingChargedToClient = 200m
        });
        var paymentId = await service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Transfer, ProductAmount = 950m, ShippingAmount = shippingPaid,
            SaleDeliveryId = deliveryId, AmountReceivedUsd = usd ? 950m + shippingPaid + usdDifference : 0m,
            ExchangeRate = usd ? 1m : null
        });

        if (!allowed)
        {
            await Assert.ThrowsAsync<AppBadRequestException>(() => service.MarkDeliveryAsSentAsync(saleId, deliveryId));
            return;
        }

        await service.MarkDeliveryAsSentAsync(saleId, deliveryId);
        await service.MarkDeliveryAsCompletedAsync(saleId, deliveryId);
        Assert.Equal((int)DeliveryStatusCode.Completed, (await context.SaleDeliveries.SingleAsync()).DeliveryStatusId);
        var payment = await context.SalePaymentMovements.SingleAsync(item => item.Id == paymentId);
        Assert.Equal(shippingPaid, payment.ShippingAmount);
        Assert.Equal(950m + shippingPaid + usdDifference, (await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == paymentId)).Amount);
    }

    [Fact]
    public async Task MarkDeliveryAsSentAsync_AcceptsUsdConversionDifferenceForAgencyWithoutCashCollection()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        context.DeliveryAgencies.Add(new DeliveryAgency { Id = 2, Name = "Agencia prepago", PhoneNumber = "88881111", CanCollectCashOnDelivery = false });
        await context.SaveChangesAsync();
        var product = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "PREPAID-USD", MunicipalityId = 1, DeliveryAgencyId = 2, ShippingChargedToClient = 50m
        });
        var paymentId = await service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Cash, ProductAmount = 500m, ShippingAmount = 50m,
            SaleDeliveryId = deliveryId, AmountReceivedUsd = 549.50m, ExchangeRate = 1m
        });

        await service.MarkDeliveryAsSentAsync(saleId, deliveryId);

        Assert.Equal((int)DeliveryStatusCode.Sent, (await context.SaleDeliveries.SingleAsync()).DeliveryStatusId);
        Assert.Equal(-0.50m, (await context.SalePaymentMovements.SingleAsync(item => item.Id == paymentId)).ExchangeDifferenceNio);
    }

    [Fact]
    public async Task MarkDeliveryAsSentAsync_RequiresShippingPaymentForAgencyWithoutCashCollection()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        context.DeliveryAgencies.Add(new DeliveryAgency { Id = 2, Name = "Agencia prepago", PhoneNumber = "88881111", CanCollectCashOnDelivery = false });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var service = CreateService(context);
        var saleId = await service.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Transfer, ProductAmount = 500m }]
        });
        var deliveryId = await service.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-NONCOD-SEND",
            MunicipalityId = 1,
            DeliveryAgencyId = 2,
            ShippingChargedToClient = 90m
        });

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => service.MarkDeliveryAsSentAsync(saleId, deliveryId));
        Assert.Contains("envio deben estar pagados", exception.Message, StringComparison.OrdinalIgnoreCase);

        await service.AddPaymentMovementAsync(saleId, new CreateSalePaymentMovementDTO
        {
            PaymentMethodId = (int)PaymentMethodOption.Transfer,
            ProductAmount = 0,
            ShippingAmount = 90m,
            SaleDeliveryId = deliveryId
        });

        await service.MarkDeliveryAsSentAsync(saleId, deliveryId);
        var sale = await context.Sales.SingleAsync(item => item.Id == saleId);
        Assert.Equal((int)SaleStatusOption.SentForDelivery, sale.SaleStatusId);
    }

    [Fact]
    public async Task GetPendingDeliveriesAsync_ReturnsOnlyUnreconciledCompletedOrFailedDeliveriesAndFiltersByAgency()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.DeliveryAgencies.Add(new DeliveryAgency { Id = 2, Name = "Agencia dos", PhoneNumber = "88882222", CanCollectCashOnDelivery = true });
        context.Clients.Add(new Client { Id = 1, Name = "Ana Perez" });
        context.Sales.Add(new Sale
        {
            SaleDate = new DateTime(2026, 7, 11, 10, 0, 0, DateTimeKind.Utc),
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.ReadyForDelivery,
            Total = 500m,
            UserId = "test-user"
        });
        await context.SaveChangesAsync();
        var saleId = await context.Sales.Select(item => item.Id).SingleAsync();
        context.SaleDeliveries.AddRange(
            new SaleDelivery
            {
                Code = "DEL-PENDING-COMPLETE", DeliveryDate = new DateOnly(2026, 12, 18), SaleId = saleId, ClientId = 1, DeliveryAgencyId = 1,
                DeliveryStatusId = (int)DeliveryStatusCode.Completed, MunicipalityId = 1, AmountToCollect = 550m,
                ShippingChargedToClient = 50m, DeliveryAddress = "Managua", UserId = "test-user"
            },
            new SaleDelivery
            {
                Code = "DEL-PENDING-FAILED", SaleId = saleId, DeliveryAgencyId = 1,
                DeliveryStatusId = (int)DeliveryStatusCode.Failed, MunicipalityId = 1, UserId = "test-user"
            },
            new SaleDelivery
            {
                Code = "DEL-NOT-FINAL", SaleId = saleId, DeliveryAgencyId = 1,
                DeliveryStatusId = (int)DeliveryStatusCode.Pending, MunicipalityId = 1, UserId = "test-user"
            },
            new SaleDelivery
            {
                Code = "DEL-OTHER-AGENCY", SaleId = saleId, DeliveryAgencyId = 2,
                DeliveryStatusId = (int)DeliveryStatusCode.Completed, MunicipalityId = 1, UserId = "test-user"
            },
            new SaleDelivery
            {
                Code = "DEL-RECONCILED", SaleId = saleId, DeliveryAgencyId = 1,
                DeliveryStatusId = (int)DeliveryStatusCode.Completed, MunicipalityId = 1,
                DeliveryAgencyReconciliationId = 1, UserId = "test-user"
            });
        await context.SaveChangesAsync();
        var service = new DeliveryAgencyReconciliationService(context, new TestCurrentUserService());

        var allPending = (await service.GetPendingDeliveriesAsync()).ToList();
        var agencyOnePending = (await service.GetPendingDeliveriesAsync(1)).ToList();

        Assert.Equal(3, allPending.Count);
        Assert.Equal(2, agencyOnePending.Count);
        Assert.All(agencyOnePending, item => Assert.Equal(1, item.DeliveryAgencyId));
        var completedDelivery = Assert.Single(agencyOnePending, item => item.Code == "DEL-PENDING-COMPLETE");
        Assert.Equal(new DateOnly(2026, 12, 18), completedDelivery.DeliveryDate);
        Assert.Equal("Agencia COD", completedDelivery.DeliveryAgencyName);
        Assert.Equal("Ana Perez", completedDelivery.ClientName);
        Assert.Equal(500m, completedDelivery.SaleTotal);
        Assert.Equal(550m, completedDelivery.AmountToCollect);
    }

    [Fact]
    public async Task GetPendingPostSaleDeliveriesAsync_ReturnsPickedUpOrCompletedItemsAndFiltersByAgency()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.DeliveryAgencies.Add(new DeliveryAgency { Id = 2, Name = "Agencia dos", PhoneNumber = "88882222", CanCollectCashOnDelivery = true });
        context.Clients.Add(new Client { Id = 1, Name = "Ana Perez" });
        context.Sales.Add(new Sale
        {
            SaleDate = new DateTime(2026, 7, 11, 10, 0, 0, DateTimeKind.Utc),
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.ReadyForDelivery,
            ClientId = 1,
            Total = 500m,
            UserId = "test-user"
        });
        await context.SaveChangesAsync();
        var saleId = await context.Sales.Select(item => item.Id).SingleAsync();
        var pickedUpReturn = new SaleReturn
            {
                OriginalSaleId = saleId,
                MethodId = (int)SaleReturnMethodOption.DeliveryAgency,
                StatusId = (int)SaleReturnStatusOption.PickedUpAndRefunded,
                DeliveryAgencyId = 1,
                ReturnCode = "RET-PICKED-UP",
                RefundTotal = 120m,
                ReturnShippingPaidToAgency = 35m,
                PickedUpAt = new DateTime(2026, 7, 12, 10, 0, 0, DateTimeKind.Utc),
                PostSaleDelivery = new PostSaleDelivery
                {
                    DeliveryAgencyId = 1,
                    Code = "RET-PICKED-UP",
                    StatusId = (int)PostSaleDeliveryStatusOption.InTransit,
                    ShippingPaidToAgency = 35m,
                    PickedUpAt = new DateTime(2026, 7, 12, 10, 0, 0, DateTimeKind.Utc)
                }
            };
        var completedReturn = new SaleReturn
            {
                OriginalSaleId = saleId,
                MethodId = (int)SaleReturnMethodOption.DeliveryAgency,
                StatusId = (int)SaleReturnStatusOption.Completed,
                DeliveryAgencyId = 1,
                ReturnCode = "RET-COMPLETED",
                RefundTotal = 80m,
                ReturnShippingPaidToAgency = 25m,
                PostSaleDelivery = new PostSaleDelivery
                {
                    DeliveryAgencyId = 1,
                    Code = "RET-COMPLETED",
                    StatusId = (int)PostSaleDeliveryStatusOption.Completed,
                    ShippingPaidToAgency = 25m
                }
            };
        var requestedReturn = new SaleReturn
            {
                OriginalSaleId = saleId,
                MethodId = (int)SaleReturnMethodOption.DeliveryAgency,
                StatusId = (int)SaleReturnStatusOption.Requested,
                DeliveryAgencyId = 1,
                ReturnCode = "RET-REQUESTED",
                PostSaleDelivery = new PostSaleDelivery { DeliveryAgencyId = 1, StatusId = (int)PostSaleDeliveryStatusOption.Pending }
            };
        var cancelledReturn = new SaleReturn
            {
                OriginalSaleId = saleId,
                MethodId = (int)SaleReturnMethodOption.DeliveryAgency,
                StatusId = (int)SaleReturnStatusOption.Cancelled,
                DeliveryAgencyId = 1,
                ReturnCode = "RET-CANCELLED",
                PostSaleDelivery = new PostSaleDelivery { DeliveryAgencyId = 1, StatusId = (int)PostSaleDeliveryStatusOption.Cancelled }
            };
        var reconciledReturn = new SaleReturn
            {
                OriginalSaleId = saleId,
                MethodId = (int)SaleReturnMethodOption.DeliveryAgency,
                StatusId = (int)SaleReturnStatusOption.Completed,
                DeliveryAgencyId = 1,
                ReturnCode = "RET-RECONCILED",
                DeliveryAgencyReconciliationId = 1,
                PostSaleDelivery = new PostSaleDelivery { DeliveryAgencyId = 1, StatusId = (int)PostSaleDeliveryStatusOption.Completed, DeliveryAgencyReconciliationId = 1 }
            };
        var otherAgencyReturn = new SaleReturn
            {
                OriginalSaleId = saleId,
                MethodId = (int)SaleReturnMethodOption.DeliveryAgency,
                StatusId = (int)SaleReturnStatusOption.Completed,
                DeliveryAgencyId = 2,
                ReturnCode = "RET-OTHER-AGENCY",
                PostSaleDelivery = new PostSaleDelivery { DeliveryAgencyId = 2, StatusId = (int)PostSaleDeliveryStatusOption.Completed }
            };
        context.SaleReturns.AddRange(pickedUpReturn, completedReturn, requestedReturn, cancelledReturn, reconciledReturn, otherAgencyReturn);
        await context.SaveChangesAsync();
        var service = new DeliveryAgencyReconciliationService(context, new TestCurrentUserService());

        var allPending = (await service.GetPendingPostSaleDeliveriesAsync()).ToList();
        var agencyOnePending = (await service.GetPendingPostSaleDeliveriesAsync(1)).ToList();

        Assert.Equal(3, allPending.Count);
        Assert.Equal(2, agencyOnePending.Count);
        Assert.All(agencyOnePending, item => Assert.Equal(1, item.DeliveryAgencyId));
        var pickedUpDelivery = Assert.Single(agencyOnePending, item => item.Code == "RET-PICKED-UP");
        Assert.Equal("Agencia COD", pickedUpDelivery.DeliveryAgencyName);
        Assert.Equal("Ana Perez", pickedUpDelivery.ClientName);
        Assert.Equal(saleId, pickedUpDelivery.SaleId);
        Assert.Equal(pickedUpReturn.Id, pickedUpDelivery.SaleReturnId);
        Assert.Equal(35m, pickedUpDelivery.ShippingPaidToAgency);
    }

    [Theory]
    [InlineData(499.50, true)]
    [InlineData(500.50, true)]
    [InlineData(499.49, false)]
    [InlineData(500.51, false)]
    public async Task CreateAgencyReconciliationAsync_UsesUsdTolerance(decimal collectedNio, bool accepted)
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var product = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var sales = CreateService(context);
        var saleId = await sales.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = product.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await sales.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO { Code = "USD-TOL", MunicipalityId = 1, DeliveryAgencyId = 1 });
        await sales.MarkDeliveryAsSentAsync(saleId, deliveryId);
        var reconciliations = new DeliveryAgencyReconciliationService(context, new TestCurrentUserService());
        var request = new CreateDeliveryAgencyReconciliationDTO
        {
            DeliveryAgencyId = 1,
            SettlementExchangeRate = 1m,
            Deliveries = [new ReconcileSaleDeliveryDTO { SaleDeliveryId = deliveryId, AmountCollectedUsd = collectedNio, CollectionExchangeRate = 1m }]
        };

        if (!accepted)
        {
            await Assert.ThrowsAsync<AppBadRequestException>(() => reconciliations.CreateAsync(request));
            return;
        }

        var reconciliationId = await reconciliations.CreateAsync(request);
        var sale = await context.Sales.Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        var payment = Assert.Single(sale.PaymentMovements);
        Assert.Equal((int)SalePaymentStatusOption.Paid, sale.SalePaymentStatusId);
        Assert.Equal(500m, payment.GrossAmount);
        Assert.Equal(collectedNio - 500m, payment.ExchangeDifferenceNio);
        Assert.Equal((int)DeliveryStatusCode.Completed, (await context.SaleDeliveries.SingleAsync()).DeliveryStatusId);
        Assert.Equal(collectedNio, (await context.FinancialMovements.SingleAsync(item => item.DeliveryAgencyReconciliationId == reconciliationId)).Amount);
    }

    [Theory]
    [InlineData(100.50, true)]
    [InlineData(99.50, true)]
    [InlineData(100.51, false)]
    [InlineData(99.49, false)]
    public async Task CreateAgencyReconciliationAsync_UsesUsdToleranceForPostSaleExchange(decimal collected, bool accepted)
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var sale = new Sale { SaleChannelId = (int)SaleChannelOption.Whatsapp, UserId = "test-user" };
        var exchange = new SaleExchange { OriginalSale = sale };
        var delivery = new PostSaleDelivery
        {
            SaleExchange = exchange, DeliveryAgencyId = 1,
            StatusId = (int)PostSaleDeliveryStatusOption.InTransit, AmountToCollect = 100m
        };
        context.PostSaleDeliveries.Add(delivery);
        await context.SaveChangesAsync();
        var service = new DeliveryAgencyReconciliationService(context, new TestCurrentUserService());
        var request = new CreateDeliveryAgencyReconciliationDTO
        {
            DeliveryAgencyId = 1, SettlementExchangeRate = 1m,
            PostSaleDeliveries = [new ReconcilePostSaleDeliveryDTO { PostSaleDeliveryId = delivery.Id, AmountCollectedUsd = collected, CollectionExchangeRate = 1m }]
        };

        if (!accepted)
        {
            await Assert.ThrowsAsync<AppBadRequestException>(() => service.CreateAsync(request));
            return;
        }

        var id = await service.CreateAsync(request);
        Assert.Equal(id, delivery.DeliveryAgencyReconciliationId);
        Assert.Equal(collected, delivery.AmountCollectedUsd);
    }

    [Fact]
    public async Task CreateAgencyReconciliationAsync_RecordsUsdCollectionChangeAndSettlementCashFlows()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var productVariant = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var saleService = CreateService(context);
        var reconciliationService = new DeliveryAgencyReconciliationService(context, new TestCurrentUserService());
        var saleId = await saleService.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        var deliveryId = await saleService.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-RECON-USD",
            MunicipalityId = 1,
            DeliveryAgencyId = 1,
            ShippingChargedToClient = 50m
        });
        await saleService.MarkDeliveryAsSentAsync(saleId, deliveryId);

        var reconciliationId = await reconciliationService.CreateAsync(new CreateDeliveryAgencyReconciliationDTO
        {
            DeliveryAgencyId = 1,
            SettlementExchangeRate = 36m,
            Deliveries =
            [
                new ReconcileSaleDeliveryDTO
                {
                    SaleDeliveryId = deliveryId,
                    AmountCollectedNio = 100m,
                    AmountCollectedUsd = 20.01m,
                    CollectionExchangeRate = 36.5m,
                    ChangeGivenNio = 280.37m,
                    ShippingPaidToAgency = 80m
                }
            ]
        });

        var delivery = await context.SaleDeliveries.SingleAsync(item => item.Id == deliveryId);
        var reconciliation = await context.DeliveryAgencyReconciliations.SingleAsync(item => item.Id == reconciliationId);
        var sale = await context.Sales.Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        var financialMovements = await context.FinancialMovements
            .Where(item => item.DeliveryAgencyReconciliationId == reconciliationId)
            .OrderBy(item => item.MovementDirectionId)
            .ToListAsync();

        Assert.Equal(reconciliationId, delivery.DeliveryAgencyReconciliationId);
        Assert.Equal(100m, delivery.AmountCollectedNio);
        Assert.Equal(20.01m, delivery.AmountCollectedUsd);
        Assert.Equal(280.37m, delivery.ChangeGivenNio);
        Assert.Equal(36.5m, delivery.CollectionExchangeRate);
        Assert.Equal(80m, delivery.ShippingPaidToAgency);
        Assert.Equal(100m, reconciliation.AmountReceivedNio);
        Assert.Equal(20.01m, reconciliation.AmountReceivedUsd);
        Assert.Equal(360.37m, reconciliation.AmountPaidToAgencyNio);
        Assert.Equal((int)SalePaymentStatusOption.Paid, sale.SalePaymentStatusId);
        var agencyPayment = Assert.Single(sale.PaymentMovements, item => item.DeliveryAgencyReconciliationId == reconciliationId);
        Assert.Equal(500m, agencyPayment.ProductAmount);
        Assert.Equal(50m, agencyPayment.ShippingAmount);
        Assert.Equal(550m, agencyPayment.GrossAmount);
        Assert.Equal(100m, agencyPayment.AmountReceivedNio);
        Assert.Equal(20.01m, agencyPayment.AmountReceivedUsd);
        Assert.Equal(280.37m, agencyPayment.ChangeGivenNio);
        Assert.Equal(36.5m, agencyPayment.ExchangeRate);
        Assert.Equal(0m, agencyPayment.ExchangeDifferenceNio);
        Assert.Equal(2, financialMovements.Count);
        Assert.Contains(financialMovements, item => item.MovementDirectionId == (int)MovementDirectionOptions.In && item.Amount == 820.36m);
        Assert.Contains(financialMovements, item => item.MovementDirectionId == (int)MovementDirectionOptions.Out && item.Amount == 360.37m);

        var refundId = await saleService.RefundPaymentMovementAsync(saleId, agencyPayment.Id, new RefundSalePaymentMovementDTO());
        var refund = await context.SalePaymentMovements.SingleAsync(item => item.Id == refundId);
        Assert.Equal(agencyPayment.Id, refund.ReversedSalePaymentMovementId);
        Assert.Equal(100m, refund.AmountReceivedNio);
        Assert.Equal(20.01m, refund.AmountReceivedUsd);
        Assert.Equal(280.37m, refund.ChangeGivenNio);
        Assert.Equal(36.5m, refund.ExchangeRate);
        var refundFinancialMovement = await context.FinancialMovements.SingleAsync(item => item.SalePaymentMovementId == refundId);
        Assert.Equal(550m, refundFinancialMovement.Amount);
    }

    [Fact]
    public async Task CreateAgencyReconciliationAsync_AllowsShippingCollectionWhenSaleIsRefundPending()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        context.Departments.Add(new Department { Id = 1, Name = "Managua" });
        context.Municipalities.Add(new Municipality { Id = 1, Name = "Managua", DepartmentId = 1 });
        await context.SaveChangesAsync();
        var expensiveProduct = await AddProductAsync(context, availableQuantity: 1, salePrice: 500m, unitCostNio: 200m);
        var cheaperProduct = await AddProductAsync(context, availableQuantity: 1, salePrice: 300m, unitCostNio: 120m);
        var saleService = CreateService(context);
        var reconciliationService = new DeliveryAgencyReconciliationService(context, new TestCurrentUserService());
        var saleId = await saleService.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = expensiveProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }],
            PaymentMovements = [new CreateSalePaymentMovementDTO { PaymentMethodId = (int)PaymentMethodOption.Transfer, ProductAmount = 500m }]
        });
        var deliveryId = await saleService.CreateDeliveryAsync(saleId, new CreateSaleDeliveryDTO
        {
            Code = "DEL-RECON-REFUND",
            MunicipalityId = 1,
            DeliveryAgencyId = 1,
            ShippingChargedToClient = 50m
        });
        await saleService.ReplaceProductsAsync(saleId, new ReplaceSaleProductsDTO
        {
            ProductVariants = [new ReplaceSaleProductDTO { ProductId = cheaperProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        await saleService.MarkDeliveryAsSentAsync(saleId, deliveryId);

        var reconciliationId = await reconciliationService.CreateAsync(new CreateDeliveryAgencyReconciliationDTO
        {
            DeliveryAgencyId = 1,
            SettlementExchangeRate = 36m,
            Deliveries =
            [
                new ReconcileSaleDeliveryDTO
                {
                    SaleDeliveryId = deliveryId,
                    AmountCollectedNio = 50m,
                    ShippingPaidToAgency = 25m
                }
            ]
        });

        var sale = await context.Sales.Include(item => item.PaymentMovements).SingleAsync(item => item.Id == saleId);
        var reloadedExpensiveProduct = await context.ProductVariants.SingleAsync(item => item.Id == expensiveProduct.Id);
        var reloadedCheaperProduct = await context.ProductVariants.SingleAsync(item => item.Id == cheaperProduct.Id);
        var saleMovement = await context.InventoryMovements.SingleAsync(item =>
            item.ToStockBucketId == (int)InventoryStockBucketOption.OutOfInventory);

        Assert.Equal((int)SalePaymentStatusOption.RefundPending, sale.SalePaymentStatusId);
        Assert.Equal(1, reloadedExpensiveProduct.AvailableQuantity);
        Assert.Equal(0, reloadedCheaperProduct.AvailableQuantity);
        Assert.Equal(cheaperProduct.Id, saleMovement.ProductId);
        Assert.Equal((int)InventoryMovementTypeOption.ReservationConvertedToSale, saleMovement.InventoryMovementTypeId);
        Assert.Contains(sale.PaymentMovements, item =>
            item.DeliveryAgencyReconciliationId == reconciliationId &&
            item.ProductAmount == 0m &&
            item.ShippingAmount == 50m);
    }

    [Fact]
    public async Task CreateAgencyReconciliationAsync_RejectsNullDeliveries()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var reconciliationService = new DeliveryAgencyReconciliationService(context, new TestCurrentUserService());
        var request = JsonSerializer.Deserialize<CreateDeliveryAgencyReconciliationDTO>(
            """
            {
              "deliveryAgencyId": 1,
              "settlementExchangeRate": 36,
              "deliveries": null
            }
            """)!;

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => reconciliationService.CreateAsync(request));

        Assert.Contains("al menos un envío", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SaleExchange_CompletesHandoverAndReceivesReturnedItem()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var originalProduct = await AddProductAsync(context, availableQuantity: 1, salePrice: 1000m, unitCostNio: 400m);
        var replacementProduct = await AddProductAsync(context, availableQuantity: 2, salePrice: 1300m, unitCostNio: 700m);
        var saleService = CreateService(context);
        var saleId = await saleService.CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)SaleStatusOption.Reserved,
            ProductVariants = [new CreateSaleProductDTO { ProductId = originalProduct.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });
        await MoveSaleToSentAsync(context, saleId);
        var originalLineId = await context.SaleProducts.Where(item => item.SaleId == saleId).Select(item => item.Id).SingleAsync();
        var service = CreateExchangeService(context);

        var exchangeId = await service.CreateAsync(saleId, new CreateSaleExchangeDTO
        {
            ReturnItems = [new CreateExchangeReturnItemDTO { OriginalSaleProductId = originalLineId, Quantity = 1, RecognizedUnitAmount = 1000m }],
            OutboundItems = [new CreateExchangeOutboundItemDTO { ProductId = replacementProduct.Id, Quantity = 1, ItemTypeId = (int)ExchangeOutboundItemTypeOption.Replacement }]
        });

        var exchange = await context.SaleExchanges
            .Include(item => item.ReturnItems)
            .Include(item => item.OutboundItems)
            .SingleAsync(item => item.Id == exchangeId);
        await service.CompleteHandoverAsync(saleId, exchangeId);
        await service.MarkReturnReceivedAsync(saleId, exchangeId, exchange.ReturnItems.Single().Id);

        Assert.Equal((int)SaleExchangeStatusOption.Completed, exchange.StatusId);

        Assert.Equal(300m, exchange.BalanceToCollect);
        Assert.Equal(1, (await context.ProductVariants.SingleAsync(item => item.Id == originalProduct.Id)).AvailableQuantity);
        var updatedReplacement = await context.ProductVariants.SingleAsync(item => item.Id == replacementProduct.Id);
        Assert.Equal(1, updatedReplacement.AvailableQuantity);
        Assert.Equal(0, updatedReplacement.ReservedQuantity);
        Assert.Single(await context.SaleProducts.Where(item => item.SaleId == saleId).ToListAsync());

        var returnMovement = await context.InventoryMovements
            .SingleAsync(item => item.ExchangeReturnItemId == exchange.ReturnItems.Single().Id);
        Assert.Equal((int)InventoryMovementTypeOption.ExchangeReturnReceivedByAgency, returnMovement.InventoryMovementTypeId);
        Assert.Equal((int)InventoryStockBucketOption.OutOfInventory, returnMovement.FromStockBucketId);
        Assert.Equal((int)InventoryStockBucketOption.Available, returnMovement.ToStockBucketId);

        var outboundMovements = await context.InventoryMovements
            .Where(item => item.ExchangeOutboundItemId == exchange.OutboundItems.Single().Id)
            .OrderBy(item => item.Id)
            .ToListAsync();
        Assert.Equal(2, outboundMovements.Count);
        Assert.Equal((int)InventoryMovementTypeOption.ExchangeReplacementReserved, outboundMovements[0].InventoryMovementTypeId);
        Assert.Equal((int)InventoryMovementTypeOption.ExchangeReplacementDelivered, outboundMovements[1].InventoryMovementTypeId);
    }

    [Fact]
    public async Task SaleExchange_StoresTheActivePresentationDiscountWhenCreated()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var original = await AddProductAsync(context, 1, 800m, 200m);
        var replacement = await AddProductAsync(context, 1, 800m, 400m);
        replacement.ProductPresentationId = 10;
        var now = DateTime.UtcNow;
        var campaign = new DiscountCampaign
        {
            Name = "Oferta", StartDate = now.AddDays(-1), EndDate = now.AddDays(1),
            DiscountCampaignProducts =
            [
                new() { ProductId = replacement.ProductId, DiscountTypeId = (int)DiscountTypeOption.FixedPrice, DiscountValue = 600m },
                new() { ProductPresentationId = 10, DiscountTypeId = (int)DiscountTypeOption.FixedPrice, DiscountValue = 650m }
            ]
        };
        context.DiscountCampaigns.Add(campaign);
        await context.SaveChangesAsync();
        var saleId = await CreateSaleWithProductAsync(context, original.Id, SaleStatusOption.SentForDelivery);
        var lineId = await context.SaleProducts.Where(item => item.SaleId == saleId).Select(item => item.Id).SingleAsync();
        var service = CreateExchangeService(context);

        var agencyRequest = new CreateSaleExchangeDTO
        {
            DeliveryAgencyId = 1,
            ShippingChargedToClient = 200m,
            ReturnItems = [new CreateExchangeReturnItemDTO { OriginalSaleProductId = lineId, Quantity = 1, RecognizedUnitAmount = 800m }],
            OutboundItems = [new CreateExchangeOutboundItemDTO { ProductId = replacement.Id, Quantity = 1, ItemTypeId = (int)ExchangeOutboundItemTypeOption.Replacement }]
        };
        var error = await Assert.ThrowsAsync<AppBadRequestException>(() => service.CreateAsync(saleId, agencyRequest));
        Assert.Contains("saldo a favor", error.Message);
        Assert.Empty(context.SaleExchanges);
        Assert.Equal(1, replacement.AvailableQuantity);
        Assert.Equal(0, replacement.ReservedQuantity);

        var exchangeId = await service.CreateAsync(saleId, new CreateSaleExchangeDTO
        {
            ReturnItems = [new CreateExchangeReturnItemDTO { OriginalSaleProductId = lineId, Quantity = 1, RecognizedUnitAmount = 500m }],
            OutboundItems = [new CreateExchangeOutboundItemDTO { ProductId = replacement.Id, Quantity = 1, ItemTypeId = (int)ExchangeOutboundItemTypeOption.Replacement }]
        });
        campaign.EndDate = now.AddMinutes(-1);
        await context.SaveChangesAsync();

        var exchange = await context.SaleExchanges.Include(item => item.OutboundItems).SingleAsync(item => item.Id == exchangeId);
        Assert.Equal(650m, Assert.Single(exchange.OutboundItems).UnitPrice);
        Assert.Equal(650m, exchange.OutboundItemsTotal);
        Assert.Equal(150m, exchange.BalanceToCollect);
    }

    [Fact]
    public async Task SaleExchange_CorrectsDeliveredVariantAndCostWithoutChangingSettlement()
    {
        await using var context = CreateContext(ignoreTransactionWarnings: true);
        await SeedCatalogAsync(context);
        context.Products.Add(new Product { Id = 1, Code = 7711, SupplierProductCode = "TEST", Name = "Prenda" });
        await context.SaveChangesAsync();
        var original = await AddProductAsync(context, 1, 1000m, 400m);
        var recorded = await AddProductAsync(context, 1, 1300m, 700m);
        var actual = await AddProductAsync(context, 1, 1300m, 750m);
        var saleId = await CreateSaleWithProductAsync(context, original.Id, SaleStatusOption.SentForDelivery);
        var lineId = await context.SaleProducts.Where(item => item.SaleId == saleId).Select(item => item.Id).SingleAsync();
        var service = CreateExchangeService(context);
        var exchangeId = await service.CreateAsync(saleId, new CreateSaleExchangeDTO
        {
            ReturnItems = [new CreateExchangeReturnItemDTO { OriginalSaleProductId = lineId, Quantity = 1, RecognizedUnitAmount = 1000m }],
            OutboundItems = [new CreateExchangeOutboundItemDTO { ProductId = recorded.Id, Quantity = 1, ItemTypeId = (int)ExchangeOutboundItemTypeOption.Replacement }]
        });
        await service.CompleteHandoverAsync(saleId, exchangeId);
        var before = Assert.Single(await service.GetBySaleIdAsync(saleId));
        await service.MarkReturnReceivedAsync(saleId, exchangeId, Assert.Single(before.ReturnItems).Id);
        context.SaleExchangeSettlements.Add(new SaleExchangeSettlement
        {
            SaleExchangeId = exchangeId,
            Amount = 300m,
            MovementDirectionId = (int)MovementDirectionOptions.In,
            MovementDate = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
        before = Assert.Single(await service.GetBySaleIdAsync(saleId));
        var outboundId = Assert.Single(before.OutboundItems).Id;

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CorrectOutboundItemAsync(
            saleId, exchangeId, outboundId, new(recorded.Id, actual.Id, 1200m, "Comprobante 21", 750m, "Recepción 4", "Precio distinto")));
        actual.SalePrice = 1400m;
        actual.UnitCostNio = 800m;
        await context.SaveChangesAsync();
        var request = new CorrectExchangeOutboundItemDTO(recorded.Id, actual.Id, 1300m, "Comprobante 21", 750m, "Recepción 4", "Código ingresado por error");
        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CorrectOutboundItemAsync(
            saleId, exchangeId, outboundId, request with { OriginalUnitCost = null }));
        var auditError = await Assert.ThrowsAsync<AppBadRequestException>(() => service.CorrectOutboundItemAsync(
            saleId, exchangeId, outboundId, request with
            {
                Reason = new string('a', 200), PriceReference = new string('b', 100), CostReference = new string('c', 100)
            }));
        Assert.Contains("500", auditError.Message);
        Assert.Equal(0, recorded.AvailableQuantity);
        Assert.Equal(1, actual.AvailableQuantity);
        await service.CorrectOutboundItemAsync(saleId, exchangeId, outboundId, request);
        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CorrectOutboundItemAsync(saleId, exchangeId, outboundId, request));

        var corrected = Assert.Single(await service.GetBySaleIdAsync(saleId));
        var item = Assert.Single(corrected.OutboundItems);
        Assert.Equal(actual.Id, item.ProductId);
        Assert.Equal(750m, item.TotalCost);
        Assert.Equal(1300m, item.LineTotal);
        Assert.Equal(before.NetGrossProfit - 50m, corrected.NetGrossProfit);
        Assert.Equal(before.StatusId, corrected.StatusId);
        Assert.Equal(before.BalanceToCollect, corrected.BalanceToCollect);
        Assert.Equal(before.Settlement!.Id, corrected.Settlement!.Id);
        Assert.Equal(300m, corrected.Settlement.Amount);
        Assert.Equal(before.ReturnItems.Single().StatusId, corrected.ReturnItems.Single().StatusId);
        Assert.Equal(1, recorded.AvailableQuantity);
        Assert.Equal(0, actual.AvailableQuantity);

        var movements = await context.InventoryMovements
            .Where(row => row.ExchangeOutboundItemId == outboundId && row.InventoryMovementTypeId == (int)InventoryMovementTypeOption.AdjustmentTransfer)
            .ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.Contains(movements, row => row.ProductId == recorded.Id && row.ToStockBucketId == (int)InventoryStockBucketOption.Available);
        Assert.Contains(movements, row => row.ProductId == actual.Id && row.ToStockBucketId == (int)InventoryStockBucketOption.OutOfInventory);
        Assert.All(movements, row =>
        {
            Assert.Contains(request.Reason, row.Comments);
            Assert.Contains(request.PriceReference, row.Comments);
            Assert.Contains(request.CostReference, row.Comments);
        });
    }

    [Fact]
    public async Task SaleExchange_RejectsHandoverAfterCancellationWithoutChangingInventory()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var original = await AddProductAsync(context, 1, 1000m, 400m);
        var replacement = await AddProductAsync(context, 1, 900m, 300m);
        var saleId = await CreateSaleWithProductAsync(context, original.Id, SaleStatusOption.SentForDelivery);
        var originalLineId = await context.SaleProducts.Where(item => item.SaleId == saleId).Select(item => item.Id).SingleAsync();
        var service = CreateExchangeService(context);
        var exchangeId = await service.CreateAsync(saleId, new CreateSaleExchangeDTO
        {
            ReturnItems = [new CreateExchangeReturnItemDTO { OriginalSaleProductId = originalLineId, Quantity = 1, RecognizedUnitAmount = 1000m }],
            OutboundItems = [new CreateExchangeOutboundItemDTO { ProductId = replacement.Id, Quantity = 1, ItemTypeId = (int)ExchangeOutboundItemTypeOption.Replacement }]
        });
        await service.CancelAsync(saleId, exchangeId);

        await Assert.ThrowsAsync<AppBadRequestException>(() => service.CompleteHandoverAsync(saleId, exchangeId));

        Assert.Equal(0, (await context.ProductVariants.SingleAsync(item => item.Id == original.Id)).AvailableQuantity);
        Assert.Equal(1, (await context.ProductVariants.SingleAsync(item => item.Id == replacement.Id)).AvailableQuantity);
        var outboundMovements = await context.InventoryMovements
            .Where(item => item.ExchangeOutboundItemId.HasValue)
            .OrderBy(item => item.Id)
            .ToListAsync();
        Assert.Equal(2, outboundMovements.Count);
        Assert.Equal((int)InventoryMovementTypeOption.ExchangeReplacementReserved, outboundMovements[0].InventoryMovementTypeId);
        Assert.Equal((int)InventoryMovementTypeOption.ExchangeReplacementReservationReleased, outboundMovements[1].InventoryMovementTypeId);
    }

    [Fact]
    public async Task SaleExchange_RejectsSaleThatCanStillBeCancelled()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var original = await AddProductAsync(context, 1, 1000m, 400m);
        var replacement = await AddProductAsync(context, 1, 900m, 300m);
        var saleId = await CreateSaleWithProductAsync(context, original.Id, SaleStatusOption.Reserved);
        var originalLineId = await context.SaleProducts.Where(item => item.SaleId == saleId).Select(item => item.Id).SingleAsync();

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => CreateExchangeService(context).CreateAsync(saleId, new CreateSaleExchangeDTO
        {
            ReturnItems = [new CreateExchangeReturnItemDTO { OriginalSaleProductId = originalLineId, Quantity = 1, RecognizedUnitAmount = 1000m }],
            OutboundItems = [new CreateExchangeOutboundItemDTO { ProductId = replacement.Id, Quantity = 1, ItemTypeId = (int)ExchangeOutboundItemTypeOption.Replacement }]
        }));

        Assert.Contains("no puede cancelarse", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, (await context.ProductVariants.SingleAsync(item => item.Id == replacement.Id)).AvailableQuantity);
    }

    [Fact]
    public async Task SaleExchange_RejectsLineAlreadyReferencedByActiveReturn()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var original = await AddProductAsync(context, 1, 1000m, 400m);
        var replacement = await AddProductAsync(context, 1, 900m, 300m);
        var saleId = await CreateSaleWithProductAsync(context, original.Id, SaleStatusOption.SentForDelivery);
        var originalLineId = await context.SaleProducts
            .Where(item => item.SaleId == saleId)
            .Select(item => item.Id)
            .SingleAsync();

        await CreateReturnService(context).CreateAsync(saleId, new CreateSaleReturnDTO
        {
            ReasonId = (int)SaleReturnReasonOption.CustomerPreference,
            MethodId = (int)SaleReturnMethodOption.InStore,
            Items =
            [
                new CreateSaleReturnItemDTO
                {
                    OriginalSaleProductId = originalLineId,
                    Quantity = 1,
                    RecognizedUnitAmount = 1000m
                }
            ]
        });

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => CreateExchangeService(context).CreateAsync(saleId, new CreateSaleExchangeDTO
        {
            ReturnItems = [new CreateExchangeReturnItemDTO { OriginalSaleProductId = originalLineId, Quantity = 1, RecognizedUnitAmount = 1000m }],
            OutboundItems = [new CreateExchangeOutboundItemDTO { ProductId = replacement.Id, Quantity = 1, ItemTypeId = (int)ExchangeOutboundItemTypeOption.Replacement }]
        }));

        Assert.Contains("cantidad vendida disponible", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, (await context.ProductVariants.SingleAsync(item => item.Id == replacement.Id)).AvailableQuantity);
        Assert.Empty(await context.SaleExchanges.ToListAsync());
    }

    [Fact]
    public async Task CreateAsync_RejectsDiscountWithoutSource()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, 1, 500m, 200m);

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => CreateService(context).CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountAmount = 50m, DiscountSourceId = (int)DiscountSourceOption.None }]
        }));

        Assert.Contains("fuente", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateAsync_RejectsManualDiscountWithCampaign()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, 1, 500m, 200m);

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => CreateService(context).CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountAmount = 50m, DiscountSourceId = (int)DiscountSourceOption.Manual, DiscountCampaignId = 1 }]
        }));

        Assert.Contains("manual", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateAsync_RejectsSourceOrCampaignWhenThereIsNoDiscount()
    {
        await using var context = CreateContext();
        await SeedCatalogAsync(context);
        var productVariant = await AddProductAsync(context, 1, 500m, 200m);

        var exception = await Assert.ThrowsAsync<AppBadRequestException>(() => CreateService(context).CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productVariant.Id, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.Manual }]
        }));

        Assert.Contains("no hay descuento", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<int> CreateSaleWithProductAsync(ApplicationDbContext context, int productId, SaleStatusOption status)
    {
        var initialStatus = status == SaleStatusOption.SentForDelivery ? SaleStatusOption.Reserved : status;
        var saleId = await CreateService(context).CreateAsync(new CreateSaleDTO
        {
            SaleChannelId = (int)SaleChannelOption.Whatsapp,
            SaleStatusId = (int)initialStatus,
            ProductVariants = [new CreateSaleProductDTO { ProductId = productId, Quantity = 1, DiscountSourceId = (int)DiscountSourceOption.None }]
        });

        if (initialStatus != status)
            await MoveSaleToSentAsync(context, saleId);

        return saleId;
    }

    private static async Task MoveSaleToSentAsync(ApplicationDbContext context, int saleId)
    {
        var sale = await context.Sales
            .Include(item => item.ProductVariants).ThenInclude(item => item.ProductVariant)
            .SingleAsync(item => item.Id == saleId);
        var inventoryService = new InventoryService(context);
        foreach (var saleProduct in sale.ProductVariants)
        {
            var movement = inventoryService.Move(
                saleProduct.ProductVariant!,
                InventoryStockBucketOption.Reserved,
                InventoryStockBucketOption.OutOfInventory,
                saleProduct.Quantity,
                InventoryMovementTypeOption.ReservationConvertedToSale,
                DateTime.UtcNow,
                "Venta enviada en preparación de prueba.");
            movement.SaleProduct = saleProduct;
        }

        sale.SaleStatusId = (int)SaleStatusOption.SentForDelivery;
        await context.SaveChangesAsync();
    }

    private static SaleService CreateService(ApplicationDbContext context)
    {
        var currentUser = new TestCurrentUserService();
        var inventoryService = new InventoryService(context);
        var deliveryService = new SaleDeliveryService(context, currentUser, inventoryService);
        var paymentService = new SalePaymentMovementService(context, currentUser, deliveryService);
        return new SaleService(context, currentUser, paymentService, deliveryService, inventoryService);
    }

    private static SaleExchangeService CreateExchangeService(ApplicationDbContext context)
    {
        return new SaleExchangeService(context, new InventoryService(context));
    }

    private static SaleReturnService CreateReturnService(ApplicationDbContext context)
    {
        return new SaleReturnService(context, new InventoryService(context));
    }

    private static async Task<ProductVariant> AddProductAsync(ApplicationDbContext context, int availableQuantity, decimal salePrice, decimal unitCostNio)
    {
        var productVariant = new ProductVariant
        {
            OrderId = 1,
            ProductId = 1,
            SizeId = 1,
            Quantity = availableQuantity,
            ReceivedQuantity = availableQuantity,
            AvailableQuantity = availableQuantity,
            UnitCostNio = unitCostNio,
            SalePrice = salePrice
        };

        context.ProductVariants.Add(productVariant);
        await context.SaveChangesAsync();

        return productVariant;
    }

    private static async Task SeedCatalogAsync(ApplicationDbContext context)
    {
        context.SaleChannels.AddRange(
            new SaleChannel { Id = (int)SaleChannelOption.InStoreSale, Name = nameof(SaleChannelOption.InStoreSale) },
            new SaleChannel { Id = (int)SaleChannelOption.Whatsapp, Name = nameof(SaleChannelOption.Whatsapp) });
        context.SaleStatuses.AddRange(
            new SaleStatus { Id = (int)SaleStatusOption.Pending, Name = nameof(SaleStatusOption.Pending) },
            new SaleStatus { Id = (int)SaleStatusOption.Reserved, Name = nameof(SaleStatusOption.Reserved) },
            new SaleStatus { Id = (int)SaleStatusOption.ReadyForDelivery, Name = nameof(SaleStatusOption.ReadyForDelivery) },
            new SaleStatus { Id = (int)SaleStatusOption.SentForDelivery, Name = nameof(SaleStatusOption.SentForDelivery) },
            new SaleStatus { Id = (int)SaleStatusOption.Completed, Name = nameof(SaleStatusOption.Completed) },
            new SaleStatus { Id = (int)SaleStatusOption.Cancelled, Name = nameof(SaleStatusOption.Cancelled) });
        context.SalePaymentStatuses.AddRange(
            new SalePaymentStatus { Id = (int)SalePaymentStatusOption.Unpaid, Name = nameof(SalePaymentStatusOption.Unpaid) },
            new SalePaymentStatus { Id = (int)SalePaymentStatusOption.PartiallyPaid, Name = nameof(SalePaymentStatusOption.PartiallyPaid) },
            new SalePaymentStatus { Id = (int)SalePaymentStatusOption.Paid, Name = nameof(SalePaymentStatusOption.Paid) },
            new SalePaymentStatus { Id = (int)SalePaymentStatusOption.RefundPending, Name = nameof(SalePaymentStatusOption.RefundPending) });
        context.DeliveryStatuses.AddRange(
            new DeliveryStatus { Id = (int)DeliveryStatusCode.Pending, Name = nameof(DeliveryStatusCode.Pending) },
            new DeliveryStatus { Id = (int)DeliveryStatusCode.Completed, Name = nameof(DeliveryStatusCode.Completed) },
            new DeliveryStatus { Id = (int)DeliveryStatusCode.Cancelled, Name = nameof(DeliveryStatusCode.Cancelled) },
            new DeliveryStatus { Id = (int)DeliveryStatusCode.Sent, Name = nameof(DeliveryStatusCode.Sent) },
            new DeliveryStatus { Id = (int)DeliveryStatusCode.Failed, Name = nameof(DeliveryStatusCode.Failed) });
        context.DiscountSources.AddRange(
            new DiscountSource { Id = (int)DiscountSourceOption.None, Name = nameof(DiscountSourceOption.None) },
            new DiscountSource { Id = (int)DiscountSourceOption.Campaign, Name = nameof(DiscountSourceOption.Campaign) },
            new DiscountSource { Id = (int)DiscountSourceOption.Manual, Name = nameof(DiscountSourceOption.Manual) });
        context.PaymentMethods.AddRange(
            new PaymentMethod { Id = (int)PaymentMethodOption.Cash, Name = "Efectivo" },
            new PaymentMethod { Id = (int)PaymentMethodOption.Transfer, Name = "Transferencia" },
            new PaymentMethod { Id = (int)PaymentMethodOption.Card, Name = "Tarjeta" });
        context.PaymentTerminals.Add(new PaymentTerminal
        {
            Id = 1,
            Name = "POS BAC",
            ComissionPercentage = 5m,
            IncomeTaxPercentage = 1m,
            Enabled = true
        });
        context.DeliveryAgencies.Add(new DeliveryAgency { Id = 1, Name = "Agencia COD", PhoneNumber = "88880000", CanCollectCashOnDelivery = true });
        context.FinancialMovementTypes.Add(new FinancialMovementType
        {
            Id = (int)FinancialMovementTypeOption.DeliveryAgencyReconciliation,
            Name = nameof(FinancialMovementTypeOption.DeliveryAgencyReconciliation)
        });

        context.DollarExchangeRates.Add(new DollarExchangeRate
        {
            Id = 1,
            BankRate = 36.5m,
            StartDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
            Enabled = true
        });

        await context.SaveChangesAsync();
    }

    private static ApplicationDbContext CreateContext(bool ignoreTransactionWarnings = false)
    {
        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString());

        if (ignoreTransactionWarnings)
        {
            optionsBuilder.ConfigureWarnings(warnings => warnings.Ignore(
                Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning));
        }

        return new ApplicationDbContext(optionsBuilder.Options);
    }

    private sealed class TestCurrentUserService : ICurrentUserService
    {
        public string? UserId => "test-user";
    }
}

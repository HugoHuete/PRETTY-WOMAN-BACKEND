using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PrettyWoman.Application.DTOs.Dashboard;
using PrettyWoman.Application.Services;
using PrettyWoman.Domain.Entities;
using PrettyWoman.Domain.Enums;
using PrettyWoman.Infrastructure.Persistence;

namespace PrettyWoman.Application.Tests.Services;

public class DashboardServiceTests
{
    [Fact]
    public async Task GetSummaryAsync_IncludesExchangeDifferenceInCollections()
    {
        await using var context = CreateContext();
        var cash = new PaymentMethod { Id = (int)PaymentMethodOption.Cash, Name = "Efectivo" };
        context.PaymentMethods.Add(cash);
        context.SalePaymentMovements.Add(new SalePaymentMovement
        {
            SaleId = 1,
            MovementDate = new DateTime(2026, 7, 20, 18, 0, 0, DateTimeKind.Utc),
            MovementDirectionId = (int)MovementDirectionOptions.In,
            PaymentMethodId = cash.Id,
            PaymentMethod = cash,
            GrossAmount = 400m,
            ProductAmount = 400m,
            NetReceivedAmount = 400m,
            AmountReceivedUsd = 10.96m,
            ExchangeRate = 36.51m,
            ExchangeDifferenceNio = 0.15m,
            UserId = "test-user"
        });
        await context.SaveChangesAsync();

        var summary = await new DashboardService(context, new FinancialService(context)).GetSummaryAsync(
            new DashboardSummaryQueryDTO
            {
                FromDate = new DateOnly(2026, 7, 20),
                ToDate = new DateOnly(2026, 7, 20)
            },
            includeFinancialSummary: false);

        Assert.Equal(400.15m, summary.Payments.CollectedNio);
        var paymentMethod = Assert.Single(summary.Payments.ByPaymentMethod);
        Assert.Equal(cash.Id, paymentMethod.PaymentMethodId);
        Assert.Equal(400.15m, paymentMethod.CollectedNio);
    }

    [Fact]
    public async Task GetPeriodAsync_UsesManaguaSaleDatesAndScheduledShipmentDates()
    {
        await using var context = CreateContext();
        var date = new DateOnly(2026, 7, 20);
        var utcBoundary = new DateTime(2026, 7, 21, 6, 0, 0, DateTimeKind.Utc);
        context.SaleChannels.Add(new SaleChannel { Id = 1, Name = "InStoreSale" });
        context.DeliveryAgencies.Add(new DeliveryAgency { Id = 1, Name = "Agencia", PhoneNumber = "88888888" });
        context.Sales.AddRange(
            new Sale { Id = 1, UserId = "test-user", SaleDate = utcBoundary.AddMinutes(-1), SaleChannelId = 1, Total = 100m },
            new Sale { Id = 2, UserId = "test-user", SaleDate = utcBoundary, SaleChannelId = 1, Total = 200m },
            new Sale
            {
                Id = 3,
                UserId = "test-user",
                SaleDate = utcBoundary.AddMinutes(-1),
                SaleChannelId = 1,
                SaleStatusId = (int)SaleStatusOption.Cancelled,
                Total = 400m
            });
        context.SaleDeliveries.AddRange(
            new SaleDelivery
            {
                Code = "A",
                UserId = "test-user",
                SaleId = 1,
                DeliveryAgencyId = 1,
                DeliveryDate = date,
                CreatedAt = utcBoundary.AddDays(-2),
                DeliveryStatusId = (int)DeliveryStatusCode.Failed
            },
            new SaleDelivery
            {
                Code = "B",
                UserId = "test-user",
                SaleId = 2,
                DeliveryAgencyId = 1,
                DeliveryDate = date,
                DeliveryStatusId = (int)DeliveryStatusCode.Pending
            });
        context.PostSaleDeliveries.Add(new PostSaleDelivery
        {
            DeliveryAgencyId = 1,
            CreatedAt = utcBoundary.AddDays(-2),
            PickedUpAt = utcBoundary.AddMinutes(-1),
            StatusId = (int)PostSaleDeliveryStatusOption.Completed
        });
        context.FinancialMovements.Add(new FinancialMovement
        {
            Description = "Publicidad",
            ExpenseCategory = new ExpenseCategory { Name = "Publicidad" },
            MovementDate = utcBoundary.AddMinutes(-1),
            FinancialMovementTypeId = (int)FinancialMovementTypeOption.Expense,
            MovementDirectionId = (int)MovementDirectionOptions.Out,
            Amount = 75m,
            ExchangeRate = 1m
        });
        await context.SaveChangesAsync();

        var service = new DashboardService(context, new FinancialService(context));
        var day = await service.GetPeriodAsync(date, monthly: false, CancellationToken.None);
        var month = await service.GetPeriodAsync(date, monthly: true, CancellationToken.None);

        Assert.Equal(100m, day.SalesNio);
        Assert.Equal(1, day.SalesCount);
        Assert.Equal(new DashboardChannelSalesDTO("Tienda física", 1, 100m), Assert.Single(day.SalesByChannel));
        Assert.Equal(2, day.ShipmentCount);
        Assert.Equal(new DashboardCountDTO("Agencia", 2), Assert.Single(day.ShipmentsByAgency));
        Assert.Null(day.Month);

        Assert.Equal(300m, month.SalesNio);
        Assert.NotNull(month.Month);
        Assert.Equal(1, month.Month.FailedShipments);
        Assert.Equal(75m, month.Month.ExpensesNio);
        Assert.Equal(new DashboardExpenseDTO("Publicidad", 75m), Assert.Single(month.Month.ExpensesByCategory));
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new ApplicationDbContext(options);
    }
}

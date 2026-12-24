namespace PrettyWoman.Application.DTOs.Dashboard;

public record DashboardCountDTO(string Name, int Count);
public record DashboardChannelSalesDTO(string Name, int Count, decimal AmountNio);
public record DashboardExpenseDTO(string Name, decimal AmountNio);
public record DashboardPeriodFinancialDTO(decimal GrossProfitNio, decimal ExpensesNio, IReadOnlyList<DashboardExpenseDTO> ExpensesByCategory);

public record DashboardMonthDetailsDTO(
    decimal ExpensesNio, IReadOnlyList<DashboardExpenseDTO> ExpensesByCategory,
    int Exchanges, int Returns, int FailedShipments);

public record DashboardPeriodDTO(
    decimal SalesNio, decimal GrossProfitNio, int SalesCount, int ShipmentCount,
    IReadOnlyList<DashboardChannelSalesDTO> SalesByChannel, IReadOnlyList<DashboardCountDTO> ShipmentsByAgency,
    DashboardMonthDetailsDTO? Month);

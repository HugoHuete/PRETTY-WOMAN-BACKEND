using PrettyWoman.Application.DTOs.Dashboard;

namespace PrettyWoman.Application.Interfaces;

public interface IDashboardService
{
    Task<DashboardPeriodDTO> GetPeriodAsync(DateOnly? date, bool monthly, CancellationToken cancellationToken);

    Task<DashboardSummaryDTO> GetSummaryAsync(
        DashboardSummaryQueryDTO query,
        bool includeFinancialSummary,
        CancellationToken cancellationToken = default);
}

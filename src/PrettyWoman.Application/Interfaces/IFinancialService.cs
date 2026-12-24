using PrettyWoman.Application.DTOs.Dashboard;
using PrettyWoman.Application.Common.Models;
using PrettyWoman.Application.DTOs.Finances;

namespace PrettyWoman.Application.Interfaces;

public interface IFinancialService
{
    Task<DashboardPeriodFinancialDTO> GetDashboardPeriodFinancialAsync(
        DateTime startUtc, DateTime endUtcExclusive, bool includeExpenses, CancellationToken cancellationToken);
    Task<CurrentFinancialBalanceDTO> GetCurrentBalanceAsync();
    Task<MonthlyFinancialSummaryDTO> GetMonthlySummaryAsync(int? fromYear, int? toYear);
    Task<byte[]> ExportMonthlySummaryAsync(int? fromYear, int? toYear);
    Task<IEnumerable<FinancialMovementTypeDTO>> GetMovementTypesAsync();
    Task<PaginatedResult<FinancialMovementDTO>> GetMovementsAsync(FinancialMovementQueryDTO query);
    Task<FinancialMovementDTO> CreateManualMovementAsync(CreateFinancialMovementDTO createMovementDTO);
    Task<FinancialMovementDTO> UpdateManualMovementAsync(int id, UpdateFinancialMovementDTO updateMovementDTO);
    Task DeleteManualMovementAsync(int id);
}

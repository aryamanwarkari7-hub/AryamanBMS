using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Business.Services;

public sealed class SalaryAdvanceRecoveryService(ISalaryPaymentBatchRepository repository)
{
    public Task<List<SalaryAdvanceRecoveryModel>> HistoryAsync(int advanceId) =>
        repository.Recoveries.AsNoTracking().Where(x => x.SalaryAdvanceId == advanceId)
            .OrderByDescending(x => x.PostedOn).ToListAsync();

    public async Task<Dictionary<int, decimal>> PreviewAsync(
        IReadOnlyCollection<int> employeeIds, int month, int year)
    {
        var period = year * 100 + month;
        var periodEnd = new DateTime(year, month, DateTime.DaysInMonth(year, month));
        var advances = await OpenAdvances().AsNoTracking()
            .Where(x => employeeIds.Contains(x.EmployeeId)
                && x.AdvanceDate.Date <= periodEnd
                && x.RecoveryStartYear * 100 + x.RecoveryStartMonth <= period)
            .ToListAsync();
        return advances.GroupBy(x => x.EmployeeId).ToDictionary(
            group => group.Key, group => group.Sum(ScheduledAmount));
    }

    public async Task<string?> PostSalaryAsync(SalaryRecordModel salary)
    {
        if (await ConflictsWithSettlementAsync(salary.EmployeeId, salary.Month, salary.Year))
        {
            return "Final Payouts already includes salary for this employee and month.";
        }
        var period = salary.Year * 100 + salary.Month;
        var periodEnd = new DateTime(salary.Year, salary.Month, DateTime.DaysInMonth(salary.Year, salary.Month));
        var advances = await OpenAdvances().Where(x => x.EmployeeId == salary.EmployeeId
                && x.AdvanceDate.Date <= periodEnd
                && x.RecoveryStartYear * 100 + x.RecoveryStartMonth <= period)
            .ToListAsync();
        var allocations = advances.Select(x => (Advance: x, Amount: ScheduledAmount(x))).ToList();
        if (allocations.Sum(x => x.Amount) != salary.Advance)
        {
            return $"Salary #{salary.Id} has a different advance deduction from the current schedule. Reconcile it before recording payment.";
        }

        return await PostAsync("Salary", salary.Id, allocations);
    }

    public Task<bool> ConflictsWithSettlementAsync(int employeeId, int month, int year) =>
        repository.Settlements.AnyAsync(x => x.EmployeeId == employeeId
            && x.LastWorkingDate.Month == month && x.LastWorkingDate.Year == year
            && x.SalaryUpToLastWorkingDate > 0m && x.ApprovalStatus == "Approved");

    public async Task<string?> PostSettlementAsync(FullAndFinalSettlementModel settlement)
    {
        if (settlement.SalaryAdvanceRecovery < 0m)
        {
            return "Advance recovery must be zero or greater.";
        }

        var advances = await OpenAdvances().Where(x => x.EmployeeId == settlement.EmployeeId)
            .OrderBy(x => x.AdvanceDate).ThenBy(x => x.SalaryAdvanceId).ToListAsync();
        var remaining = settlement.SalaryAdvanceRecovery;
        var allocations = new List<(SalaryAdvanceModel Advance, decimal Amount)>();
        foreach (var advance in advances)
        {
            var amount = Math.Min(remaining, advance.OutstandingBalance);
            allocations.Add((advance, amount));
            remaining -= amount;
        }
        if (remaining != 0m)
        {
            return "Settlement advance recovery exceeds the outstanding approved balance.";
        }

        return await PostAsync("Settlement", settlement.FullAndFinalSettlementId, allocations);
    }

    private IQueryable<SalaryAdvanceModel> OpenAdvances() => repository.Advances.Where(x =>
        x.Status == "Open" && x.ApprovedOn != null && x.OutstandingBalance > 0m);

    private static decimal ScheduledAmount(SalaryAdvanceModel advance) =>
        Math.Min(advance.OutstandingBalance, Math.Max(0m, advance.MonthlyRecoveryAmount));

    private async Task<string?> PostAsync(
        string source, int sourceId, List<(SalaryAdvanceModel Advance, decimal Amount)> allocations)
    {
        if (await repository.Recoveries.AnyAsync(x => x.Source == source && x.SourceId == sourceId))
        {
            return "Advance recovery is already posted for this payment.";
        }
        foreach (var (advance, amount) in allocations.Where(x => x.Amount > 0m))
        {
            repository.AddRecovery(new SalaryAdvanceRecoveryModel
            {
                SalaryAdvanceId = advance.SalaryAdvanceId,
                Source = source,
                SourceId = sourceId,
                Amount = amount,
                PostedOn = DateTime.Now
            });
            advance.TotalRecovered += amount;
            advance.OutstandingBalance -= amount;
            advance.UpdatedOn = DateTime.Now;
            if (advance.OutstandingBalance == 0m)
            {
                advance.Status = "Closed";
            }
        }
        return null;
    }
}

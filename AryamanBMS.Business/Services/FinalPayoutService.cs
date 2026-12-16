using AryamanBMS.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Business.Services;

public sealed class FinalPayoutService(
    ISalaryPaymentBatchRepository repository, SalaryAdvanceRecoveryService recovery)
{
    public async Task<string?> AdvanceAsync(int id, bool pay, string? reference, string? userId)
    {
        await using var transaction = await repository.BeginTransactionAsync();
        var settlement = await repository.Settlements.SingleOrDefaultAsync(x => x.FullAndFinalSettlementId == id);
        if (settlement == null
            || settlement.PaymentStatus != "Pending"
            || settlement.ApprovalStatus != (pay ? "Approved" : "Draft"))
        {
            return "The settlement is no longer eligible for this action.";
        }

        int month = settlement.LastWorkingDate.Month;
        int year = settlement.LastWorkingDate.Year;
        if (settlement.SalaryUpToLastWorkingDate > 0m
            && await repository.Salaries.AnyAsync(x => x.EmployeeId == settlement.EmployeeId
                && x.Month == month && x.Year == year))
        {
            return "The exit month already has a Salary Register record. Reconcile it before including salary in the final payout.";
        }

        if (pay)
        {
            reference = reference?.Trim();
            if (string.IsNullOrEmpty(reference) || reference.Length > 150 || settlement.FinalNetPayable < 0m)
            {
                return "A payment reference and non-negative net payable are required.";
            }

            if (settlement.SalaryAdvanceRecovery > 0m
                && await repository.Salaries.AnyAsync(x => x.EmployeeId == settlement.EmployeeId
                    && x.Year * 100 + x.Month <= year * 100 + month
                    && x.PaymentStatus != "Paid" && x.Advance > 0m))
            {
                return "Resolve salary rows with unpaid advance deductions before posting the settlement recovery.";
            }
            var error = await recovery.PostSettlementAsync(settlement);
            if (error != null)
            {
                return error;
            }
            settlement.PaymentStatus = "Paid";
            settlement.PaymentReference = reference;
            settlement.PaidOn = DateTime.Now;
            settlement.PaidByUserId = userId;
        }
        else
        {
            settlement.ApprovalStatus = "Approved";
            settlement.ApprovedOn = DateTime.Now;
            settlement.ApprovedByUserId = userId;
        }
        settlement.UpdatedOn = DateTime.Now;
        await repository.SaveAsync();
        await transaction.CommitAsync();
        return null;
    }
}

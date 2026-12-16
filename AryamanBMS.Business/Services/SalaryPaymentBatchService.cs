using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Business.Services;

public sealed class SalaryPaymentBatchService(
    ISalaryPaymentBatchRepository repository, SalaryAdvanceRecoveryService recovery)
{
    public async Task<string?> CreateAsync(int month, int year, string? bankAccount, string? userId)
    {
        if (month is < 1 or > 12 || year is < 1 or > 9999 || bankAccount?.Trim().Length > 100)
        {
            return "Enter a valid payroll period and bank account.";
        }

        await using var transaction = await repository.BeginTransactionAsync();
        var salaries = await repository.Salaries.Where(salary =>
            salary.Month == month && salary.Year == year
            && salary.PayrollStatus == "Finalized" && salary.PaymentStatus == "Pending").ToListAsync();
        if (salaries.Count == 0 || salaries.Any(salary => salary.NetSalary < 0))
        {
            return "A batch needs finalized pending salaries with non-negative net pay.";
        }

        var batch = new SalaryPaymentBatchModel
        {
            Month = month,
            Year = year,
            BankAccount = bankAccount?.Trim(),
            TotalEmployees = salaries.Count,
            TotalNetSalary = salaries.Sum(salary => salary.NetSalary),
            PaymentStatus = "Processing",
            ProcessedByUserId = userId
        };

        foreach (var salary in salaries)
        {
            salary.PaymentStatus = "Processing";
            batch.Items.Add(new SalaryPaymentBatchItemModel
            {
                SalaryRecord = salary,
                NetSalary = salary.NetSalary
            });
        }

        repository.Add(batch);
        await repository.SaveAsync();
        await transaction.CommitAsync();
        return null;
    }

    public async Task<(string? Error, IReadOnlyList<SalaryRecordModel> Paid)> CompleteAsync(
        int batchId, IReadOnlyCollection<int> salaryIds, string? reference, string? cancellationReason, string? userId)
    {
        bool cancel = cancellationReason != null;
        string? note = (cancel ? cancellationReason : reference)?.Trim();
        if (string.IsNullOrEmpty(note) || note.Length > (cancel ? 500 : 150))
        {
            return (cancel ? "Enter a cancellation reason." : "Enter a payment reference.", []);
        }

        await using var transaction = await repository.BeginTransactionAsync();
        var batch = await repository.Batches.Include(x => x.Items).ThenInclude(x => x.SalaryRecord)
            .ThenInclude(x => x.Employee).SingleOrDefaultAsync(x => x.SalaryPaymentBatchId == batchId);
        if (batch == null || batch.PaymentStatus is not ("Processing" or "Partially Paid") || batch.Items.Count == 0)
        {
            return ("This batch has no actionable tracked members. Existing batches without member records require reconciliation.", []);
        }

        var remaining = batch.Items.Where(item => item.Status == "Processing").ToList();
        var selectedIds = salaryIds.ToHashSet();
        var selected = cancel ? remaining : remaining.Where(item => selectedIds.Contains(item.SalaryRecordId)).ToList();
        if (selected.Count == 0 || (!cancel && selected.Count != selectedIds.Count)
            || selected.Any(item => item.SalaryRecord.PaymentStatus != "Processing"
                || item.SalaryRecord.PayrollStatus != "Finalized" || item.SalaryRecord.NetSalary != item.NetSalary))
        {
            return ("The selected members changed or are no longer eligible. Review the batch before proceeding.", []);
        }

        if (!cancel)
        {
            foreach (var item in selected)
            {
                var error = await recovery.PostSalaryAsync(item.SalaryRecord);
                if (error != null)
                {
                    return (error, []);
                }
            }
        }

        foreach (var item in selected)
        {
            item.Status = cancel ? "Cancelled" : "Paid";
            var salary = item.SalaryRecord;
            salary.PaymentStatus = cancel ? "Pending" : "Paid";
            if (!cancel)
            {
                item.TransactionReference = note;
                salary.PaidOn = DateTime.Now;
                salary.PaidByUserId = userId;
            }
        }

        if (cancel)
        {
            batch.ReversalReason = note;
            batch.PaymentStatus = batch.Items.Any(item => item.Status == "Paid") ? "Partially Paid Closed" : "Cancelled";
        }
        else
        {
            batch.PaymentDate = DateTime.Today;
            batch.TransactionReference = note;
            batch.PaymentStatus = batch.Items.All(item => item.Status == "Paid") ? "Paid" : "Partially Paid";
        }
        batch.UpdatedOn = DateTime.Now;

        await repository.SaveAsync();
        await transaction.CommitAsync();
        return (null, cancel ? [] : selected.Select(item => item.SalaryRecord).ToList());
    }
}

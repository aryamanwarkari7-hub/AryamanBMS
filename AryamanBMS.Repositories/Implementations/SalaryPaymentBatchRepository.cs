using AryamanBMS.Data;
using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AryamanBMS.Repositories;

public sealed class SalaryPaymentBatchRepository(ApplicationDbContext context) : ISalaryPaymentBatchRepository
{
    public IQueryable<SalaryPaymentBatchModel> Batches => context.SalaryPaymentBatches;
    public IQueryable<SalaryRecordModel> Salaries => context.SalaryRecords;
    public IQueryable<SalaryAdvanceModel> Advances => context.SalaryAdvances;
    public IQueryable<FullAndFinalSettlementModel> Settlements => context.FullAndFinalSettlements;
    public IQueryable<SalaryAdvanceRecoveryModel> Recoveries => context.Set<SalaryAdvanceRecoveryModel>();
    public void Add(SalaryPaymentBatchModel batch) => context.SalaryPaymentBatches.Add(batch);
    public void AddRecovery(SalaryAdvanceRecoveryModel recovery) => context.Add(recovery);
    public async Task SaveAsync() => await context.SaveChangesAsync();
    public Task<IDbContextTransaction> BeginTransactionAsync() =>
        context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
}

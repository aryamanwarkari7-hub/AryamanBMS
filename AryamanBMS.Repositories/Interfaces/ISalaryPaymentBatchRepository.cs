using AryamanBMS.Models;
using Microsoft.EntityFrameworkCore.Storage;

namespace AryamanBMS.Repositories.Interfaces;

public interface ISalaryPaymentBatchRepository
{
    IQueryable<SalaryPaymentBatchModel> Batches { get; }
    IQueryable<SalaryRecordModel> Salaries { get; }
    IQueryable<SalaryAdvanceModel> Advances { get; }
    IQueryable<FullAndFinalSettlementModel> Settlements { get; }
    IQueryable<SalaryAdvanceRecoveryModel> Recoveries { get; }
    void Add(SalaryPaymentBatchModel batch);
    void AddRecovery(SalaryAdvanceRecoveryModel recovery);
    Task SaveAsync();
    Task<IDbContextTransaction> BeginTransactionAsync();
}

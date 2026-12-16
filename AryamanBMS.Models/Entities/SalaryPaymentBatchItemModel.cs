namespace AryamanBMS.Models;

public sealed class SalaryPaymentBatchItemModel
{
    public int SalaryPaymentBatchId { get; set; }
    public int SalaryRecordId { get; set; }
    public SalaryRecordModel SalaryRecord { get; set; } = null!;
    public decimal NetSalary { get; set; }
    public string Status { get; set; } = "Processing";
    public string? TransactionReference { get; set; }
}

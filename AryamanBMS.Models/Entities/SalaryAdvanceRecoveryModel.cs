namespace AryamanBMS.Models;

public sealed class SalaryAdvanceRecoveryModel
{
    public int SalaryAdvanceId { get; set; }
    public string Source { get; set; } = "";
    public int SourceId { get; set; }
    public decimal Amount { get; set; }
    public DateTime PostedOn { get; set; }
}

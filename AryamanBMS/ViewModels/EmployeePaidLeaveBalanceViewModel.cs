namespace AryamanBMS.ViewModels
{
    public class EmployeePaidLeaveBalanceViewModel
    {
        public PaidLeaveMonthlyCreditViewModel SelectedMonthBalance { get; set; } = new();
        public int EmployeeId { get; set; }
        public string EmployeeCode { get; set; } = string.Empty;
        public string EmployeeName { get; set; } = string.Empty;
        public DateTime JoiningDate { get; set; }

        public DateTime FinancialYearStart { get; set; }
        public DateTime FinancialYearEnd { get; set; }

        public decimal AnnualEntitlement { get; set; }
        public decimal MonthlyAccrual { get; set; }
        public decimal ProratedEntitlement { get; set; }

        // --- NEW: Accrued till date properties ---
        public decimal AccruedToDateEntitlement { get; set; }
        public decimal CurrentBalance { get; set; }
        public string AccrualMonthLabel { get; set; } = string.Empty;

        public decimal CarryForwardDays { get; set; }

        public decimal PaidUsed { get; set; }
        public decimal PendingPaidLeaveReserved { get; set; }
        public decimal PaidBalance { get; set; }

        public BirthdayLeaveBalanceViewModel BirthdayLeave { get; set; } = new();

        public string FinancialYearLabel =>
            $"{FinancialYearStart:dd-MMM-yyyy} to {FinancialYearEnd:dd-MMM-yyyy}";
    }
}

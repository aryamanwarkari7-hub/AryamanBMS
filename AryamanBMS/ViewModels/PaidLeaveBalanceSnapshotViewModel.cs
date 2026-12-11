namespace AryamanBMS.ViewModels
{
    public class PaidLeaveBalanceSnapshotViewModel
    {
        public DateTime FinancialYearStart { get; set; }
        public DateTime FinancialYearEnd { get; set; }

        public decimal AnnualEntitlement { get; set; }
        public decimal MonthlyAccrual { get; set; }
        public decimal ProratedEntitlement { get; set; }

        // --- NEW: Accrued till date properties ---
        public decimal AccruedToDateEntitlement { get; set; }
        public decimal CurrentBalance { get; set; }
        public DateTime? BalanceAsOfDate { get; set; }
        public string AccrualMonthLabel { get; set; } = string.Empty;

        public decimal CarryForwardDays { get; set; }
        public decimal PaidLeaveUsed { get; set; }
        public decimal PendingPaidLeaveReserved { get; set; }
        public decimal PaidLeaveBalance { get; set; }

        public List<PaidLeaveMonthlyCreditViewModel> MonthlyCredits { get; set; } = new();

        public decimal RequestedDays { get; set; }
        public decimal PaidDaysForRequest { get; set; }
        public decimal UnpaidDaysForRequest { get; set; }

        public BirthdayLeaveBalanceViewModel BirthdayLeave { get; set; } = new();

        public string FinancialYearLabel =>
            $"{FinancialYearStart:dd-MMM-yyyy} to {FinancialYearEnd:dd-MMM-yyyy}";
    }

    public class PaidLeaveMonthlyCreditViewModel
    {
        public DateTime MonthStart { get; set; }
        public string MonthLabel => MonthStart.ToString("MMM yyyy");

        public decimal StartingBalance { get; set; } // Opening balance carried from last month
        public decimal Credit { get; set; } // Earned this month (+1.5 or +1.0)
        public decimal Used { get; set; } // Approved paid leaves taken in this month
        public decimal BalanceLeft { get; set; } // StartingBalance + Credit - Used

        public decimal CompOffEarned { get; set; }
        public decimal BirthdayLeaveUsed { get; set; }

        public bool IsCurrentMonth { get; set; } // True if this is the ongoing month
        public bool IsFutureMonth { get; set; } // True if month is in the future
        public string Remarks { get; set; } = string.Empty;
    }
}

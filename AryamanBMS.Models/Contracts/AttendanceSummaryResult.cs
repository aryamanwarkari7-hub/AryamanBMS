namespace AryamanBMS.Models
{
    public class AttendanceSummaryResult
    {
        public int EmployeeId { get; set; }

        public string EmployeeCode { get; set; } = string.Empty;

        public string EmployeeName { get; set; } = string.Empty;

        public int Month { get; set; }

        public int Year { get; set; }

        public decimal PresentCount { get; set; }

        public decimal AbsentCount { get; set; }

        public decimal LeaveCount { get; set; }

        public decimal PaidLeaveCount { get; set; }

        public decimal UnpaidLeaveCount { get; set; }

        public decimal HolidayCount { get; set; }

        public decimal WeekOffCount { get; set; }

        public decimal OnDutyCount { get; set; }

        public decimal TotalDays { get; set; }

        public decimal PayDays { get; set; }

        public decimal MarkedAbsentCount { get; set; }

        public decimal MissingDays { get; set; }
        public decimal TotalUnpaidDays { get; set; }

        public decimal AttendancePercentage { get; set; }

        public List<AttendanceSummaryDayResult> Days { get; set; } = new();
    }

    public class AttendanceSummaryDayResult
    {
        public DateTime Date { get; init; }
        public decimal Present { get; init; }
        public decimal OnDuty { get; init; }
        public decimal PaidLeave { get; init; }
        public decimal BirthdayLeave { get; init; }
        public decimal CompOffLeave { get; init; }
        public decimal RegularPaidLeave => PaidLeave - BirthdayLeave - CompOffLeave;
        public decimal UnpaidLeave { get; init; }
        public decimal Absent { get; init; }
        public decimal Missing { get; init; }
        public decimal Holiday { get; init; }
        public decimal WeekOff { get; init; }
    }
}

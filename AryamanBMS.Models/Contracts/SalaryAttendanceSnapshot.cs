namespace AryamanBMS.Models;

public sealed record SalaryAttendanceSnapshot(
    decimal PayDays, decimal PresentDays, decimal PaidLeaveDays, decimal UnpaidLeaveDays,
    decimal WeeklyOffs, decimal Holidays, decimal OnDutyDays, decimal AbsentDays);

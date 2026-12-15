using AryamanBMS.Business.Interfaces;
using AryamanBMS.Models;

namespace AryamanBMS.Business.Services
{
    public class AttendanceSummaryCalculator : IAttendanceSummaryCalculator
    {
        private readonly IWorkingDayService _workingDayService;

        public AttendanceSummaryCalculator(IWorkingDayService workingDayService)
        {
            _workingDayService = workingDayService;
        }

        public async Task<List<AttendanceSummaryResult>> CalculateAsync(
            AttendanceSummaryCalculationInput input
        )
        {
            int totalDays = DateTime.DaysInMonth(input.Year, input.Month);

            var startDate = new DateTime(input.Year, input.Month, 1);

            var endDate = new DateTime(input.Year, input.Month, totalDays);

            var summaries = new List<AttendanceSummaryResult>();

            var employees = input
                .Employees.Where(e =>
                    e.JoiningDate.Date <= endDate
                    && (
                        e.IsActive
                        || (e.LastWorkingDate.HasValue && e.LastWorkingDate.Value.Date >= startDate)
                    )
                )
                .OrderBy(e => e.EmployeeCode);

            foreach (var employee in employees)
            {
                DateTime eligibleStart =
                    employee.JoiningDate.Date > startDate ? employee.JoiningDate.Date : startDate;

                DateTime eligibleEnd =
                    employee.LastWorkingDate.HasValue
                    && employee.LastWorkingDate.Value.Date < endDate
                        ? employee.LastWorkingDate.Value.Date
                        : endDate;

                if (eligibleStart > eligibleEnd)
                {
                    continue;
                }

                decimal eligibleDays = (eligibleEnd - eligibleStart).Days + 1;

                var employeeAttendance = employee
                    .Attendances.Where(a =>
                        a.AttendanceDate.Date >= eligibleStart
                        && a.AttendanceDate.Date <= eligibleEnd
                    )
                    .GroupBy(a => a.AttendanceDate.Date)
                    .ToDictionary(
                        g => g.Key,
                        g => g.OrderByDescending(a => a.AttendanceRecordId).First()
                    );

                var days = new List<AttendanceSummaryDayResult>();

                for (var date = eligibleStart.Date; date <= eligibleEnd.Date; date = date.AddDays(1))
                {
                    var workingDayStatus = await _workingDayService.GetDayStatusAsync(date);
                    employeeAttendance.TryGetValue(date, out var attendance);

                    days.Add(ClassifyDay(date, workingDayStatus, attendance, employee.ApprovedLeaves));
                }

                decimal presentCount = days.Sum(day => day.Present);
                decimal markedAbsentCount = days.Sum(day => day.Absent);
                decimal paidLeaveCount = days.Sum(day => day.PaidLeave);
                decimal unpaidLeaveCount = days.Sum(day => day.UnpaidLeave);
                decimal leaveCount = paidLeaveCount + unpaidLeaveCount;
                decimal holidayCount = days.Sum(day => day.Holiday);
                decimal weekOffCount = days.Sum(day => day.WeekOff);
                decimal onDutyCount = days.Sum(day => day.OnDuty);
                decimal missingDays = days.Sum(day => day.Missing);

                decimal absentCount = markedAbsentCount;
                decimal totalUnpaidDays = unpaidLeaveCount + markedAbsentCount + missingDays;

                decimal payDays =
                    presentCount + onDutyCount + holidayCount + weekOffCount + paidLeaveCount;

                decimal workingDays = eligibleDays - holidayCount - weekOffCount;

                // Attendance % based on elapsed working days up to today
                DateTime effectiveEnd =
                    eligibleEnd.Date <= DateTime.Today ? eligibleEnd.Date : DateTime.Today;
                decimal elapsedWorkingDays = 0m;
                if (eligibleStart.Date <= effectiveEnd)
                {
                    for (var d = eligibleStart.Date; d <= effectiveEnd; d = d.AddDays(1))
                    {
                        var s = await _workingDayService.GetDayStatusAsync(d);
                        if (s == "Working")
                        {
                            elapsedWorkingDays++;
                        }
                    }
                }

                decimal attendancePercentage =
                    elapsedWorkingDays == 0
                        ? 0
                        : Math.Round(((presentCount + onDutyCount) / elapsedWorkingDays) * 100, 2);
                if (attendancePercentage > 100m)
                {
                    attendancePercentage = 100m;
                }

                summaries.Add(
                    new AttendanceSummaryResult
                    {
                        EmployeeId = employee.EmployeeId,
                        EmployeeCode = employee.EmployeeCode,
                        EmployeeName = employee.EmployeeName,
                        Month = input.Month,
                        Year = input.Year,
                        PresentCount = presentCount,
                        AbsentCount = absentCount,
                        MarkedAbsentCount = markedAbsentCount,
                        MissingDays = missingDays,
                        TotalUnpaidDays = totalUnpaidDays,
                        LeaveCount = leaveCount,
                        PaidLeaveCount = paidLeaveCount,
                        UnpaidLeaveCount = unpaidLeaveCount,
                        HolidayCount = holidayCount,
                        WeekOffCount = weekOffCount,
                        OnDutyCount = onDutyCount,
                        TotalDays = eligibleDays,
                        PayDays = payDays,
                        Days = days,
                        AttendancePercentage = attendancePercentage,
                    }
                );
            }

            return summaries;
        }

        private static AttendanceSummaryDayResult ClassifyDay(
            DateTime date,
            string workingDayStatus,
            AttendanceSummaryAttendanceInput? attendance,
            IEnumerable<AttendanceSummaryLeaveInput> approvedLeaves)
        {
            var status = attendance?.Status;
            decimal attendanceValue = NormalizeDayValue(attendance?.AttendanceValue ?? 1m);

            if (IsStatus(status, "H", "Holiday") || workingDayStatus == "Holiday")
            {
                return new AttendanceSummaryDayResult { Date = date, Holiday = 1m };
            }

            if (IsStatus(status, "WO", "Week Off", "WeekOff", "Weekly Off")
                || workingDayStatus == "WeeklyOff")
            {
                return new AttendanceSummaryDayResult { Date = date, WeekOff = 1m };
            }

            var leaveForDate = approvedLeaves
                .Where(leave => leave.FromDate.Date <= date && leave.ToDate.Date >= date)
                .Select(leave =>
                {
                    var (dayValue, paidDays) = GetApprovedLeaveForDate(leave, date);

                    return (
                        DayValue: dayValue,
                        PaidDays: paidDays,
                        LeaveCode: leave.LeaveCode?.Trim().ToUpperInvariant()
                    );
                })
                .ToList();

            decimal approvedDayValue = Math.Min(1m, leaveForDate.Sum(leave => leave.DayValue));
            bool isOnDuty = IsStatus(status, "OD", "On Duty", "OnDuty");
            bool isPresent = IsStatus(status, "P", "Present");
            bool isAbsent = IsStatus(status, "A", "Absent");

            if (isOnDuty && (attendanceValue >= 1m || approvedDayValue >= 1m))
            {
                return new AttendanceSummaryDayResult
                {
                    Date = date,
                    OnDuty = attendanceValue,
                    Absent = 1m - attendanceValue,
                };
            }

            if (isPresent && attendanceValue >= 1m && approvedDayValue >= 1m)
            {
                return new AttendanceSummaryDayResult { Date = date, Present = 1m };
            }

            if (approvedDayValue > 0m || IsStatus(status, "L", "Leave"))
            {
                decimal leaveValue = approvedDayValue > 0m ? approvedDayValue : attendanceValue;
                decimal paidLeave = approvedDayValue > 0m
                    ? Math.Min(leaveValue, leaveForDate.Sum(leave => leave.PaidDays))
                    : 0m;
                decimal birthdayLeave = Math.Clamp(
                    leaveForDate.Where(leave => leave.LeaveCode == "BDL").Sum(leave => leave.PaidDays),
                    0m,
                    paidLeave);

                decimal compOffLeave = Math.Clamp(
                    leaveForDate.Where(leave => leave.LeaveCode == "COMP").Sum(leave => leave.PaidDays),
                    0m,
                    paidLeave - birthdayLeave);
                decimal remainder = Math.Max(0m, 1m - leaveValue);

                return new AttendanceSummaryDayResult
                {
                    Date = date,
                    PaidLeave = paidLeave,
                    BirthdayLeave = birthdayLeave,
                    CompOffLeave = compOffLeave,
                    UnpaidLeave = leaveValue - paidLeave,
                    Present = !isAbsent && !isOnDuty ? remainder : 0m,
                    OnDuty = isOnDuty ? remainder : 0m,
                    Absent = isAbsent ? remainder : 0m,
                };
            }

            if (isOnDuty)
            {
                return new AttendanceSummaryDayResult
                {
                    Date = date,
                    OnDuty = attendanceValue,
                    Absent = 1m - attendanceValue,
                };
            }

            if (isPresent || isAbsent)
            {
                return new AttendanceSummaryDayResult
                {
                    Date = date,
                    Present = isPresent ? attendanceValue : 1m - attendanceValue,
                    Absent = isAbsent ? attendanceValue : 1m - attendanceValue,
                };
            }

            return new AttendanceSummaryDayResult
            {
                Date = date,
                Missing = date <= DateTime.Today ? 1m : 0m,
            };
        }

        public static (decimal DayValue, decimal PaidDays) GetApprovedLeaveForDate(
            AttendanceSummaryLeaveInput leave,
            DateTime date
        )
        {
            if (leave.LeaveDays.Count > 0)
            {
                var days = leave.LeaveDays.Where(d =>
                    d.LeaveDate.Date == date
                    && (d.Status == "Active" || d.Status == "CancellationRequested")
                ).ToList();

                decimal dayValue = days.Sum(d => d.DayValue);
                return (dayValue, Math.Min(dayValue, days.Sum(d => d.PaidDays)));
            }

            if (leave.NumberOfDays <= 0m)
            {
                return (0m, 0m);
            }

            decimal legacyDayValue = leave.IsHalfDay ? 0.5m : 1m;
            decimal paidRatio = Math.Clamp(leave.PaidDays / leave.NumberOfDays, 0m, 1m);
            return (legacyDayValue, Math.Round(legacyDayValue * paidRatio, 2));
        }

        private static decimal NormalizeDayValue(decimal value)
        {
            return value == 0.5m ? 0.5m : 1m;
        }

        private static bool IsStatus(string? status, params string[] validStatuses)
        {
            if (string.IsNullOrWhiteSpace(status))
            {
                return false;
            }

            return validStatuses.Any(x =>
                string.Equals(status.Trim(), x, StringComparison.OrdinalIgnoreCase)
            );
        }
    }
}

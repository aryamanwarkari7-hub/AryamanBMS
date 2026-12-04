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

                decimal presentCount = 0;
                decimal markedAbsentCount = 0;
                decimal leaveCount = 0;
                decimal paidLeaveCount = 0;
                decimal unpaidLeaveCount = 0;
                decimal holidayCount = 0;
                decimal weekOffCount = 0;
                decimal onDutyCount = 0;
                decimal missingDays = 0;

                for (
                    var date = eligibleStart.Date;
                    date <= eligibleEnd.Date;
                    date = date.AddDays(1)
                )
                {
                    var workingDayStatus = await _workingDayService.GetDayStatusAsync(date);

                    employeeAttendance.TryGetValue(date, out var attendance);

                    decimal attendanceValue = NormalizeDayValue(attendance?.AttendanceValue ?? 1m);

                    // 1. Holiday checked first (calendar & status priority)
                    if (
                        IsStatus(attendance?.Status, "H", "Holiday")
                        || workingDayStatus == "Holiday"
                    )
                    {
                        holidayCount += 1m;
                        continue;
                    }

                    // 2. Weekly Off checked before absences (Sundays, alternate Saturdays)
                    if (
                        IsStatus(attendance?.Status, "WO", "Week Off", "WeekOff", "Weekly Off")
                        || workingDayStatus == "WeeklyOff"
                    )
                    {
                        weekOffCount += 1m;
                        continue;
                    }

                    // 3. On Duty
                    if (IsStatus(attendance?.Status, "OD", "On Duty", "OnDuty"))
                    {
                        onDutyCount += attendanceValue;
                        continue;
                    }

                    // 3b. Full-day Present in Attendance overrides overlapping Leave
                    if (IsStatus(attendance?.Status, "P", "Present") && attendanceValue >= 1m)
                    {
                        presentCount += 1m;
                        continue;
                    }

                    // 4. Approved Leaves & Leave Status
                    var dateApprovedLeaves = employee
                        .ApprovedLeaves.Where(l => l.FromDate.Date <= date && l.ToDate.Date >= date)
                        .ToList();

                    bool hasApprovedLeave =
                        dateApprovedLeaves.Any() || IsStatus(attendance?.Status, "L", "Leave");

                    if (hasApprovedLeave)
                    {
                        decimal leaveDayValue = dateApprovedLeaves.Any()
                            ? Math.Min(1m, dateApprovedLeaves.Sum(l => GetLeaveDayValue(l, date)))
                            : attendanceValue;

                        leaveCount += leaveDayValue;

                        if (dateApprovedLeaves.Any())
                        {
                            decimal paidLeaveValue = dateApprovedLeaves.Sum(l =>
                            {
                                decimal dateLeaveValue = GetLeaveDayValue(l, date);

                                var matchedDays = l
                                    .LeaveDays.Where(d => d.LeaveDate.Date == date)
                                    .ToList();

                                if (matchedDays.Any())
                                {
                                    return Math.Min(
                                        dateLeaveValue,
                                        matchedDays.Sum(d => d.PaidDays)
                                    );
                                }

                                if (l.PaidDays <= 0)
                                {
                                    return 0m;
                                }

                                decimal paidRatio =
                                    l.NumberOfDays <= 0 ? 0m : l.PaidDays / l.NumberOfDays;

                                return Math.Min(
                                    dateLeaveValue,
                                    Math.Round(dateLeaveValue * paidRatio, 2)
                                );
                            });

                            paidLeaveValue = Math.Min(paidLeaveValue, leaveDayValue);

                            paidLeaveCount += paidLeaveValue;
                            unpaidLeaveCount += leaveDayValue - paidLeaveValue;
                        }
                        else
                        {
                            unpaidLeaveCount += leaveDayValue;
                        }

                        // HALF-DAY LEAVE FIX:
                        // If leave is 0.5, credit the remaining 0.5 to Present (unless marked explicitly absent)
                        if (leaveDayValue < 1m)
                        {
                            decimal remainingHalf = 1m - leaveDayValue;
                            if (IsStatus(attendance?.Status, "A", "Absent"))
                            {
                                markedAbsentCount += remainingHalf;
                            }
                            else
                            {
                                presentCount += remainingHalf;
                            }
                        }

                        continue;
                    }

                    // 5. Present
                    if (IsStatus(attendance?.Status, "P", "Present"))
                    {
                        presentCount += attendanceValue;
                        if (attendanceValue < 1m)
                        {
                            // Half-day present without approved leave: other half is absent
                            markedAbsentCount += (1m - attendanceValue);
                        }
                        continue;
                    }

                    // 6. Marked Absent
                    if (IsStatus(attendance?.Status, "A", "Absent"))
                    {
                        markedAbsentCount += attendanceValue;

                        if (attendanceValue < 1m)
                        {
                            presentCount += 1m - attendanceValue;
                        }

                        continue;
                    }

                    // 7. Missing Days: Only count past and today's dates as missing (NOT future dates!)
                    if (date <= DateTime.Today)
                    {
                        missingDays += 1m;
                    }
                }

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
                        AttendancePercentage = attendancePercentage,
                    }
                );
            }

            return summaries;
        }

        private static decimal GetLeaveDayValue(
            AttendanceSummaryLeaveInput leaveApplication,
            DateTime date
        )
        {
            if (leaveApplication.IsHalfDay && leaveApplication.FromDate.Date == date.Date)
            {
                return 0.5m;
            }

            return 1m;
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

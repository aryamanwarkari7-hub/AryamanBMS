using AryamanBMS.Models;

namespace AryamanBMS.Business.Services
{
    public static class LeaveUsageCalculator
    {
        public static (decimal Days, decimal PaidDays, decimal UnpaidDays) GetUsage(
            LeaveApplicationModel leave,
            DateTime fromDate,
            DateTime toDate
        )
        {
            var start = fromDate.Date;
            var end = toDate.Date;

            if (leave.LeaveDays.Count == 0)
            {
                return leave.FromDate.Date >= start && leave.FromDate.Date <= end
                    ? (leave.NumberOfDays, leave.PaidDays, leave.UnpaidDays)
                    : (0m, 0m, 0m);
            }

            var days = leave.LeaveDays.Where(d =>
                d.LeaveDate.Date >= start
                && d.LeaveDate.Date <= end
                && (d.Status == "Active" || d.Status == "CancellationRequested")
            ).ToList();

            return (
                days.Sum(d => d.DayValue),
                days.Sum(d => d.PaidDays),
                days.Sum(d => d.UnpaidDays)
            );
        }
    }
}
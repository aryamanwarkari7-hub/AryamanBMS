using AryamanBMS.Business.Interfaces;
using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Business.Services
{
    public class LeaveAttendanceSalarySyncService : ILeaveAttendanceSalarySyncService
    {
        private readonly IEmployeeRepository _employeeRepository;
        private readonly ILeaveApplicationRepository _leaveApplicationRepository;
        private readonly IAttendanceRepository _attendanceRepository;
        private readonly ISalaryRecordRepository _salaryRecordRepository;
        private readonly ILeaveBalanceRepository _leaveBalanceRepository;
        private readonly ILeaveApplicationDayRepository _leaveApplicationDayRepository;
        private readonly IWorkingDayService _workingDayService;
        private readonly IAttendanceSummaryCalculator _attendanceSummaryCalculator;

        private const decimal AnnualPaidLeaveEntitlement = 18m;
        private const decimal MonthlyPaidLeaveAccrual = 1.5m;
        private const int FinancialYearStartMonth = 4;
        private const int FinancialYearStartDay = 1;

        public LeaveAttendanceSalarySyncService(
            IEmployeeRepository employeeRepository,
            ILeaveApplicationRepository leaveApplicationRepository,
            IAttendanceRepository attendanceRepository,
            ISalaryRecordRepository salaryRecordRepository,
            ILeaveBalanceRepository leaveBalanceRepository,
            ILeaveApplicationDayRepository leaveApplicationDayRepository,
            IWorkingDayService workingDayService,
            IAttendanceSummaryCalculator attendanceSummaryCalculator
        )
        {
            _employeeRepository = employeeRepository;
            _leaveApplicationRepository = leaveApplicationRepository;
            _attendanceRepository = attendanceRepository;
            _salaryRecordRepository = salaryRecordRepository;
            _leaveBalanceRepository = leaveBalanceRepository;
            _leaveApplicationDayRepository = leaveApplicationDayRepository;
            _workingDayService = workingDayService;
            _attendanceSummaryCalculator = attendanceSummaryCalculator;
        }

        public async Task<LeaveSyncResult> SyncAllAsync(int financialYear)
        {
            var result = new LeaveSyncResult();

            var employees = await _employeeRepository
                .Employees.Where(e => e.IsActive && e.IsEligibleForPaidLeave)
                .OrderBy(e => e.EmployeeCode)
                .ToListAsync();

            foreach (var employee in employees)
            {
                var empResult = await SyncEmployeeAsync(employee.Id, financialYear);
                result.EmployeesProcessed++;
                result.LeavesRecalculated += empResult.LeavesRecalculated;
                result.AttendanceRecordsSynced += empResult.AttendanceRecordsSynced;
            }

            // Sync existing salary records for all months in this financial year
            int salaryCount = await SyncSalaryRecordsForFinancialYearAsync(financialYear);
            result.SalaryRecordsSynced = salaryCount;

            result.Success = true;
            result.Message =
                $"Successfully synchronized {result.EmployeesProcessed} employee(s): "
                + $"{result.LeavesRecalculated} leave(s) re-allocated, "
                + $"{result.AttendanceRecordsSynced} attendance date(s) verified, "
                + $"{result.SalaryRecordsSynced} salary record(s) updated.";

            return result;
        }

        public async Task<LeaveSyncResult> SyncEmployeeAsync(int employeeId, int financialYear)
        {
            var result = new LeaveSyncResult();
            var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(e =>
                e.Id == employeeId
            );

            if (employee == null || !employee.IsEligibleForPaidLeave)
            {
                result.Success = false;
                result.Message = "Employee not found or not eligible for paid leave.";
                return result;
            }

            DateTime fyStart = new DateTime(
                financialYear,
                FinancialYearStartMonth,
                FinancialYearStartDay
            );
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            // 1. Calculate Available Pool (Carry Forward + Prorated Entitlement)
            decimal carryForward = await GetPaidLeaveCarryForwardDaysAsync(
                employeeId,
                financialYear
            );
            decimal proratedEntitlement = GetProratedPaidLeaveEntitlement(
                employee.JoiningDate,
                fyStart
            );
            decimal availablePool = carryForward + proratedEntitlement;

            // 2. Fetch and Re-evaluate Approved Regular Leaves Chronologically
            var approvedLeaves = await _leaveApplicationRepository
                .LeaveApplications.Include(l => l.LeaveType)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date >= fyStart.Date
                    && l.FromDate.Date <= fyEnd.Date
                    && (
                        l.LeaveType == null
                        || l.LeaveType.LeaveCode == null
                        || (l.LeaveType.LeaveCode != "COMP" && l.LeaveType.LeaveCode != "BDL")
                    )
                )
                .OrderBy(l => l.FromDate)
                .ToListAsync();

            foreach (var leave in approvedLeaves)
            {
                // Lock half-day to 0.5; otherwise calculate actual working dates excluding off-days/holidays
                decimal requested;
                if (leave.IsHalfDay)
                {
                    requested = 0.5m;
                }
                else
                {
                    var workingDates = await GetLeaveWorkingDatesAsync(leave);
                    requested =
                        workingDates.Count > 0 ? (decimal)workingDates.Count : leave.NumberOfDays;
                }
                leave.NumberOfDays = requested;

                decimal paid = Math.Min(requested, Math.Max(0, availablePool));
                decimal unpaid = Math.Max(0, requested - paid);

                leave.PaidDays = paid;
                leave.UnpaidDays = unpaid;
                availablePool -= paid;

                await _leaveApplicationRepository.UpdateAsync(leave);
                await RebuildLeaveApplicationDaysAsync(leave);

                int syncedDates = await SyncLeaveAttendanceRecordsAsync(leave);
                result.AttendanceRecordsSynced += syncedDates;
                result.LeavesRecalculated++;
            }

            // 3. Process Birthday Leaves (1 dedicated day)
            var birthdayLeaves = await _leaveApplicationRepository
                .LeaveApplications.Include(l => l.LeaveType)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date >= fyStart.Date
                    && l.FromDate.Date <= fyEnd.Date
                    && l.LeaveType != null
                    && l.LeaveType.LeaveCode == "BDL"
                )
                .ToListAsync();

            foreach (var bdl in birthdayLeaves)
            {
                bdl.NumberOfDays = 1.0m;
                bdl.PaidDays = 1.0m;
                bdl.UnpaidDays = 0m;

                await _leaveApplicationRepository.UpdateAsync(bdl);
                await RebuildLeaveApplicationDaysAsync(bdl);

                int syncedDates = await SyncLeaveAttendanceRecordsAsync(bdl);
                result.AttendanceRecordsSynced += syncedDates;
                result.LeavesRecalculated++;
            }

            // 4. Process Comp Off Leaves
            var compOffLeaves = await _leaveApplicationRepository
                .LeaveApplications.Include(l => l.LeaveType)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date >= fyStart.Date
                    && l.FromDate.Date <= fyEnd.Date
                    && l.LeaveType != null
                    && l.LeaveType.LeaveCode == "COMP"
                )
                .ToListAsync();

            foreach (var comp in compOffLeaves)
            {
                int syncedDates = await SyncLeaveAttendanceRecordsAsync(comp);
                result.AttendanceRecordsSynced += syncedDates;
            }

            await _leaveApplicationRepository.SaveAsync();
            await _attendanceRepository.SaveAsync();

            result.Success = true;
            result.EmployeesProcessed = 1;
            return result;
        }

        private async Task<int> SyncLeaveAttendanceRecordsAsync(LeaveApplicationModel leave)
        {
            var workingDates = await GetLeaveWorkingDatesAsync(leave);
            int synced = 0;

            foreach (var date in workingDates)
            {
                decimal leaveDayValue = leave.IsHalfDay ? 0.5m : 1.0m;
                var existing = await _attendanceRepository.Attendances.FirstOrDefaultAsync(a =>
                    a.EmployeeId == leave.EmployeeId && a.AttendanceDate.Date == date.Date
                );

                if (existing == null)
                {
                    var attendance = new AttendanceModel
                    {
                        EmployeeId = leave.EmployeeId,
                        AttendanceDate = date.Date,
                        Status = "L",
                        AttendanceValue = leaveDayValue,
                        Remarks =
                            $"Leave: {leave.ApplicationNumber} ({leave.LeaveType?.LeaveName ?? "Leave"})",
                        CreatedOn = DateTime.Now
                    };
                    await _attendanceRepository.AddAsync(attendance);
                    synced++;
                }
                else
                {
                    existing.Status = "L";
                    existing.AttendanceValue = leaveDayValue;
                    existing.Remarks =
                        $"Leave: {leave.ApplicationNumber} ({leave.LeaveType?.LeaveName ?? "Leave"})";
                    
                    await _attendanceRepository.UpdateAsync(existing);
                    synced++;
                }
            }

            return synced;
        }

        private async Task RebuildLeaveApplicationDaysAsync(LeaveApplicationModel leave)
        {
            var existingDays = await _leaveApplicationDayRepository
                .LeaveApplicationDays.Where(x => x.LeaveApplicationId == leave.Id)
                .ToListAsync();

            if (existingDays.Any())
            {
                await _leaveApplicationDayRepository.DeleteRangeAsync(existingDays);
            }

            var workingDates = await GetLeaveWorkingDatesAsync(leave);
            decimal remainingPaidDays = leave.PaidDays;
            var leaveDays = new List<LeaveApplicationDayModel>();

            foreach (var date in workingDates)
            {
                decimal dayValue = leave.IsHalfDay ? 0.5m : 1.0m;
                decimal paidDays = Math.Min(dayValue, remainingPaidDays);
                decimal unpaidDays = dayValue - paidDays;

                leaveDays.Add(
                    new LeaveApplicationDayModel
                    {
                        LeaveApplicationId = leave.Id,
                        LeaveDate = date,
                        DayValue = dayValue,
                        PaidDays = paidDays,
                        UnpaidDays = unpaidDays,
                        Status = "Active"
                    }
                );

                remainingPaidDays = Math.Max(0, remainingPaidDays - paidDays);
            }

            if (leaveDays.Any())
            {
                await _leaveApplicationDayRepository.AddRangeAsync(leaveDays);
                await _leaveApplicationDayRepository.SaveAsync();
            }
        }

        private async Task<int> SyncSalaryRecordsForFinancialYearAsync(int financialYear)
        {
            var fyMonths = new List<(int Month, int Year)>();
            for (int m = 4; m <= 12; m++)
                fyMonths.Add((m, financialYear));
            for (int m = 1; m <= 3; m++)
                fyMonths.Add((m, financialYear + 1));

            int totalSynced = 0;

            foreach (var (month, year) in fyMonths)
            {
                var existingSalaries = await _salaryRecordRepository
                    .SalaryRecords.Where(s => s.Month == month && s.Year == year)
                    .ToListAsync();

                if (!existingSalaries.Any())
                    continue;

                int totalDays = DateTime.DaysInMonth(year, month);
                var startDate = new DateTime(year, month, 1);
                var endDate = new DateTime(year, month, totalDays);

                var employees = await _employeeRepository
                    .Employees.Where(e =>
                        e.JoiningDate.Date <= endDate
                        && (
                            e.IsActive
                            || (
                                e.LastWorkingDate.HasValue
                                && e.LastWorkingDate.Value.Date >= startDate
                            )
                        )
                    )
                    .ToListAsync();

                var attendances = await _attendanceRepository
                    .Attendances.Where(a =>
                        a.AttendanceDate >= startDate && a.AttendanceDate <= endDate
                    )
                    .ToListAsync();

                var approvedLeaves = await _leaveApplicationRepository
                    .LeaveApplications.Where(l =>
                        l.Status == "Approved" && l.FromDate <= endDate && l.ToDate >= startDate
                    )
                    .ToListAsync();

                var calcInput = new AttendanceSummaryCalculationInput
                {
                    Month = month,
                    Year = year,
                    Employees = employees
                        .Select(emp => new AttendanceSummaryEmployeeInput
                        {
                            EmployeeId = emp.Id,
                            EmployeeCode = emp.EmployeeCode ?? string.Empty,
                            EmployeeName = emp.FullName,
                            JoiningDate = emp.JoiningDate,
                            LastWorkingDate = emp.LastWorkingDate,
                            IsActive = emp.IsActive,
                            Attendances = attendances
                                .Where(a => a.EmployeeId == emp.Id)
                                .Select(a => new AttendanceSummaryAttendanceInput
                                {
                                    AttendanceRecordId = a.Id,
                                    AttendanceDate = a.AttendanceDate,
                                    Status = a.Status,
                                    AttendanceValue = a.AttendanceValue,
                                })
                                .ToList(),
                            ApprovedLeaves = approvedLeaves
                                .Where(l => l.EmployeeId == emp.Id)
                                .Select(l => new AttendanceSummaryLeaveInput
                                {
                                    FromDate = l.FromDate,
                                    ToDate = l.ToDate,
                                    NumberOfDays = l.NumberOfDays,
                                    PaidDays = l.PaidDays,
                                    IsHalfDay = l.IsHalfDay,
                                })
                                .ToList(),
                        })
                        .ToList(),
                };

                var summaries = await _attendanceSummaryCalculator.CalculateAsync(calcInput);

                foreach (var sal in existingSalaries)
                {
                    var summary = summaries.FirstOrDefault(s => s.EmployeeId == sal.EmployeeId);
                    if (summary != null)
                    {
                        sal.PaidLeaveDays = summary.PaidLeaveCount;
                        sal.UnpaidLeaveDays = summary.UnpaidLeaveCount;
                        sal.PresentDaysValue = summary.PresentCount;
                        sal.Holidays = summary.HolidayCount;
                        sal.PayDays = summary.PayDays;
                        sal.UpdatedOn = DateTime.Now;

                        if (sal.ActualSalary > 0)
                        {
                            sal.PerDaySalary = Math.Round(sal.ActualSalary / totalDays, 2);
                            sal.ProratedSalary = Math.Round(sal.PerDaySalary * sal.PayDays, 2);
                        }

                        await _salaryRecordRepository.UpdateAsync(sal);
                        totalSynced++;
                    }
                }
            }

            if (totalSynced > 0)
            {
                await _salaryRecordRepository.SaveAsync();
            }

            return totalSynced;
        }

        private async Task<List<DateTime>> GetLeaveWorkingDatesAsync(LeaveApplicationModel leave)
        {
            var workingDates = new List<DateTime>();
            for (var d = leave.FromDate.Date; d <= leave.ToDate.Date; d = d.AddDays(1))
            {
                var dayStatus = await _workingDayService.GetDayStatusAsync(d);
                if (dayStatus == "Working")
                {
                    workingDates.Add(d);
                }
            }

            // Fallback for half-day or single day if working day service marked it
            if (!workingDates.Any() && leave.FromDate.Date == leave.ToDate.Date)
            {
                workingDates.Add(leave.FromDate.Date);
            }

            return workingDates;
        }

        private async Task<decimal> GetPaidLeaveCarryForwardDaysAsync(
            int employeeId,
            int financialYear
        )
        {
            var balanceRecord = await _leaveBalanceRepository
                .LeaveBalances.AsNoTracking()
                .FirstOrDefaultAsync(b => b.EmployeeId == employeeId && b.LeaveYear == financialYear);

            return balanceRecord?.CarryForwardDays ?? 0m;
        }

        private static decimal GetProratedPaidLeaveEntitlement(
            DateTime joiningDate,
            DateTime fyStart
        )
        {
            if (joiningDate <= fyStart)
            {
                return AnnualPaidLeaveEntitlement;
            }

            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);
            if (joiningDate > fyEnd)
            {
                return 0m;
            }

            decimal totalMonths = 0m;
            for (int m = 0; m < 12; m++)
            {
                var monthStart = fyStart.AddMonths(m);
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);

                if (joiningDate > monthEnd)
                {
                    continue;
                }

                if (joiningDate >= monthStart && joiningDate <= monthEnd)
                {
                    totalMonths += joiningDate.Day > 15 ? 1m : MonthlyPaidLeaveAccrual;
                }
                else
                {
                    totalMonths += MonthlyPaidLeaveAccrual;
                }
            }

            return Math.Min(AnnualPaidLeaveEntitlement, totalMonths);
        }
    }
}

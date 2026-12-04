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
        private readonly ILeaveTypeRepository _leaveTypeRepository;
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
            ILeaveTypeRepository leaveTypeRepository,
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
            _leaveTypeRepository = leaveTypeRepository;
            _attendanceRepository = attendanceRepository;
            _salaryRecordRepository = salaryRecordRepository;
            _leaveBalanceRepository = leaveBalanceRepository;
            _leaveApplicationDayRepository = leaveApplicationDayRepository;
            _workingDayService = workingDayService;
            _attendanceSummaryCalculator = attendanceSummaryCalculator;
        }

        public async Task<LeaveSyncResult> RollOverCarryForwardAsync(int targetFinancialYear)
        {
            DateTime fyStart = new DateTime(
                targetFinancialYear,
                FinancialYearStartMonth,
                FinancialYearStartDay
            );
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            var employees = await _employeeRepository
                .Employees.Where(e =>
                    e.IsEligibleForPaidLeave
                    && e.JoiningDate.Date <= fyEnd.Date
                    && (
                        e.IsActive
                        || (
                            e.LastWorkingDate.HasValue
                            && e.LastWorkingDate.Value.Date >= fyStart.Date
                        )
                    )
                )
                .OrderBy(e => e.EmployeeCode)
                .ToListAsync();

            var defaultLeaveType = await GetDefaultPaidLeaveTypeAsync();
            int rolledOverCount = 0;

            if (defaultLeaveType != null)
            {
                foreach (var employee in employees)
                {
                    decimal carryForward = await CalculatePreviousFyUnusedPaidLeaveAsync(
                        employee,
                        targetFinancialYear
                    );
                    decimal allocation = GetProratedPaidLeaveEntitlement(
                        employee.JoiningDate,
                        fyStart
                    );
                    decimal used = await GetPaidLeaveUsedInFyAsync(employee.Id, fyStart, fyEnd);

                    await UpsertLeaveBalanceAsync(
                        employee.Id,
                        defaultLeaveType.Id,
                        targetFinancialYear,
                        carryForward,
                        allocation,
                        used
                    );
                    rolledOverCount++;
                }

                await _leaveBalanceRepository.SaveAsync();
            }

            var syncResult = await SyncAllAsync(targetFinancialYear);
            syncResult.Message =
                $"Rolled over carry-forward for {rolledOverCount} employee(s) into FY {targetFinancialYear}-{(targetFinancialYear + 1) % 100}. "
                + syncResult.Message;

            return syncResult;
        }

        public async Task<LeaveSyncResult> SyncAllAsync(int financialYear)
        {
            var result = new LeaveSyncResult();
            DateTime fyStart = new DateTime(
                financialYear,
                FinancialYearStartMonth,
                FinancialYearStartDay
            );
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            var employees = await _employeeRepository
                .Employees.Where(e =>
                    e.JoiningDate.Date <= fyEnd.Date
                    && (
                        e.IsActive
                        || (
                            e.LastWorkingDate.HasValue
                            && e.LastWorkingDate.Value.Date >= fyStart.Date
                        )
                    )
                )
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

            if (employee == null)
            {
                result.Success = false;
                result.Message = "Employee not found.";
                return result;
            }

            DateTime fyStart = new DateTime(
                financialYear,
                FinancialYearStartMonth,
                FinancialYearStartDay
            );
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            // 1. Calculate Available Pool (0 if not eligible for paid leave)
            decimal availablePool = 0m;
            decimal carryForwardForBalance = 0m;
            decimal proratedForBalance = 0m;
            bool hasExistingBalanceRow = false;

            if (employee.IsEligibleForPaidLeave)
            {
                var existingBalance = await _leaveBalanceRepository
                    .LeaveBalances.AsNoTracking()
                    .FirstOrDefaultAsync(b =>
                        b.EmployeeId == employeeId && b.LeaveYear == financialYear
                    );

                hasExistingBalanceRow = existingBalance != null;
                carryForwardForBalance =
                    existingBalance != null
                        ? existingBalance.CarryForwardDays
                        : await CalculatePreviousFyUnusedPaidLeaveAsync(employee, financialYear);

                proratedForBalance = GetProratedPaidLeaveEntitlement(employee.JoiningDate, fyStart);
                decimal accruedToDate = GetAccruedPaidLeaveToDate(
                    employee.JoiningDate,
                    fyStart,
                    DateTime.Today
                );
                availablePool = carryForwardForBalance + accruedToDate;
            }

            // 1a. Remove orphaned synced Leave attendance rows whose LeaveApplication was rejected/cancelled
            await CleanupOrphanedLeaveAttendanceAsync(employeeId, fyStart, fyEnd);

            // 1b. Auto-create Approved Leave Applications for manual Attendance (Status = "L") rows without one
            await EnsureLeaveApplicationsForManualAttendanceAsync(employeeId, fyStart, fyEnd);

            // 2. Fetch and Re-evaluate Approved Regular Leaves Chronologically (including cross-FY overlaps)
            var approvedLeaves = await _leaveApplicationRepository
                .LeaveApplications.Include(l => l.LeaveType)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date <= fyEnd.Date
                    && l.ToDate.Date >= fyStart.Date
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
                bool crossesFy =
                    leave.FromDate.Date < fyStart.Date || leave.ToDate.Date > fyEnd.Date;

                if (!crossesFy)
                {
                    // Lock half-day to 0.5 when the working date is still a leave day; 0 if overridden as Present/OD
                    var workingDates = await GetLeaveWorkingDatesAsync(leave);
                    decimal requested = leave.IsHalfDay
                        ? (workingDates.Any() ? 0.5m : 0m)
                        : (decimal)workingDates.Count;
                    leave.NumberOfDays = requested;

                    decimal paid = Math.Min(requested, Math.Max(0, availablePool));
                    decimal unpaid = Math.Max(0, requested - paid);

                    leave.PaidDays = paid;
                    leave.UnpaidDays = unpaid;
                    availablePool -= paid;

                    await _leaveApplicationRepository.UpdateAsync(leave);
                    await RebuildLeaveApplicationDaysAsync(leave);
                }
                else
                {
                    // Cross-FY leave: only evaluate and allocate days falling inside [fyStart, fyEnd]
                    var fyWorkingDates = await GetLeaveWorkingDatesAsync(leave, fyStart, fyEnd);
                    decimal fyRequested = leave.IsHalfDay ? 0.5m : (decimal)fyWorkingDates.Count;

                    decimal fyPaid = Math.Min(fyRequested, Math.Max(0, availablePool));
                    availablePool -= fyPaid;

                    await RebuildLeaveApplicationDaysInRangeAsync(
                        leave,
                        fyStart,
                        fyEnd,
                        fyWorkingDates,
                        fyPaid
                    );

                    var allDays = await _leaveApplicationDayRepository
                        .LeaveApplicationDays.AsNoTracking()
                        .Where(x => x.LeaveApplicationId == leave.Id)
                        .ToListAsync();

                    leave.NumberOfDays = allDays.Sum(d => d.DayValue);
                    leave.PaidDays = allDays.Sum(d => d.PaidDays);
                    leave.UnpaidDays = allDays.Sum(d => d.UnpaidDays);

                    await _leaveApplicationRepository.UpdateAsync(leave);
                }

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

            // 4. Process Comp Off Leaves (normalize PaidDays & LeaveApplicationDays)
            var compOffLeaves = await _leaveApplicationRepository
                .LeaveApplications.Include(l => l.LeaveType)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date <= fyEnd.Date
                    && l.ToDate.Date >= fyStart.Date
                    && l.LeaveType != null
                    && l.LeaveType.LeaveCode == "COMP"
                )
                .ToListAsync();

            foreach (var comp in compOffLeaves)
            {
                var workingDates = await GetLeaveWorkingDatesAsync(comp);
                decimal compDays = comp.IsHalfDay
                    ? (workingDates.Any() ? 0.5m : 0m)
                    : (decimal)workingDates.Count;

                comp.NumberOfDays = compDays;
                comp.PaidDays = compDays;
                comp.UnpaidDays = 0m;

                await _leaveApplicationRepository.UpdateAsync(comp);
                await RebuildLeaveApplicationDaysAsync(comp);

                int syncedDates = await SyncLeaveAttendanceRecordsAsync(comp);
                result.AttendanceRecordsSynced += syncedDates;
                result.LeavesRecalculated++;
            }

            await _leaveApplicationRepository.SaveAsync();
            await _attendanceRepository.SaveAsync();

            if (employee.IsEligibleForPaidLeave)
            {
                var defaultLeaveType = await GetDefaultPaidLeaveTypeAsync();
                if (defaultLeaveType != null)
                {
                    decimal usedInFy = await GetPaidLeaveUsedInFyAsync(employeeId, fyStart, fyEnd);
                    await UpsertLeaveBalanceAsync(
                        employeeId,
                        defaultLeaveType.Id,
                        financialYear,
                        carryForwardForBalance,
                        proratedForBalance,
                        usedInFy
                    );
                    await _leaveBalanceRepository.SaveAsync();
                }
            }

            result.Success = true;
            result.EmployeesProcessed = 1;
            return result;
        }

        private async Task CleanupOrphanedLeaveAttendanceAsync(
            int employeeId,
            DateTime fyStart,
            DateTime fyEnd
        )
        {
            var syncedLeaveAttendances = await _attendanceRepository
                .Attendances.Where(a =>
                    a.EmployeeId == employeeId
                    && a.AttendanceDate.Date >= fyStart.Date
                    && a.AttendanceDate.Date <= fyEnd.Date
                    && (a.Status == "L" || a.Status == "Leave")
                    && a.Remarks != null
                    && a.Remarks.StartsWith("Leave: ")
                )
                .ToListAsync();

            if (!syncedLeaveAttendances.Any())
            {
                return;
            }

            var approvedLeaves = await _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date <= fyEnd.Date
                    && l.ToDate.Date >= fyStart.Date
                )
                .Select(l => new { l.FromDate, l.ToDate })
                .ToListAsync();

            bool removedAny = false;
            foreach (var att in syncedLeaveAttendances)
            {
                var attDate = att.AttendanceDate.Date;
                bool isStillApproved = approvedLeaves.Any(l =>
                    l.FromDate.Date <= attDate && l.ToDate.Date >= attDate
                );

                if (!isStillApproved)
                {
                    await _attendanceRepository.DeleteAsync(att);
                    removedAny = true;
                }
            }

            if (removedAny)
            {
                await _attendanceRepository.SaveAsync();
            }
        }

        private async Task EnsureLeaveApplicationsForManualAttendanceAsync(
            int employeeId,
            DateTime fyStart,
            DateTime fyEnd
        )
        {
            var manualLeaveAttendances = await _attendanceRepository
                .Attendances.AsNoTracking()
                .Where(a =>
                    a.EmployeeId == employeeId
                    && a.AttendanceDate.Date >= fyStart.Date
                    && a.AttendanceDate.Date <= fyEnd.Date
                    && (a.Status == "L" || a.Status == "Leave")
                )
                .OrderBy(a => a.AttendanceDate)
                .ToListAsync();

            if (!manualLeaveAttendances.Any())
            {
                return;
            }

            var existingApproved = await _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date <= fyEnd.Date
                    && l.ToDate.Date >= fyStart.Date
                )
                .Select(l => new { l.FromDate, l.ToDate })
                .ToListAsync();

            var defaultLeaveType =
                await _leaveTypeRepository
                    .LeaveTypes.AsNoTracking()
                    .Where(t => t.IsActive && t.LeaveCode != "COMP" && t.LeaveCode != "BDL")
                    .OrderByDescending(t => t.LeaveCode == "PL")
                    .ThenBy(t => t.Id)
                    .FirstOrDefaultAsync()
                ?? await _leaveTypeRepository
                    .LeaveTypes.AsNoTracking()
                    .Where(t => t.LeaveCode != "COMP" && t.LeaveCode != "BDL")
                    .OrderBy(t => t.Id)
                    .FirstOrDefaultAsync();

            if (defaultLeaveType == null)
            {
                return;
            }

            int createdCount = 0;

            foreach (var att in manualLeaveAttendances)
            {
                var attDate = att.AttendanceDate.Date;

                bool alreadyCovered = existingApproved.Any(l =>
                    l.FromDate.Date <= attDate && l.ToDate.Date >= attDate
                );
                if (alreadyCovered)
                {
                    continue;
                }

                var dayStatus = await _workingDayService.GetDayStatusAsync(attDate);
                if (!string.Equals(dayStatus, "Working", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool isHalfDay = att.AttendanceValue > 0m && att.AttendanceValue < 1m;
                decimal days = isHalfDay ? 0.5m : 1.0m;

                string appNumber = $"SYNC-{employeeId}-{attDate:yyyyMMdd}";
                bool appNumExists = await _leaveApplicationRepository
                    .LeaveApplications.AsNoTracking()
                    .AnyAsync(l => l.ApplicationNumber == appNumber);
                if (appNumExists)
                {
                    appNumber = $"SYNC-{employeeId}-{attDate:yyyyMMdd}-{att.Id}";
                }

                var leave = new LeaveApplicationModel
                {
                    ApplicationNumber = appNumber,
                    EmployeeId = employeeId,
                    LeaveTypeId = defaultLeaveType.Id,
                    FromDate = attDate,
                    ToDate = attDate,
                    NumberOfDays = days,
                    PaidDays = 0m,
                    UnpaidDays = 0m,
                    IsHalfDay = isHalfDay,
                    Reason = string.IsNullOrWhiteSpace(att.Remarks)
                        ? "Synced from manual Attendance (L) entry"
                        : att.Remarks,
                    AppliedOn = DateTime.Now,
                    Status = "Approved",
                    ApprovedBy = "System Sync",
                    ApprovedOn = DateTime.Now,
                    ApprovalRemarks = "Auto-created from manual Attendance Leave entry",
                };

                await _leaveApplicationRepository.AddAsync(leave);
                existingApproved.Add(new { FromDate = attDate, ToDate = attDate });
                createdCount++;
            }

            if (createdCount > 0)
            {
                await _leaveApplicationRepository.SaveAsync();
            }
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
                        CreatedOn = DateTime.Now,
                    };
                    await _attendanceRepository.AddAsync(attendance);
                    synced++;
                }
                else if (
                    string.Equals(existing.Status, "L", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(existing.Status, "Leave", StringComparison.OrdinalIgnoreCase)
                )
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
            var workingDates = await GetLeaveWorkingDatesAsync(leave);
            await RebuildLeaveApplicationDaysInRangeAsync(
                leave,
                leave.FromDate.Date,
                leave.ToDate.Date,
                workingDates,
                leave.PaidDays
            );
        }

        private async Task RebuildLeaveApplicationDaysInRangeAsync(
            LeaveApplicationModel leave,
            DateTime rangeStart,
            DateTime rangeEnd,
            List<DateTime> workingDates,
            decimal paidDaysToAllocate
        )
        {
            var existingDays = await _leaveApplicationDayRepository
                .LeaveApplicationDays.Where(x =>
                    x.LeaveApplicationId == leave.Id
                    && x.LeaveDate.Date >= rangeStart.Date
                    && x.LeaveDate.Date <= rangeEnd.Date
                )
                .ToListAsync();

            if (existingDays.Any())
            {
                await _leaveApplicationDayRepository.DeleteRangeAsync(existingDays);
            }

            decimal remainingPaidDays = paidDaysToAllocate;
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
                        Status = "Active",
                    }
                );

                remainingPaidDays = Math.Max(0, remainingPaidDays - paidDays);
            }

            if (leaveDays.Any())
            {
                await _leaveApplicationDayRepository.AddRangeAsync(leaveDays);
                await _leaveApplicationDayRepository.SaveAsync();
            }
            else if (existingDays.Any())
            {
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
                    .LeaveApplications.Include(l => l.LeaveDays)
                    .Where(l =>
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
                                    LeaveDays = l
                                        .LeaveDays.Select(d => new AttendanceSummaryLeaveDayInput
                                        {
                                            LeaveDate = d.LeaveDate,
                                            DayValue = d.DayValue,
                                            PaidDays = d.PaidDays,
                                        })
                                        .ToList(),
                                })
                                .ToList(),
                        })
                        .ToList(),
                };

                var summaries = await _attendanceSummaryCalculator.CalculateAsync(calcInput);

                foreach (var sal in existingSalaries)
                {
                    if (
                        string.Equals(
                            sal.PayrollStatus,
                            "Finalized",
                            StringComparison.OrdinalIgnoreCase
                        )
                        || string.Equals(
                            sal.PaymentStatus,
                            "Paid",
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        continue;
                    }

                    var summary = summaries.FirstOrDefault(s => s.EmployeeId == sal.EmployeeId);
                    if (summary != null)
                    {
                        decimal previousPayDays = sal.PayDays;
                        bool payDaysChanged = previousPayDays != summary.PayDays;

                        sal.PaidLeaveDays = summary.PaidLeaveCount;
                        sal.UnpaidLeaveDays = summary.TotalUnpaidDays;
                        sal.PresentDaysValue = summary.PresentCount;
                        sal.Holidays = summary.HolidayCount;
                        sal.PayDays = summary.PayDays;
                        sal.UpdatedOn = DateTime.Now;

                        if (payDaysChanged && previousPayDays > 0m)
                        {
                            decimal ratio = sal.PayDays / previousPayDays;
                            sal.BasicSalary = Math.Round(sal.BasicSalary * ratio, 2);
                            sal.HRA = Math.Round(sal.HRA * ratio, 2);
                            sal.DA = Math.Round(sal.DA * ratio, 2);
                            sal.Conveyance = Math.Round(sal.Conveyance * ratio, 2);
                            sal.MedicalAllowance = Math.Round(sal.MedicalAllowance * ratio, 2);
                            sal.EducationAllowance = Math.Round(sal.EducationAllowance * ratio, 2);
                            sal.SpecialAllowance = Math.Round(sal.SpecialAllowance * ratio, 2);
                            sal.OtherAllowances = Math.Round(sal.OtherAllowances * ratio, 2);
                            sal.GrossSalary = Math.Round(sal.GrossSalary * ratio, 2);
                            sal.TotalEarnings = sal.GrossSalary;
                            sal.GrossMinusConveyance = Math.Max(
                                0m,
                                Math.Round(sal.GrossSalary - sal.Conveyance, 2)
                            );
                        }

                        if (sal.ActualSalary > 0)
                        {
                            decimal divisor =
                                sal.PayrollDivisor > 0 ? sal.PayrollDivisor : totalDays;
                            sal.PerDaySalary = Math.Round(sal.ActualSalary / divisor, 2);
                            sal.ProratedSalary = Math.Round(sal.PerDaySalary * sal.PayDays, 2);
                        }
                        else if (sal.GrossSalary > 0 && sal.PayDays > 0)
                        {
                            sal.PerDaySalary = Math.Round(sal.GrossSalary / sal.PayDays, 2);
                            sal.ProratedSalary = sal.GrossSalary;
                        }

                        if (sal.ActualSalary > 0 || (payDaysChanged && sal.GrossSalary > 0))
                        {
                            sal.TotalDeductions =
                                sal.PfDeduction
                                + sal.EsicDeduction
                                + sal.ProfessionalTax
                                + sal.Advance
                                + sal.TdsDeduction
                                + sal.OtherDeductions;
                            decimal earningsBasis =
                                sal.ProratedSalary > 0 ? sal.ProratedSalary : sal.GrossSalary;
                            sal.NetSalary = Math.Max(
                                0m,
                                Math.Round(earningsBasis - sal.TotalDeductions, 2)
                            );
                        }

                        if (payDaysChanged)
                        {
                            string note =
                                $"PayDays synced ({previousPayDays:0.##} -> {sal.PayDays:0.##}); verify PF/ESIC/PT deductions.";
                            if (string.IsNullOrWhiteSpace(sal.Remark))
                            {
                                sal.Remark = note;
                            }
                            else if (
                                !sal.Remark.Contains(
                                    "PayDays synced",
                                    StringComparison.OrdinalIgnoreCase
                                )
                            )
                            {
                                sal.Remark = $"{sal.Remark.Trim()} | {note}";
                            }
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

        private async Task<List<DateTime>> GetLeaveWorkingDatesAsync(
            LeaveApplicationModel leave,
            DateTime? rangeStart = null,
            DateTime? rangeEnd = null
        )
        {
            var start =
                rangeStart.HasValue && rangeStart.Value.Date > leave.FromDate.Date
                    ? rangeStart.Value.Date
                    : leave.FromDate.Date;
            var end =
                rangeEnd.HasValue && rangeEnd.Value.Date < leave.ToDate.Date
                    ? rangeEnd.Value.Date
                    : leave.ToDate.Date;

            if (start > end)
            {
                return new List<DateTime>();
            }

            var overriddenDates = await _attendanceRepository
                .Attendances.AsNoTracking()
                .Where(a =>
                    a.EmployeeId == leave.EmployeeId
                    && a.AttendanceDate.Date >= start
                    && a.AttendanceDate.Date <= end
                    && (
                        a.Status == "OD"
                        || a.Status == "On Duty"
                        || a.Status == "OnDuty"
                        || ((a.Status == "P" || a.Status == "Present") && a.AttendanceValue >= 1m)
                    )
                )
                .Select(a => a.AttendanceDate.Date)
                .ToListAsync();

            var overriddenSet = new HashSet<DateTime>(overriddenDates);

            var workingDates = new List<DateTime>();
            for (var d = start; d <= end; d = d.AddDays(1))
            {
                if (overriddenSet.Contains(d))
                {
                    continue;
                }

                var dayStatus = await _workingDayService.GetDayStatusAsync(d);
                if (dayStatus == "Working")
                {
                    workingDates.Add(d);
                }
            }

            // Fallback for half-day or single day if working day service marked it (unless overridden as P/OD)
            if (
                !workingDates.Any()
                && leave.FromDate.Date == leave.ToDate.Date
                && start <= end
                && !overriddenSet.Contains(leave.FromDate.Date)
            )
            {
                workingDates.Add(leave.FromDate.Date);
            }

            return workingDates;
        }

        private async Task<LeaveTypeModel?> GetDefaultPaidLeaveTypeAsync()
        {
            return await _leaveTypeRepository
                    .LeaveTypes.AsNoTracking()
                    .Where(t =>
                        t.IsActive && t.IsPaidLeave && t.LeaveCode != "COMP" && t.LeaveCode != "BDL"
                    )
                    .OrderByDescending(t => t.LeaveCode == "PL")
                    .ThenBy(t => t.Id)
                    .FirstOrDefaultAsync()
                ?? await _leaveTypeRepository
                    .LeaveTypes.AsNoTracking()
                    .Where(t => t.IsActive && t.LeaveCode != "COMP" && t.LeaveCode != "BDL")
                    .OrderBy(t => t.Id)
                    .FirstOrDefaultAsync();
        }

        private async Task<decimal> GetPaidLeaveUsedInFyAsync(
            int employeeId,
            DateTime fyStart,
            DateTime fyEnd
        )
        {
            var regularApprovedLeaves = await _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Include(l => l.LeaveType)
                .Include(l => l.LeaveDays)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date <= fyEnd.Date
                    && l.ToDate.Date >= fyStart.Date
                    && (
                        l.LeaveType == null
                        || l.LeaveType.LeaveCode == null
                        || (l.LeaveType.LeaveCode != "COMP" && l.LeaveType.LeaveCode != "BDL")
                    )
                )
                .ToListAsync();

            decimal used = 0m;
            foreach (var leave in regularApprovedLeaves)
            {
                if (leave.LeaveDays != null && leave.LeaveDays.Any())
                {
                    used += leave
                        .LeaveDays.Where(d =>
                            d.LeaveDate.Date >= fyStart.Date && d.LeaveDate.Date <= fyEnd.Date
                        )
                        .Sum(d => d.PaidDays);
                }
                else
                {
                    used += leave.PaidDays;
                }
            }

            return used;
        }

        private async Task<decimal> CalculatePreviousFyUnusedPaidLeaveAsync(
            EmployeeModel employee,
            int targetFinancialYear
        )
        {
            int prevFy = targetFinancialYear - 1;
            DateTime prevFyStart = new DateTime(
                prevFy,
                FinancialYearStartMonth,
                FinancialYearStartDay
            );
            DateTime prevFyEnd = prevFyStart.AddYears(1).AddDays(-1);

            if (employee.JoiningDate.Date > prevFyEnd.Date)
            {
                return 0m;
            }

            var prevBalance = await _leaveBalanceRepository
                .LeaveBalances.AsNoTracking()
                .FirstOrDefaultAsync(b => b.EmployeeId == employee.Id && b.LeaveYear == prevFy);

            decimal prevCarryForward = prevBalance?.CarryForwardDays ?? 0m;
            decimal prevAllocation = GetProratedPaidLeaveEntitlement(
                employee.JoiningDate,
                prevFyStart
            );
            decimal prevUsed = await GetPaidLeaveUsedInFyAsync(employee.Id, prevFyStart, prevFyEnd);

            return Math.Max(0m, prevCarryForward + prevAllocation - prevUsed);
        }

        private async Task UpsertLeaveBalanceAsync(
            int employeeId,
            int leaveTypeId,
            int financialYear,
            decimal carryForwardDays,
            decimal currentYearAllocation,
            decimal usedDays
        )
        {
            var balance = await _leaveBalanceRepository.LeaveBalances.FirstOrDefaultAsync(b =>
                b.EmployeeId == employeeId && b.LeaveYear == financialYear
            );

            decimal allocated = currentYearAllocation + carryForwardDays;
            decimal remaining = Math.Max(0m, allocated - usedDays);

            if (balance == null)
            {
                balance = new LeaveBalanceModel
                {
                    EmployeeId = employeeId,
                    LeaveTypeId = leaveTypeId,
                    LeaveYear = financialYear,
                    CurrentYearAllocation = currentYearAllocation,
                    CarryForwardDays = carryForwardDays,
                    AllocatedDays = allocated,
                    UsedDays = usedDays,
                    BalanceDays = remaining,
                };
                await _leaveBalanceRepository.AddAsync(balance);
            }
            else
            {
                balance.CurrentYearAllocation = currentYearAllocation;
                balance.CarryForwardDays = carryForwardDays;
                balance.AllocatedDays = allocated;
                balance.UsedDays = usedDays;
                balance.BalanceDays = remaining;
                await _leaveBalanceRepository.UpdateAsync(balance);
            }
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

        private static decimal GetAccruedPaidLeaveToDate(
            DateTime joiningDate,
            DateTime fyStart,
            DateTime asOfDate
        )
        {
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);
            DateTime effectiveDate =
                asOfDate.Date < fyStart
                    ? fyStart.AddDays(-1)
                    : (asOfDate.Date > fyEnd ? fyEnd : asOfDate.Date);

            if (effectiveDate < fyStart || joiningDate.Date > effectiveDate)
            {
                return 0m;
            }

            decimal total = 0m;
            for (int m = 0; m < 12; m++)
            {
                var monthStart = fyStart.AddMonths(m);
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);

                if (monthStart > effectiveDate)
                {
                    break;
                }

                if (joiningDate.Date > monthEnd)
                {
                    continue;
                }

                if (joiningDate.Date >= monthStart && joiningDate.Date <= monthEnd)
                {
                    total += joiningDate.Day > 15 ? 1m : MonthlyPaidLeaveAccrual;
                }
                else
                {
                    total += MonthlyPaidLeaveAccrual;
                }
            }

            return Math.Min(AnnualPaidLeaveEntitlement, total);
        }
    }
}

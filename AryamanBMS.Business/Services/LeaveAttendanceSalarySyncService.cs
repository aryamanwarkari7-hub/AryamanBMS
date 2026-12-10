using AryamanBMS.Business.Interfaces;
using AryamanBMS.Data;
using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AryamanBMS.Business.Services
{
    public class LeaveAttendanceSalarySyncService : ILeaveAttendanceSalarySyncService
    {
        private readonly ApplicationDbContext _context;
        private readonly IEmployeeRepository _employeeRepository;
        private readonly ILeaveApplicationRepository _leaveApplicationRepository;
        private readonly ILeaveTypeRepository _leaveTypeRepository;
        private readonly IAttendanceRepository _attendanceRepository;
        private readonly ISalaryRecordRepository _salaryRecordRepository;
        private readonly ILeaveBalanceRepository _leaveBalanceRepository;
        private readonly ILeaveApplicationDayRepository _leaveApplicationDayRepository;
        private readonly IWorkingDayService _workingDayService;
        private readonly IAttendanceSummaryCalculator _attendanceSummaryCalculator;

        private readonly ICompOffCreditRepository _compOffCreditRepository;
        private readonly ICompOffUsageRepository _compOffUsageRepository;
        private const decimal AnnualPaidLeaveEntitlement = 18m;
        private const decimal MonthlyPaidLeaveAccrual = 1.5m;
        private const int FinancialYearStartMonth = 4;
        private const int FinancialYearStartDay = 1;

        private readonly ILogger<LeaveAttendanceSalarySyncService> _logger;
        private readonly IServiceScopeFactory _scopeFactory;

        public LeaveAttendanceSalarySyncService(
            IEmployeeRepository employeeRepository,
            ILeaveApplicationRepository leaveApplicationRepository,
            ILeaveTypeRepository leaveTypeRepository,
            IAttendanceRepository attendanceRepository,
            ISalaryRecordRepository salaryRecordRepository,
            ILeaveBalanceRepository leaveBalanceRepository,
            ILeaveApplicationDayRepository leaveApplicationDayRepository,
            IWorkingDayService workingDayService,
            IAttendanceSummaryCalculator attendanceSummaryCalculator,
            ApplicationDbContext context,
            ICompOffCreditRepository compOffCreditRepository,
            ICompOffUsageRepository compOffUsageRepository,
            ILogger<LeaveAttendanceSalarySyncService> logger,
            IServiceScopeFactory scopeFactory
        )
        {
            _context = context;
            _compOffCreditRepository = compOffCreditRepository;
            _compOffUsageRepository = compOffUsageRepository;
            _logger = logger;
            _scopeFactory = scopeFactory;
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

        public Task<LeaveSyncResult> RollOverCarryForwardAsync(
            int targetFinancialYear, SyncRunRequest request
        ) => RunWithLogAsync(targetFinancialYear, request, rollOver: true);

        public Task<LeaveSyncResult> SyncAllAsync(int financialYear, SyncRunRequest request)
            => RunWithLogAsync(financialYear, request, rollOver: false);

        private async Task<LeaveSyncResult> RunWithLogAsync(
            int financialYear, SyncRunRequest request, bool rollOver
        )
        {
            if (financialYear is < 1 or > 9998)
            {
                return new LeaveSyncResult { Message = "Select a valid financial year." };
            }

            // Log writes use their own context so they cannot flush payroll or leave changes.
            await using var scope = _scopeFactory.CreateAsyncScope();
            var logContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var log = new SyncRunLogModel
            {
                FinancialYear = financialYear,
                StartedFrom = request.Source,
                StartedBy = request.UserName,
                StartedByUserId = request.UserId,
                StartedOn = DateTime.UtcNow,
                Stage = rollOver ? "Roll Over" : "Leave and Attendance",
            };

            try
            {
                logContext.SyncRunLogs.Add(log);
                await logContext.SaveChangesAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Could not create the Sync log for FY {FinancialYear}", financialYear);
                return new LeaveSyncResult
                {
                    Message = "Sync did not start because its log could not be saved.",
                };
            }

            var result = new LeaveSyncResult();
            try
            {
                if (rollOver)
                {
                    log.CarryForwardEmployees = await RollOverBalancesAsync(financialYear);
                }

                await SyncAllCoreAsync(financialYear, result, log, logContext);
                if (rollOver)
                {
                    result.Message =
                        $"Rolled over carry-forward for {log.CarryForwardEmployees} employee(s). "
                        + result.Message;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sync run {SyncRunId} stopped in {Stage}", log.Id, log.Stage);
                result.Success = false;
                result.Message = $"Sync stopped during {log.Stage}. "
                    + $"{result.EmployeesProcessed} employee(s) completed. "
                    + "Earlier changes may already be saved.";
            }

            log.FinishedOn = DateTime.UtcNow;
            log.Status = !result.Success ? "Stopped"
                : result.Details.Count > 0 ? "Completed with Review Items" : "Completed";
            log.Message = result.Message;
            log.SalaryRecordsSynced = result.SalaryRecordsSynced;
            log.ReviewItemCount = result.Details.Count;
            log.DetailsJson = JsonSerializer.Serialize(result.Details);

            try
            {
                await logContext.SaveChangesAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Could not save the final outcome of Sync run {SyncRunId}", log.Id);
                result.Success = false;
                result.Message += " The final outcome could not be saved in Sync Logs.";
            }

            return result;
        }

        private async Task<int> RollOverBalancesAsync(int targetFinancialYear)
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

            return rolledOverCount;
        }

        private async Task SyncAllCoreAsync(
            int financialYear,
            LeaveSyncResult result,
            SyncRunLogModel log,
            ApplicationDbContext logContext
        )
        {
            log.Stage = "Leave and Attendance";
            await logContext.SaveChangesAsync();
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

            log.EmployeesTotal = employees.Count;
            await logContext.SaveChangesAsync();

            foreach (var employee in employees)
            {
                try
                {
                    var employeeResult = await SyncEmployeeAsync(employee.Id, financialYear);

                    if (!employeeResult.Success)
                    {
                        result.Message =
                            $"Sync stopped at employee {employee.EmployeeCode}. "
                            + $"{result.EmployeesProcessed} of {employees.Count} employee(s) completed. "
                            + $"The salary phase did not start. {employeeResult.Message}";

                        return;
                    }

                    result.EmployeesProcessed++;
                    result.LeavesRecalculated += employeeResult.LeavesRecalculated;
                    result.AttendanceRecordsSynced += employeeResult.AttendanceRecordsSynced;
                    result.Details.AddRange(employeeResult.Details);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(
                        ex,
                        "Leave and attendance sync failed for employee {EmployeeId} in FY {FinancialYear}",
                        employee.Id,
                        financialYear
                    );

                    result.Message =
                        $"Sync stopped at employee {employee.EmployeeCode}. "
                        + $"{result.EmployeesProcessed} of {employees.Count} employee(s) completed. "
                        + "Earlier employee changes remain saved. The salary phase did not start.";

                    return;
                }

                log.EmployeesProcessed = result.EmployeesProcessed;
                log.LeavesRecalculated = result.LeavesRecalculated;
                log.AttendanceRecordsSynced = result.AttendanceRecordsSynced;
                await logContext.SaveChangesAsync();
            }

            log.Stage = "Salary";
            await logContext.SaveChangesAsync();

            try
            {
                result.SalaryRecordsSynced = await SyncSalaryRecordsForFinancialYearAsync(
                    financialYear,
                    result
                );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Salary sync failed in FY {FinancialYear}", financialYear);

                result.Message =
                    $"Leave and attendance completed for {result.EmployeesProcessed} employee(s). "
                    + "The salary phase failed. Review payroll before finalizing.";

                return;
            }

            result.Success = true;
            result.Message =
                $"Successfully synchronized {result.EmployeesProcessed} employee(s): "
                + $"{result.LeavesRecalculated} leave(s) re-allocated, "
                + $"{result.AttendanceRecordsSynced} attendance date(s) verified, "
                + $"{result.SalaryRecordsSynced} salary record(s) updated.";

            if (result.Details.Count > 0)
            {
                result.Message += $" {result.Details.Count} item(s) need review."
    + $" First item: {result.Details[0]}";
            }

        }

        private async Task<List<DateTime>> GetActiveLeaveWorkingDatesAsync(
            LeaveApplicationModel leave,
            DateTime? rangeStart = null,
            DateTime? rangeEnd = null
        )
        {
            var workingDates = await GetLeaveWorkingDatesAsync(leave, rangeStart, rangeEnd);

            var cancelledDates = await _leaveApplicationDayRepository
                .LeaveApplicationDays.AsNoTracking()
                .Where(x =>
                    x.LeaveApplicationId == leave.Id
                    && x.Status == "Cancelled"
                    && (!rangeStart.HasValue || x.LeaveDate.Date >= rangeStart.Value.Date)
                    && (!rangeEnd.HasValue || x.LeaveDate.Date <= rangeEnd.Value.Date)
                )
                .Select(x => x.LeaveDate.Date)
                .ToListAsync();

            var cancelledDateSet = cancelledDates.ToHashSet();

            return workingDates.Where(d => !cancelledDateSet.Contains(d.Date)).ToList();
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

            await using var transaction = await _context.Database.BeginTransactionAsync();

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
            await EnsureLeaveApplicationsForManualAttendanceAsync(employeeId, fyStart, fyEnd, result);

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
                    var workingDates = await GetActiveLeaveWorkingDatesAsync(leave);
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
                    var fyWorkingDates = await GetActiveLeaveWorkingDatesAsync(
                        leave,
                        fyStart,
                        fyEnd
                    );
                    decimal fyRequested = leave.IsHalfDay
                        ? (fyWorkingDates.Any() ? 0.5m : 0m)
                        : (decimal)fyWorkingDates.Count;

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

                    var activeDays = allDays
                        .Where(d => d.Status == "Active" || d.Status == "CancellationRequested")
                        .ToList();

                    leave.NumberOfDays = activeDays.Sum(d => d.DayValue);
                    leave.PaidDays = activeDays.Sum(d => d.PaidDays);
                    leave.UnpaidDays = activeDays.Sum(d => d.UnpaidDays);

                    await _leaveApplicationRepository.UpdateAsync(leave);
                }

                await SyncLeaveAttendanceRecordsAsync(leave, fyStart, fyEnd, result);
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
                var bdlWorkingDates = await GetActiveLeaveWorkingDatesAsync(bdl);

                decimal bdlDays = bdlWorkingDates.Any() ? 1.0m : 0m;

                bdl.NumberOfDays = bdlDays;
                bdl.PaidDays = bdlDays;
                bdl.UnpaidDays = 0m;

                await _leaveApplicationRepository.UpdateAsync(bdl);

                await RebuildLeaveApplicationDaysInRangeAsync(
                    bdl,
                    bdl.FromDate.Date,
                    bdl.ToDate.Date,
                    bdlWorkingDates,
                    bdlDays
                );

                await SyncLeaveAttendanceRecordsAsync(bdl, fyStart, fyEnd, result);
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
                var compWorkingDates = await GetActiveLeaveWorkingDatesAsync(comp);

                decimal compDays = comp.IsHalfDay
                    ? (compWorkingDates.Any() ? 0.5m : 0m)
                    : (decimal)compWorkingDates.Count;

                comp.NumberOfDays = compDays;
                comp.PaidDays = compDays;
                comp.UnpaidDays = 0m;

                await _leaveApplicationRepository.UpdateAsync(comp);

                await RebuildLeaveApplicationDaysInRangeAsync(
                    comp,
                    comp.FromDate.Date,
                    comp.ToDate.Date,
                    compWorkingDates,
                    compDays
                );

                await SyncLeaveAttendanceRecordsAsync(comp, fyStart, fyEnd, result);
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
            await transaction.CommitAsync();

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
                .Include(l => l.LeaveDays)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date <= fyEnd.Date
                    && l.ToDate.Date >= fyStart.Date
                )
                .ToListAsync();

            var sourceAttendanceIds = await _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Where(l => l.EmployeeId == employeeId && l.SourceAttendanceId != null)
                .Select(l => l.SourceAttendanceId!.Value)
                .ToListAsync();

            var sourceIdSet = sourceAttendanceIds.ToHashSet();

            bool removedAny = false;

            foreach (var att in syncedLeaveAttendances)
            {
                // Never delete a manual Attendance row used as a SYNC source.
                if (sourceIdSet.Contains(att.Id))
                {
                    continue;
                }

                var attDate = att.AttendanceDate.Date;

                bool isStillApproved = approvedLeaves.Any(l => CoversApprovedDate(l, attDate));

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
            DateTime fyEnd,
            LeaveSyncResult result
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

            const string attendanceEditCancellationRemark =
     "Cancelled automatically because the source Attendance record was edited.";

            var sourceApplications = await _leaveApplicationRepository.LeaveApplications
                .AsNoTracking()
                .Where(l => l.EmployeeId == employeeId && l.SourceAttendanceId != null)
                .Select(l => new
                {
                    l.Id,
                    SourceId = l.SourceAttendanceId!.Value,
                    l.Status,
                    l.CancellationRemarks,
                })
                .ToListAsync();

            var processedSourceIds = sourceApplications
                .Where(l => l.Status != "Cancelled"
                    || l.CancellationRemarks != attendanceEditCancellationRemark)
                .Select(l => l.SourceId)
                .ToHashSet();

            var previousCorrectionIds = sourceApplications
                .Where(l => l.Status == "Cancelled"
                    && l.CancellationRemarks == attendanceEditCancellationRemark)
                .GroupBy(l => l.SourceId)
                .ToDictionary(g => g.Key, g => g.Max(l => l.Id));

            var existingApproved = await _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Include(l => l.LeaveDays)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date <= fyEnd.Date
                    && l.ToDate.Date >= fyStart.Date
                )
                .ToListAsync();

            var leaveTypes = await _leaveTypeRepository
                .LeaveTypes.AsNoTracking()
                .Where(t => t.IsActive)
                .ToListAsync();

            var plLeaveType = leaveTypes.FirstOrDefault(t =>
                string.Equals(t.LeaveCode, "PL", StringComparison.OrdinalIgnoreCase)
            );

            plLeaveType ??= await _leaveTypeRepository
                .LeaveTypes.AsNoTracking()
                .Where(t =>
                    t.IsActive && (t.LeaveCode == "PL" || t.LeaveCode == null || t.LeaveCode == "")
                )
                .OrderBy(t => t.Id)
                .FirstOrDefaultAsync();

            // if (plLeaveType == null)
            // {
            //     return;
            // }

            var leaveTypesByCode = leaveTypes
                .Where(t => !string.IsNullOrWhiteSpace(t.LeaveCode))
                .GroupBy(t => t.LeaveCode!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var att in manualLeaveAttendances)
            {
                // Existing applications block recreation unless they were cancelled by an attendance edit.
                if (processedSourceIds.Contains(att.Id))
                {
                    continue;
                }

                var attDate = att.AttendanceDate.Date;

                if (attDate > DateTime.Today)
                {
                    continue;
                }

                bool alreadyCovered = existingApproved.Any(l => CoversApprovedDate(l, attDate));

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

                // Explicit PL, BDL and COMP are respected.
                // NULL, empty and unrecognized values default to PL.
                string requestedCode = att.LeaveTypeCode?.Trim() ?? "";

                if (
                    !string.Equals(requestedCode, "PL", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(requestedCode, "BDL", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(requestedCode, "COMP", StringComparison.OrdinalIgnoreCase)
                )
                {
                    requestedCode = "PL";
                }

                LeaveTypeModel? selectedLeaveType;

                if (string.Equals(requestedCode, "PL", StringComparison.OrdinalIgnoreCase))
                {
                    selectedLeaveType = plLeaveType;
                }
                else
                {
                    leaveTypesByCode.TryGetValue(requestedCode, out selectedLeaveType);
                }

                if (selectedLeaveType == null)
                {
                    result.Details.Add(
                        $"Employee ID {employeeId}, attendance #{att.Id}, {attDate:dd-MMM-yyyy}: "
                        + $"manual leave skipped because leave type {requestedCode} is unavailable."
                    );

                    continue;
                }

                bool isBirthdayLeave = string.Equals(
                    requestedCode,
                    "BDL",
                    StringComparison.OrdinalIgnoreCase
                );

                bool isCompOff = string.Equals(
                    requestedCode,
                    "COMP",
                    StringComparison.OrdinalIgnoreCase
                );

                if (isBirthdayLeave)
                {
                    var employee = await _employeeRepository
                        .Employees.AsNoTracking()
                        .FirstOrDefaultAsync(x => x.Id == employeeId);

                    if (employee == null || !employee.DateOfBirth.HasValue)
                    {
                        continue;
                    }

                    // Birthday Leave must be one full working day.
                    if (days != 1m)
                    {
                        continue;
                    }

                    var attendanceFyStart =
                        attDate.Month >= 4
                            ? new DateTime(attDate.Year, 4, 1)
                            : new DateTime(attDate.Year - 1, 4, 1);

                    var attendanceFyEnd = attendanceFyStart.AddYears(1).AddDays(-1);

                    if (
                        !IsWithinBirthdayLeaveWindow(
                            attDate,
                            employee.DateOfBirth,
                            attendanceFyStart,
                            attendanceFyEnd
                        )
                    )
                    {
                        continue;
                    }

                    bool birthdayLeaveAlreadyUsed = await _leaveApplicationRepository
                        .LeaveApplications.AsNoTracking()
                        .AnyAsync(l =>
                            l.EmployeeId == employeeId
                            && l.LeaveTypeId == selectedLeaveType.Id
                            && (l.Status == "Pending" || l.Status == "Approved")
                            && l.FromDate.Date >= attendanceFyStart.Date
                            && l.FromDate.Date <= attendanceFyEnd.Date
                        );

                    if (birthdayLeaveAlreadyUsed)
                    {
                        continue;
                    }
                }

                var existingConflict = await _attendanceRepository
                    .Attendances.AsNoTracking()
                    .AnyAsync(a =>
                        a.EmployeeId == employeeId
                        && a.AttendanceDate.Date == attDate
                        && a.Id != att.Id
                        && !isHalfDay
                        && (
                            a.Status == "P"
                            || a.Status == "Present"
                            || a.Status == "OD"
                            || a.Status == "On Duty"
                            || a.Status == "OnDuty"
                        )
                    );

                if (existingConflict)
                {
                    continue;
                }

                var applicationNumber = $"SYNC-{employeeId}-{attDate:yyyyMMdd}-{att.Id}";


                if (previousCorrectionIds.TryGetValue(att.Id, out var previousCorrectionId))
                {
                    applicationNumber += $"-R{previousCorrectionId}";
                }
                var leave = new LeaveApplicationModel
                {
                    ApplicationNumber = applicationNumber,
                    EmployeeId = employeeId,
                    LeaveTypeId = selectedLeaveType.Id,
                    SourceAttendanceId = att.Id,
                    FromDate = attDate,
                    ToDate = attDate,
                    NumberOfDays = days,
                    PaidDays = isCompOff || isBirthdayLeave ? days : 0m,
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

                // Save first so the application receives its database ID.
                await _leaveApplicationRepository.AddAsync(leave);
                await _leaveApplicationRepository.SaveAsync();

                if (isCompOff)
                {
                    var availableCredits = await _compOffCreditRepository
                        .CompOffCredits.Where(x =>
                            x.EmployeeId == employeeId
                            && x.Status == "Available"
                            && x.ExpiryDate.Date >= attDate
                            && x.UsedDays < x.CreditDays
                        )
                        .OrderBy(x => x.ExpiryDate)
                        .ThenBy(x => x.WorkedDate)
                        .ThenBy(x => x.Id)
                        .ToListAsync();

                    decimal remainingRequiredDays = days;

                    foreach (var credit in availableCredits)
                    {
                        if (remainingRequiredDays <= 0)
                        {
                            break;
                        }

                        decimal remainingCreditDays = credit.CreditDays - credit.UsedDays;

                        if (remainingCreditDays <= 0)
                        {
                            continue;
                        }

                        decimal daysToUse = Math.Min(remainingCreditDays, remainingRequiredDays);

                        credit.UsedDays += daysToUse;
                        credit.UpdatedOn = DateTime.Now;

                        if (credit.UsedDays >= credit.CreditDays)
                        {
                            credit.UsedDays = credit.CreditDays;
                            credit.Status = "Used";
                        }
                        else
                        {
                            credit.Status = "Available";
                        }

                        await _compOffCreditRepository.UpdateAsync(credit);

                        await _compOffUsageRepository.AddAsync(
                            new CompOffUsageModel
                            {
                                CompOffCreditId = credit.Id,
                                LeaveApplicationId = leave.Id,
                                UsedDays = daysToUse,
                                UsedOn = DateTime.Now,
                                IsReversed = false,
                            }
                        );

                        remainingRequiredDays -= daysToUse;
                    }

                    if (remainingRequiredDays > 0)
                    {
                        // The outer SyncEmployeeAsync transaction will roll back
                        // this application and any credit changes.
                        throw new InvalidOperationException(
                            $"Insufficient valid Comp Off credit for Attendance ID {att.Id}."
                        );
                    }

                    await _compOffCreditRepository.SaveAsync();
                    await _compOffUsageRepository.SaveAsync();
                }

                processedSourceIds.Add(att.Id);
                existingApproved.Add(leave);
            }
        }

        private async Task SyncLeaveAttendanceRecordsAsync(
            LeaveApplicationModel leave, DateTime fyStart, DateTime fyEnd, LeaveSyncResult result
        )
        {
            var workingDates = await GetActiveLeaveWorkingDatesAsync(leave, fyStart, fyEnd);

            foreach (var date in workingDates)
            {
                decimal leaveDayValue = leave.IsHalfDay ? 0.5m : 1.0m;

                // Never modify the original manual Attendance source row.
                if (leave.SourceAttendanceId.HasValue)
                {
                    var sourceAttendance =
                        await _attendanceRepository.Attendances.FirstOrDefaultAsync(a =>
                            a.Id == leave.SourceAttendanceId.Value
                            && a.EmployeeId == leave.EmployeeId
                        );

                    if (
                        sourceAttendance != null
                        && sourceAttendance.AttendanceDate.Date == date.Date
                    )
                    {
                        continue;
                    }
                }

                var existing = await _attendanceRepository.Attendances.FirstOrDefaultAsync(a =>
                    a.EmployeeId == leave.EmployeeId && a.AttendanceDate.Date == date.Date
                );

                string leaveTypeCode = leave.LeaveType?.LeaveCode?.Trim() ?? "PL";

                string expectedRemarks = $"Leave: {leave.ApplicationNumber} (";

                if (existing == null)
                {
                    var attendance = new AttendanceModel
                    {
                        EmployeeId = leave.EmployeeId,
                        AttendanceDate = date.Date,
                        Status = "L",
                        AttendanceValue = leaveDayValue,
                        LeaveTypeCode = leaveTypeCode,
                        Remarks =
                            $"Leave: {leave.ApplicationNumber} ({leave.LeaveType?.LeaveName ?? "Leave"})",
                        CreatedOn = DateTime.Now,
                    };

                    await _attendanceRepository.AddAsync(attendance);
                    result.AttendanceRecordsSynced++;
                }
                else if (
                    string.Equals(existing.Status, "L", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(existing.Status, "Leave", StringComparison.OrdinalIgnoreCase)
                )
                {
                    // Update only Attendance generated by this exact Leave Application.
                    if (
                        string.IsNullOrWhiteSpace(existing.Remarks)
                        || !existing.Remarks.StartsWith(
                            expectedRemarks,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        continue;
                    }

                    existing.Status = "L";
                    existing.AttendanceValue = leaveDayValue;
                    existing.LeaveTypeCode = leaveTypeCode;
                    existing.Remarks =
                        $"Leave: {leave.ApplicationNumber} ({leave.LeaveType?.LeaveName ?? "Leave"})";

                    await _attendanceRepository.UpdateAsync(existing);
                    result.AttendanceRecordsSynced++;
                }
                else if (
                    leaveDayValue >= 1m
                    && (string.Equals(existing.Status, "A", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(existing.Status, "Absent", StringComparison.OrdinalIgnoreCase))
                )
                {
                    result.Details.Add(
                        $"{leave.ApplicationNumber}, {date:dd-MMM-yyyy}: approved leave overlaps recorded absence."
                    );
                }
            }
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

            var existingByDate = existingDays
                .GroupBy(x => x.LeaveDate.Date)
                .ToDictionary(g => g.Key, g => g.First());

            var workingDateSet = workingDates
                .Select(d => d.Date)
                .Where(d => d >= rangeStart.Date && d <= rangeEnd.Date)
                .ToHashSet();

            // Preserve cancellation-requested days and their existing allocation.
            decimal cancellationRequestedPaidDays = existingDays
                .Where(x => x.Status == "CancellationRequested")
                .Sum(x => x.PaidDays);

            decimal remainingPaidDays = Math.Max(
                0m,
                paidDaysToAllocate - cancellationRequestedPaidDays
            );

            // Remove obsolete active records only.
            var obsoleteDays = existingDays
                .Where(x => x.Status == "Active" && !workingDateSet.Contains(x.LeaveDate.Date))
                .ToList();

            if (obsoleteDays.Any())
            {
                await _leaveApplicationDayRepository.DeleteRangeAsync(obsoleteDays);
            }

            var newDays = new List<LeaveApplicationDayModel>();

            foreach (var date in workingDateSet.OrderBy(d => d))
            {
                if (existingByDate.TryGetValue(date, out var existing))
                {
                    // Never reactivate or overwrite cancellation records.
                    if (
                        existing.Status == "Cancelled"
                        || existing.Status == "CancellationRequested"
                    )
                    {
                        continue;
                    }

                    decimal dayValue = leave.IsHalfDay ? 0.5m : 1.0m;
                    decimal paidDays = Math.Min(dayValue, remainingPaidDays);

                    existing.DayValue = dayValue;
                    existing.PaidDays = paidDays;
                    existing.UnpaidDays = dayValue - paidDays;

                    remainingPaidDays = Math.Max(0m, remainingPaidDays - paidDays);
                }
                else
                {
                    decimal dayValue = leave.IsHalfDay ? 0.5m : 1.0m;
                    decimal paidDays = Math.Min(dayValue, remainingPaidDays);

                    newDays.Add(
                        new LeaveApplicationDayModel
                        {
                            LeaveApplicationId = leave.Id,
                            LeaveDate = date,
                            DayValue = dayValue,
                            PaidDays = paidDays,
                            UnpaidDays = dayValue - paidDays,
                            Status = "Active",
                        }
                    );

                    remainingPaidDays = Math.Max(0m, remainingPaidDays - paidDays);
                }
            }

            if (newDays.Any())
            {
                await _leaveApplicationDayRepository.AddRangeAsync(newDays);
            }

            await _leaveApplicationDayRepository.SaveAsync();
        }

        private async Task<int> SyncSalaryRecordsForFinancialYearAsync(int financialYear, LeaveSyncResult result)
        {
            var fyMonths = new List<(int Month, int Year)>();
            for (int m = 4; m <= 12; m++)
                fyMonths.Add((m, financialYear));
            for (int m = 1; m <= 3; m++)
                fyMonths.Add((m, financialYear + 1));

            int totalSynced = 0;

            bool hasSavedReviewNote = false;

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
                                            Status = d.Status,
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

                        bool hasEarningsBaseline =
    sal.BaselinePayDays is > 0m
    && sal.BaselineBasicSalary.HasValue
    && sal.BaselineHRA.HasValue
    && sal.BaselineDA.HasValue
    && sal.BaselineConveyance.HasValue
    && sal.BaselineMedicalAllowance.HasValue
    && sal.BaselineEducationAllowance.HasValue
    && sal.BaselineSpecialAllowance.HasValue
    && sal.BaselineOtherAllowances.HasValue
    && sal.BaselineGrossSalary.HasValue;

                        if (payDaysChanged && !hasEarningsBaseline)
                        {


                            result.Details.Add(
                                $"Salary #{sal.Id}, employee ID {sal.EmployeeId}, {month:00}/{year}: "
                                + $"payable days changed from {previousPayDays:0.##} to {summary.PayDays:0.##}, "
                                + "but payroll was skipped because the earnings baseline is missing or invalid."
                            );

                            const string note = "Pay-day change pending: salary earnings baseline is missing or invalid.";

                            if (sal.Remark?.Contains(note, StringComparison.Ordinal) != true)
                            {
                                sal.Remark = string.IsNullOrWhiteSpace(sal.Remark)
                                    ? note
                                    : $"{sal.Remark.Trim()} | {note}";

                                sal.UpdatedOn = DateTime.Now;
                                await _salaryRecordRepository.UpdateAsync(sal);
                                hasSavedReviewNote = true;
                            }

                            continue;
                        }

                        bool attendanceTotalsChanged =
                            payDaysChanged
                            || sal.PaidLeaveDays != summary.PaidLeaveCount
                            || sal.UnpaidLeaveDays != summary.TotalUnpaidDays
                            || sal.PresentDaysValue != summary.PresentCount
                            || sal.Holidays != summary.HolidayCount;

                        var previousSalaryTotals = (
                            sal.PerDaySalary,
                            sal.ProratedSalary,
                            sal.TotalDeductions,
                            sal.NetSalary
                        );

                        sal.PaidLeaveDays = summary.PaidLeaveCount;
                        sal.UnpaidLeaveDays = summary.TotalUnpaidDays;
                        sal.PresentDaysValue = summary.PresentCount;
                        sal.Holidays = summary.HolidayCount;
                        sal.PayDays = summary.PayDays;
                        sal.UpdatedOn = DateTime.Now;

                        if (payDaysChanged)
                        {
                            decimal ratio = sal.PayDays / sal.BaselinePayDays.GetValueOrDefault();

                            sal.BasicSalary = Math.Round(sal.BaselineBasicSalary.GetValueOrDefault() * ratio, 2);
                            sal.HRA = Math.Round(sal.BaselineHRA.GetValueOrDefault() * ratio, 2);
                            sal.DA = Math.Round(sal.BaselineDA.GetValueOrDefault() * ratio, 2);
                            sal.Conveyance = Math.Round(sal.BaselineConveyance.GetValueOrDefault() * ratio, 2);
                            sal.MedicalAllowance = Math.Round(sal.BaselineMedicalAllowance.GetValueOrDefault() * ratio, 2);
                            sal.EducationAllowance = Math.Round(sal.BaselineEducationAllowance.GetValueOrDefault() * ratio, 2);
                            sal.SpecialAllowance = Math.Round(sal.BaselineSpecialAllowance.GetValueOrDefault() * ratio, 2);
                            sal.OtherAllowances = Math.Round(sal.BaselineOtherAllowances.GetValueOrDefault() * ratio, 2);
                            sal.GrossSalary = Math.Round(sal.BaselineGrossSalary.GetValueOrDefault() * ratio, 2);

                            sal.TotalEarnings = sal.GrossSalary;
                            sal.GrossMinusConveyance = Math.Max(
                                0m,
                                Math.Round(sal.GrossSalary - sal.Conveyance, 2)
                            );
                        }

                        if (payDaysChanged && sal.PayDays == 0m)
                        {
                            sal.ProratedSalary = 0m;
                            sal.NetSalary = 0m;
                        }
                        else if (sal.ActualSalary > 0m)
                        {
                            decimal divisor = sal.PayrollDivisor > 0 ? sal.PayrollDivisor : totalDays;
                            sal.PerDaySalary = Math.Round(sal.ActualSalary / divisor, 2);
                            sal.ProratedSalary = Math.Round(sal.PerDaySalary * sal.PayDays, 2);
                        }
                        else if (sal.GrossSalary > 0m && sal.PayDays > 0m)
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

                        var currentSalaryTotals = (
                                sal.PerDaySalary,
                                sal.ProratedSalary,
                                sal.TotalDeductions,
                                sal.NetSalary
                            );

                        if (string.Equals(sal.PayrollStatus, "Verified", StringComparison.OrdinalIgnoreCase)
                            && (attendanceTotalsChanged || previousSalaryTotals != currentSalaryTotals))
                        {
                            sal.PayrollStatus = "Draft";
                            sal.VerifiedByUserId = null;
                            sal.VerifiedOn = null;
                        }

                        await _salaryRecordRepository.UpdateAsync(sal);
                        totalSynced++;
                    }
                }
            }

            if (totalSynced > 0 || hasSavedReviewNote)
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
                        ((a.Status == "OD" || a.Status == "On Duty" || a.Status == "OnDuty")
                            && (!leave.IsHalfDay || a.AttendanceValue >= 1m))
                        || (!leave.IsHalfDay
                            && (a.Status == "P" || a.Status == "Present")
                            && a.AttendanceValue >= 1m)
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

        private static bool CoversApprovedDate(LeaveApplicationModel leave, DateTime date)
        {
            return leave.LeaveDays.Count > 0
                ? leave.LeaveDays.Any(d =>
                    d.LeaveDate.Date == date
                    && (d.Status == "Active" || d.Status == "CancellationRequested"))
                : leave.FromDate.Date <= date && leave.ToDate.Date >= date;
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

            return regularApprovedLeaves.Sum(
    leave => LeaveUsageCalculator.GetUsage(leave, fyStart, fyEnd).PaidDays
);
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

        private static bool IsWithinBirthdayLeaveWindow(
            DateTime leaveDate,
            DateTime? dateOfBirth,
            DateTime fyStart,
            DateTime fyEnd
        )
        {
            if (!dateOfBirth.HasValue)
            {
                return false;
            }

            for (int year = fyStart.Year; year <= fyEnd.Year; year++)
            {
                DateTime birthday = GetBirthdayForYear(dateOfBirth.Value, year);

                if (birthday.Date >= fyStart.Date && birthday.Date <= fyEnd.Date)
                {
                    return leaveDate.Date >= birthday.Date && leaveDate.Date <= fyEnd.Date;
                }
            }

            return false;
        }

        private static DateTime GetBirthdayForYear(DateTime dateOfBirth, int year)
        {
            if (dateOfBirth.Month == 2 && dateOfBirth.Day == 29 && !DateTime.IsLeapYear(year))
            {
                return new DateTime(year, 2, 28);
            }

            return new DateTime(year, dateOfBirth.Month, dateOfBirth.Day);
        }
    }
}

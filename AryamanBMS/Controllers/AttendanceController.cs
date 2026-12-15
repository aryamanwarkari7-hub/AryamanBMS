using AryamanBMS.Business.Interfaces;
using AryamanBMS.Data;
using AryamanBMS.Extensions;
using AryamanBMS.Models;
using AryamanBMS.Repositories.Implementations;
using AryamanBMS.Repositories.Interfaces;
using AryamanBMS.Services.Interface;
using AryamanBMS.Services.Interfaces;
using AryamanBMS.Business.Services;
using AryamanBMS.ViewModels;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Controllers
{
    [Authorize(Roles = "Admin,HR,Employee,Master")]
    public class AttendanceController : Controller
    {
        #region Actions

        private readonly IAttendanceRepository _attendanceRepository;
        private readonly IEmployeeRepository _employeeRepository;
        private readonly UserManager<ApplicationUserModel> _userManager;
        private readonly ILeaveApplicationRepository _leaveApplicationRepository;

        private readonly IOffDayWorkRequestRepository _offDayWorkRequestRepository;
        private readonly ApplicationDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly INotificationService _notificationService;
        private readonly IWorkingDayService _workingDayService;
        private readonly IDailyWorkReportRepository _dailyWorkReportRepository;
        private readonly ILeaveAttendanceSalarySyncService _leaveSyncService;

        private readonly ISalaryAttendanceSummaryService _salaryAttendanceSummaryService;
        private const decimal MonthlyPaidLeaveAccrual = 1.5m;
        private const int FinancialYearStartMonth = 4;
        private const int FinancialYearStartDay = 1;

        public AttendanceController(
            IAttendanceRepository attendanceRepository,
            IEmployeeRepository employeeRepository,
            ILeaveApplicationRepository leaveApplicationRepository,
            IOffDayWorkRequestRepository offDayWorkRequestRepository,
            UserManager<ApplicationUserModel> userManager,
            ISalaryAttendanceSummaryService salaryAttendanceSummaryService,
            ApplicationDbContext context,
            IConfiguration configuration,
            INotificationService notificationService,
            IWorkingDayService workingDayService,
            IDailyWorkReportRepository dailyWorkReportRepository,
            ILeaveAttendanceSalarySyncService leaveSyncService
        )
        {
            _attendanceRepository = attendanceRepository;
            _employeeRepository = employeeRepository;
            _leaveApplicationRepository = leaveApplicationRepository;
            _offDayWorkRequestRepository = offDayWorkRequestRepository;
            _userManager = userManager;
            _salaryAttendanceSummaryService = salaryAttendanceSummaryService;
            _context = context;
            _configuration = configuration;
            _notificationService = notificationService;
            _workingDayService = workingDayService;
            _dailyWorkReportRepository = dailyWorkReportRepository;
            _leaveSyncService = leaveSyncService;
        }

        public async Task<IActionResult> Index()
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(e =>
                e.ApplicationUserId == user.Id
            );

            if (employee == null)
            {
                if (User.IsInRole("Admin") || User.IsInRole("HR"))
                {
                    return View();
                }

                TempData["Error"] = "No employee record mapped to this user.";

                return View();
            }

            var todayAttendance = await _attendanceRepository
                .Attendances.Include(a => a.Employee)
                .FirstOrDefaultAsync(a =>
                    a.EmployeeId == employee.Id && a.AttendanceDate.Date == DateTime.Today
                );

            ViewBag.Employee = employee;
            ViewBag.TodayAttendance = todayAttendance;
            ViewBag.ApprovedLeaveDayValue = await GetApprovedLeaveDayValueAsync(
    employee.Id,
    DateTime.Today
);
            ViewBag.TodayCalendarStatus =
                todayAttendance == null ? await GetCalendarStatusAsync(DateTime.Today) : null;
            ViewBag.HasSubmittedDwrToday = await _dailyWorkReportRepository.ExistsForDateAsync(
                employee.Id,
                DateTime.Today
            );

            ViewBag.TodayEntries = await _context.AttendanceEntries
    .AsNoTracking()
    .Where(x => x.EmployeeId == employee.Id &&
                x.AttendanceDate == DateTime.Today)
    .OrderByDescending(x => x.CreatedOn)
    .ThenByDescending(x => x.Id)
    .ToListAsync();

            return View(todayAttendance);
        }

        [Authorize(Roles = "Employee,Admin,HR,Master")]
        public async Task<IActionResult> MyMonthly(int? month, int? year)
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(e =>
                e.ApplicationUserId == user.Id
            );

            if (employee == null)
            {
                TempData["Error"] = "No employee record mapped to this user.";

                return RedirectToAction(nameof(Index));
            }

            int selectedMonth =
                month.HasValue && month.Value >= 1 && month.Value <= 12
                    ? month.Value
                    : DateTime.Today.Month;

            int selectedYear = year ?? DateTime.Today.Year;

            var attendanceRecords = await _attendanceRepository
                .Attendances.Where(a =>
                    a.EmployeeId == employee.Id
                    && a.AttendanceDate.Month == selectedMonth
                    && a.AttendanceDate.Year == selectedYear
                )
                .OrderBy(a => a.AttendanceDate)
                .ToListAsync();

            int totalDays = DateTime.DaysInMonth(selectedYear, selectedMonth);
            var monthStart = new DateTime(selectedYear, selectedMonth, 1);
            var monthEnd = new DateTime(selectedYear, selectedMonth, totalDays);
            var today = DateTime.Today;

            DateTime eligibleStart =
                employee.JoiningDate.Date > monthStart ? employee.JoiningDate.Date : monthStart;

            DateTime eligibleEnd =
                employee.LastWorkingDate.HasValue && employee.LastWorkingDate.Value.Date < monthEnd
                    ? employee.LastWorkingDate.Value.Date
                    : monthEnd;

            DateTime attendanceCountEnd = eligibleEnd;

            if (
                selectedYear == today.Year
                && selectedMonth == today.Month
                && today < attendanceCountEnd
            )
            {
                attendanceCountEnd = today;
            }

            var markedDates = attendanceRecords.Select(a => a.AttendanceDate.Date).ToHashSet();

            var visibleAttendanceRecords = attendanceRecords.ToList();

            int expectedAttendanceDays = 0;

            if (eligibleStart <= eligibleEnd)
            {
                for (
                    var date = eligibleStart.Date;
                    date <= eligibleEnd.Date;
                    date = date.AddDays(1)
                )
                {
                    if (await _workingDayService.IsWorkingDayAsync(date))
                    {
                        if (date > attendanceCountEnd.Date)
                        {
                            continue;
                        }

                        expectedAttendanceDays++;

                        if (!markedDates.Contains(date))
                        {
                            visibleAttendanceRecords.Add(
                                new AttendanceModel
                                {
                                    EmployeeId = employee.Id,
                                    AttendanceDate = date,
                                    Status = "M",
                                    AttendanceValue = 0m,
                                    Remarks = "Missing attendance",
                                }
                            );
                        }
                    }
                    else if (!markedDates.Contains(date))
                    {
                        var dayStatus = await _workingDayService.GetDayStatusAsync(date);

                        visibleAttendanceRecords.Add(
                            new AttendanceModel
                            {
                                EmployeeId = employee.Id,
                                AttendanceDate = date,
                                Status = dayStatus == "Holiday" ? "H" : "WO",
                                AttendanceValue = 0m,
                                Remarks = dayStatus == "Holiday" ? "Holiday" : "Weekly off",
                            }
                        );
                    }
                }
            }

            ViewBag.Employee = employee;
            ViewBag.Month = selectedMonth;
            ViewBag.Year = selectedYear;
            ViewBag.ExpectedAttendanceDays = expectedAttendanceDays;
            var monthlySummary = await _salaryAttendanceSummaryService.GetMonthlySummaryAsync(
                selectedMonth,
                selectedYear,
                employee.Id
            );

            ViewBag.MonthlySummary = monthlySummary.SingleOrDefault();

            DateTime balanceReferenceDate = monthEnd.Date;

            ViewBag.PaidLeaveBalance = await GetPaidLeaveBalanceAsOfAsync(
                employee,
                balanceReferenceDate
            );

            // Check if employee has submitted today's daily work report
            ViewBag.HasSubmittedDwrToday = await _dailyWorkReportRepository.ExistsForDateAsync(
                employee.Id,
                DateTime.Today
            );

            return View(
                visibleAttendanceRecords.OrderBy(x => x.AttendanceDate).ThenBy(x => x.Id).ToList()
            );
        }

        [Authorize(Roles = "Admin,HR")]
        public IActionResult Create(int? employeeId, DateTime? attendanceDate, string? status)
        {
            ViewBag.Employees = _employeeRepository
                .Employees.Where(e => e.IsActive)
                .OrderBy(e => e.FirstName)
                .ToList();

            var model = new AttendanceModel
            {
                EmployeeId = employeeId ?? 0,
                AttendanceDate = attendanceDate?.Date ?? DateTime.Today,
                Status = string.IsNullOrWhiteSpace(status) ? "P" : status.Trim(),
                AttendanceValue = 1m,

                LeaveTypeCode = null,

                IsOffDayWork = false,
                OffDayType = null,
            };

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Create(AttendanceModel model)
        {
            // Normalize submitted values
            model.Status = (model.Status ?? "P").Trim().ToUpperInvariant();

            model.LeaveTypeCode = string.IsNullOrWhiteSpace(model.LeaveTypeCode)
                ? null
                : model.LeaveTypeCode.Trim().ToUpperInvariant();

            if (model.AttendanceDate.Date > DateTime.Today)
            {
                ModelState.AddModelError(
                    "AttendanceDate",
                    "Attendance cannot be marked for a future date."
                );
            }

            model.AttendanceValue = NormalizeAttendanceValue(model.AttendanceValue);

            bool alreadyExists = await _attendanceRepository.Attendances.AnyAsync(a =>
                a.EmployeeId == model.EmployeeId
                && a.AttendanceDate.Date == model.AttendanceDate.Date
            );

            await ValidateApprovedLeaveConflictAsync(
                model.EmployeeId, model.AttendanceDate, model.Status, model.AttendanceValue
            );

            if (alreadyExists)
            {
                ModelState.AddModelError(
                    "",
                    "Attendance already exists for selected employee and date."
                );
            }

            /*
             * Off-Day Work validation
             */
            if (model.IsOffDayWork)
            {
                if (model.OffDayType != "H" && model.OffDayType != "WO")
                {
                    ModelState.AddModelError("OffDayType", "Select Holiday or Weekly Off.");
                }

                var dayStatus = await _workingDayService.GetDayStatusAsync(
                    model.AttendanceDate.Date
                );

                bool isHoliday = string.Equals(
                    dayStatus,
                    "Holiday",
                    StringComparison.OrdinalIgnoreCase
                );

                bool isWeeklyOff = string.Equals(
                    dayStatus,
                    "WeeklyOff",
                    StringComparison.OrdinalIgnoreCase
                );

                if (!isHoliday && !isWeeklyOff)
                {
                    ModelState.AddModelError(
                        "OffDayType",
                        "The selected date is not a Holiday or Weekly Off."
                    );
                }
                else
                {
                    string expectedOffDayType = isHoliday ? "H" : "WO";

                    if (
                        !string.Equals(
                            model.OffDayType,
                            expectedOffDayType,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        ModelState.AddModelError(
                            "OffDayType",
                            isHoliday
                                ? "The selected date is a Holiday. Select Holiday as the Off-Day Type."
                                : "The selected date is a Weekly Off. Select Weekly Off as the Off-Day Type."
                        );
                    }
                }

                if (!model.CheckInTime.HasValue)
                {
                    ModelState.AddModelError(
                        "CheckInTime",
                        "Check-in time is required for off-day work."
                    );
                }

                if (!model.CheckOutTime.HasValue)
                {
                    ModelState.AddModelError(
                        "CheckOutTime",
                        "Check-out time is required for off-day work."
                    );
                }

                if (
                    model.CheckInTime.HasValue
                    && model.CheckOutTime.HasValue
                    && model.CheckOutTime <= model.CheckInTime
                )
                {
                    ModelState.AddModelError(
                        "CheckOutTime",
                        "Check-out time must be later than check-in time."
                    );
                }

                // Off-day work is always recorded as full-day Present.
                model.Status = "P";
                model.AttendanceValue = 1m;
                model.LeaveTypeCode = null;
            }
            else
            {
                model.OffDayType = null;
                model.CheckInTime = null;
                model.CheckOutTime = null;
            }

            /*
             * Leave Type validation
             */
            if (model.Status == "L")
            {
                string[] allowedLeaveTypes = { "PL", "BDL", "COMP" };

                if (string.IsNullOrWhiteSpace(model.LeaveTypeCode))
                {
                    ModelState.AddModelError("LeaveTypeCode", "Select a Leave Type.");
                }
                else if (!allowedLeaveTypes.Contains(model.LeaveTypeCode))
                {
                    ModelState.AddModelError("LeaveTypeCode", "Invalid Leave Type selected.");
                }
            }
            else
            {
                model.LeaveTypeCode = null;
            }

            if (ModelState.IsValid)
            {
                model.CreatedOn = DateTime.Now;

                await _attendanceRepository.AddAsync(model);
                await _attendanceRepository.SaveAsync();

                await NotifyAttendanceChangedAsync(
                    model.EmployeeId,
                    model.AttendanceDate,
                    model.Status,
                    model.AttendanceValue,
                    "Attendance Marked",
                    "ManualAttendanceCreated"
                );

                TempData["Success"] = model.IsOffDayWork
                    ? "Off-day work attendance registered successfully."
                    : "Attendance created successfully.";

                return RedirectToAction(nameof(Register));
            }

            ViewBag.Employees = _employeeRepository
                .Employees.Where(e => e.IsActive)
                .OrderBy(e => e.FirstName)
                .ToList();

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckIn(string locationType)
        {
            if (string.IsNullOrWhiteSpace(locationType))
            {
                TempData["Error"] = "Please select Office or Site.";
                return RedirectToAction(nameof(Index));
            }

            if (locationType != "Office" && locationType != "Site")
            {
                TempData["Error"] = "Invalid attendance location.";
                return RedirectToAction(nameof(Index));
            }

            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(e =>
                e.ApplicationUserId == user.Id
            );

            if (employee == null)
            {
                TempData["Error"] = "Employee mapping not found.";
                return RedirectToAction(nameof(Index));
            }

            var calendarStatus = await GetCalendarStatusAsync(DateTime.Today);

            bool isOffDay = calendarStatus == "H" || calendarStatus == "WO";

            if (isOffDay)
            {
                var approvedOffDayRequest = await _offDayWorkRequestRepository
                    .Requests.AsNoTracking()
                    .AnyAsync(x =>
                        x.EmployeeId == employee.Id
                        && x.WorkDate.Date == DateTime.Today
                        && x.Status == "Approved"
                    );

                if (!approvedOffDayRequest)
                {
                    TempData["Error"] =
                        calendarStatus == "H"
                            ? "Today is a Holiday. Attendance cannot be marked without approved off-day work permission."
                            : "Today is a Weekly Off. Attendance cannot be marked without approved off-day work permission.";

                    return RedirectToAction(nameof(Index));
                }
            }

            var approvedLeaveValue = await GetApprovedLeaveDayValueAsync(
                 employee.Id,
                 DateTime.Today
             );

            if (approvedLeaveValue >= 1m)
            {
                TempData["Error"] = "You are on full-day approved leave today. Check-in is not allowed.";
                return RedirectToAction(nameof(Index));
            }

            bool hasApprovedHalfDayLeave = approvedLeaveValue == 0.5m;

            var todayAttendance = await _attendanceRepository.Attendances.FirstOrDefaultAsync(a =>
                a.EmployeeId == employee.Id && a.AttendanceDate.Date == DateTime.Today
            );

            bool canReuseHalfDayLeaveRow =
     hasApprovedHalfDayLeave
     && todayAttendance?.Status == "L"
     && todayAttendance.AttendanceValue == 0.5m;

            if (todayAttendance != null
                && todayAttendance.Status != "P"
                && !canReuseHalfDayLeaveRow)
            {
                TempData["Error"] =
                    $"Attendance is already marked as {todayAttendance.Status}. Check-in is not allowed.";

                return RedirectToAction(nameof(Index));
            }

            if (todayAttendance != null)
            {
                if (todayAttendance.CheckInTime != null)
                {
                    TempData["Error"] = "Check In already completed today.";
                    return RedirectToAction(nameof(Index));
                }

                todayAttendance.Status = "P";
                todayAttendance.AttendanceValue =
                    hasApprovedHalfDayLeave || todayAttendance.AttendanceValue == 0.5m
                        ? 0.5m
                        : 1m;
                todayAttendance.CheckInTime = DateTime.Now;
                todayAttendance.LocationType = locationType;

                await _attendanceRepository.SaveAsync();

                TempData["Success"] = $"Check In successful from {locationType}.";
                return RedirectToAction(nameof(Index));
            }

            var attendance = new AttendanceModel
            {
                EmployeeId = employee.Id,
                AttendanceDate = DateTime.Today,
                Status = "P",
                AttendanceValue = hasApprovedHalfDayLeave ? 0.5m : 1m,
                CheckInTime = DateTime.Now,
                LocationType = locationType,
                IsOffDayWork = isOffDay,
                OffDayType = isOffDay ? calendarStatus : null,
                CreatedOn = DateTime.Now,
            };

            await _attendanceRepository.AddAsync(attendance);
            await _attendanceRepository.SaveAsync();

            TempData["Success"] = $"Check In successful from {locationType}.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckOut()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(e =>
                e.ApplicationUserId == user.Id
            );

            if (employee == null)
            {
                TempData["Error"] = "Employee mapping not found.";
                return RedirectToAction(nameof(Index));
            }

            var calendarStatus = await GetCalendarStatusAsync(DateTime.Today);

            bool isOffDay = calendarStatus == "H" || calendarStatus == "WO";

            if (isOffDay)
            {
                var approvedOffDayRequest = await _offDayWorkRequestRepository
                    .Requests.AsNoTracking()
                    .AnyAsync(x =>
                        x.EmployeeId == employee.Id
                        && x.WorkDate.Date == DateTime.Today
                        && x.Status == "Approved"
                    );

                if (!approvedOffDayRequest)
                {
                    TempData["Error"] =
                        calendarStatus == "H"
                            ? "Today is a Holiday. Check-out is not available without approved off-day work permission."
                            : "Today is a Weekly Off. Check-out is not available without approved off-day work permission.";

                    return RedirectToAction(nameof(Index));
                }
            }

            var approvedLeaveValue = await GetApprovedLeaveDayValueAsync(
     employee.Id,
     DateTime.Today
 );

            if (approvedLeaveValue >= 1m)
            {
                TempData["Error"] = "You are on full-day approved leave today. Check-out is not allowed.";
                return RedirectToAction(nameof(Index));
            }

            var attendance = await _attendanceRepository.Attendances.FirstOrDefaultAsync(a =>
                a.EmployeeId == employee.Id && a.AttendanceDate.Date == DateTime.Today
            );

            if (attendance?.CheckInTime == null)
            {
                TempData["Error"] = "Check In first.";
                return RedirectToAction(nameof(Index));
            }

            if (attendance.Status == "L")
            {
                TempData["Error"] = "You are on leave today. Check-out is not allowed.";
                return RedirectToAction(nameof(Index));
            }

            if (attendance.CheckOutTime != null)
            {
                TempData["Error"] = "Already checked out.";
                return RedirectToAction(nameof(Index));
            }
            bool hasSubmittedDwr = await _dailyWorkReportRepository.ExistsForDateAsync(
                employee.Id,
                DateTime.Today
            );
            if (!hasSubmittedDwr)
            {
                TempData["Error"] =
                    "You must submit your Daily Work Report for today before checking out.";
                return RedirectToAction(nameof(Index));
            }

            attendance.CheckOutTime = DateTime.Now;

            await _attendanceRepository.SaveAsync();

            TempData["Success"] = "Check Out successful.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddAttendanceEntry(
    string? entryType,
    string? message,
    string? siteOrClient,
    TimeSpan? requestedCheckIn,
    TimeSpan? requestedCheckOut)
        {
            IActionResult Error(string error)
            {
                TempData["Error"] = error;
                return RedirectToAction(nameof(Index));
            }

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return Challenge();

            var employee = await _employeeRepository.Employees.AsNoTracking()
                .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);
            if (employee == null)
                return Forbid();

            bool isNote = entryType is "Site Visit" or "Working From Home"
                or "Late Arrival" or "Stepped Out for Work" or "General / Other";
            bool isCorrection = entryType is "Missed Check-in" or "Missed Check-out"
                or "Missed Both" or "Incorrect Recorded Time";

            if (!ModelState.IsValid || (!isNote && !isCorrection))
                return Error("Select a valid attendance entry type and enter valid times.");

            message = message?.Trim();
            if (string.IsNullOrEmpty(message) || message.Length > 500)
                return Error("Enter a note or reason of up to 500 characters.");

            siteOrClient = entryType == "Site Visit" ? siteOrClient?.Trim() : null;
            if (siteOrClient?.Length > 150)
                return Error("Site / Client cannot exceed 150 characters.");

            var today = DateTime.Today;
            var attendance = await _attendanceRepository.Attendances.AsNoTracking()
                .FirstOrDefaultAsync(x => x.EmployeeId == employee.Id &&
                                           x.AttendanceDate.Date == today);

            DateTime? checkIn = null;
            DateTime? checkOut = null;

            if (isNote)
            {
                if (attendance?.CheckInTime == null || attendance.Status == "L")
                    return Error("Check in before adding an attendance note.");
            }
            else
            {
                bool alreadyPending = await _context.AttendanceEntries.AnyAsync(x =>
                    x.EmployeeId == employee.Id &&
                    x.AttendanceDate == today &&
                    x.Status == "Pending");

                if (alreadyPending || attendance?.LateCheckoutRequestStatus == "Pending")
                    return Error("You already have a pending correction request for today.");

                if (entryType == "Missed Check-in")
                {
                    if (attendance?.CheckInTime != null || !requestedCheckIn.HasValue)
                        return Error("Missed Check-in requires a missing check-in and a requested time.");

                    requestedCheckOut = null;
                }
                else if (entryType == "Missed Check-out")
                {
                    if (attendance?.CheckInTime == null || attendance.CheckOutTime != null ||
                        !requestedCheckOut.HasValue)
                        return Error("Missed Check-out requires a recorded check-in and a requested checkout time.");

                    requestedCheckIn = null;
                }
                else if (entryType == "Missed Both")
                {
                    if (attendance?.CheckInTime != null || attendance?.CheckOutTime != null ||
                        !requestedCheckIn.HasValue || !requestedCheckOut.HasValue)
                        return Error("Missed Both requires both recorded times to be missing and both requested times.");
                }
                else if ((attendance?.CheckInTime == null && attendance?.CheckOutTime == null) ||
                         (!requestedCheckIn.HasValue && !requestedCheckOut.HasValue))
                {
                    return Error("Select a recorded time to correct and enter its replacement.");
                }

                static bool InvalidTime(TimeSpan? time) =>
                    time.HasValue && (time.Value < TimeSpan.Zero || time.Value >= TimeSpan.FromDays(1));

                if (InvalidTime(requestedCheckIn) || InvalidTime(requestedCheckOut))
                    return Error("Enter times within the selected day.");

                checkIn = requestedCheckIn.HasValue ? today.Add(requestedCheckIn.Value) : null;
                checkOut = requestedCheckOut.HasValue ? today.Add(requestedCheckOut.Value) : null;

                if (checkIn > DateTime.Now || checkOut > DateTime.Now)
                    return Error("Requested times cannot be in the future.");

                var effectiveCheckIn = checkIn ?? attendance?.CheckInTime;
                var effectiveCheckOut = checkOut ?? attendance?.CheckOutTime;

                if (effectiveCheckIn.HasValue && effectiveCheckOut.HasValue &&
                    effectiveCheckOut <= effectiveCheckIn)
                    return Error("Check-out must be later than check-in.");
            }

            _context.AttendanceEntries.Add(new AttendanceEntryModel
            {
                EmployeeId = employee.Id,
                AttendanceId = attendance?.Id,
                AttendanceDate = today,
                EntryType = entryType!,
                Message = message,
                SiteOrClient = siteOrClient,
                RequestedCheckIn = checkIn,
                RequestedCheckOut = checkOut,
                Status = isNote ? "Note" : "Pending",
                CreatedByUserId = user.Id,
                CreatedOn = DateTime.Now
            });

            await _context.SaveChangesAsync();

            TempData["Success"] = isNote
                ? "Attendance note saved."
                : "Attendance correction request recorded as pending.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddRemark(string? remark)
        {
            if (string.IsNullOrWhiteSpace(remark))
            {
                TempData["Error"] = "Please enter an attendance remark.";
                return RedirectToAction(nameof(Index));
            }

            remark = remark.Trim();

            if (remark.Length > 500)
            {
                TempData["Error"] = "An attendance remark cannot exceed 500 characters.";
                return RedirectToAction(nameof(Index));
            }

            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(e =>
                e.ApplicationUserId == user.Id
            );

            if (employee == null)
            {
                TempData["Error"] = "Employee mapping not found.";
                return RedirectToAction(nameof(Index));
            }

            var attendance = await _attendanceRepository.Attendances.FirstOrDefaultAsync(a =>
                a.EmployeeId == employee.Id && a.AttendanceDate.Date == DateTime.Today
            );

            if (attendance?.CheckInTime == null || attendance.Status == "L")
            {
                TempData["Error"] = "Check in before adding an attendance remark.";
                return RedirectToAction(nameof(Index));
            }

            string entry = $"[{DateTime.Now:dd-MMM-yyyy hh:mm tt}] {remark}";

            attendance.Remarks = string.IsNullOrWhiteSpace(attendance.Remarks)
                ? entry
                : $"{attendance.Remarks}{Environment.NewLine}{entry}";

            await _attendanceRepository.SaveAsync();

            TempData["Success"] = "Attendance remark added.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RequestLateCheckoutCorrection(
            TimeSpan? requestedCheckOutTime,
            string? lateCheckoutReason
        )
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(e =>
                e.ApplicationUserId == user.Id
            );

            if (employee == null)
            {
                TempData["Error"] = "Employee mapping not found.";
                return RedirectToAction(nameof(Index));
            }

            if (!requestedCheckOutTime.HasValue)
            {
                TempData["Error"] = "Please enter the time you actually left.";
                return RedirectToAction(nameof(Index));
            }

            var reason = lateCheckoutReason?.Trim();

            if (string.IsNullOrWhiteSpace(reason))
            {
                TempData["Error"] = "Please provide a reason for the checkout correction request.";
                return RedirectToAction(nameof(Index));
            }

            if (reason.Length > 1000)
            {
                TempData["Error"] = "The correction reason cannot exceed 1000 characters.";
                return RedirectToAction(nameof(Index));
            }

            var attendance = await _attendanceRepository.Attendances.FirstOrDefaultAsync(a =>
                a.EmployeeId == employee.Id && a.AttendanceDate.Date == DateTime.Today
            );

            if (attendance == null || attendance.CheckOutTime == null)
            {
                TempData["Error"] = "Check out first before requesting a checkout-time correction.";
                return RedirectToAction(nameof(Index));
            }

            var requestedTime = attendance.AttendanceDate.Date.Add(requestedCheckOutTime.Value);

            if (attendance.CheckInTime.HasValue && requestedTime <= attendance.CheckInTime.Value)
            {
                TempData["Error"] = "Requested checkout time must be after your check-in time.";
                return RedirectToAction(nameof(Index));
            }

            if (requestedTime > attendance.CheckOutTime.Value)
            {
                TempData["Error"] =
                    "Requested checkout time cannot be later than the recorded checkout time.";
                return RedirectToAction(nameof(Index));
            }

            if (attendance.LateCheckoutRequestStatus == "Pending")
            {
                TempData["Error"] = "Your checkout-time correction request is already pending.";
                return RedirectToAction(nameof(Index));
            }

            attendance.RequestedCheckOutTime = requestedTime;
            attendance.LateCheckoutReason = reason;
            attendance.LateCheckoutRequestedOn = DateTime.Now;
            attendance.LateCheckoutRequestStatus = "Pending";
            attendance.LateCheckoutResolvedOn = null;
            attendance.LateCheckoutResolvedByUserId = null;
            attendance.LateCheckoutResolutionNote = null;

            await _attendanceRepository.SaveAsync();

            TempData["Success"] = "Checkout correction request submitted. Admin/HR will review it.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> SyncLeaveAttendance(
            int? financialYear = null,
            int? month = null,
            int? year = null,
            string? returnTo = null
        )
        {
            int targetFinancialYear;
            if (financialYear.HasValue)
            {
                targetFinancialYear = financialYear.Value;
            }
            else if (month.HasValue || year.HasValue)
            {
                int targetMonth = month ?? DateTime.Today.Month;
                int calendarYear = year ?? DateTime.Today.Year;
                targetFinancialYear = targetMonth < 4 ? calendarYear - 1 : calendarYear;
            }
            else
            {
                targetFinancialYear =
                    DateTime.Today.Month < 4 ? DateTime.Today.Year - 1 : DateTime.Today.Year;
            }

            var result = await _leaveSyncService.SyncAllAsync(
                targetFinancialYear,
                new SyncRunRequest(
                    string.Equals(returnTo, "Summary", StringComparison.OrdinalIgnoreCase)
                        ? "Attendance Summary" : "Attendance Register",
                    User.Identity?.Name,
                    User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                )
            );
            TempData[result.Success ? "Success" : "Error"] = result.Message;

            if (string.Equals(returnTo, "Summary", StringComparison.OrdinalIgnoreCase))
            {
                return RedirectToAction(nameof(Summary), new { month, year });
            }

            return RedirectToAction(nameof(Register));
        }

        public async Task<IActionResult> Register(
            string? searchText,
            DateTime? fromDate,
            DateTime? toDate,
            string? statusFilter,
            string sortBy = "AttendanceDate",
            string sortOrder = "desc",
            int page = 1,
            int? departmentId = null,
            int? employeeId = null
        )
        {
            const int pageSize = 10;
            var today = DateTime.Today;

            sortBy = sortBy switch
            {
                "Employee" => "Employee",
                "Status" => "Status",
                "AttendanceValue" => "AttendanceValue",
                _ => "AttendanceDate",
            };
            sortOrder = string.Equals(sortOrder, "asc", StringComparison.OrdinalIgnoreCase)
                ? "asc"
                : "desc";
            statusFilter = NormalizeAttendanceStatusFilter(statusFilter);

            var effectiveFromDate = fromDate?.Date ?? new DateTime(today.Year, today.Month, 1);

            var effectiveToDate = toDate?.Date ?? today.Date;

            if (ModelState.IsValid && effectiveToDate < effectiveFromDate)
            {
                ModelState.AddModelError(nameof(toDate), "The end date must be on or after the start date.");
            }

            var employeeQuery = _employeeRepository
                .Employees.AsNoTracking()
                .Where(e => e.IsActive)
                .AsQueryable();

            ViewBag.Departments = await employeeQuery
                .Where(e => e.Department != null)
                .Select(e => e.Department!)
                .Distinct()
                .OrderBy(d => d.DepartmentName)
                .ThenBy(d => d.Id)
                .ToListAsync();
            ViewBag.DepartmentId = departmentId;
            ViewBag.EmployeeId = employeeId;

            searchText = searchText?.Trim();
            employeeQuery = FilterRegisterEmployees(employeeQuery, searchText, departmentId, employeeId);

            if (!ModelState.IsValid)
            {
                employeeQuery = employeeQuery.Where(e => false);
            }

            var employees = await employeeQuery
                .Include(e => e.Department)
                .OrderBy(e => e.FirstName)
                .ThenBy(e => e.LastName)
                .ToListAsync();

            var employeeIds = employees.Select(e => e.Id).ToHashSet();

            var attendanceRecords = await _attendanceRepository
                .Attendances.AsNoTracking()
                .Include(a => a.Employee)
                    .ThenInclude(e => e!.Department)
                .Where(a =>
                    employeeIds.Contains(a.EmployeeId)
                    && a.AttendanceDate.Date >= effectiveFromDate.Date
                    && a.AttendanceDate.Date <= effectiveToDate.Date
                )
                .ToListAsync();

            var displayRecords = await BuildDisplayAttendanceRecordsAsync(
                employees,
                attendanceRecords,
                effectiveFromDate,
                effectiveToDate,
                today
            );

            var halfDayRemainders = await GetHalfDayRemaindersAsync(displayRecords);
            ViewBag.HalfDayRemainders = halfDayRemainders;

            displayRecords = displayRecords
           .Where(a => MatchesRegisterStatus(a, statusFilter, halfDayRemainders))
           .ToList();

            var sortedRecords = sortBy switch
            {
                "Employee" => sortOrder == "asc"
                    ? displayRecords
                        .OrderBy(a => a.Employee?.FirstName)
                        .ThenBy(a => a.Employee?.LastName)
                        .ThenBy(a => a.AttendanceDate)
                        .ThenBy(a => a.Id)
                    : displayRecords
                        .OrderByDescending(a => a.Employee?.FirstName)
                        .ThenByDescending(a => a.Employee?.LastName)
                        .ThenByDescending(a => a.AttendanceDate)
                        .ThenByDescending(a => a.Id),

                "Status" => sortOrder == "asc"
                    ? displayRecords
                        .OrderBy(a => a.Status)
                        .ThenByDescending(a => a.AttendanceDate)
                        .ThenByDescending(a => a.Id)
                    : displayRecords
                        .OrderByDescending(a => a.Status)
                        .ThenByDescending(a => a.AttendanceDate)
                        .ThenByDescending(a => a.Id),

                "AttendanceValue" => sortOrder == "asc"
                    ? displayRecords
                        .OrderBy(a => a.AttendanceValue)
                        .ThenByDescending(a => a.AttendanceDate)
                        .ThenByDescending(a => a.Id)
                    : displayRecords
                        .OrderByDescending(a => a.AttendanceValue)
                        .ThenByDescending(a => a.AttendanceDate)
                        .ThenByDescending(a => a.Id),

                _ => sortOrder == "asc"
                    ? displayRecords
                        .OrderBy(a => a.AttendanceDate)
                        .ThenBy(a => a.Employee?.FirstName)
                        .ThenBy(a => a.Employee?.LastName)
                        .ThenBy(a => a.Id)
                    : displayRecords
                        .OrderByDescending(a => a.AttendanceDate)
                        .ThenBy(a => a.Employee?.FirstName)
                        .ThenBy(a => a.Employee?.LastName)
                        .ThenByDescending(a => a.Id),
            };

            var routeValues = new Dictionary<string, string>();

            if (!string.IsNullOrWhiteSpace(searchText))
            {
                routeValues["searchText"] = searchText;
            }

            if (fromDate.HasValue)
            {
                routeValues["fromDate"] = fromDate.Value.ToString("yyyy-MM-dd");
            }

            if (toDate.HasValue)
            {
                routeValues["toDate"] = toDate.Value.ToString("yyyy-MM-dd");
            }

            if (statusFilter != null)
            {
                routeValues["statusFilter"] = statusFilter;
            }

            if (employeeId.HasValue)
            {
                routeValues["employeeId"] = employeeId.Value.ToString();
            }

            if (departmentId.HasValue)
            {
                routeValues["departmentId"] = departmentId.Value.ToString();
            }

            routeValues["sortBy"] = sortBy;
            routeValues["sortOrder"] = sortOrder;

            page = page < 1 ? 1 : page;

            int totalRecords = displayRecords.Count;
            int totalPages = pageSize > 0 ? (int)Math.Ceiling(totalRecords / (double)pageSize) : 0;

            if (totalPages > 0 && page > totalPages)
            {
                page = totalPages;
            }

            var model = new PagedListViewModel<AttendanceModel>
            {
                Items = sortedRecords.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
                Pagination = new PaginationViewModel
                {
                    CurrentPage = page,
                    PageSize = pageSize,
                    TotalRecords = totalRecords,
                    RouteValues = routeValues,
                },
            };

            model.Pagination.ControllerName = "Attendance";
            model.Pagination.ActionName = nameof(Register);

            ViewBag.SearchText = searchText;
            ViewBag.FromDate = effectiveFromDate.ToString("yyyy-MM-dd");
            ViewBag.ToDate = effectiveToDate.ToString("yyyy-MM-dd");
            ViewBag.StatusFilter = statusFilter;
            ViewBag.SortBy = sortBy;
            ViewBag.SortOrder = sortOrder;

            return View(model);
        }

        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Edit(int id)
        {
            var attendance = await _attendanceRepository.GetByIdAsync(id);

            if (attendance == null)
            {
                return NotFound();
            }

            return View(attendance);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Edit(
            AttendanceModel model,
            string? lateCheckoutDecision,
            string? lateCheckoutResolutionNote
        )
        {
            var attendance = await _attendanceRepository.GetByIdAsync(model.Id);

            if (attendance == null)
            {
                return NotFound();
            }

            model.Employee = attendance.Employee;

            if (!ModelState.IsValid)
            {
                return View(model);
            }
            model.Status = (model.Status ?? "P").Trim().ToUpperInvariant();

            model.LeaveTypeCode = string.IsNullOrWhiteSpace(model.LeaveTypeCode)
                ? null
                : model.LeaveTypeCode.Trim().ToUpperInvariant();

            model.AttendanceValue = NormalizeAttendanceValue(model.AttendanceValue);

            if (model.AttendanceDate.Date > DateTime.Today)
            {
                ModelState.AddModelError(
                    "AttendanceDate",
                    "Attendance cannot be moved to a future date."
                );

                return View(model);
            }

            if (
                model.CheckInTime.HasValue
                && model.CheckOutTime.HasValue
                && model.CheckOutTime.Value < model.CheckInTime.Value
            )
            {
                ModelState.AddModelError(
                    "CheckOutTime",
                    "Check Out Time cannot be earlier than Check In Time."
                );

                return View(model);
            }

            bool duplicateExists = await _attendanceRepository.Attendances.AnyAsync(a =>
                a.EmployeeId == attendance.EmployeeId
                && a.AttendanceDate.Date == model.AttendanceDate.Date
                && a.Id != model.Id
            );

            if (duplicateExists)
            {
                ModelState.AddModelError(
                    "",
                    "Attendance already exists for this employee and date."
                );

                return View(model);
            }

            if (model.Status == "L")
            {
                string[] allowedLeaveTypes = { "PL", "BDL", "COMP" };

                if (string.IsNullOrWhiteSpace(model.LeaveTypeCode))
                {
                    ModelState.AddModelError("LeaveTypeCode", "Select a Leave Type.");
                }
                else if (!allowedLeaveTypes.Contains(model.LeaveTypeCode))
                {
                    ModelState.AddModelError("LeaveTypeCode", "Invalid Leave Type selected.");
                }
            }
            else
            {
                model.LeaveTypeCode = null;
            }

            if (
                !string.IsNullOrWhiteSpace(lateCheckoutDecision)
                && lateCheckoutDecision != "Pending"
                && lateCheckoutDecision != "Approved"
                && lateCheckoutDecision != "Rejected"
            )
            {
                ModelState.AddModelError("", "Invalid checkout correction decision.");
                return View(model);
            }

            if (!ModelState.IsValid)
            {
                return View(model);
            }

            bool leaveDetailsChanged =
                attendance.AttendanceDate.Date != model.AttendanceDate.Date
                || !string.Equals(
                    attendance.Status,
                    model.Status,
                    StringComparison.OrdinalIgnoreCase
                )
                || !string.Equals(
                    attendance.LeaveTypeCode,
                    model.LeaveTypeCode,
                    StringComparison.OrdinalIgnoreCase
                )
                || attendance.AttendanceValue != model.AttendanceValue;

            if (leaveDetailsChanged)
            {
                await ValidateApprovedLeaveConflictAsync(
                    attendance.EmployeeId, model.AttendanceDate, model.Status, model.AttendanceValue,
                    attendance.Id
                );

                if (!ModelState.IsValid)
                {
                    return View(model);
                }
            }

            await using var transaction = await _context.Database.BeginTransactionAsync();

            try
            {
                // Find only the SYNC application linked to this exact Attendance row.
                var linkedLeave = await _leaveApplicationRepository.LeaveApplications
    .FirstOrDefaultAsync(x =>
        x.SourceAttendanceId == attendance.Id
        && x.EmployeeId == attendance.EmployeeId
        && x.Status == "Approved"
    );

                // A cancelled application is never recreated or reactivated.
                if (leaveDetailsChanged && linkedLeave != null)
                {
                    var linkedLeaveType = await _context.LeaveTypes.FirstOrDefaultAsync(x =>
                        x.Id == linkedLeave.LeaveTypeId
                    );

                    if (linkedLeaveType == null)
                    {
                        await transaction.RollbackAsync();

                        TempData["Error"] = "Linked leave type was not found.";
                        return RedirectToAction(nameof(Register));
                    }

                    bool isCompOff = string.Equals(
                        linkedLeaveType.LeaveCode,
                        "COMP",
                        StringComparison.OrdinalIgnoreCase
                    );

                    // Reverse all active Comp-Off usage associated with this application.
                    if (isCompOff)
                    {
                        var usages = await _context
                            .CompOffUsages.Include(x => x.CompOffCredit)
                            .Where(x =>
                                x.LeaveApplicationId == linkedLeave.Id
                                && !x.IsReversed
                                && x.UsedDays > 0
                            )
                            .OrderByDescending(x => x.UsedOn)
                            .ThenByDescending(x => x.Id)
                            .ToListAsync();

                        if (!usages.Any() || usages.Any(x => x.CompOffCredit == null))
                        {
                            await transaction.RollbackAsync();

                            TempData["Error"] =
                                "Comp Off usage records or linked credits are missing. "
                                + "Attendance was not changed.";

                            return RedirectToAction(nameof(Register));
                        }

                        foreach (var usage in usages)
                        {
                            var credit = usage.CompOffCredit!;

                            credit.UsedDays = Math.Max(0m, credit.UsedDays - usage.UsedDays);

                            credit.Status =
                                credit.ExpiryDate.Date < DateTime.Today ? "Expired"
                                : credit.UsedDays >= credit.CreditDays ? "Used"
                                : "Available";

                            credit.UpdatedOn = DateTime.Now;

                            usage.UsedDays = 0m;
                            usage.IsReversed = true;
                            usage.ReversedOn = DateTime.Now;
                            usage.ReversedBy = User.Identity?.Name;
                        }
                    }

                    // Preserve day records as cancellation history.
                    var linkedDays = await _context
                        .LeaveApplicationDays.Where(x => x.LeaveApplicationId == linkedLeave.Id)
                        .ToListAsync();

                    foreach (
                        var leaveDay in linkedDays.Where(x =>
                            x.Status == "Active" || x.Status == "CancellationRequested"
                        )
                    )
                    {
                        leaveDay.Status = "Cancelled";
                        leaveDay.CancellationReviewedOn = DateTime.Now;
                        leaveDay.CancellationReviewedBy = User.Identity?.Name;
                        leaveDay.CancellationRemarks =
                            "Cancelled automatically because the source Attendance record was edited.";
                    }

                    // Retain the application and its SourceAttendanceId permanently.
                    linkedLeave.NumberOfDays = 0m;
                    linkedLeave.PaidDays = 0m;
                    linkedLeave.UnpaidDays = 0m;
                    linkedLeave.Status = "Cancelled";
                    linkedLeave.CancellationStatus = "Approved";
                    linkedLeave.CancellationReviewedOn = DateTime.Now;
                    linkedLeave.CancellationReviewedBy = User.Identity?.Name;
                    linkedLeave.CancellationRemarks =
                        "Cancelled automatically because the source Attendance record was edited.";
                }

                if (
                    attendance.LateCheckoutRequestStatus == "Pending"
                    && (lateCheckoutDecision == "Approved" || lateCheckoutDecision == "Rejected")
                )
                {
                    var currentUser = await _userManager.GetUserAsync(User);

                    attendance.LateCheckoutRequestStatus = lateCheckoutDecision;
                    attendance.LateCheckoutResolvedOn = DateTime.Now;
                    attendance.LateCheckoutResolvedByUserId = currentUser?.Id;
                    attendance.LateCheckoutResolutionNote = lateCheckoutResolutionNote?.Trim();
                }

                attendance.AttendanceDate = model.AttendanceDate;
                attendance.Status = model.Status;
                attendance.LeaveTypeCode = model.LeaveTypeCode;
                attendance.AttendanceValue = model.AttendanceValue;
                attendance.CheckInTime = model.CheckInTime;
                attendance.CheckOutTime = model.CheckOutTime;
                attendance.Remarks = model.Remarks;

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }

            await NotifyAttendanceChangedAsync(
                attendance.EmployeeId,
                attendance.AttendanceDate,
                attendance.Status,
                attendance.AttendanceValue,
                "Attendance Updated",
                "ManualAttendanceUpdated"
            );

            TempData["Success"] =
                attendance.LateCheckoutRequestStatus == "Approved"
                    ? "Attendance updated and checkout correction approved."
                : attendance.LateCheckoutRequestStatus == "Rejected"
                    ? "Attendance updated and checkout correction rejected."
                : "Attendance updated successfully.";

            return RedirectToAction(nameof(Register));
        }

        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> Details(int id)
        {
            var attendance = await _attendanceRepository
                .Attendances.Include(a => a.Employee)
                .FirstOrDefaultAsync(a => a.Id == id);

            if (attendance == null)
            {
                return NotFound();
            }

            return View(attendance);
        }

        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Delete(int id)
        {
            var attendance = await _attendanceRepository
                .Attendances.Include(a => a.Employee)
                .FirstOrDefaultAsync(a => a.Id == id);

            if (attendance == null)
            {
                return NotFound();
            }

            return View(attendance);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> DeleteConfirmed(int id)
        {
            var attendance = await _attendanceRepository.GetByIdAsync(id);

            if (attendance != null)
            {
                int employeeId = attendance.EmployeeId;
                DateTime attendanceDate = attendance.AttendanceDate;

                await _attendanceRepository.DeleteAsync(attendance);

                await _attendanceRepository.SaveAsync();

                await NotifyAttendanceDeletedAsync(employeeId, attendanceDate);
            }

            TempData["Success"] = "Attendance deleted successfully.";

            return RedirectToAction(nameof(Register));
        }

        [Authorize(Roles = "Admin,HR")]
        public IActionResult Dashboard()
        {
            return RedirectToAction("Index", "Dashboard", new { tab = "attendance" });
        }

        // [Authorize(Roles = "Admin,HR,Master")]
        // public async Task<IActionResult> Dashboard(int? day, int? month, int? year)
        // {
        //     var today = DateTime.Today;

        //     int selectedMonth = month ?? today.Month;
        //     int selectedYear = year ?? today.Year;

        //     int totalDays = DateTime.DaysInMonth(selectedYear, selectedMonth);

        //     DateTime? selectedDate = null;

        //     if (day.HasValue && day.Value >= 1 && day.Value <= totalDays)
        //     {
        //         selectedDate = new DateTime(selectedYear, selectedMonth, day.Value);
        //     }

        //     var employees = _employeeRepository
        //         .Employees.Where(e => e.IsActive)
        //         .OrderBy(e => e.FirstName)
        //         .ThenBy(e => e.LastName)
        //         .ToList();

        //     var attendanceRecords = _attendanceRepository
        //         .Attendances.Include(a => a.Employee)
        //         .Where(a =>
        //             a.AttendanceDate.Month == selectedMonth && a.AttendanceDate.Year == selectedYear
        //         )
        //         .ToList();

        //     var attendanceByEmployeeDate = attendanceRecords
        //         .GroupBy(a => (a.EmployeeId, Date: a.AttendanceDate.Date))
        //         .ToDictionary(
        //             g => g.Key,
        //             g =>
        //                 g.OrderByDescending(a => a.CheckInTime.HasValue)
        //                     .ThenByDescending(a => a.Id)
        //                     .First()
        //         );

        //     var displayAttendanceRecords = new List<AttendanceModel>();

        //     foreach (var employee in employees)
        //     {
        //         for (int calendarDay = 1; calendarDay <= totalDays; calendarDay++)
        //         {
        //             var date = new DateTime(selectedYear, selectedMonth, calendarDay);

        //             if (
        //                 attendanceByEmployeeDate.TryGetValue(
        //                     (employee.Id, date.Date),
        //                     out var record
        //                 )
        //             )
        //             {
        //                 displayAttendanceRecords.Add(record);
        //                 continue;
        //             }

        //             if (!IsEligibleDashboardAttendanceDate(employee, date, today))
        //             {
        //                 continue;
        //             }

        //             var dayStatus = await _workingDayService.GetDayStatusAsync(date);
        //             string? status = dayStatus switch
        //             {
        //                 "Holiday" => "H",
        //                 "WeeklyOff" => "WO",
        //                 "Working" => "M",
        //                 _ => null,
        //             };

        //             if (status == null)
        //             {
        //                 continue;
        //             }

        //             displayAttendanceRecords.Add(
        //                 new AttendanceModel
        //                 {
        //                     EmployeeId = employee.Id,
        //                     Employee = employee,
        //                     AttendanceDate = date,
        //                     Status = status,
        //                     AttendanceValue = 0,
        //                     Remarks = status switch
        //                     {
        //                         "H" => "Holiday",
        //                         "WO" => "Weekly off",
        //                         _ => "Missing attendance",
        //                     },
        //                 }
        //             );
        //         }
        //     }

        //     var monthStart = new DateTime(selectedYear, selectedMonth, 1);
        //     var monthEnd = new DateTime(selectedYear, selectedMonth, totalDays);
        //     var defaultSummaryDate =
        //         monthStart > today ? monthStart
        //         : monthEnd > today ? today
        //         : monthEnd;

        //     DateTime summaryDate = selectedDate ?? defaultSummaryDate;

        //     var summaryRecords = displayAttendanceRecords
        //         .Where(a => a.AttendanceDate.Date == summaryDate.Date)
        //         .ToList();

        //     var missingEmployeeIds = summaryRecords
        //         .Where(a => a.Status == "M")
        //         .Select(a => a.EmployeeId)
        //         .Distinct()
        //         .ToHashSet();

        //     var vm = new AttendanceDashboardViewModel
        //     {
        //         Month = selectedMonth,
        //         Year = selectedYear,
        //         TotalDays = totalDays,
        //         SummaryDate = summaryDate,
        //         TotalActiveEmployees = employees.Count,
        //     };

        //     foreach (var employee in employees)
        //     {
        //         var employeeAttendance = new EmployeeAttendanceViewModel
        //         {
        //             EmployeeId = employee.Id,
        //             EmployeeCode = employee.EmployeeCode ?? string.Empty,
        //             EmployeeName = employee.FullName,
        //         };

        //         for (int calendarDay = 1; calendarDay <= totalDays; calendarDay++)
        //         {
        //             var record = displayAttendanceRecords.FirstOrDefault(a =>
        //                 a.EmployeeId == employee.Id && a.AttendanceDate.Day == calendarDay
        //             );

        //             string status = record?.Status ?? "";

        //             employeeAttendance.DailyStatus[calendarDay] = status;

        //             switch (status)
        //             {
        //                 case "P":
        //                     employeeAttendance.PresentCount++;
        //                     break;

        //                 case "A":
        //                     employeeAttendance.AbsentCount++;
        //                     break;

        //                 case "M":
        //                     employeeAttendance.MissingCount++;
        //                     break;

        //                 case "L":
        //                     employeeAttendance.LeaveCount++;
        //                     break;

        //                 case "H":
        //                     employeeAttendance.HolidayCount++;
        //                     break;

        //                 case "WO":
        //                     employeeAttendance.WeekOffCount++;
        //                     break;

        //                 case "OD":
        //                     employeeAttendance.OnDutyCount++;
        //                     break;
        //             }
        //         }

        //         vm.Employees.Add(employeeAttendance);
        //     }

        //     vm.PresentToday = summaryRecords.Count(a => a.Status == "P");
        //     vm.AbsentToday = summaryRecords.Count(a => a.Status == "A");
        //     vm.OnLeaveToday = summaryRecords.Count(a => a.Status == "L");
        //     vm.OnDutyToday = summaryRecords.Count(a => a.Status == "OD");
        //     vm.NotMarkedToday = missingEmployeeIds.Count;

        //     vm.MissingCheckoutCount = summaryRecords.Count(a =>
        //         a.CheckInTime.HasValue && !a.CheckOutTime.HasValue
        //     );

        //     vm.AttendancePercentage =
        //         employees.Count > 0
        //             ? Math.Round((decimal)vm.PresentToday / employees.Count * 100, 2)
        //             : 0;

        //     vm.StatusBuckets = BuildAttendanceBuckets(
        //         new List<AttendanceDashboardBucket>
        //         {
        //             new()
        //             {
        //                 Label = "Present",
        //                 Count = vm.PresentToday,
        //                 CssClass = "bucket-success",
        //             },
        //             new()
        //             {
        //                 Label = "Absent",
        //                 Count = vm.AbsentToday,
        //                 CssClass = "bucket-danger",
        //             },
        //             new()
        //             {
        //                 Label = "Leave",
        //                 Count = vm.OnLeaveToday,
        //                 CssClass = "bucket-warning",
        //             },
        //             new()
        //             {
        //                 Label = "On Duty",
        //                 Count = vm.OnDutyToday,
        //                 CssClass = "bucket-info",
        //             },
        //             new()
        //             {
        //                 Label = "Missing",
        //                 Count = vm.NotMarkedToday,
        //                 CssClass = "bucket-danger",
        //             },
        //         }
        //     );

        //     vm.MonthlyStatusBuckets = BuildAttendanceBuckets(
        //         new List<AttendanceDashboardBucket>
        //         {
        //             new()
        //             {
        //                 Label = "Present",
        //                 Count = vm.Employees.Sum(x => x.PresentCount),
        //                 CssClass = "bucket-success",
        //             },
        //             new()
        //             {
        //                 Label = "Absent",
        //                 Count = vm.Employees.Sum(x => x.AbsentCount),
        //                 CssClass = "bucket-danger",
        //             },
        //             new()
        //             {
        //                 Label = "Missing",
        //                 Count = vm.Employees.Sum(x => x.MissingCount),
        //                 CssClass = "bucket-danger",
        //             },
        //             new()
        //             {
        //                 Label = "Leave",
        //                 Count = vm.Employees.Sum(x => x.LeaveCount),
        //                 CssClass = "bucket-warning",
        //             },
        //             new()
        //             {
        //                 Label = "Holiday",
        //                 Count = vm.Employees.Sum(x => x.HolidayCount),
        //                 CssClass = "bucket-info",
        //             },
        //             new()
        //             {
        //                 Label = "Week Off",
        //                 Count = vm.Employees.Sum(x => x.WeekOffCount),
        //                 CssClass = "bucket-neutral",
        //             },
        //             new()
        //             {
        //                 Label = "On Duty",
        //                 Count = vm.Employees.Sum(x => x.OnDutyCount),
        //                 CssClass = "bucket-info",
        //             },
        //         }
        //     );

        //     for (int calendarDay = 1; calendarDay <= totalDays; calendarDay++)
        //     {
        //         var dayRecords = displayAttendanceRecords
        //             .Where(a => a.AttendanceDate.Day == calendarDay)
        //             .ToList();

        //         int dayPresent = dayRecords.Count(a => a.Status == "P");

        //         vm.DayTrends.Add(
        //             new AttendanceDashboardDayTrend
        //             {
        //                 Day = calendarDay,
        //                 PresentCount = dayPresent,
        //                 LeaveCount = dayRecords.Count(a => a.Status == "L"),
        //                 AbsentCount = dayRecords.Count(a => a.Status == "A"),
        //                 NotMarkedCount = dayRecords.Count(a => a.Status == "M"),
        //                 PresentPercent =
        //                     employees.Count > 0
        //                         ? Math.Round((decimal)dayPresent / employees.Count * 100, 2)
        //                         : 0,
        //             }
        //         );
        //     }

        //     vm.NotMarkedEmployees = summaryRecords
        //         .Where(a => a.Status == "M" && a.Employee != null)
        //         .OrderBy(a => a.Employee!.FirstName)
        //         .Take(8)
        //         .Select(a =>
        //             ToAttendanceDashboardListItem(
        //                 a.Employee!,
        //                 "Missing",
        //                 summaryDate.ToString("dd-MMM-yyyy")
        //             )
        //         )
        //         .ToList();

        //     vm.OnLeaveEmployees = summaryRecords
        //         .Where(a => a.Status == "L")
        //         .OrderBy(a => a.Employee!.FirstName)
        //         .Take(8)
        //         .Select(a => ToAttendanceDashboardListItem(a.Employee!, "Leave", a.Remarks))
        //         .ToList();

        //     vm.MissingCheckoutEmployees = summaryRecords
        //         .Where(a => a.CheckInTime.HasValue && !a.CheckOutTime.HasValue)
        //         .OrderBy(a => a.Employee!.FirstName)
        //         .Take(8)
        //         .Select(a =>
        //             ToAttendanceDashboardListItem(
        //                 a.Employee!,
        //                 "Missing checkout",
        //                 a.CheckInTime?.ToString("hh:mm tt")
        //             )
        //         )
        //         .ToList();

        //     ViewBag.SelectedDay = day;
        //     ViewBag.SelectedMonth = selectedMonth;
        //     ViewBag.SelectedYear = selectedYear;
        //     ViewBag.SelectedDate = selectedDate;
        //     ViewBag.IsDailyView = selectedDate.HasValue;

        //     ViewBag.DailyAttendance = selectedDate.HasValue
        //         ? summaryRecords
        //             .OrderBy(a => a.Employee!.FirstName)
        //             .ThenBy(a => a.Employee!.LastName)
        //             .ToList()
        //         : new List<AttendanceModel>();

        //     return View(vm);
        // }

        // private static List<AttendanceDashboardBucket> BuildAttendanceBuckets(
        //     List<AttendanceDashboardBucket> buckets
        // )
        // {
        //     int total = buckets.Sum(x => x.Count);

        //     foreach (var bucket in buckets)
        //     {
        //         bucket.Percent =
        //             total == 0 ? 0 : Math.Round((decimal)bucket.Count / total * 100, 2);
        //     }

        //     return buckets;
        // }

        private static bool IsEligibleDashboardAttendanceDate(
            EmployeeModel employee,
            DateTime date,
            DateTime today
        )
        {
            if (date.Date > today.Date)
            {
                return false;
            }

            if (employee.JoiningDate.Date > date.Date)
            {
                return false;
            }

            if (
                employee.LastWorkingDate.HasValue
                && employee.LastWorkingDate.Value.Date < date.Date
            )
            {
                return false;
            }

            return true;
        }

        private async Task<Dictionary<int, (decimal PaidLeave, decimal UnpaidLeave, decimal Absent)>>
         GetHalfDayRemaindersAsync(IEnumerable<AttendanceModel> displayRecords)
        {
            var halfDayRows = displayRecords
                   .Where(a => a.Id > 0 && a.Status == "P" && a.AttendanceValue == 0.5m)
                   .ToList();

            var leaveByEmployee = new Dictionary<int, List<AttendanceSummaryLeaveInput>>();
            var halfDayRemainders = new Dictionary<int,
                (decimal PaidLeave, decimal UnpaidLeave, decimal Absent)>();

            if (halfDayRows.Count > 0)
            {
                var halfDayEmployeeIds = halfDayRows
                .Select(a => a.EmployeeId)
                .Distinct()
                .ToList();
                var firstDate = halfDayRows.Min(a => a.AttendanceDate.Date);
                var endExclusive = halfDayRows.Max(a => a.AttendanceDate.Date).AddDays(1);

                var approvedLeaves = await _leaveApplicationRepository.LeaveApplications
                    .AsNoTracking()
                    .Include(l => l.LeaveDays)
                    .Where(l => l.Status == "Approved"
                && halfDayEmployeeIds.Contains(l.EmployeeId)
                && l.FromDate < endExclusive
                && l.ToDate >= firstDate)
                    .ToListAsync();

                leaveByEmployee = approvedLeaves
                    .GroupBy(l => l.EmployeeId)
                    .ToDictionary(g => g.Key, g => g.Select(l => new AttendanceSummaryLeaveInput
                    {
                        FromDate = l.FromDate,
                        ToDate = l.ToDate,
                        NumberOfDays = l.NumberOfDays,
                        PaidDays = l.PaidDays,
                        IsHalfDay = l.IsHalfDay,
                        LeaveDays = l.LeaveDays.Select(d => new AttendanceSummaryLeaveDayInput
                        {
                            LeaveDate = d.LeaveDate,
                            DayValue = d.DayValue,
                            PaidDays = d.PaidDays,
                            Status = d.Status,
                        }).ToList(),
                    }).ToList());

                foreach (var row in halfDayRows)
                {
                    var date = row.AttendanceDate.Date;
                    var leaveForDate = leaveByEmployee.TryGetValue(row.EmployeeId, out var leaves)
                        ? leaves.Where(l => l.FromDate.Date <= date && l.ToDate.Date >= date)
                            .Select(l => AttendanceSummaryCalculator.GetApprovedLeaveForDate(l, date))
                            .ToList()
                        : new List<(decimal DayValue, decimal PaidDays)>();

                    var leaveValue = Math.Min(0.5m, leaveForDate.Sum(l => l.DayValue));
                    var paidValue = Math.Min(leaveValue, leaveForDate.Sum(l => l.PaidDays));

                    halfDayRemainders[row.Id] = (paidValue, leaveValue - paidValue, 0.5m - leaveValue);
                }
            }

            return halfDayRemainders;
        }

        private static bool MatchesRegisterStatus(
    AttendanceModel attendance,
    string? statusFilter,
    IReadOnlyDictionary<int, (decimal PaidLeave, decimal UnpaidLeave, decimal Absent)> halfDayRemainders
)
        {
            return statusFilter == null
                || attendance.Status == statusFilter
                || (halfDayRemainders.TryGetValue(attendance.Id, out var remainder)
                    && ((statusFilter == "A" && remainder.Absent > 0m)
                        || (statusFilter == "L" && remainder.PaidLeave + remainder.UnpaidLeave > 0m)));
        }

        private static IQueryable<EmployeeModel> FilterRegisterEmployees(
            IQueryable<EmployeeModel> employees,
            string? searchText,
            int? departmentId,
            int? employeeId
        )
        {
            if (employeeId.HasValue)
                employees = employees.Where(e => e.Id == employeeId.Value);

            if (departmentId.HasValue)
                employees = employees.Where(e => e.DepartmentId == departmentId.Value);

            if (string.IsNullOrWhiteSpace(searchText))
                return employees;

            var nameSearch = string.Join(" ", searchText.Split(
                (char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return employees.Where(e =>
                (e.EmployeeCode ?? "").Contains(searchText)
                || ((e.FirstName ?? "") + " " + (e.LastName ?? "")).Contains(nameSearch)
                || ((e.FirstName ?? "") + " " + (e.MiddleName ?? "") + " " + (e.LastName ?? ""))
                    .Replace("  ", " ").Contains(nameSearch)
                || (e.MobileNumber ?? "").Contains(searchText)
                || (e.OfficialEmail ?? "").Contains(searchText)
            );
        }

        private async Task<List<AttendanceModel>> BuildDisplayAttendanceRecordsAsync(
            IReadOnlyCollection<EmployeeModel> employees,
            IReadOnlyCollection<AttendanceModel> attendanceRecords,
            DateTime fromDate,
            DateTime toDate,
            DateTime today
        )
        {
            var attendanceByEmployeeDate = attendanceRecords
                .GroupBy(a => (a.EmployeeId, Date: a.AttendanceDate.Date))
                .ToDictionary(
                    g => g.Key,
                    g =>
                        g.OrderByDescending(a => a.CheckInTime.HasValue)
                            .ThenByDescending(a => a.Id)
                            .First()
                );

            var displayRecords = new List<AttendanceModel>();

            foreach (var employee in employees)
            {
                var employeeStart =
                    employee.JoiningDate.Date > fromDate.Date
                        ? employee.JoiningDate.Date
                        : fromDate.Date;

                var employeeEnd =
                    employee.LastWorkingDate.HasValue
                    && employee.LastWorkingDate.Value.Date < toDate.Date
                        ? employee.LastWorkingDate.Value.Date
                        : toDate.Date;

                for (var date = employeeStart; date <= employeeEnd; date = date.AddDays(1))
                {
                    if (
                        attendanceByEmployeeDate.TryGetValue(
                            (employee.Id, date.Date),
                            out var record
                        )
                    )
                    {
                        displayRecords.Add(record);
                        continue;
                    }

                    if (!IsEligibleDashboardAttendanceDate(employee, date, today))
                    {
                        continue;
                    }

                    var dayStatus = await _workingDayService.GetDayStatusAsync(date);
                    string? status = dayStatus switch
                    {
                        "Holiday" => "H",
                        "WeeklyOff" => "WO",
                        "Working" => "M",
                        _ => null,
                    };

                    if (status == null)
                    {
                        continue;
                    }

                    displayRecords.Add(
                        new AttendanceModel
                        {
                            EmployeeId = employee.Id,
                            Employee = employee,
                            AttendanceDate = date,
                            Status = status,
                            AttendanceValue = 0m,
                            Remarks = status switch
                            {
                                "H" => "Holiday",
                                "WO" => "Weekly off",
                                _ => "Missing attendance",
                            },
                        }
                    );
                }
            }

            return displayRecords;
        }

        // private static AttendanceDashboardListItem ToAttendanceDashboardListItem(
        //     EmployeeModel employee,
        //     string badge,
        //     string? meta
        // )
        // {
        //     return new AttendanceDashboardListItem
        //     {
        //         EmployeeId = employee.Id,
        //         EmployeeName = employee.FullName,
        //         EmployeeCode = employee.EmployeeCode ?? string.Empty,
        //         Badge = badge,
        //         Meta = meta,
        //     };
        // }

        private static string GetAttendanceStatusText(string? status)
        {
            return status switch
            {
                "P" or "Present" => "Present",
                "A" or "Absent" => "Absent",
                "M" or "Missing" => "Missing",
                "L" or "Leave" => "Leave",
                "H" or "Holiday" => "Holiday",
                "WO" or "WeekOff" or "Weekly Off" => "Week Off",
                "OD" or "On Duty" => "On Duty",
                _ => string.IsNullOrWhiteSpace(status) ? "-" : status,
            };
        }

        private static string? NormalizeAttendanceStatusFilter(string? statusFilter)
        {
            return statusFilter switch
            {
                "P" or "A" or "M" or "L" or "H" or "WO" or "OD" => statusFilter,
                _ => null,
            };
        }

        private async Task<string?> GetCalendarStatusAsync(DateTime date)
        {
            var dayStatus = await _workingDayService.GetDayStatusAsync(date);

            return dayStatus switch
            {
                "Holiday" => "H",
                "WeeklyOff" => "WO",
                _ => null,
            };
        }

        private async Task<decimal> GetApprovedLeaveDayValueAsync(int employeeId, DateTime date)
        {
            var day = date.Date;
            var nextDay = day.AddDays(1);

            var approvedLeaves = await _leaveApplicationRepository.LeaveApplications
                .AsNoTracking()
                .Include(l => l.LeaveDays)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate < nextDay
                    && l.ToDate >= day
                )
                .ToListAsync();

            var leaveValue = approvedLeaves.Sum(leave =>
    leave.LeaveDays.Count > 0
        ? LeaveUsageCalculator.GetUsage(leave, day, day).Days
        : leave.NumberOfDays <= 0m
            ? 0m
            : leave.IsHalfDay ? 0.5m : 1m
);

            return Math.Min(1m, leaveValue);
        }

        private async Task ValidateApprovedLeaveConflictAsync(
            int employeeId, DateTime date, string status, decimal attendanceValue,
            int? sourceAttendanceId = null
        )
        {
            if (status == "L")
            {
                return;
            }

            var leaveApplications = await _leaveApplicationRepository
                .LeaveApplications.Include(x => x.LeaveDays)
                .Where(l =>
                    l.EmployeeId == employeeId
                    && l.Status == "Approved"
                    && l.FromDate.Date <= date.Date
                    && l.ToDate.Date >= date.Date
                    && (!sourceAttendanceId.HasValue || l.SourceAttendanceId != sourceAttendanceId)
                )
                .ToListAsync();

            decimal approvedValue = leaveApplications.Sum(l =>
                l.LeaveDays.Count > 0
                    ? l.LeaveDays
                        .Where(d => d.LeaveDate.Date == date.Date
                            && (d.Status == "Active" || d.Status == "CancellationRequested"))
                        .Sum(d => d.DayValue)
                    : l.NumberOfDays <= 0m ? 0m : l.IsHalfDay ? 0.5m : 1m
            );

            bool canShareDay = (status is "A" or "P" or "OD") && approvedValue + attendanceValue <= 1m;
            if (approvedValue > 0m && !canShareDay)
            {
                ModelState.AddModelError(
                    "",
                    "Approved leave overlaps this attendance entry. Cancel the overlapping leave dates first, or enter a compatible half day."
                );
            }
        }

        private static decimal NormalizeAttendanceValue(decimal value)
        {
            return value == 0.5m ? 0.5m : 1m;
        }

        private async Task NotifyAttendanceChangedAsync(
            int employeeId,
            DateTime attendanceDate,
            string status,
            decimal attendanceValue,
            string title,
            string notificationType
        )
        {
            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == employeeId);

            if (string.IsNullOrWhiteSpace(employee?.ApplicationUserId))
            {
                return;
            }

            await _notificationService.CreateAsync(
                employee.ApplicationUserId,
                title,
                $"Your attendance for {attendanceDate:dd-MMM-yyyy} is marked as {status} ({attendanceValue:0.##} day).",
                notificationType,
                "Attendance",
                employeeId,
                "/Attendance/MyMonthly"
            );
        }

        private async Task NotifyAttendanceDeletedAsync(int employeeId, DateTime attendanceDate)
        {
            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == employeeId);

            if (string.IsNullOrWhiteSpace(employee?.ApplicationUserId))
            {
                return;
            }

            await _notificationService.CreateAsync(
                employee.ApplicationUserId,
                "Attendance Deleted",
                $"Your attendance record for {attendanceDate:dd-MMM-yyyy} was deleted.",
                "ManualAttendanceDeleted",
                "Attendance",
                employeeId,
                "/Attendance/MyMonthly"
            );
        }

        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> ExportExcel(
            string? searchText,
            DateTime? fromDate,
            DateTime? toDate,
            string? statusFilter,
            int? departmentId = null,
            int? employeeId = null
        )
        {
            statusFilter = NormalizeAttendanceStatusFilter(statusFilter);
            var today = DateTime.Today;
            var effectiveFromDate = fromDate?.Date ?? new DateTime(today.Year, today.Month, 1);

            var effectiveToDate = toDate?.Date ?? today.Date;

            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            if (effectiveToDate < effectiveFromDate)
            {
                return BadRequest("The end date must be on or after the start date.");
            }

            var employeeQuery = _employeeRepository
                .Employees.AsNoTracking()
                .Include(e => e.Department)
                .Include(e => e.Designation)
                .Where(e => e.IsActive)
                .AsQueryable();

            searchText = searchText?.Trim();
            employeeQuery = FilterRegisterEmployees(employeeQuery, searchText, departmentId, employeeId);

            var employees = await employeeQuery
                .OrderBy(e => e.FirstName)
                .ThenBy(e => e.LastName)
                .ToListAsync();

            var employeeIds = employees.Select(e => e.Id).ToHashSet();

            var attendanceRecords = await _attendanceRepository
                .Attendances.AsNoTracking()
                .Include(a => a.Employee)
                .Where(a =>
                    employeeIds.Contains(a.EmployeeId)
                    && a.AttendanceDate.Date >= effectiveFromDate.Date
                    && a.AttendanceDate.Date <= effectiveToDate.Date
                )
                .ToListAsync();

            var displayRecords = await BuildDisplayAttendanceRecordsAsync(
     employees,
     attendanceRecords,
     effectiveFromDate,
     effectiveToDate,
     today
 );

            var halfDayRemainders = await GetHalfDayRemaindersAsync(displayRecords);

            var attendanceList = displayRecords
                .Where(a => MatchesRegisterStatus(a, statusFilter, halfDayRemainders))
                .OrderByDescending(a => a.AttendanceDate)
                .ThenBy(a => a.Employee?.FirstName)
                .ThenBy(a => a.Employee?.LastName)
                .ToList();

            using var workbook = new XLWorkbook();

            var worksheet = workbook.Worksheets.Add("Attendance");

            worksheet.Cell(1, 1).Value = "Employee Code";
            worksheet.Cell(1, 2).Value = "Employee Name";
            worksheet.Cell(1, 3).Value = "Department";
            worksheet.Cell(1, 4).Value = "Designation";
            worksheet.Cell(1, 5).Value = "Date";
            worksheet.Cell(1, 6).Value = "Status";
            worksheet.Cell(1, 7).Value = "Recorded  Day Value";
            worksheet.Cell(1, 8).Value = "Remarks";
            worksheet.Cell(1, 9).Value = "Created On";

            var headerRange = worksheet.Range("A1:I1");

            headerRange.Style.Font.Bold = true;
            headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

            int row = 2;

            foreach (var attendance in attendanceList)
            {
                worksheet.Cell(row, 1).Value = attendance.Employee?.EmployeeCode;

                worksheet.Cell(row, 2).Value =
                    $"{attendance.Employee?.FirstName} {attendance.Employee?.LastName}";

                worksheet.Cell(row, 3).Value = attendance.Employee?.Department?.DepartmentName;

                worksheet.Cell(row, 4).Value = attendance.Employee?.Designation?.DesignationName;

                worksheet.Cell(row, 5).Value = attendance.AttendanceDate;

                var statusText = GetAttendanceStatusText(attendance.Status);

                if (halfDayRemainders.TryGetValue(attendance.Id, out var remainder))
                {
                    var portions = new List<string> { "0.5 Present" };

                    if (remainder.PaidLeave > 0m)
                    {
                        portions.Add($"{remainder.PaidLeave:0.##} Paid Leave");
                    }

                    if (remainder.UnpaidLeave > 0m)
                    {
                        portions.Add($"{remainder.UnpaidLeave:0.##} Unpaid Leave");
                    }

                    if (remainder.Absent > 0m)
                    {
                        portions.Add($"{remainder.Absent:0.##} Absent");
                    }

                    statusText = string.Join(" + ", portions);
                }

                worksheet.Cell(row, 6).Value = statusText;

                worksheet.Cell(row, 7).Value = attendance.AttendanceValue;

                worksheet.Cell(row, 8).Value = attendance.Remarks;

                if (attendance.Id > 0)
                {
                    worksheet.Cell(row, 9).Value = attendance.CreatedOn;
                }
                else
                {
                    worksheet.Cell(row, 9).Value = string.Empty;
                }

                row++;
            }

            worksheet.Columns().AdjustToContents();
            worksheet.Column(5).Style.DateFormat.Format = "dd-MMM-yyyy";

            worksheet.Column(9).Style.DateFormat.Format = "dd-MMM-yyyy HH:mm";

            using var stream = new MemoryStream();

            workbook.SaveAs(stream);

            return File(
                stream.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Attendance_{DateTime.Now:yyyyMMdd}.xlsx"
            );
        }

        private async Task<decimal> GetPaidLeaveBalanceAsOfAsync(
            EmployeeModel employee,
            DateTime referenceDate
        )
        {
            DateTime fyStart = GetFinancialYearStart(referenceDate);
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            decimal earnedThisFy = GetPaidLeaveEntitlementAsOf(
                employee.JoiningDate,
                fyStart,
                fyEnd
            );

            decimal carryForwardDays =
                employee.JoiningDate.Date <= fyStart.Date
                    ? await _context
                        .LeaveBalances.AsNoTracking()
                        .Include(x => x.LeaveType)
                        .Where(x =>
                            x.EmployeeId == employee.Id
                            && x.LeaveYear == fyStart.Year
                            && x.LeaveType.IsPaidLeave
                            && x.LeaveType.LeaveCode != "COMP"
                            && x.LeaveType.LeaveCode != "BDL"
                        )
                        .SumAsync(x => (decimal?)x.CarryForwardDays)
                        ?? 0m
                    : 0m;

            var paidLeaveApplications = await _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Include(x => x.LeaveType)
                .Include(x => x.LeaveDays)
                .Where(x =>
                    x.EmployeeId == employee.Id
                    && x.FromDate.Date <= referenceDate.Date
                    && x.ToDate.Date >= fyStart.Date
                    && (
                        x.LeaveType == null
                        || x.LeaveType.LeaveCode == null
                        || (x.LeaveType.LeaveCode != "COMP" && x.LeaveType.LeaveCode != "BDL")
                    )
                )
                .ToListAsync();

            decimal paidUsed = paidLeaveApplications
              .Where(x => x.Status == "Approved")
              .Sum(x => LeaveUsageCalculator.GetUsage(x, fyStart, referenceDate).PaidDays);

            decimal balanceBeforePending = Math.Max(0, carryForwardDays + earnedThisFy - paidUsed);

            decimal pendingRequestedDays = paidLeaveApplications
    .Where(x => x.Status == "Pending" && x.FromDate.Date >= fyStart.Date)
    .Sum(x => x.NumberOfDays);

            decimal pendingReserved = Math.Min(pendingRequestedDays, balanceBeforePending);

            return Math.Max(0, balanceBeforePending - pendingReserved);
        }

        private static DateTime GetFinancialYearStart(DateTime referenceDate)
        {
            return referenceDate.Month >= FinancialYearStartMonth
                ? new DateTime(referenceDate.Year, FinancialYearStartMonth, FinancialYearStartDay)
                : new DateTime(
                    referenceDate.Year - 1,
                    FinancialYearStartMonth,
                    FinancialYearStartDay
                );
        }

        private static decimal GetPaidLeaveEntitlementAsOf(
            DateTime joiningDate,
            DateTime fyStart,
            DateTime referenceDate
        )
        {
            DateTime entitlementStart =
                joiningDate.Date > fyStart.Date
                    ? new DateTime(joiningDate.Year, joiningDate.Month, 1)
                    : fyStart.Date;

            DateTime referenceMonthStart = new DateTime(referenceDate.Year, referenceDate.Month, 1);

            if (entitlementStart > referenceMonthStart)
            {
                return 0m;
            }

            decimal entitlement = 0m;

            for (
                var monthStart = entitlementStart;
                monthStart <= referenceMonthStart;
                monthStart = monthStart.AddMonths(1)
            )
            {
                decimal credit = MonthlyPaidLeaveAccrual;

                if (joiningDate.Year == monthStart.Year && joiningDate.Month == monthStart.Month)
                {
                    credit = joiningDate.Day > 15 ? 1m : MonthlyPaidLeaveAccrual;
                }

                entitlement += credit;
            }

            return entitlement;
        }

        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> Summary(int? month, int? year)
        {
            int selectedMonth =
                month.HasValue && month.Value >= 1 && month.Value <= 12
                    ? month.Value
                    : DateTime.Today.Month;

            int selectedYear = year ?? DateTime.Today.Year;

            var summary = await _salaryAttendanceSummaryService.GetMonthlySummaryAsync(
                selectedMonth,
                selectedYear
            );

            ViewBag.Month = selectedMonth;
            ViewBag.Year = selectedYear;

            return View(summary);
        }

        #endregion Actions
    }
}

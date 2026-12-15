using AryamanBMS.Business.Interfaces;
using AryamanBMS.Extensions;
using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using AryamanBMS.Business.Services;
using AryamanBMS.Services.Interfaces;
using AryamanBMS.ViewModels;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.InkML;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Controllers
{
    [Authorize(Roles = "Admin,HR,Employee,Master")]
    public class LeaveApplicationController : Controller
    {
        #region Actions

        private readonly ILeaveApplicationRepository _leaveApplicationRepository;
        private readonly ILeaveTypeRepository _leaveTypeRepository;
        private readonly IEmployeeRepository _employeeRepository;
        private readonly IAttendanceRepository _attendanceRepository;
        private readonly ILeaveBalanceRepository _leaveBalanceRepository;
        private readonly ILeaveApplicationDayRepository _leaveApplicationDayRepository;

        private readonly UserManager<ApplicationUserModel> _userManager;
        private readonly ICompOffCreditRepository _compOffCreditRepository;
        private readonly ICompOffUsageRepository _compOffUsageRepository;
        private readonly INotificationService _notificationService;
        private readonly IWorkingDayService _workingDayService;

        private readonly ILeaveAttendanceSalarySyncService _leaveSyncService;
        private readonly ILogger<LeaveApplicationController> _logger;
        private const decimal AnnualPaidLeaveEntitlement = 18m;
        private const decimal MonthlyPaidLeaveAccrual = 1.5m;
        private const int FinancialYearStartMonth = 4;
        private const int FinancialYearStartDay = 1;

        public LeaveApplicationController(
            ILeaveApplicationRepository leaveApplicationRepository,
            ILeaveTypeRepository leaveTypeRepository,
            IEmployeeRepository employeeRepository,
            IAttendanceRepository attendanceRepository,
            ILeaveApplicationDayRepository leaveApplicationDayRepository,
            UserManager<ApplicationUserModel> userManager,
            ICompOffCreditRepository compOffCreditRepository,
            ICompOffUsageRepository compOffUsageRepository,
            ILeaveBalanceRepository leaveBalanceRepository,
            INotificationService notificationService,
            IWorkingDayService workingDayService,
            ILeaveAttendanceSalarySyncService leaveSyncService,
            ILogger<LeaveApplicationController> logger
        )
        {
            _leaveApplicationRepository = leaveApplicationRepository;
            _leaveTypeRepository = leaveTypeRepository;
            _employeeRepository = employeeRepository;
            _attendanceRepository = attendanceRepository;
            _leaveBalanceRepository = leaveBalanceRepository;
            _leaveApplicationDayRepository = leaveApplicationDayRepository;
            _userManager = userManager;
            _compOffCreditRepository = compOffCreditRepository;
            _compOffUsageRepository = compOffUsageRepository;
            _notificationService = notificationService;
            _workingDayService = workingDayService;
            _leaveSyncService = leaveSyncService;
            _logger = logger;
        }

        public async Task<IActionResult> Index(
            string? searchText,
            string status = "All",
            string sortBy = "AppliedOn",
            string sortOrder = "desc",
            int page = 1,
            bool mine = false,
            string? dashboardFilter = null,
string? cancellationStatus = null,
int? leaveTypeId = null,
bool? isHalfDay = null,
DateTime? leaveFrom = null,
DateTime? leaveTo = null,
DateTime? appliedFrom = null,
DateTime? appliedTo = null
        )
        {
            const int pageSize = 10;

            sortBy = sortBy switch
            {
                "ApplicationNumber" => "ApplicationNumber",
                "Employee" => "Employee",
                "LeaveType" => "LeaveType",
                "FromDate" => "FromDate",
                "Status" => "Status",
                _ => "AppliedOn",
            };
            sortOrder = string.Equals(sortOrder, "asc", StringComparison.OrdinalIgnoreCase)
                ? "asc"
                : "desc";

            var query = _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Include(x => x.Employee)
                .Include(x => x.LeaveType)
                .Include(x => x.LeaveDays)
                .AsQueryable();

            bool isEmployeeOnly =
                User.IsInRole("Employee") && !User.IsInRole("Admin") && !User.IsInRole("HR")
                || mine;

            if (isEmployeeOnly)
            {
                var user = await _userManager.GetUserAsync(User);

                var employee =
                    user == null
                        ? null
                        : await _employeeRepository
                            .Employees.AsNoTracking()
                            .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

                if (employee == null)
                {
                    TempData["Error"] = "No employee record mapped to this user.";

                    query = query.Where(x => false);
                }
                else
                {
                    query = query.Where(x => x.EmployeeId == employee.Id);
                }
            }

            bool isManagementView =
                !mine && (User.IsInRole("Admin") || User.IsInRole("HR") || User.IsInRole("Master"));

            if (isManagementView)
            {
                DateTime today = DateTime.Today;
                DateTime monthStart = new(today.Year, today.Month, 1);
                DateTime nextMonth = monthStart.AddMonths(1);
                DateTime upcomingEnd = today.AddDays(30);

                var overviewApplications = await _leaveApplicationRepository
                    .LeaveApplications.AsNoTracking()
                    .Select(x => new
                    {
                        x.Status,
                        x.CancellationStatus,
                        x.AppliedOn,
                        x.ApprovedOn,
                        x.CancellationReviewedOn,
                        x.FromDate,
                        x.ToDate,
                    })
                    .ToListAsync();

                ViewBag.LeaveOverview = new LeaveDashboardSummary
                {
                    TotalThisMonth = overviewApplications.Count(x =>
                        x.AppliedOn >= monthStart && x.AppliedOn < nextMonth
                    ),
                    PendingApplications = overviewApplications.Count(x => x.Status == "Pending"),
                    ApprovedThisMonth = overviewApplications.Count(x =>
                        x.Status == "Approved"
                        && x.ApprovedOn.HasValue
                        && x.ApprovedOn.Value >= monthStart
                        && x.ApprovedOn.Value < nextMonth
                    ),
                    RejectedThisMonth = overviewApplications.Count(x =>
                        x.Status == "Rejected"
                        && x.ApprovedOn.HasValue
                        && x.ApprovedOn.Value >= monthStart
                        && x.ApprovedOn.Value < nextMonth
                    ),
                    OnLeaveToday = overviewApplications.Count(x =>
                        x.Status == "Approved" && x.FromDate <= today && x.ToDate >= today
                    ),
                    UpcomingLeaves = overviewApplications.Count(x =>
                        x.Status == "Approved" && x.FromDate > today && x.FromDate <= upcomingEnd
                    ),
                    CancellationRequests = overviewApplications.Count(x =>
                        x.CancellationStatus == "Pending"
                    ),
                    CancelledThisMonth = overviewApplications.Count(x =>
                        x.Status == "Cancelled"
                        && x.CancellationReviewedOn.HasValue
                        && x.CancellationReviewedOn.Value >= monthStart
                        && x.CancellationReviewedOn.Value < nextMonth
                    ),
                };
            }

            if (!string.IsNullOrWhiteSpace(searchText))
            {
                searchText = searchText.Trim();

                query = query.Where(x =>
                    x.ApplicationNumber.Contains(searchText)
                    || (
                        x.Employee != null
                        && x.Employee.EmployeeCode != null
                        && x.Employee.EmployeeCode.Contains(searchText)
                    )
                    || (
                        x.Employee != null
                        && x.Employee.FirstName != null
                        && x.Employee.FirstName.Contains(searchText)
                    )
                    || (
                        x.Employee != null
                        && x.Employee.LastName != null
                        && x.Employee.LastName.Contains(searchText)
                    )
                    || (x.LeaveType != null && x.LeaveType.LeaveName.Contains(searchText))
                );
            }

            if (!string.IsNullOrWhiteSpace(status) && status != "All")
            {
                query = query.Where(x => x.Status == status);
            }

            cancellationStatus = cancellationStatus switch
            {
                "None" or "Pending" or "Approved" or "Rejected" => cancellationStatus,
                _ => null
            };

            query = cancellationStatus switch
            {
                "None" => query.Where(x =>
                    (x.CancellationStatus == null || x.CancellationStatus == "")
                    && !x.LeaveDays.Any(day =>
                        day.Status == "CancellationRequested"
                        || (day.Status == "Cancelled"
                            && day.CancellationRequestedOn != null
                            && day.CancellationReviewedOn != null))),

                "Pending" => query.Where(x =>
                    x.CancellationStatus == "Pending"
                    || x.LeaveDays.Any(day => day.Status == "CancellationRequested")),

                "Approved" => query.Where(x =>
                    x.CancellationStatus == "Approved"
                    || x.LeaveDays.Any(day =>
                        day.Status == "Cancelled"
                        && day.CancellationRequestedOn != null
                        && day.CancellationReviewedOn != null)),

                "Rejected" => query.Where(x => x.CancellationStatus == "Rejected"),

                _ => query
            };

            if (leaveTypeId.HasValue)
            {
                query = query.Where(x => x.LeaveTypeId == leaveTypeId.Value);
            }

            if (isHalfDay.HasValue)
            {
                query = query.Where(x => x.IsHalfDay == isHalfDay.Value);
            }

            if (leaveFrom?.Date > leaveTo?.Date || appliedFrom?.Date > appliedTo?.Date)
            {
                ViewBag.FilterError = "The From date must be on or before the To date in each date range.";
                query = query.Where(x => false);
            }
            else
            {
                if (leaveFrom is DateTime firstLeaveDate)
                {
                    var start = firstLeaveDate.Date;
                    query = query.Where(x => x.ToDate >= start);
                }

                if (leaveTo is DateTime lastLeaveDate)
                {
                    var end = lastLeaveDate.Date;
                    query = query.Where(x => x.FromDate.Date <= end);
                }

                if (appliedFrom is DateTime firstAppliedDate)
                {
                    var start = firstAppliedDate.Date;
                    query = query.Where(x => x.AppliedOn >= start);
                }

                if (appliedTo is DateTime lastAppliedDate)
                {
                    var end = lastAppliedDate.Date;
                    query = query.Where(x => x.AppliedOn.Date <= end);
                }
            }

            string? dashboardFilterLabel = dashboardFilter switch
            {
                "this-month" => "This Month Applications",
                "pending" => "Pending Applications",
                "approved-this-month" => "Approved This Month",
                "rejected-this-month" => "Rejected This Month",
                "on-leave-today" => "On Leave Today",
                "upcoming" => "Upcoming Leaves",
                "cancellation-pending" => "Cancellation Requests",
                "cancelled-this-month" => "Cancelled This Month",
                _ => null,
            };

            if (dashboardFilterLabel != null)
            {
                DateTime today = DateTime.Today;
                DateTime monthStart = new(today.Year, today.Month, 1);
                DateTime nextMonth = monthStart.AddMonths(1);
                DateTime upcomingEnd = today.AddDays(30);

                query = dashboardFilter switch
                {
                    "this-month" => query.Where(x =>
                        x.AppliedOn >= monthStart && x.AppliedOn < nextMonth
                    ),
                    "pending" => query.Where(x => x.Status == "Pending"),
                    "approved-this-month" => query.Where(x =>
                        x.Status == "Approved"
                        && x.ApprovedOn.HasValue
                        && x.ApprovedOn.Value >= monthStart
                        && x.ApprovedOn.Value < nextMonth
                    ),
                    "rejected-this-month" => query.Where(x =>
                        x.Status == "Rejected"
                        && x.ApprovedOn.HasValue
                        && x.ApprovedOn.Value >= monthStart
                        && x.ApprovedOn.Value < nextMonth
                    ),
                    "on-leave-today" => query.Where(x =>
                        x.Status == "Approved" && x.FromDate <= today && x.ToDate >= today
                    ),
                    "upcoming" => query.Where(x =>
                        x.Status == "Approved" && x.FromDate > today && x.FromDate <= upcomingEnd
                    ),
                    "cancellation-pending" => query.Where(x => x.CancellationStatus == "Pending"),
                    "cancelled-this-month" => query.Where(x =>
                        x.Status == "Cancelled"
                        && x.CancellationReviewedOn.HasValue
                        && x.CancellationReviewedOn.Value >= monthStart
                        && x.CancellationReviewedOn.Value < nextMonth
                    ),
                    _ => query,
                };
            }

            query = sortBy switch
            {
                "ApplicationNumber" => sortOrder == "asc"
                    ? query.OrderBy(x => x.ApplicationNumber).ThenBy(x => x.Id)
                    : query.OrderByDescending(x => x.ApplicationNumber).ThenByDescending(x => x.Id),
                "Employee" => sortOrder == "asc"
                    ? query
                        .OrderBy(x => x.Employee!.FirstName)
                        .ThenBy(x => x.Employee!.LastName)
                        .ThenBy(x => x.Id)
                    : query
                        .OrderByDescending(x => x.Employee!.FirstName)
                        .ThenByDescending(x => x.Employee!.LastName)
                        .ThenByDescending(x => x.Id),
                "LeaveType" => sortOrder == "asc"
                    ? query.OrderBy(x => x.LeaveType!.LeaveName).ThenBy(x => x.Id)
                    : query
                        .OrderByDescending(x => x.LeaveType!.LeaveName)
                        .ThenByDescending(x => x.Id),
                "FromDate" => sortOrder == "asc"
                    ? query.OrderBy(x => x.FromDate).ThenBy(x => x.Id)
                    : query.OrderByDescending(x => x.FromDate).ThenByDescending(x => x.Id),
                "Status" => sortOrder == "asc"
                    ? query
                        .OrderBy(x => x.Status)
                        .ThenByDescending(x => x.AppliedOn)
                        .ThenByDescending(x => x.Id)
                    : query
                        .OrderByDescending(x => x.Status)
                        .ThenByDescending(x => x.AppliedOn)
                        .ThenByDescending(x => x.Id),
                _ => sortOrder == "asc"
                    ? query.OrderBy(x => x.AppliedOn).ThenBy(x => x.Id)
                    : query.OrderByDescending(x => x.AppliedOn).ThenByDescending(x => x.Id),
            };

            var routeValues = new Dictionary<string, string>();

            if (!string.IsNullOrWhiteSpace(searchText))
            {
                routeValues["searchText"] = searchText;
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                routeValues["status"] = status;
            }

            if (mine)
            {
                routeValues["mine"] = "true";
            }

            if (dashboardFilterLabel != null)
            {
                routeValues["dashboardFilter"] = dashboardFilter!;
            }

            routeValues["sortBy"] = sortBy;
            routeValues["sortOrder"] = sortOrder;

            var model = await query.ToPagedListAsync(page, pageSize, routeValues);

            model.Pagination.ControllerName = "LeaveApplication";

            model.Pagination.ActionName = nameof(Index);

            ViewBag.SearchText = searchText;
            ViewBag.Status = status;
            ViewBag.SortBy = sortBy;
            ViewBag.SortOrder = sortOrder;
            ViewBag.DashboardFilterLabel = dashboardFilterLabel;

            return View(model);
        }

        [HttpGet]
        public async Task<IActionResult> Create()
        {
            await LoadDropdowns();

            var user = await _userManager.GetUserAsync(User);

            if (user != null)
            {
                var employee = await _employeeRepository
                    .Employees.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

                if (employee != null)
                {
                    ViewBag.PaidLeaveSnapshot = await GetPaidLeaveBalanceSnapshotAsync(
                        employee,
                        DateTime.Today,
                        0m
                    );

                    var availableCompOffDays = await _compOffCreditRepository
                        .CompOffCredits.AsNoTracking()
                        .Where(x =>
                            x.EmployeeId == employee.Id
                            && x.Status == "Available"
                            && x.ExpiryDate.Date >= DateTime.Today
                            && x.CreditDays > x.UsedDays
                        )
                        .SumAsync(x => (decimal?)(x.CreditDays - x.UsedDays))
                        ?? 0m;

                    ViewBag.AvailableCompOffDays = availableCompOffDays;
                    ViewBag.IsEligibleForPaidLeave = employee.IsEligibleForPaidLeave;
                    ViewBag.EmploymentType = string.IsNullOrWhiteSpace(employee.EmploymentType)
                        ? "Permanent"
                        : employee.EmploymentType;
                }
            }

            ViewBag.IsEligibleForPaidLeave ??= true;
            ViewBag.EmploymentType ??= "Permanent";

            return View();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> Create(LeaveApplicationModel leaveApplication, bool mine = false)
        {
            return SubmitLeaveAsync(leaveApplication, mine);
        }

        [HttpGet]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> CreateForEmployee(
    int? employeeId,
    DateTime? fromDate,
    DateTime? toDate,
    bool isHalfDay = false
)
        {
            var yesterday = DateTime.Today.AddDays(-1);

            var start = fromDate.HasValue && fromDate.Value.Date <= yesterday
                ? fromDate.Value.Date
                : yesterday;

            var end = start;

            if (!isHalfDay && toDate is DateTime selectedEnd
                && selectedEnd.Date >= start && selectedEnd.Date <= yesterday)
            {
                end = selectedEnd.Date;
            }

            return await ShowApplyForEmployeeFormAsync(
                new LeaveApplicationModel
                {
                    FromDate = start,
                    ToDate = end,
                    IsHalfDay = isHalfDay,
                },
                employeeId
            );
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin")]
        public Task<IActionResult> CreateForEmployee(
            [Bind("LeaveTypeId,FromDate,ToDate,IsHalfDay,HalfDaySession,Reason")]
    LeaveApplicationModel leaveApplication,
            int employeeId
        )
        {
            return SubmitLeaveAsync(leaveApplication, mine: false, employeeIdOnBehalf: employeeId);
        }

        private async Task<IActionResult> SubmitLeaveAsync(
    LeaveApplicationModel leaveApplication,
    bool mine,
    int? employeeIdOnBehalf = null
)
        {
            ModelState.Remove("Employee");
            ModelState.Remove("LeaveType");
            ModelState.Remove("ApplicationNumber");
            ModelState.Remove("Status");
            ModelState.Remove("PaidDays");
            ModelState.Remove("UnpaidDays");
            ModelState.Remove("ApprovedBy");
            ModelState.Remove("ApprovedOn");
            ModelState.Remove("ApprovalRemarks");

            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employees = _employeeRepository.Employees.AsNoTracking();
            var employee = employeeIdOnBehalf is int selectedEmployeeId
                ? await employees.FirstOrDefaultAsync(x => x.Id == selectedEmployeeId)
                : await employees.FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

            if (employee == null)
            {
                ModelState.AddModelError("", employeeIdOnBehalf.HasValue
                    ? "Select a valid employee."
                    : "No employee record mapped to this user.");
            }
            else
            {
                leaveApplication.EmployeeId = employee.Id;
            }

            if (employeeIdOnBehalf.HasValue)
            {
                if (leaveApplication.FromDate == default
                    || leaveApplication.FromDate.Date >= DateTime.Today)
                {
                    ModelState.AddModelError("FromDate", "Select a date before today.");
                }

                if (!leaveApplication.IsHalfDay
                    && (leaveApplication.ToDate == default
                        || leaveApplication.ToDate.Date >= DateTime.Today))
                {
                    ModelState.AddModelError("ToDate", "Select a date before today.");
                }

                if (!ModelState.IsValid)
                {
                    return await ShowApplyForEmployeeFormAsync(leaveApplication, employeeIdOnBehalf);
                }
            }
            if (leaveApplication.IsHalfDay)
            {
                leaveApplication.ToDate = leaveApplication.FromDate;

                if (!IsValidHalfDaySession(leaveApplication.HalfDaySession))
                {
                    ModelState.AddModelError("HalfDaySession", "Please select first half or second half.");
                }
            }
            else
            {
                leaveApplication.HalfDaySession = null;
            }

            var requestedDates = (await GetLeaveWorkingDatesAsync(leaveApplication)).ToHashSet();

            leaveApplication.NumberOfDays = requestedDates.Count == 0
                ? 0m
                : leaveApplication.IsHalfDay ? 0.5m : requestedDates.Count;

            if (leaveApplication.FromDate > leaveApplication.ToDate)
            {
                ModelState.AddModelError("ToDate", "To Date cannot be earlier than From Date.");
            }

            if (leaveApplication.NumberOfDays <= 0)
            {
                ModelState.AddModelError(
                    "",
                    "Selected leave range does not contain any working leave day."
                );

                var leaveType = await _leaveTypeRepository.LeaveTypes.FirstOrDefaultAsync(x =>
                    x.Id == leaveApplication.LeaveTypeId
                );
            }

            var overlappingLeaves = await _leaveApplicationRepository
       .LeaveApplications.AsNoTracking()
       .Include(x => x.LeaveDays)
       .Where(x =>
           x.EmployeeId == leaveApplication.EmployeeId
           && x.Status != "Rejected"
           && x.Status != "Cancelled"
           && leaveApplication.FromDate <= x.ToDate
           && leaveApplication.ToDate >= x.FromDate
       )
       .ToListAsync();

            var conflictingLeave = overlappingLeaves.FirstOrDefault(existing =>
                IsLeaveOverlap(existing, leaveApplication, requestedDates));

            if (conflictingLeave != null)
            {
                ModelState.AddModelError(
                    string.Empty,
                    $"Leave application {conflictingLeave.ApplicationNumber} already covers part of the selected date range.");
            }

            var selectedLeaveType = await _leaveTypeRepository
                .LeaveTypes.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == leaveApplication.LeaveTypeId && x.IsActive);

            if (selectedLeaveType == null)
            {
                ModelState.AddModelError(
                    "LeaveTypeId",
                    "Selected leave type is inactive or unavailable."
                );
            }
            else if (employee != null && IsBirthdayLeave(selectedLeaveType))
            {
                if (!employee.DateOfBirth.HasValue)
                {
                    ModelState.AddModelError(
                        "LeaveTypeId",
                        "Birthday Leave cannot be applied because your date of birth is not saved in Employee Details."
                    );
                }
                else if (leaveApplication.NumberOfDays != 1)
                {
                    ModelState.AddModelError(
                        "ToDate",
                        "Birthday Leave can be applied for one day only."
                    );
                }
                else if (
                    GetFinancialYearStart(leaveApplication.FromDate)
                    != GetFinancialYearStart(leaveApplication.ToDate)
                )
                {
                    ModelState.AddModelError(
                        "ToDate",
                        "Birthday Leave must be taken within one financial year."
                    );
                }
                else
                {
                    var financialYearStart = GetFinancialYearStart(leaveApplication.FromDate);

                    var financialYearEnd = GetFinancialYearEnd(leaveApplication.FromDate);

                    if (
                        !IsWithinBirthdayLeaveWindow(
                            leaveApplication.FromDate,
                            employee.DateOfBirth,
                            financialYearStart,
                            financialYearEnd
                        )
                    )
                    {
                        TempData["Error"] =
                            "Birthday Leave can only be taken on the employee's birthday or on a later working day within the same financial year.";

                        return RedirectToAction(nameof(Index), new { mine = mine ? "true" : null });
                    }

                    var birthdayLeaveAlreadyUsed = await _leaveApplicationRepository
                        .LeaveApplications.AsNoTracking()
                        .AnyAsync(x =>
                            x.Id != leaveApplication.Id
                            && x.EmployeeId == employee.Id
                            && x.LeaveTypeId == selectedLeaveType.Id
                            && (x.Status == "Pending" || x.Status == "Approved")
                            && x.FromDate.Date >= financialYearStart.Date
                            && x.FromDate.Date <= financialYearEnd.Date
                        );

                    if (birthdayLeaveAlreadyUsed)
                    {
                        ModelState.AddModelError(
                            "LeaveTypeId",
                            "Birthday Leave has already been applied for this financial year."
                        );
                    }
                }
            }
            else if (
                string.Equals(
                    selectedLeaveType.LeaveCode,
                    "COMP",
                    StringComparison.OrdinalIgnoreCase
                )
                && employee != null
                && leaveApplication.NumberOfDays > 0
            )
            {
                decimal availableCreditDays = await _compOffCreditRepository
                    .CompOffCredits.AsNoTracking()
                    .Where(x =>
                        x.EmployeeId == employee.Id
                        && x.Status == "Available"
                        && x.ExpiryDate.Date >= leaveApplication.ToDate.Date
                    )
                    .SumAsync(x => (decimal?)(x.CreditDays - x.UsedDays))
                    ?? 0m;

                decimal reservedCreditDays = await _leaveApplicationRepository
                    .LeaveApplications.AsNoTracking()
                    .Where(x =>
                        x.EmployeeId == employee.Id
                        && x.LeaveTypeId == selectedLeaveType.Id
                        && x.Status == "Pending"
                    )
                    .SumAsync(x => (decimal?)x.NumberOfDays)
                    ?? 0m;

                decimal usableCreditDays = availableCreditDays - reservedCreditDays;

                if (usableCreditDays < leaveApplication.NumberOfDays)
                {
                    ModelState.AddModelError(
                        "LeaveTypeId",
                        $"Insufficient Comp Off credit. "
                            + $"Available: {Math.Max(usableCreditDays, 0):0.##} day(s), "
                            + $"Required: {leaveApplication.NumberOfDays:0.##} day(s)."
                    );
                }
            }

            if (ModelState.IsValid)
            {
                leaveApplication.PaidDays = 0;
                leaveApplication.UnpaidDays = 0;

                leaveApplication.ApplicationNumber = GenerateApplicationNumber();

                leaveApplication.AppliedOn = DateTime.Now;

                leaveApplication.SubmittedBy = user.UserName ?? user.Id;

                leaveApplication.Status = "Pending";

                await _leaveApplicationRepository.AddAsync(leaveApplication);

                await _leaveApplicationRepository.SaveAsync();

                await NotifyHrUsersAsync(
                    notificationType: "LeaveRequest",
                    title: "Leave Request Submitted",
                    message: $"{employee?.FullName ?? "Employee"} submitted leave request "
                        + $"{leaveApplication.ApplicationNumber} for "
                        + $"{leaveApplication.FromDate:dd-MMM-yyyy} to {leaveApplication.ToDate:dd-MMM-yyyy}.",
                    referenceType: "LeaveApplication",
                    referenceId: leaveApplication.Id,
                    actionUrl: $"/LeaveApplication/Details/{leaveApplication.Id}",
                    actionUserId: user.Id
                );

                TempData["Success"] = "Leave application submitted successfully.";

                return RedirectToAction(nameof(Index), new { mine = mine ? "true" : null });
            }

            if (employeeIdOnBehalf.HasValue)
            {
                return await ShowApplyForEmployeeFormAsync(leaveApplication, employeeIdOnBehalf);
            }

            await LoadDropdowns();

            return View(nameof(Create), leaveApplication);
        }

        [HttpGet]
        public async Task<IActionResult> CalculateDays(
            DateTime fromDate,
            DateTime toDate,
            bool isHalfDay = false
        )
        {
            if (fromDate == default || toDate == default)
            {
                return Json(new { success = false, message = "Invalid dates." });
            }

            if (fromDate.Date > toDate.Date)
            {
                return Json(
                    new { success = false, message = "To Date cannot be earlier than From Date." }
                );
            }

            var dummyLeave = new LeaveApplicationModel
            {
                FromDate = fromDate.Date,
                ToDate = toDate.Date,
                IsHalfDay = isHalfDay,
            };

            decimal workingDays = await CalculateLeaveDaysAsync(dummyLeave);
            int totalCalendarDays = isHalfDay
                ? 1
                : (int)(toDate.Date - fromDate.Date).TotalDays + 1;
            decimal nonWorkingDays = Math.Max(0, totalCalendarDays - workingDays);

            // Fetch active holidays in date range to display exact holiday names
            var holidayRepo = HttpContext.RequestServices.GetService<IHolidayRepository>();
            var holidays =
                holidayRepo != null
                    ? await holidayRepo.GetActiveInRangeAsync(fromDate.Date, toDate.Date)
                    : new List<HolidayModel>();

            var dayList = new List<object>();

            for (var dt = fromDate.Date; dt <= toDate.Date; dt = dt.AddDays(1))
            {
                string status = await _workingDayService.GetDayStatusAsync(dt);
                string dayOfWeek = dt.ToString("ddd");
                string reason;

                if (status == "Working")
                {
                    if (dt.DayOfWeek == DayOfWeek.Saturday)
                    {
                        int satNum = ((dt.Day - 1) / 7) + 1;
                        reason = $"{satNum}th Sat (Working)";
                    }
                    else
                    {
                        reason = "Leave Day";
                    }
                }
                else if (status == "WeeklyOff")
                {
                    if (dt.DayOfWeek == DayOfWeek.Saturday)
                    {
                        int satNum = ((dt.Day - 1) / 7) + 1;
                        reason = $"{satNum}th Sat Off";
                    }
                    else
                    {
                        reason = "Sunday Off";
                    }
                }
                else // Holiday
                {
                    var holidayMatch = holidays.FirstOrDefault(h => h.HolidayDate.Date == dt.Date);
                    reason = holidayMatch != null ? holidayMatch.HolidayName : "Office Holiday";
                }

                dayList.Add(
                    new
                    {
                        date = dt.ToString("dd"),
                        month = dt.ToString("MMM yyyy"),
                        day = dayOfWeek,
                        fullDate = dt.ToString("yyyy-MM-dd"),
                        status = status, // "Working", "WeeklyOff", "Holiday"
                        reason = reason,
                        isWorking = status == "Working",
                    }
                );
            }

            return Json(
                new
                {
                    success = true,
                    workingDays = workingDays,
                    totalCalendarDays = totalCalendarDays,
                    nonWorkingDays = nonWorkingDays,
                    days = dayList,
                }
            );
        }

        [HttpGet]
        public async Task<IActionResult> Details(int id)
        {
            var leaveApplication = await _leaveApplicationRepository.GetByIdAsync(id);

            if (leaveApplication == null)
            {
                return NotFound();
            }

            if (
                User.IsInRole("Employee")
                && !User.IsInRole("Admin")
                && !User.IsInRole("HR")
                && !User.IsInRole("Master")
            )
            {
                var user = await _userManager.GetUserAsync(User);

                if (user == null)
                {
                    return RedirectToAction("Login", "Account");
                }

                var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(x =>
                    x.ApplicationUserId == user.Id
                );

                if (employee == null || leaveApplication.EmployeeId != employee.Id)
                {
                    return Forbid();
                }
            }

            var employeeForSnapshot = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == leaveApplication.EmployeeId);

            if (employeeForSnapshot != null)
            {
                ViewBag.PaidLeaveSnapshot = await GetPaidLeaveBalanceSnapshotAsync(
                    employeeForSnapshot,
                    leaveApplication.FromDate,
                    leaveApplication.NumberOfDays,
                    leaveApplication.Id
                );
            }

            return View(leaveApplication);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Approve(int id)
        {
            var leaveApplication = await _leaveApplicationRepository.GetByIdAsync(id);

            if (leaveApplication == null)
            {
                return NotFound();
            }

            if (leaveApplication.Status != "Pending")
            {
                TempData["Error"] = "Only pending leave applications can be approved.";

                return RedirectToAction(nameof(Index));
            }

            var leaveType = await _leaveTypeRepository.LeaveTypes.FirstOrDefaultAsync(x =>
                x.Id == leaveApplication.LeaveTypeId
            );

            if (leaveType == null)
            {
                TempData["Error"] = "Leave type not found.";
                return RedirectToAction(nameof(Index));
            }

            bool isCompOff = string.Equals(
                leaveType.LeaveCode,
                "COMP",
                StringComparison.OrdinalIgnoreCase
            );

            bool isBirthdayLeave = IsBirthdayLeave(leaveType);

            leaveApplication.NumberOfDays = await CalculateLeaveDaysAsync(leaveApplication);

            if (leaveApplication.NumberOfDays <= 0)
            {
                TempData["Error"] =
                    "Cannot approve leave because the selected range does not contain any working leave day.";

                return RedirectToAction(nameof(Index));
            }

            var compOffAllocations = new List<(CompOffCreditModel Credit, decimal DaysToUse)>();

            if (isCompOff)
            {
                var availableCredits = await _compOffCreditRepository
                    .CompOffCredits.Where(x =>
                        x.EmployeeId == leaveApplication.EmployeeId
                        && x.Status == "Available"
                        && x.ExpiryDate.Date >= leaveApplication.ToDate.Date
                        && x.UsedDays < x.CreditDays
                    )
                    .OrderBy(x => x.ExpiryDate)
                    .ThenBy(x => x.WorkedDate)
                    .ThenBy(x => x.Id)
                    .ToListAsync();

                decimal remainingRequiredDays = leaveApplication.NumberOfDays;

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

                    compOffAllocations.Add((credit, daysToUse));

                    remainingRequiredDays -= daysToUse;
                }

                if (remainingRequiredDays > 0)
                {
                    TempData["Error"] = "Insufficient valid Comp Off credit to approve this leave.";

                    return RedirectToAction(nameof(Index));
                }
            }

            var leaveDates = await GetLeaveWorkingDatesAsync(leaveApplication);

            bool attendanceConflict = await _attendanceRepository.Attendances.AnyAsync(a =>
                a.EmployeeId == leaveApplication.EmployeeId
                && leaveDates.Contains(a.AttendanceDate.Date)
                && !leaveApplication.IsHalfDay
                && (
                    a.Status == "P"
                    || a.Status == "Present"
                    || a.Status == "OD"
                    || a.Status == "On Duty"
                    || a.Status == "OnDuty"
                )
            );

            if (attendanceConflict)
            {
                TempData["Error"] =
                    "Cannot approve leave because Present or On Duty attendance already exists in this date range.";

                return RedirectToAction(nameof(Index));
            }

            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == leaveApplication.EmployeeId);

            if (employee == null)
            {
                TempData["Error"] = "Employee not found.";
                return RedirectToAction(nameof(Index));
            }

            if (isBirthdayLeave)
            {
                if (!employee.DateOfBirth.HasValue)
                {
                    TempData["Error"] =
                        "Birthday Leave cannot be approved because the employee date of birth is missing.";

                    return RedirectToAction(nameof(Index));
                }

                if (leaveApplication.NumberOfDays != 1)
                {
                    TempData["Error"] = "Birthday Leave can only be approved for one day.";

                    return RedirectToAction(nameof(Index));
                }

                if (
                    GetFinancialYearStart(leaveApplication.FromDate)
                    != GetFinancialYearStart(leaveApplication.ToDate)
                )
                {
                    TempData["Error"] = "Birthday Leave must be within one financial year.";

                    return RedirectToAction(nameof(Index));
                }

                var financialYearStart = GetFinancialYearStart(leaveApplication.FromDate);

                var financialYearEnd = GetFinancialYearEnd(leaveApplication.FromDate);

                var birthdayLeaveAlreadyUsed = await _leaveApplicationRepository
                    .LeaveApplications.AsNoTracking()
                    .AnyAsync(x =>
                        x.Id != leaveApplication.Id
                        && x.EmployeeId == leaveApplication.EmployeeId
                        && x.LeaveTypeId == leaveApplication.LeaveTypeId
                        && (x.Status == "Pending" || x.Status == "Approved")
                        && x.FromDate.Date >= financialYearStart.Date
                        && x.FromDate.Date <= financialYearEnd.Date
                    );

                if (birthdayLeaveAlreadyUsed)
                {
                    TempData["Error"] =
                        "Birthday Leave has already been used for this financial year.";

                    return RedirectToAction(nameof(Index));
                }
            }

            if (isCompOff)
            {
                leaveApplication.PaidDays = leaveApplication.NumberOfDays;
                leaveApplication.UnpaidDays = 0;

                TempData["LeaveApprovalSplit"] =
                    $"Comp Off | Paid: {leaveApplication.PaidDays:0.##}, Unpaid: 0";
            }
            else if (isBirthdayLeave)
            {
                leaveApplication.PaidDays = leaveApplication.NumberOfDays;

                leaveApplication.UnpaidDays = 0;

                TempData["LeaveApprovalSplit"] =
                    $"Birthday Leave | Paid: {leaveApplication.PaidDays:0.##}, Unpaid: 0";
            }
            else
            {
                var paidLeaveSnapshot = await GetPaidLeaveBalanceSnapshotAsync(
                    employee,
                    leaveApplication.FromDate,
                    leaveApplication.NumberOfDays,
                    leaveApplication.Id,
                    useLeaveDateBalance: true
                );

                leaveApplication.PaidDays = paidLeaveSnapshot.PaidDaysForRequest;

                leaveApplication.UnpaidDays = paidLeaveSnapshot.UnpaidDaysForRequest;

                TempData["LeaveApprovalSplit"] =
                    $"FY {paidLeaveSnapshot.FinancialYearLabel} | "
                    + $"Entitlement: {paidLeaveSnapshot.ProratedEntitlement:0.##}, "
                    + $"Used: {paidLeaveSnapshot.PaidLeaveUsed:0.##}, "
                    + $"Balance: {paidLeaveSnapshot.PaidLeaveBalance:0.##}, "
                    + $"This Request Paid: {paidLeaveSnapshot.PaidDaysForRequest:0.##}, "
                    + $"Unpaid: {paidLeaveSnapshot.UnpaidDaysForRequest:0.##}";
            }

            leaveApplication.Status = "Approved";
            leaveApplication.ApprovedOn = DateTime.Now;
            leaveApplication.ApprovedBy = User.Identity?.Name;

            if (isCompOff)
            {
                foreach (var allocation in compOffAllocations)
                {
                    var credit = allocation.Credit;

                    credit.UsedDays += allocation.DaysToUse;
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

                    var usage = new CompOffUsageModel
                    {
                        CompOffCreditId = credit.Id,
                        LeaveApplicationId = leaveApplication.Id,
                        UsedDays = allocation.DaysToUse,
                        UsedOn = DateTime.Now,
                        IsReversed = false,
                    };

                    await _compOffUsageRepository.AddAsync(usage);
                }
            }
            string leaveTypeCode = leaveType.LeaveCode?.Trim() ?? "PL";

            foreach (var date in leaveDates)
            {
                decimal leaveDayValue = GetLeaveDayValue(leaveApplication, date);

                var existingAttendance =
                    await _attendanceRepository.Attendances.FirstOrDefaultAsync(a =>
                        a.EmployeeId == leaveApplication.EmployeeId && a.AttendanceDate.Date == date
                    );

                if (existingAttendance == null)
                {
                    var attendance = new AttendanceModel
                    {
                        EmployeeId = leaveApplication.EmployeeId,
                        AttendanceDate = date,
                        Status = "L",
                        AttendanceValue = leaveDayValue,
                        LeaveTypeCode = leaveTypeCode,
                        Remarks = BuildLeaveAttendanceRemarks(leaveApplication),
                        CreatedOn = DateTime.Now,
                    };

                    await _attendanceRepository.AddAsync(attendance);
                }
                else if (
                    leaveDayValue >= 1m
                    && IsAttendanceStatus(existingAttendance.Status, "A", "Absent")
                )
                {
                    existingAttendance.Status = "L";
                    existingAttendance.AttendanceValue = leaveDayValue;
                    existingAttendance.LeaveTypeCode = leaveTypeCode;
                    existingAttendance.Remarks =
                        $"Absent converted to leave: {BuildLeaveAttendanceRemarks(leaveApplication)}";

                    await _attendanceRepository.UpdateAsync(existingAttendance);
                }
                else if (IsAttendanceStatus(existingAttendance.Status, "L", "Leave"))
                {
                    existingAttendance.AttendanceValue = leaveApplication.IsHalfDay
                        ? leaveDayValue
                        : Math.Max(existingAttendance.AttendanceValue, leaveDayValue);
                    existingAttendance.LeaveTypeCode = leaveTypeCode;
                    existingAttendance.Remarks = BuildLeaveAttendanceRemarks(leaveApplication);

                    await _attendanceRepository.UpdateAsync(existingAttendance);
                }
            }

            await _leaveApplicationRepository.UpdateAsync(leaveApplication);
            await RebuildLeaveApplicationDaysAsync(leaveApplication);

            await RebuildLeaveApplicationDaysAsync(leaveApplication);

            if (isCompOff)
            {
                await _compOffCreditRepository.SaveAsync();
                await _compOffUsageRepository.SaveAsync();
            }

            await _attendanceRepository.SaveAsync();

            await NotifyEmployeeLeaveAsync(
                leaveApplication,
                notificationType: "LeaveApproved",
                title: "Leave Approved",
                message: $"Your leave request {leaveApplication.ApplicationNumber} "
                    + $"has been approved for {leaveApplication.FromDate:dd-MMM-yyyy} "
                    + $"to {leaveApplication.ToDate:dd-MMM-yyyy}. "
                    + $"Paid: {leaveApplication.PaidDays:0.##} day(s), "
                    + $"Unpaid: {leaveApplication.UnpaidDays:0.##} day(s).",
                actionUrl: $"/LeaveApplication/Details/{leaveApplication.Id}"
            );

            TempData["Success"] = isCompOff
                ? "Comp Off leave approved, credits consumed and attendance marked."
                : "Leave application approved and attendance marked.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [Authorize(Roles = "Admin,HR")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reject(int id)
        {
            var leaveApplication = await _leaveApplicationRepository.GetByIdAsync(id);

            if (leaveApplication == null)
            {
                return NotFound();
            }

            if (leaveApplication.Status != "Pending")
            {
                TempData["Error"] = "Only pending leave applications can be rejected.";

                return RedirectToAction(nameof(Index));
            }

            leaveApplication.PaidDays = 0;
            leaveApplication.UnpaidDays = 0;
            leaveApplication.Status = "Rejected";
            leaveApplication.ApprovedOn = DateTime.Now;
            leaveApplication.ApprovedBy = User.Identity?.Name;

            await _leaveApplicationRepository.UpdateAsync(leaveApplication);
            await _leaveApplicationRepository.SaveAsync();

            await NotifyEmployeeLeaveAsync(
                leaveApplication,
                notificationType: "LeaveRejected",
                title: "Leave Rejected",
                message: $"Your leave request {leaveApplication.ApplicationNumber} "
                    + $"has been rejected. No paid or unpaid leave days were consumed.",
                actionUrl: $"/LeaveApplication/Details/{leaveApplication.Id}"
            );

            TempData["Success"] = "Leave application rejected.";

            return RedirectToAction(nameof(Index));
        }

        private async Task<IActionResult> ShowApplyForEmployeeFormAsync(
    LeaveApplicationModel leaveApplication,
    int? selectedEmployeeId = null
)
        {
            await LoadDropdowns();

            ViewBag.EmployeeOptions = await _employeeRepository.Employees
                .AsNoTracking()
                .OrderBy(x => x.EmployeeCode)
                .ToListAsync();

            ViewBag.SelectedEmployeeId = selectedEmployeeId;

            if (selectedEmployeeId is int employeeId)
            {
                var employee = await _employeeRepository.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == employeeId);

                if (employee != null && leaveApplication.FromDate != default)
                {
                    var referenceDate = leaveApplication.FromDate.Date;
                    var creditNeededThrough = leaveApplication.IsHalfDay
                        || leaveApplication.ToDate.Date < referenceDate
                            ? referenceDate
                            : leaveApplication.ToDate.Date;

                    ViewBag.PaidLeaveSnapshot = await GetPaidLeaveBalanceSnapshotAsync(
                        employee,
                        referenceDate,
                        0m,
                        useLeaveDateBalance: true
                    );

                    ViewBag.IsEligibleForPaidLeave = employee.IsEligibleForPaidLeave;
                    ViewBag.EmploymentType = employee.EmploymentType;

                    ViewBag.AvailableCompOffDays = await _compOffCreditRepository
                        .CompOffCredits.AsNoTracking()
                        .Where(c =>
                            c.EmployeeId == employeeId
                            && c.Status == "Available"
                            && c.ExpiryDate.Date >= creditNeededThrough
                            && c.CreditDays > c.UsedDays
                        )
                        .SumAsync(c => (decimal?)(c.CreditDays - c.UsedDays)) ?? 0m;
                }
            }

            return View(nameof(Create), leaveApplication);
        }

        private async Task LoadDropdowns()
        {
            ViewBag.LeaveTypes = await _leaveTypeRepository
                .LeaveTypes.Where(x => x.IsActive)
                .OrderBy(x => x.LeaveName)
                .ToListAsync();
        }

        private string GenerateApplicationNumber()
        {
            int nextId = _leaveApplicationRepository.LeaveApplications.Count() + 1;

            return $"LA{nextId:00000}";
        }

        [HttpPost]
        [Authorize(Roles = "Admin,HR,Employee,Master")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id)
        {
            var leaveApplication = await _leaveApplicationRepository.GetByIdAsync(id);

            if (leaveApplication == null)
            {
                return NotFound();
            }

            if (leaveApplication.Status != "Pending")
            {
                TempData["Error"] = "Only pending leave applications can be cancelled.";

                return RedirectToAction(nameof(Index));
            }

            if (!User.IsInRole("Admin") && !User.IsInRole("HR"))
            {
                var user = await _userManager.GetUserAsync(User);

                if (user == null)
                {
                    return RedirectToAction("Login", "Account");
                }

                var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(x =>
                    x.ApplicationUserId == user.Id
                );

                if (employee == null || leaveApplication.EmployeeId != employee.Id)
                {
                    return Forbid();
                }
            }

            leaveApplication.PaidDays = 0;
            leaveApplication.UnpaidDays = 0;
            leaveApplication.Status = "Cancelled";
            leaveApplication.ApprovedOn = DateTime.Now;
            leaveApplication.ApprovedBy = User.Identity?.Name;
            leaveApplication.ApprovalRemarks = "Cancelled by user.";

            await _leaveApplicationRepository.UpdateAsync(leaveApplication);
            await _leaveApplicationRepository.SaveAsync();

            TempData["Success"] = "Leave application cancelled successfully.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR,Employee,Master")]
        public async Task<IActionResult> RequestCancellation(
            int id,
            int[]? leaveDayIds,
            string cancellationReason,
            bool requireDaySelection
        )
        {
            var leaveApplication = await _leaveApplicationRepository.GetByIdAsync(id);

            if (leaveApplication == null)
            {
                return NotFound();
            }

            // Employee can request cancellation only for their own leave
            if (!User.IsInRole("Admin") && !User.IsInRole("HR"))
            {
                var user = await _userManager.GetUserAsync(User);

                if (user == null)
                {
                    return Forbid();
                }

                var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(x =>
                    x.ApplicationUserId == user.Id
                );

                if (employee == null || leaveApplication.EmployeeId != employee.Id)
                {
                    return Forbid();
                }
            }

            if (leaveApplication.Status != "Approved")
            {
                TempData["Error"] =
                    "Only approved leave applications can be requested for cancellation.";

                return RedirectToAction(nameof(Index));
            }

            if (string.IsNullOrWhiteSpace(cancellationReason))
            {
                TempData["Error"] = "Cancellation reason is required.";

                return RedirectToAction(nameof(Index));
            }

            var leaveDays = await EnsureLeaveApplicationDaysAsync(leaveApplication);

            if (!leaveDays.Any(x => x.Status == "Active"))
            {
                TempData["Error"] = "No active leave days are available for cancellation.";

                return RedirectToAction(nameof(Index));
            }

            if (leaveDays.Any(x => x.Status == "CancellationRequested"))
            {
                TempData["Error"] =
                    "A cancellation request is already pending for this leave application.";

                return RedirectToAction(nameof(Index));
            }

            if (requireDaySelection && (leaveDayIds == null || leaveDayIds.Length == 0))
            {
                TempData["Error"] = "Please select at least one active leave day to cancel.";
                return RedirectToAction(nameof(Index));
            }

            var selectedLeaveDays =
                leaveDayIds != null && leaveDayIds.Any()
                    ? leaveDays
                        .Where(x => leaveDayIds.Contains(x.Id) && x.Status == "Active")
                        .ToList()
                    : leaveDays.Where(x => x.Status == "Active").ToList();

            if (!selectedLeaveDays.Any())
            {
                TempData["Error"] = "Please select at least one active leave day to cancel.";

                return RedirectToAction(nameof(Index));
            }

            leaveApplication.CancellationStatus = "Pending";
            leaveApplication.CancellationReason = cancellationReason.Trim();

            leaveApplication.CancellationRequestedOn = DateTime.Now;

            leaveApplication.CancellationRequestedBy = User.Identity?.Name;

            leaveApplication.CancellationReviewedOn = null;
            leaveApplication.CancellationReviewedBy = null;
            leaveApplication.CancellationRemarks = null;

            foreach (var leaveDay in selectedLeaveDays)
            {
                leaveDay.Status = "CancellationRequested";
                leaveDay.CancellationReason = cancellationReason.Trim();
                leaveDay.CancellationRequestedOn = DateTime.Now;
                leaveDay.CancellationRequestedBy = User.Identity?.Name;
                leaveDay.CancellationReviewedOn = null;
                leaveDay.CancellationReviewedBy = null;
                leaveDay.CancellationRemarks = null;

                await _leaveApplicationDayRepository.UpdateAsync(leaveDay);
            }

            await _leaveApplicationRepository.UpdateAsync(leaveApplication);

            await _leaveApplicationDayRepository.SaveAsync();
            await _leaveApplicationRepository.SaveAsync();

            await NotifyHrUsersAsync(
                notificationType: "LeaveCancellationRequested",
                title: "Leave Cancellation Requested",
                message: $"{leaveApplication.Employee?.FullName ?? "Employee"} requested cancellation for "
                    + $"{selectedLeaveDays.Sum(x => x.DayValue):0.##} day(s) from leave {leaveApplication.ApplicationNumber}.",
                referenceType: "LeaveApplication",
                referenceId: leaveApplication.Id,
                actionUrl: $"/LeaveApplication/Details/{leaveApplication.Id}",
                actionUserId: _userManager.GetUserId(User)
            );

            TempData["Success"] = "Leave cancellation request submitted successfully.";

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> ApproveCancellation(int id, string? cancellationRemarks)
        {
            var leaveApplication = await _leaveApplicationRepository.GetByIdAsync(id);

            if (leaveApplication == null)
            {
                return NotFound();
            }

            if (leaveApplication.Status != "Approved")
            {
                TempData["Error"] = "Only approved leave applications can be cancelled.";

                return RedirectToAction(nameof(Index));
            }

            if (leaveApplication.CancellationStatus != "Pending")
            {
                TempData["Error"] = "Only pending cancellation requests can be approved.";

                return RedirectToAction(nameof(Index));
            }

            var leaveType = await _leaveTypeRepository.LeaveTypes.FirstOrDefaultAsync(x =>
                x.Id == leaveApplication.LeaveTypeId
            );

            if (leaveType == null)
            {
                TempData["Error"] = "Leave type not found.";

                return RedirectToAction(nameof(Index));
            }

            bool isCompOff = string.Equals(
                leaveType.LeaveCode,
                "COMP",
                StringComparison.OrdinalIgnoreCase
            );

            var leaveDays = await EnsureLeaveApplicationDaysAsync(leaveApplication);

            var cancellationRequestedDays = leaveDays
                .Where(x => x.Status == "CancellationRequested")
                .ToList();

            if (!cancellationRequestedDays.Any())
            {
                TempData["Error"] = "No leave days are pending cancellation for this application.";

                return RedirectToAction(nameof(Index));
            }

            decimal cancelledDayValue = cancellationRequestedDays.Sum(x => x.DayValue);

            if (isCompOff)
            {
                bool compOffReversed = await ReverseCompOffUsageAsync(
                    leaveApplication.Id,
                    cancelledDayValue
                );

                if (!compOffReversed)
                {
                    TempData["Error"] = "Comp Off usage records were not found.";

                    return RedirectToAction(nameof(Index));
                }
            }

            var cancellationDates = cancellationRequestedDays
                .Select(x => x.LeaveDate.Date)
                .ToList();

            var attendanceRecords = await _attendanceRepository
                .Attendances.Where(x =>
                    x.EmployeeId == leaveApplication.EmployeeId
                    && cancellationDates.Contains(x.AttendanceDate.Date)
                    && x.Remarks != null
                    && x.Remarks.Contains(leaveApplication.ApplicationNumber)
                )
                .ToListAsync();

            attendanceRecords = attendanceRecords
                .Where(x =>
                    IsAttendanceStatus(x.Status, "L", "Leave")
                    && (
                        !leaveApplication.SourceAttendanceId.HasValue
                        || x.Id != leaveApplication.SourceAttendanceId.Value
                    )
                )
                .ToList();

            foreach (var attendance in attendanceRecords)
            {
                await _attendanceRepository.DeleteAsync(attendance);
            }

            foreach (var leaveDay in cancellationRequestedDays)
            {
                leaveDay.Status = "Cancelled";
                leaveDay.CancellationReviewedOn = DateTime.Now;
                leaveDay.CancellationReviewedBy = User.Identity?.Name;
                leaveDay.CancellationRemarks = string.IsNullOrWhiteSpace(cancellationRemarks)
                    ? null
                    : cancellationRemarks.Trim();

                await _leaveApplicationDayRepository.UpdateAsync(leaveDay);
            }

            var activeLeaveDays = leaveDays.Where(x => x.Status == "Active").ToList();

            leaveApplication.NumberOfDays = activeLeaveDays.Sum(x => x.DayValue);

            leaveApplication.PaidDays = activeLeaveDays.Sum(x => x.PaidDays);

            leaveApplication.UnpaidDays = activeLeaveDays.Sum(x => x.UnpaidDays);

            bool hasActiveLeaveDays = activeLeaveDays.Any();

            leaveApplication.Status = hasActiveLeaveDays ? "Approved" : "Cancelled";

            leaveApplication.CancellationStatus = hasActiveLeaveDays ? null : "Approved";

            leaveApplication.CancellationReviewedOn = DateTime.Now;
            leaveApplication.CancellationReviewedBy = User.Identity?.Name;
            leaveApplication.CancellationRemarks = string.IsNullOrWhiteSpace(cancellationRemarks)
                ? null
                : cancellationRemarks.Trim();

            await _leaveApplicationRepository.UpdateAsync(leaveApplication);

            if (isCompOff)
            {
                await _compOffCreditRepository.SaveAsync();
                await _compOffUsageRepository.SaveAsync();
            }

            await _leaveApplicationDayRepository.SaveAsync();
            await _leaveApplicationRepository.SaveAsync();

            await _attendanceRepository.SaveAsync();

            await NotifyEmployeeLeaveAsync(
                leaveApplication,
                notificationType: "LeaveCancellationApproved",
                title: "Leave Cancellation Approved",
                message: $"Cancellation for {cancelledDayValue:0.##} day(s) from leave request {leaveApplication.ApplicationNumber} "
                    + "has been approved.",
                actionUrl: $"/LeaveApplication/Details/{leaveApplication.Id}"
            );

            TempData["Success"] = isCompOff
                ? "Comp Off cancellation approved. Credit restored and attendance updated."
                : "Leave cancellation approved. Balance and attendance updated.";

            var remainingAttendanceDates = await _attendanceRepository.Attendances
                .AsNoTracking()
                .Where(a =>
                    a.EmployeeId == leaveApplication.EmployeeId
                    && cancellationDates.Contains(a.AttendanceDate.Date)
                )
                .Select(a => a.AttendanceDate.Date)
                .ToListAsync();

            var recordedDates = remainingAttendanceDates.ToHashSet();
            var missingDates = new List<string>();

            foreach (var date in cancellationDates.Distinct().OrderBy(date => date))
            {
                if (date <= DateTime.Today
                    && !recordedDates.Contains(date)
                    && await _workingDayService.IsWorkingDayAsync(date))
                {
                    missingDates.Add(date.ToString("dddd, dd MMMM yyyy"));
                }
            }

            if (missingDates.Count > 0)
            {
                TempData["Success"] = $"{TempData["Success"]} "
                    + $"Attendance is missing for {string.Join("; ", missingDates)}. "
                    + "Update the Attendance Register for the listed dates.";
            }

            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> RejectCancellation(int id, string? cancellationRemarks)
        {
            var leaveApplication = await _leaveApplicationRepository.GetByIdAsync(id);

            if (leaveApplication == null)
            {
                return NotFound();
            }

            if (leaveApplication.Status != "Approved")
            {
                TempData["Error"] =
                    "Only approved leave applications can have cancellation requests.";

                return RedirectToAction(nameof(Index));
            }

            if (leaveApplication.CancellationStatus != "Pending")
            {
                TempData["Error"] = "Only pending cancellation requests can be rejected.";

                return RedirectToAction(nameof(Index));
            }

            leaveApplication.CancellationStatus = "Rejected";
            leaveApplication.CancellationReviewedOn = DateTime.Now;
            leaveApplication.CancellationReviewedBy = User.Identity?.Name;

            leaveApplication.CancellationRemarks = string.IsNullOrWhiteSpace(cancellationRemarks)
                ? null
                : cancellationRemarks.Trim();

            var leaveDays = await _leaveApplicationDayRepository
                .LeaveApplicationDays.Where(x =>
                    x.LeaveApplicationId == leaveApplication.Id
                    && x.Status == "CancellationRequested"
                )
                .ToListAsync();

            foreach (var leaveDay in leaveDays)
            {
                leaveDay.Status = "Active";
                leaveDay.CancellationReviewedOn = DateTime.Now;
                leaveDay.CancellationReviewedBy = User.Identity?.Name;
                leaveDay.CancellationRemarks = string.IsNullOrWhiteSpace(cancellationRemarks)
                    ? null
                    : cancellationRemarks.Trim();

                await _leaveApplicationDayRepository.UpdateAsync(leaveDay);
            }

            await _leaveApplicationRepository.UpdateAsync(leaveApplication);

            await _leaveApplicationDayRepository.SaveAsync();
            await _leaveApplicationRepository.SaveAsync();

            await NotifyEmployeeLeaveAsync(
                leaveApplication,
                notificationType: "LeaveCancellationRejected",
                title: "Leave Cancellation Rejected",
                message: $"Cancellation for leave request {leaveApplication.ApplicationNumber} "
                    + "has been rejected.",
                actionUrl: $"/LeaveApplication/Details/{leaveApplication.Id}"
            );

            TempData["Success"] = "Leave cancellation request rejected.";

            return RedirectToAction(nameof(Index));
        }


        private static void PopulateMonthlyLeaveBalances(
            IEnumerable<PaidLeaveMonthlyCreditViewModel> monthlyCredits,
            IEnumerable<LeaveApplicationModel> approvedLeaves,
            DateTime joiningDate,
            decimal carryForwardDays,
            DateTime today)
        {
            // Compute dynamic passbook for each month (StartingBalance + Credit - Used = BalanceLeft)
            decimal runningBalance = carryForwardDays;

            foreach (var mc in monthlyCredits)
            {
                var monthStart = mc.MonthStart;
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);

                bool isCurrentMonth = (
                    today.Year == monthStart.Year && today.Month == monthStart.Month
                );
                bool isFutureMonth = (monthStart > today);

                mc.IsCurrentMonth = isCurrentMonth;
                mc.IsFutureMonth = isFutureMonth;

                if (joiningDate.Date > monthEnd)
                {
                    mc.StartingBalance = 0m;
                    mc.Used = 0m;
                    mc.BalanceLeft = 0m;
                    continue;
                }

                // Calculate paid leaves taken in this specific month
                decimal usedInMonth = approvedLeaves.Sum(leave =>
                    LeaveUsageCalculator.GetUsage(leave, monthStart, monthEnd).PaidDays
                );

                mc.StartingBalance = runningBalance;
                mc.Used = usedInMonth;
                mc.BalanceLeft = Math.Max(0, runningBalance + mc.Credit - usedInMonth);

                // Balance left rolls forward as next month's starting balance
                runningBalance = mc.BalanceLeft;

                if (usedInMonth > 0)
                {
                    mc.Remarks = $"{usedInMonth.ToString("0.##")} day(s) paid leave taken";
                }
                else if (isCurrentMonth)
                {
                    mc.Remarks = "Current active month";
                }
                else if (isFutureMonth)
                {
                    mc.Remarks = "Projected accrual";
                }
            }
        }

        private async Task<(ILookup<int, CompOffCreditModel> CompOff,
            ILookup<int, LeaveApplicationModel> Birthday)> LoadMonthlyLeaveActivityAsync(
            List<int> employeeIds, DateTime from, DateTime toExclusive)
        {
            var compOffCredits = await _compOffCreditRepository.CompOffCredits.AsNoTracking()
                .Where(x => employeeIds.Contains(x.EmployeeId)
                    && x.ApprovedOn != null
                    && x.Status != "Cancelled" && x.Status != "Rejected"
                    && x.WorkedDate >= from && x.WorkedDate < toExclusive)
                .ToListAsync();

            var birthdayLeaves = await _leaveApplicationRepository.LeaveApplications.AsNoTracking()
                .Include(x => x.LeaveDays)
                .Where(x => employeeIds.Contains(x.EmployeeId) && x.Status == "Approved"
                    && x.LeaveType != null && x.LeaveType.LeaveCode == "BDL"
                    && x.FromDate < toExclusive && x.ToDate >= from)
                .ToListAsync();

            return (compOffCredits.ToLookup(x => x.EmployeeId),
                birthdayLeaves.ToLookup(x => x.EmployeeId));
        }

        private static void PopulateMonthlyLeaveActivity(
            PaidLeaveMonthlyCreditViewModel month,
            IEnumerable<CompOffCreditModel> compOffCredits,
            IEnumerable<LeaveApplicationModel> birthdayLeaves)
        {
            var nextMonth = month.MonthStart.AddMonths(1);
            month.CompOffEarned = compOffCredits
                .Where(x => x.WorkedDate >= month.MonthStart && x.WorkedDate < nextMonth)
                .Sum(x => x.CreditDays);
            month.BirthdayLeaveUsed = birthdayLeaves.Sum(x =>
                LeaveUsageCalculator.GetUsage(x, month.MonthStart, nextMonth.AddDays(-1)).PaidDays);
        }

        [HttpGet]
        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> PaidLeaveBalanceRegister(
            int? year,
            string? searchText,
            string sortBy = "EmployeeCode",
            string sortOrder = "asc",
            int page = 1,
            int? month = null
        )
        {
            const int pageSize = 10;
            DateTime today = DateTime.Today;

            int selectedYear = year ?? (today.Month >= 4 ? today.Year : today.Year - 1);

            DateTime fyStart = new DateTime(selectedYear, 4, 1);
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            int selectedMonth = month is >= 1 and <= 12
                ? month.Value
                : today < fyStart ? 4 : today > fyEnd ? 3 : today.Month;
            var monthStart = fyStart.AddMonths((selectedMonth + 8) % 12);

            var employeesQuery = _employeeRepository
                .Employees.AsNoTracking()
                .Where(x => x.IsActive && x.EmploymentType == "Permanent");

            if (!string.IsNullOrWhiteSpace(searchText))
            {
                string search = searchText.Trim();

                employeesQuery = employeesQuery.Where(x =>
                    x.EmployeeCode!.Contains(search)
                    || x.FirstName!.Contains(search)
                    || x.LastName!.Contains(search)
                );
            }

            var employees = await employeesQuery.OrderBy(x => x.EmployeeCode).ToListAsync();

            var employeeIds = employees.Select(x => x.Id).ToList();

            var approvedPaidLeaves = await _leaveApplicationRepository
    .LeaveApplications.AsNoTracking()
    .Include(l => l.LeaveDays)
    .Where(l =>
        employeeIds.Contains(l.EmployeeId)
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

            var approvedLeavesByEmployee = approvedPaidLeaves.ToLookup(x => x.EmployeeId);
            var monthlyActivity = await LoadMonthlyLeaveActivityAsync(
                employeeIds, monthStart, monthStart.AddMonths(1));

            var usedMap = approvedPaidLeaves
                .GroupBy(l => l.EmployeeId)
                .ToDictionary(
                    group => group.Key,
                    group => group.Sum(l => LeaveUsageCalculator.GetUsage(l, fyStart, fyEnd).PaidDays)
                );

            var pendingPaidLeaves = await _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Include(x => x.LeaveType)
                .Where(x =>
                    employeeIds.Contains(x.EmployeeId)
                    && x.Status == "Pending"
                    && x.FromDate.Date >= fyStart.Date
                    && x.FromDate.Date <= fyEnd.Date
                    && (
                        x.LeaveType == null
                        || x.LeaveType.LeaveCode == null
                        || (x.LeaveType.LeaveCode != "COMP" && x.LeaveType.LeaveCode != "BDL")
                    )
                )
                .GroupBy(x => x.EmployeeId)
                .Select(x => new
                {
                    EmployeeId = x.Key,
                    PendingRequested = x.Sum(l => l.NumberOfDays),
                })
                .ToListAsync();

            var pendingMap = pendingPaidLeaves.ToDictionary(
                x => x.EmployeeId,
                x => x.PendingRequested
            );

            var carryForwardEntries = await _leaveBalanceRepository
                .LeaveBalances.AsNoTracking()
                .Include(x => x.LeaveType)
                .Where(x =>
                    employeeIds.Contains(x.EmployeeId)
                    && x.LeaveYear == selectedYear
                    && x.LeaveType.IsPaidLeave
                    && x.LeaveType.LeaveCode != "COMP"
                    && x.LeaveType.LeaveCode != "BDL"
                )
                .GroupBy(x => x.EmployeeId)
                .Select(x => new
                {
                    EmployeeId = x.Key,
                    CarryForwardDays = x.Sum(b => b.CarryForwardDays),
                })
                .ToListAsync();

            var carryForwardMap = carryForwardEntries.ToDictionary(
                x => x.EmployeeId,
                x => x.CarryForwardDays
            );

            var approvedBirthdayLeaves = await _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Where(x =>
                    employeeIds.Contains(x.EmployeeId)
                    && x.Status == "Approved"
                    && x.LeaveType != null
                    && x.LeaveType.LeaveCode == "BDL"
                    && x.FromDate.Date >= fyStart.Date
                    && x.FromDate.Date <= fyEnd.Date
                )
                .GroupBy(x => x.EmployeeId)
                .Select(x => new { EmployeeId = x.Key, BirthdayUsed = x.Sum(l => l.PaidDays) })
                .ToListAsync();

            var birthdayUsedMap = approvedBirthdayLeaves.ToDictionary(
                x => x.EmployeeId,
                x => x.BirthdayUsed
            );

            // Determine accrual reference date: if viewing current FY, accrue up to today; if past FY, all 12 months; if future, 0
            DateTime accrualRefDate = today < fyStart ? fyStart : (today > fyEnd ? fyEnd : today);
            string accrualMonthLabel = accrualRefDate.ToString("MMM yyyy");

            var model = employees
                .Select(employee =>
                {
                    // Full-year entitlement (e.g. 18.0)
                    decimal entitlement = GetProratedPaidLeaveEntitlement(
                        employee.JoiningDate,
                        fyStart
                    );

                    // Till-date prorated entitlement (accrued from April up to current month)
                    decimal accruedToDate = BuildPaidLeaveMonthlyCredits(
                            employee.JoiningDate,
                            fyStart
                        )
                        .Where(x => x.MonthStart.Date <= accrualRefDate.Date)
                        .Sum(x => x.Credit);

                    decimal carryForwardDays = carryForwardMap.TryGetValue(
                        employee.Id,
                        out var carryForwardValue
                    )
                        ? carryForwardValue
                        : 0m;

                    decimal used = usedMap.TryGetValue(employee.Id, out var value) ? value : 0m;

                    // Full-year balance before pending
                    decimal balanceBeforePending = Math.Max(
                        0,
                        carryForwardDays + entitlement - used
                    );

                    // Till-date balance before pending
                    decimal currentBalanceBeforePending = Math.Max(
                        0,
                        carryForwardDays + accruedToDate - used
                    );

                    decimal pendingRequested = pendingMap.TryGetValue(
                        employee.Id,
                        out var pendingValue
                    )
                        ? pendingValue
                        : 0m;

                    decimal pendingReserved = Math.Min(pendingRequested, balanceBeforePending);

                    decimal birthdayUsed = birthdayUsedMap.TryGetValue(
                        employee.Id,
                        out var birthdayValue
                    )
                        ? birthdayValue
                        : 0m;

                    var monthlyCredits = BuildPaidLeaveMonthlyCredits(employee.JoiningDate, fyStart);
                    PopulateMonthlyLeaveBalances(monthlyCredits, approvedLeavesByEmployee[employee.Id],
                        employee.JoiningDate, carryForwardDays, today);
                    var selectedMonthBalance = monthlyCredits.Single(x => x.MonthStart == monthStart);
                    PopulateMonthlyLeaveActivity(selectedMonthBalance,
                        monthlyActivity.CompOff[employee.Id], monthlyActivity.Birthday[employee.Id]);

                    return new EmployeePaidLeaveBalanceViewModel
                    {
                        SelectedMonthBalance = selectedMonthBalance,
                        EmployeeId = employee.Id,
                        EmployeeCode = employee.EmployeeCode ?? "-",
                        EmployeeName = employee.FullName,
                        JoiningDate = employee.JoiningDate,
                        FinancialYearStart = fyStart,
                        FinancialYearEnd = fyEnd,
                        AnnualEntitlement = AnnualPaidLeaveEntitlement,
                        MonthlyAccrual = MonthlyPaidLeaveAccrual,
                        ProratedEntitlement = entitlement,
                        AccruedToDateEntitlement = accruedToDate,
                        CarryForwardDays = carryForwardDays,
                        PaidUsed = used,
                        PendingPaidLeaveReserved = pendingReserved,
                        PaidBalance = Math.Max(0, balanceBeforePending - pendingReserved), // Year-End projected balance
                        CurrentBalance = Math.Max(0, currentBalanceBeforePending - pendingReserved), // Till-Date active balance
                        AccrualMonthLabel = accrualMonthLabel,
                        BirthdayLeave = new BirthdayLeaveBalanceViewModel
                        {
                            Entitlement = 1m,
                            Used = Math.Min(birthdayUsed, 1m),
                        },
                    };
                })
                .ToList();

            sortBy = sortBy switch
            {
                "EmployeeName" => "EmployeeName",
                "JoiningDate" => "JoiningDate",
                "MonthlyClosingBalance" => "MonthlyClosingBalance",
                "PaidBalance" => "PaidBalance",
                "BirthdayLeave" => "BirthdayLeave",
                _ => "EmployeeCode",
            };
            sortOrder = string.Equals(sortOrder, "desc", StringComparison.OrdinalIgnoreCase)
                ? "desc"
                : "asc";

            model = sortBy switch
            {
                "EmployeeName" => sortOrder == "desc"
                    ? model.OrderByDescending(x => x.EmployeeName).ToList()
                    : model.OrderBy(x => x.EmployeeName).ToList(),
                "JoiningDate" => sortOrder == "desc"
                    ? model.OrderByDescending(x => x.JoiningDate).ToList()
                    : model.OrderBy(x => x.JoiningDate).ToList(),
                "MonthlyClosingBalance" => sortOrder == "desc"
                    ? model.OrderByDescending(x => x.SelectedMonthBalance.BalanceLeft).ToList()
                    : model.OrderBy(x => x.SelectedMonthBalance.BalanceLeft).ToList(),
                "PaidBalance" => sortOrder == "desc"
                    ? model.OrderByDescending(x => x.PaidBalance).ToList()
                    : model.OrderBy(x => x.PaidBalance).ToList(),
                "BirthdayLeave" => sortOrder == "desc"
                    ? model.OrderByDescending(x => x.BirthdayLeave.Available).ToList()
                    : model.OrderBy(x => x.BirthdayLeave.Available).ToList(),
                _ => sortOrder == "desc"
                    ? model.OrderByDescending(x => x.EmployeeCode).ToList()
                    : model.OrderBy(x => x.EmployeeCode).ToList(),
            };

            int totalRecords = model.Count;
            int totalPages = (int)Math.Ceiling(totalRecords / (double)pageSize);
            page = Math.Clamp(page, 1, Math.Max(totalPages, 1));
            var pageItems = model.Skip((page - 1) * pageSize).Take(pageSize).ToList();

            ViewBag.SelectedMonth = monthStart;
            ViewBag.IsProjectedMonth = monthStart > today;
            ViewBag.SelectedYear = selectedYear;
            ViewBag.SearchText = searchText;
            ViewBag.SortBy = sortBy;
            ViewBag.SortOrder = sortOrder;
            ViewBag.Page = page;
            ViewBag.PageSize = pageSize;
            ViewBag.TotalRecords = totalRecords;
            ViewBag.TotalPages = totalPages;

            return View(pageItems);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> UpdatePaidLeaveCarryForward(
            int employeeId,
            int year,
            decimal carryForwardDays
        )
        {
            carryForwardDays = Math.Max(0, carryForwardDays);

            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == employeeId);

            if (employee == null)
            {
                TempData["Error"] = "Employee not found.";
                return RedirectToAction(nameof(PaidLeaveBalanceRegister), new { year });
            }

            var leaveType = await _leaveTypeRepository
                .LeaveTypes.AsNoTracking()
                .Where(x =>
                    x.IsActive && x.IsPaidLeave && x.LeaveCode != "COMP" && x.LeaveCode != "BDL"
                )
                .OrderBy(x => x.Id)
                .FirstOrDefaultAsync();

            if (leaveType == null)
            {
                TempData["Error"] = "Regular paid leave type not found.";
                return RedirectToAction(nameof(PaidLeaveBalanceRegister), new { year });
            }

            DateTime fyStart = new DateTime(year, 4, 1);

            var balance = await _leaveBalanceRepository.LeaveBalances.FirstOrDefaultAsync(x =>
                x.EmployeeId == employeeId && x.LeaveTypeId == leaveType.Id && x.LeaveYear == year
            );

            decimal currentYearAllocation = GetProratedPaidLeaveEntitlement(
                employee.JoiningDate,
                fyStart
            );

            decimal approvedPaidUsed = await _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Include(x => x.LeaveType)
                .Where(x =>
                    x.EmployeeId == employeeId
                    && x.Status == "Approved"
                    && x.FromDate.Date >= fyStart.Date
                    && x.FromDate.Date <= fyStart.AddYears(1).AddDays(-1).Date
                    && (
                        x.LeaveType == null
                        || x.LeaveType.LeaveCode == null
                        || (x.LeaveType.LeaveCode != "COMP" && x.LeaveType.LeaveCode != "BDL")
                    )
                )
                .SumAsync(x => (decimal?)x.PaidDays)
                ?? 0m;

            if (balance == null)
            {
                balance = new LeaveBalanceModel
                {
                    EmployeeId = employeeId,
                    LeaveTypeId = leaveType.Id,
                    LeaveYear = year,
                };

                await _leaveBalanceRepository.AddAsync(balance);
            }

            balance.CurrentYearAllocation = currentYearAllocation;
            balance.CarryForwardDays = carryForwardDays;
            balance.AllocatedDays = currentYearAllocation + carryForwardDays;
            balance.UsedDays = approvedPaidUsed;
            balance.BalanceDays = Math.Max(0, balance.AllocatedDays - approvedPaidUsed);

            await _leaveBalanceRepository.SaveAsync();

            // Automatically re-evaluate and sync leaves, attendance, and salary for this employee in this FY
            await _leaveSyncService.SyncEmployeeAsync(employeeId, year);

            TempData["Success"] =
                $"Paid leave carry forward updated and historical leaves recalculated for {employee.FullName} ({employee.EmployeeCode}).";

            return RedirectToAction(nameof(PaidLeaveBalanceRegister), new { year });
        }

        [HttpGet]
        [Authorize(Roles = "Employee,Admin,HR,Master")]
        public async Task<IActionResult> MyPaidLeaveBalance(int? year)
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(x => x.ApplicationUserId == user.Id);

            if (employee == null)
            {
                TempData["Error"] = "No employee record is mapped to your user account.";

                return RedirectToAction(nameof(Index));
            }

            if (!employee.IsEligibleForPaidLeave)
            {
                TempData["Info"] =
                    "Annual Paid Leave balance is not applicable for your employment type. You can register leaves via Leave Applications.";
                return RedirectToAction(nameof(Index), new { mine = true });
            }

            DateTime today = DateTime.Today;

            int selectedYear = year ?? (today.Month >= 4 ? today.Year : today.Year - 1);

            DateTime fyStart = new DateTime(selectedYear, 4, 1);
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            var snapshot = await GetPaidLeaveBalanceSnapshotAsync(employee, fyStart, 0m);

            var monthlyActivity = await LoadMonthlyLeaveActivityAsync(
                new List<int> { employee.Id }, fyStart, fyEnd.AddDays(1));
            foreach (var month in snapshot.MonthlyCredits)
            {
                PopulateMonthlyLeaveActivity(month,
                    monthlyActivity.CompOff[employee.Id], monthlyActivity.Birthday[employee.Id]);
            }

            ViewBag.SelectedYear = selectedYear;
            ViewBag.EmployeeId = employee.Id;
            int firstYear =
                employee.JoiningDate.Month >= FinancialYearStartMonth
                    ? employee.JoiningDate.Year
                    : employee.JoiningDate.Year - 1;

            int currentYear = today.Month >= FinancialYearStartMonth ? today.Year : today.Year - 1;

            ViewBag.YearOptions = Enumerable
                .Range(firstYear, Math.Max(1, currentYear - firstYear + 1))
                .Reverse()
                .ToList();

            return View(snapshot);
        }

        private async Task NotifyEmployeeLeaveAsync(
            LeaveApplicationModel leaveApplication,
            string notificationType,
            string title,
            string message,
            string actionUrl
        )
        {
            try
            {
                string? recipientUserId = leaveApplication.Employee?.ApplicationUserId;

                if (string.IsNullOrWhiteSpace(recipientUserId))
                {
                    return;
                }

                var recipient = await _userManager.FindByIdAsync(recipientUserId);

                if (recipient == null || !recipient.IsActive)
                {
                    return;
                }

                bool exists = await _notificationService.ExistsAsync(
                    recipient.Id,
                    notificationType,
                    "LeaveApplication",
                    leaveApplication.Id
                );

                if (exists)
                {
                    return;
                }

                await _notificationService.CreateAsync(
                    userId: recipient.Id,
                    title: title,
                    message: message,
                    notificationType: notificationType,
                    referenceType: "LeaveApplication",
                    referenceId: leaveApplication.Id,
                    actionUrl: actionUrl
                );
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Leave notification failed. Type: {NotificationType}, LeaveApplicationId: {LeaveApplicationId}",
                    notificationType,
                    leaveApplication.Id
                );
            }
        }

        private async Task NotifyHrUsersAsync(
            string notificationType,
            string title,
            string message,
            string referenceType,
            int referenceId,
            string actionUrl,
            string? actionUserId
        )
        {
            try
            {
                var admins = await _userManager.GetUsersInRoleAsync("Admin");

                var hrUsers = await _userManager.GetUsersInRoleAsync("HR");

                var masterUsers = await _userManager.GetUsersInRoleAsync("Master");

                var recipients = admins
                    .Concat(hrUsers)
                    .Concat(masterUsers)
                    .Where(x => x.IsActive && x.Id != actionUserId)
                    .GroupBy(x => x.Id)
                    .Select(x => x.First())
                    .ToList();

                foreach (var recipient in recipients)
                {
                    bool exists = await _notificationService.ExistsAsync(
                        recipient.Id,
                        notificationType,
                        referenceType,
                        referenceId
                    );

                    if (exists)
                    {
                        continue;
                    }

                    await _notificationService.CreateAsync(
                        userId: recipient.Id,
                        title: title,
                        message: message,
                        notificationType: notificationType,
                        referenceType: referenceType,
                        referenceId: referenceId,
                        actionUrl: actionUrl
                    );
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Leave broadcast notification failed. Type: {NotificationType}, Reference: {ReferenceType}/{ReferenceId}",
                    notificationType,
                    referenceType,
                    referenceId
                );
            }
        }

        // [Authorize(Roles = "Admin,HR,Master")]
        // public async Task<IActionResult> Dashboard()
        // {
        //     DateTime today = DateTime.Today;
        //     DateTime monthStart = new(today.Year, today.Month, 1);
        //     DateTime nextMonth = monthStart.AddMonths(1);
        //     DateTime upcomingEnd = today.AddDays(30);
        //     DateTime compOffExpiryEnd = today.AddDays(15);

        //     int financialYearStartYear = today.Month >= 4 ? today.Year : today.Year - 1;

        //     var applications = await _leaveApplicationRepository
        //         .LeaveApplications.AsNoTracking()
        //         .Include(x => x.Employee)
        //         .Include(x => x.LeaveType)
        //         .ToListAsync();

        //     var compOffCredits = await _compOffCreditRepository
        //         .CompOffCredits.AsNoTracking()
        //         .Include(x => x.Employee)
        //         .ToListAsync();

        //     var compOffUsages = await _compOffUsageRepository
        //         .CompOffUsages.AsNoTracking()
        //         .ToListAsync();

        //     var model = new LeaveDashboardViewModel
        //     {
        //         Today = today,
        //         FinancialYear =
        //             $"{financialYearStartYear}-{(financialYearStartYear + 1).ToString()[2..]}",
        //     };

        //     model.Summary.TotalThisMonth = applications.Count(x =>
        //         x.AppliedOn >= monthStart && x.AppliedOn < nextMonth
        //     );

        //     model.Summary.PendingApplications = applications.Count(x => x.Status == "Pending");

        //     model.Summary.ApprovedThisMonth = applications.Count(x =>
        //         x.Status == "Approved"
        //         && x.ApprovedOn.HasValue
        //         && x.ApprovedOn.Value >= monthStart
        //         && x.ApprovedOn.Value < nextMonth
        //     );

        //     model.Summary.RejectedThisMonth = applications.Count(x =>
        //         x.Status == "Rejected"
        //         && x.ApprovedOn.HasValue
        //         && x.ApprovedOn.Value >= monthStart
        //         && x.ApprovedOn.Value < nextMonth
        //     );

        //     model.Summary.CancelledThisMonth = applications.Count(x =>
        //         x.Status == "Cancelled"
        //         && x.CancellationReviewedOn.HasValue
        //         && x.CancellationReviewedOn.Value >= monthStart
        //         && x.CancellationReviewedOn.Value < nextMonth
        //     );

        //     model.Summary.CancellationRequests = applications.Count(x =>
        //         x.CancellationStatus == "Pending"
        //     );

        //     model.Summary.OnLeaveToday = applications.Count(x =>
        //         x.Status == "Approved" && x.FromDate <= today && x.ToDate >= today
        //     );

        //     model.Summary.UpcomingLeaves = applications.Count(x =>
        //         x.Status == "Approved" && x.FromDate > today && x.FromDate <= upcomingEnd
        //     );

        //     model.CompOff.PendingRequests = compOffCredits.Count(x => x.Status == "Pending");

        //     model.CompOff.ApprovedAvailableCredits = compOffCredits.Count(x =>
        //         x.Status == "Available" && x.ExpiryDate >= today && x.CreditDays > x.UsedDays
        //     );

        //     model.CompOff.ExpiringSoon = compOffCredits.Count(x =>
        //         x.Status == "Available"
        //         && x.ExpiryDate >= today
        //         && x.ExpiryDate <= compOffExpiryEnd
        //         && x.CreditDays > x.UsedDays
        //     );

        //     model.CompOff.UsedThisMonth = compOffUsages
        //         .Where(x => !x.IsReversed && x.UsedOn >= monthStart && x.UsedOn < nextMonth)
        //         .Sum(x => x.UsedDays);

        //     model.StatusBuckets = BuildLeaveBuckets(
        //         applications
        //             .GroupBy(x => x.Status)
        //             .Select(x => new LeaveDashboardBucket
        //             {
        //                 Label = x.Key,
        //                 Count = x.Count(),
        //                 CssClass = GetLeaveStatusClass(x.Key),
        //             })
        //             .OrderByDescending(x => x.Count)
        //             .ToList()
        //     );

        //     model.LeaveTypeBuckets = BuildLeaveBuckets(
        //         applications
        //             .Where(x => x.Status == "Approved")
        //             .GroupBy(x => x.LeaveType != null ? x.LeaveType.LeaveName : "Unassigned")
        //             .Select(x => new LeaveDashboardBucket
        //             {
        //                 Label = x.Key,
        //                 Count = x.Count(),
        //                 Days = x.Sum(y => y.NumberOfDays),
        //                 CssClass = "bucket-info",
        //             })
        //             .OrderByDescending(x => x.Days)
        //             .Take(6)
        //             .ToList()
        //     );

        //     model.PendingApplications = applications
        //         .Where(x => x.Status == "Pending")
        //         .OrderBy(x => x.AppliedOn)
        //         .Take(5)
        //         .Select(ToLeaveDashboardListItem)
        //         .ToList();

        //     model.OnLeaveToday = applications
        //         .Where(x => x.Status == "Approved" && x.FromDate <= today && x.ToDate >= today)
        //         .OrderBy(x => x.ToDate)
        //         .Take(5)
        //         .Select(x =>
        //         {
        //             var item = ToLeaveDashboardListItem(x);
        //             item.Meta = $"Until {x.ToDate:dd-MMM-yyyy}";
        //             item.Badge = "On Leave";
        //             return item;
        //         })
        //         .ToList();

        //     model.UpcomingLeaves = applications
        //         .Where(x =>
        //             x.Status == "Approved" && x.FromDate > today && x.FromDate <= upcomingEnd
        //         )
        //         .OrderBy(x => x.FromDate)
        //         .Take(5)
        //         .Select(x =>
        //         {
        //             var item = ToLeaveDashboardListItem(x);
        //             item.Meta = $"{x.FromDate:dd-MMM} to {x.ToDate:dd-MMM}";
        //             item.Badge = "Upcoming";
        //             return item;
        //         })
        //         .ToList();

        //     model.CancellationRequests = applications
        //         .Where(x => x.CancellationStatus == "Pending")
        //         .OrderBy(x => x.CancellationRequestedOn)
        //         .Take(5)
        //         .Select(x =>
        //         {
        //             var item = ToLeaveDashboardListItem(x);
        //             item.Meta = x.CancellationRequestedOn?.ToString("dd-MMM-yyyy");
        //             item.Badge = "Cancel";
        //             return item;
        //         })
        //         .ToList();

        //     model.ExpiringCompOffCredits = compOffCredits
        //         .Where(x =>
        //             x.Status == "Available"
        //             && x.ExpiryDate >= today
        //             && x.ExpiryDate <= compOffExpiryEnd
        //             && x.CreditDays > x.UsedDays
        //         )
        //         .OrderBy(x => x.ExpiryDate)
        //         .Take(5)
        //         .Select(x => new LeaveDashboardListItem
        //         {
        //             EmployeeId = x.EmployeeId,
        //             EmployeeName = x.Employee?.FullName ?? "-",
        //             Subtitle = $"{x.CreditDays - x.UsedDays:0.##} day(s) available",
        //             Meta = x.ExpiryDate.ToString("dd-MMM-yyyy"),
        //             Badge = "Expiring",
        //         })
        //         .ToList();

        //     return View(model);
        // }

        [Authorize(Roles = "Admin,HR,Master")]
        public IActionResult Dashboard()
        {
            return RedirectToAction("Index", "Dashboard", new { tab = "leaves" });
        }

        // private static List<LeaveDashboardBucket> BuildLeaveBuckets(
        //     List<LeaveDashboardBucket> buckets
        // )
        // {
        //     decimal total = buckets.Sum(x => x.Days > 0 ? x.Days : x.Count);

        //     foreach (var bucket in buckets)
        //     {
        //         decimal value = bucket.Days > 0 ? bucket.Days : bucket.Count;

        //         bucket.Percent = total == 0 ? 0 : Math.Round(value * 100 / total, 2);
        //     }

        //     return buckets;
        // }

        // private static LeaveDashboardListItem ToLeaveDashboardListItem(
        //     LeaveApplicationModel application
        // )
        // {
        //     return new LeaveDashboardListItem
        //     {
        //         LeaveApplicationId = application.Id,
        //         EmployeeId = application.EmployeeId,
        //         EmployeeName = application.Employee?.FullName ?? "-",
        //         Subtitle = application.LeaveType?.LeaveName ?? "Leave",
        //         Meta = $"{application.FromDate:dd-MMM} to {application.ToDate:dd-MMM}",
        //         Badge = application.Status,
        //     };
        // }

        // private static string GetLeaveStatusClass(string status)
        // {
        //     return status switch
        //     {
        //         "Approved" => "bucket-success",
        //         "Pending" => "bucket-warning",
        //         "Rejected" => "bucket-danger",
        //         "Cancelled" => "bucket-neutral",
        //         _ => "bucket-info",
        //     };
        // }

        private static bool IsLeaveOverlap(
    LeaveApplicationModel existingLeave,
    LeaveApplicationModel newLeave,
    IReadOnlySet<DateTime> requestedDates)
        {

            if (requestedDates.Count == 0)
            {
                return false;
            }

            if (existingLeave.LeaveDays.Count > 0)
            {
                return existingLeave.LeaveDays.Any(day =>
                    requestedDates.Contains(day.LeaveDate.Date)
                    && day.Status is ("Active" or "CancellationRequested")
                    && (
                        !newLeave.IsHalfDay
                        || day.DayValue != 0.5m
                        || string.IsNullOrWhiteSpace(day.HalfDaySession)
                        || string.Equals(
                            day.HalfDaySession,
                            newLeave.HalfDaySession,
                            StringComparison.OrdinalIgnoreCase)
                    ));
            }
            bool dateRangesOverlap =
                newLeave.FromDate.Date <= existingLeave.ToDate.Date
                && newLeave.ToDate.Date >= existingLeave.FromDate.Date;

            if (!dateRangesOverlap)
            {
                return false;
            }

            if (!existingLeave.IsHalfDay || !newLeave.IsHalfDay)
            {
                return true;
            }

            bool sameDate = existingLeave.FromDate.Date == newLeave.FromDate.Date;

            if (!sameDate)
            {
                return true;
            }

            return string.Equals(
                existingLeave.HalfDaySession,
                newLeave.HalfDaySession,
                StringComparison.OrdinalIgnoreCase
            );
        }

        private static bool IsValidHalfDaySession(string? halfDaySession)
        {
            return string.Equals(halfDaySession, "FirstHalf", StringComparison.OrdinalIgnoreCase)
                || string.Equals(halfDaySession, "SecondHalf", StringComparison.OrdinalIgnoreCase);
        }

        private async Task<decimal> CalculateLeaveDaysAsync(LeaveApplicationModel leaveApplication)
        {
            if (leaveApplication.FromDate.Date > leaveApplication.ToDate.Date)
            {
                return 0m;
            }

            if (leaveApplication.IsHalfDay)
            {
                return await _workingDayService.IsWorkingDayAsync(leaveApplication.FromDate.Date)
                    ? 0.5m
                    : 0m;
            }

            return (await GetLeaveWorkingDatesAsync(leaveApplication)).Count;
        }

        private async Task<List<DateTime>> GetLeaveWorkingDatesAsync(
            LeaveApplicationModel leaveApplication
        )
        {
            var dates = new List<DateTime>();

            if (leaveApplication.FromDate.Date > leaveApplication.ToDate.Date)
            {
                return dates;
            }

            for (
                var date = leaveApplication.FromDate.Date;
                date <= leaveApplication.ToDate.Date;
                date = date.AddDays(1)
            )
            {
                if (await _workingDayService.IsWorkingDayAsync(date))
                {
                    dates.Add(date);
                }
            }

            return dates;
        }

        private static decimal GetLeaveDayValue(
            LeaveApplicationModel leaveApplication,
            DateTime date
        )
        {
            if (leaveApplication.IsHalfDay && leaveApplication.FromDate.Date == date.Date)
            {
                return 0.5m;
            }

            return 1m;
        }

        private static string BuildLeaveAttendanceRemarks(LeaveApplicationModel leaveApplication)
        {
            if (!leaveApplication.IsHalfDay)
            {
                return $"Leave approved: {leaveApplication.ApplicationNumber}";
            }

            string sessionText = string.Equals(
                leaveApplication.HalfDaySession,
                "FirstHalf",
                StringComparison.OrdinalIgnoreCase
            )
                ? "first half"
                : "second half";

            return $"Half-day leave approved ({sessionText}): {leaveApplication.ApplicationNumber}";
        }

        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> ExportApplications()
        {
            var applications = await _leaveApplicationRepository
                .LeaveApplications.Include(x => x.Employee)
                .Include(x => x.LeaveType)
                .OrderByDescending(x => x.AppliedOn)
                .ToListAsync();

            using var workbook = new XLWorkbook();

            var worksheet = workbook.Worksheets.Add("Leave Applications");

            worksheet.Cell("A1").Value = "Application No";
            worksheet.Cell("B1").Value = "Employee Code";
            worksheet.Cell("C1").Value = "Employee Name";
            worksheet.Cell("D1").Value = "Leave Type";
            worksheet.Cell("E1").Value = "From Date";
            worksheet.Cell("F1").Value = "To Date";
            worksheet.Cell("G1").Value = "Days";
            worksheet.Cell("H1").Value = "Status";
            worksheet.Cell("I1").Value = "Reason";
            worksheet.Cell("J1").Value = "Applied On";
            worksheet.Cell("K1").Value = "Approved By";
            worksheet.Cell("L1").Value = "Approved On";

            int row = 2;

            foreach (var item in applications)
            {
                worksheet.Cell(row, 1).Value = item.ApplicationNumber;
                worksheet.Cell(row, 2).Value = item.Employee?.EmployeeCode;
                worksheet.Cell(row, 3).Value = item.Employee?.FullName;
                worksheet.Cell(row, 4).Value = item.LeaveType?.LeaveName;
                worksheet.Cell(row, 5).Value = item.FromDate;
                worksheet.Cell(row, 6).Value = item.ToDate;
                worksheet.Cell(row, 7).Value = item.NumberOfDays;
                worksheet.Cell(row, 8).Value = item.Status;
                worksheet.Cell(row, 9).Value = item.Reason;
                worksheet.Cell(row, 10).Value = item.AppliedOn;
                worksheet.Cell(row, 11).Value = item.ApprovedBy;
                worksheet.Cell(row, 12).Value = item.ApprovedOn;

                row++;
            }

            var headerRange = worksheet.Range("A1:L1");
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.LightBlue;

            worksheet.Column(5).Style.DateFormat.Format = "dd-MMM-yyyy";
            worksheet.Column(6).Style.DateFormat.Format = "dd-MMM-yyyy";
            worksheet.Column(10).Style.DateFormat.Format = "dd-MMM-yyyy HH:mm";
            worksheet.Column(12).Style.DateFormat.Format = "dd-MMM-yyyy HH:mm";

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();

            workbook.SaveAs(stream);

            return File(
                stream.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"LeaveApplications_{DateTime.Now:yyyyMMddHHmmss}.xlsx"
            );
        }

        private bool IsAttendanceStatus(string? status, params string[] validStatuses)
        {
            if (string.IsNullOrWhiteSpace(status))
            {
                return false;
            }

            return validStatuses.Any(x =>
                string.Equals(status.Trim(), x, StringComparison.OrdinalIgnoreCase)
            );
        }

        private static bool IsBirthdayLeave(LeaveTypeModel leaveType)
        {
            return string.Equals(leaveType.LeaveCode, "BDL", StringComparison.OrdinalIgnoreCase)
                || leaveType.LeaveName.Contains("Birthday", StringComparison.OrdinalIgnoreCase);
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

            DateTime birthdayInFy = DateTime.MinValue;

            for (int year = fyStart.Year; year <= fyEnd.Year; year++)
            {
                DateTime birthday = GetBirthdayForYear(dateOfBirth.Value, year);

                if (birthday.Date >= fyStart.Date && birthday.Date <= fyEnd.Date)
                {
                    birthdayInFy = birthday.Date;
                    break;
                }
            }

            return birthdayInFy != DateTime.MinValue
                && leaveDate.Date >= birthdayInFy
                && leaveDate.Date <= fyEnd.Date;
        }

        private static DateTime GetBirthdayForYear(DateTime dateOfBirth, int year)
        {
            if (dateOfBirth.Month == 2 && dateOfBirth.Day == 29 && !DateTime.IsLeapYear(year))
            {
                return new DateTime(year, 2, 28);
            }

            return new DateTime(year, dateOfBirth.Month, dateOfBirth.Day);
        }

        private async Task<BirthdayLeaveBalanceViewModel> GetBirthdayLeaveBalanceAsync(
            EmployeeModel employee,
            DateTime referenceDate,
            int? excludeLeaveApplicationId = null
        )
        {
            DateTime financialYearStart = GetFinancialYearStart(referenceDate);

            DateTime financialYearEnd = GetFinancialYearEnd(referenceDate);

            var birthdayLeaveQuery = _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Include(x => x.LeaveType)
                .Where(x =>
                    x.EmployeeId == employee.Id
                    && x.Status == "Approved"
                    && x.FromDate.Date >= financialYearStart.Date
                    && x.FromDate.Date <= financialYearEnd.Date
                    && x.LeaveType != null
                    && x.LeaveType.LeaveCode == "BDL"
                );

            if (excludeLeaveApplicationId.HasValue)
            {
                birthdayLeaveQuery = birthdayLeaveQuery.Where(x =>
                    x.Id != excludeLeaveApplicationId.Value
                );
            }

            decimal used = await birthdayLeaveQuery.SumAsync(x => (decimal?)x.PaidDays) ?? 0m;

            return new BirthdayLeaveBalanceViewModel
            {
                Entitlement = 1m,
                Used = Math.Min(used, 1m),
            };
        }

        private static DateTime GetFinancialYearStart(DateTime date)
        {
            return date.Month >= FinancialYearStartMonth
                ? new DateTime(date.Year, FinancialYearStartMonth, FinancialYearStartDay)
                : new DateTime(date.Year - 1, FinancialYearStartMonth, FinancialYearStartDay);
        }

        private static DateTime GetFinancialYearEnd(DateTime date)
        {
            return GetFinancialYearStart(date).AddYears(1).AddDays(-1);
        }

        private static int GetMonthsJoinedLate(DateTime joiningDate, DateTime financialYearStart)
        {
            if (joiningDate.Date <= financialYearStart.Date)
            {
                return 0;
            }

            int monthsLate =
                ((joiningDate.Year - financialYearStart.Year) * 12)
                + joiningDate.Month
                - financialYearStart.Month;

            if (joiningDate.Day > FinancialYearStartDay)
            {
                monthsLate += 1;
            }

            return Math.Clamp(monthsLate, 0, 12);
        }

        private static decimal GetProratedPaidLeaveEntitlement(
            DateTime joiningDate,
            DateTime financialYearStart
        )
        {
            return BuildPaidLeaveMonthlyCredits(joiningDate, financialYearStart).Sum(x => x.Credit);
        }

        private static List<PaidLeaveMonthlyCreditViewModel> BuildPaidLeaveMonthlyCredits(
            DateTime joiningDate,
            DateTime financialYearStart
        )
        {
            var credits = new List<PaidLeaveMonthlyCreditViewModel>();

            for (int monthIndex = 0; monthIndex < 12; monthIndex++)
            {
                var monthStart = financialYearStart.Date.AddMonths(monthIndex);
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);
                decimal credit;
                string remarks;

                if (joiningDate.Date > monthEnd)
                {
                    credit = 0m;
                    remarks = "Before joining";
                }
                else if (
                    joiningDate.Year == monthStart.Year
                    && joiningDate.Month == monthStart.Month
                )
                {
                    credit = joiningDate.Day > 15 ? 1m : MonthlyPaidLeaveAccrual;

                    remarks = joiningDate.Day > 15 ? "Joined after 15th" : "Joined on/before 15th";
                }
                else
                {
                    credit = MonthlyPaidLeaveAccrual;
                    remarks = "Full month";
                }

                credits.Add(
                    new PaidLeaveMonthlyCreditViewModel
                    {
                        MonthStart = monthStart,
                        Credit = credit,
                        Remarks = remarks,
                    }
                );
            }

            return credits;
        }

        private async Task<PaidLeaveBalanceSnapshotViewModel> GetPaidLeaveBalanceSnapshotAsync(
            EmployeeModel employee,
            DateTime referenceDate,
            decimal requestedDays,
            int? excludeLeaveApplicationId = null,
            bool useLeaveDateBalance = false
        )
        {
            DateTime fyStart = GetFinancialYearStart(referenceDate);
            DateTime fyEnd = GetFinancialYearEnd(referenceDate);

            // If employee is not eligible for paid leave pool (e.g. Intern/Contract/Consultant),
            // all requested days are treated as registered/unpaid days without touching leave balances.
            if (!employee.IsEligibleForPaidLeave)
            {
                return new PaidLeaveBalanceSnapshotViewModel
                {
                    FinancialYearStart = fyStart,
                    FinancialYearEnd = fyEnd,
                    AnnualEntitlement = 0m,
                    MonthlyAccrual = 0m,
                    ProratedEntitlement = 0m,
                    CarryForwardDays = 0m,
                    PaidLeaveUsed = 0m,
                    PendingPaidLeaveReserved = 0m,
                    PaidLeaveBalance = 0m,
                    MonthlyCredits = new List<PaidLeaveMonthlyCreditViewModel>(),
                    RequestedDays = requestedDays,
                    PaidDaysForRequest = 0m,
                    UnpaidDaysForRequest = requestedDays,
                    BirthdayLeave = new BirthdayLeaveBalanceViewModel
                    {
                        Entitlement = 0m,
                        Used = 0m,
                    },
                };
            }

            var monthlyCredits = BuildPaidLeaveMonthlyCredits(employee.JoiningDate, fyStart);

            decimal proratedEntitlement = monthlyCredits.Sum(x => x.Credit);

            decimal carryForwardDays = await GetPaidLeaveCarryForwardDaysAsync(
                employee.Id,
                fyStart.Year
            );

            var approvedLeavesQuery = _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Include(x => x.LeaveType)
                .Include(x => x.LeaveDays)
                .Where(x =>
                    x.EmployeeId == employee.Id
                    && x.Status == "Approved"
                    && x.FromDate.Date <= fyEnd.Date
                    && x.ToDate.Date >= fyStart.Date
                    && (
                        x.LeaveType == null
                        || x.LeaveType.LeaveCode == null
                        || (x.LeaveType.LeaveCode != "COMP" && x.LeaveType.LeaveCode != "BDL")
                    )
                );

            if (excludeLeaveApplicationId.HasValue)
            {
                approvedLeavesQuery = approvedLeavesQuery.Where(x =>
                    x.Id != excludeLeaveApplicationId.Value
                );
            }

            var approvedLeaves = await approvedLeavesQuery.ToListAsync();

            decimal paidLeaveUsed = approvedLeaves.Sum(leave =>
                LeaveUsageCalculator.GetUsage(leave, fyStart, fyEnd).PaidDays
            );

            DateTime today = DateTime.Today;

            PopulateMonthlyLeaveBalances(
                monthlyCredits, approvedLeaves, employee.JoiningDate, carryForwardDays, today);

            var pendingLeavesQuery = _leaveApplicationRepository
                .LeaveApplications.AsNoTracking()
                .Include(x => x.LeaveType)
                .Where(x =>
                    x.EmployeeId == employee.Id
                    && x.Status == "Pending"
                    && x.FromDate.Date >= fyStart.Date
                    && x.FromDate.Date <= fyEnd.Date
                    && (
                        x.LeaveType == null
                        || x.LeaveType.LeaveCode == null
                        || (x.LeaveType.LeaveCode != "COMP" && x.LeaveType.LeaveCode != "BDL")
                    )
                );

            if (excludeLeaveApplicationId.HasValue)
            {
                pendingLeavesQuery = pendingLeavesQuery.Where(x =>
                    x.Id != excludeLeaveApplicationId.Value
                );
            }

            decimal pendingRequestedDays = await pendingLeavesQuery.SumAsync(x =>
                (decimal?)x.NumberOfDays
            ) ?? 0m;

            DateTime accrualRefDate = today < fyStart ? fyStart : (today > fyEnd ? fyEnd : today);
            string accrualMonthLabel = accrualRefDate.ToString("MMM yyyy");

            // Till-date prorated entitlement (accrued from April up to current month)
            decimal accruedToDate = monthlyCredits
                .Where(x => x.MonthStart.Date <= accrualRefDate.Date)
                .Sum(x => x.Credit);

            // Full year balance before pending
            decimal balanceBeforePending = Math.Max(
                0,
                carryForwardDays + proratedEntitlement - paidLeaveUsed
            );

            // Till-date active balance before pending
            decimal currentBalanceBeforePending = Math.Max(
                0,
                carryForwardDays + accruedToDate - paidLeaveUsed
            );

            decimal pendingPaidLeaveReserved = Math.Min(pendingRequestedDays, balanceBeforePending);

            decimal paidLeaveBalance = Math.Max(0, balanceBeforePending - pendingPaidLeaveReserved); // Year-End projected
            decimal currentBalance = Math.Max(
                0,
                currentBalanceBeforePending - pendingPaidLeaveReserved
            ); // Till-Date available

            DateTime? balanceAsOfDate = null;
            if (useLeaveDateBalance && referenceDate.Date < today)
            {
                balanceAsOfDate = referenceDate.Date;
                var requestMonth = monthlyCredits.Single(credit =>
                    credit.MonthStart.Year == referenceDate.Year
                    && credit.MonthStart.Month == referenceDate.Month);

                // Start with the previous month's closing balance and credit the request month.
                // Only dated usage through the request date can reduce this historical balance.
                decimal usedInRequestMonth = approvedLeaves.Sum(leave =>
                    LeaveUsageCalculator.GetUsage(
                        leave, requestMonth.MonthStart, referenceDate.Date).PaidDays);
                decimal pendingThroughRequestDate = await pendingLeavesQuery
                    .Where(leave => leave.FromDate.Date <= referenceDate.Date)
                    .SumAsync(leave => (decimal?)leave.NumberOfDays) ?? 0m;

                accruedToDate = monthlyCredits
                    .Where(credit => credit.MonthStart <= requestMonth.MonthStart)
                    .Sum(credit => credit.Credit);
                accrualMonthLabel = requestMonth.MonthLabel;
                paidLeaveUsed = monthlyCredits
                    .Where(credit => credit.MonthStart < requestMonth.MonthStart)
                    .Sum(credit => credit.Used) + usedInRequestMonth;
                decimal availableOnLeaveDate = employee.JoiningDate.Date > referenceDate.Date
                    ? 0m
                    : Math.Max(0m, requestMonth.StartingBalance + requestMonth.Credit - usedInRequestMonth);
                pendingPaidLeaveReserved = Math.Min(pendingThroughRequestDate, availableOnLeaveDate);
                currentBalance = availableOnLeaveDate - pendingPaidLeaveReserved;
            }

            decimal paidDaysForRequest = Math.Min(requestedDays, currentBalance);
            decimal unpaidDaysForRequest = Math.Max(0, requestedDays - paidDaysForRequest);

            return new PaidLeaveBalanceSnapshotViewModel
            {
                FinancialYearStart = fyStart,
                FinancialYearEnd = fyEnd,
                AnnualEntitlement = AnnualPaidLeaveEntitlement,
                MonthlyAccrual = MonthlyPaidLeaveAccrual,
                ProratedEntitlement = proratedEntitlement,
                AccruedToDateEntitlement = accruedToDate,
                CurrentBalance = currentBalance,
                BalanceAsOfDate = balanceAsOfDate,
                AccrualMonthLabel = accrualMonthLabel,
                CarryForwardDays = carryForwardDays,
                PaidLeaveUsed = paidLeaveUsed,
                PendingPaidLeaveReserved = pendingPaidLeaveReserved,
                PaidLeaveBalance = paidLeaveBalance,
                MonthlyCredits = monthlyCredits,
                RequestedDays = requestedDays,
                PaidDaysForRequest = paidDaysForRequest,
                UnpaidDaysForRequest = unpaidDaysForRequest,

                BirthdayLeave = await GetBirthdayLeaveBalanceAsync(
                    employee,
                    referenceDate,
                    excludeLeaveApplicationId
                ),
            };
        }

        private async Task<decimal> GetPaidLeaveCarryForwardDaysAsync(int employeeId, int leaveYear)
        {
            return await _leaveBalanceRepository
                .LeaveBalances.AsNoTracking()
                .Include(x => x.LeaveType)
                .Where(x =>
                    x.EmployeeId == employeeId
                    && x.LeaveYear == leaveYear
                    && x.LeaveType.IsPaidLeave
                    && x.LeaveType.LeaveCode != "COMP"
                    && x.LeaveType.LeaveCode != "BDL"
                )
                .SumAsync(x => (decimal?)x.CarryForwardDays)
                ?? 0m;
        }

        private async Task<List<LeaveApplicationDayModel>> EnsureLeaveApplicationDaysAsync(
            LeaveApplicationModel leaveApplication
        )
        {
            var leaveDays = await _leaveApplicationDayRepository
                .LeaveApplicationDays.Where(x => x.LeaveApplicationId == leaveApplication.Id)
                .OrderBy(x => x.LeaveDate)
                .ToListAsync();

            if (leaveDays.Any() || leaveApplication.Status != "Approved")
            {
                return leaveDays;
            }

            await RebuildLeaveApplicationDaysAsync(leaveApplication);

            return await _leaveApplicationDayRepository
                .LeaveApplicationDays.Where(x => x.LeaveApplicationId == leaveApplication.Id)
                .OrderBy(x => x.LeaveDate)
                .ToListAsync();
        }

        private async Task<bool> ReverseCompOffUsageAsync(
            int leaveApplicationId,
            decimal daysToReverse
        )
        {
            if (daysToReverse <= 0)
            {
                return true;
            }

            var usages = await _compOffUsageRepository
                .CompOffUsages.Include(x => x.CompOffCredit)
                .Where(x =>
                    x.LeaveApplicationId == leaveApplicationId && !x.IsReversed && x.UsedDays > 0
                )
                .OrderByDescending(x => x.UsedOn)
                .ThenByDescending(x => x.Id)
                .ToListAsync();

            if (!usages.Any())
            {
                return false;
            }

            decimal remainingDays = daysToReverse;

            foreach (var usage in usages)
            {
                if (remainingDays <= 0)
                {
                    break;
                }

                var credit = usage.CompOffCredit;

                if (credit == null)
                {
                    return false;
                }

                decimal reverseDays = Math.Min(usage.UsedDays, remainingDays);

                credit.UsedDays -= reverseDays;

                if (credit.UsedDays < 0)
                {
                    credit.UsedDays = 0;
                }

                credit.Status = credit.ExpiryDate.Date < DateTime.Today ? "Expired" : "Available";

                credit.UpdatedOn = DateTime.Now;

                usage.UsedDays -= reverseDays;

                if (usage.UsedDays <= 0)
                {
                    usage.UsedDays = 0;
                    usage.IsReversed = true;
                    usage.ReversedOn = DateTime.Now;
                    usage.ReversedBy = User.Identity?.Name;
                }

                await _compOffCreditRepository.UpdateAsync(credit);
                await _compOffUsageRepository.UpdateAsync(usage);

                remainingDays -= reverseDays;
            }

            return remainingDays <= 0;
        }

        private async Task RebuildLeaveApplicationDaysAsync(LeaveApplicationModel leaveApplication)
        {
            var existingDays = await _leaveApplicationDayRepository
                .LeaveApplicationDays.Where(x => x.LeaveApplicationId == leaveApplication.Id)
                .ToListAsync();

            if (existingDays.Any())
            {
                await _leaveApplicationDayRepository.DeleteRangeAsync(existingDays);
            }

            var workingDates = await GetLeaveWorkingDatesAsync(leaveApplication);

            decimal remainingPaidDays = leaveApplication.PaidDays;

            var leaveDays = new List<LeaveApplicationDayModel>();

            foreach (var date in workingDates)
            {
                decimal dayValue = GetLeaveDayValue(leaveApplication, date);

                decimal paidDays = Math.Min(dayValue, remainingPaidDays);
                decimal unpaidDays = dayValue - paidDays;

                leaveDays.Add(
                    new LeaveApplicationDayModel
                    {
                        LeaveApplicationId = leaveApplication.Id,
                        LeaveDate = date,
                        DayValue = dayValue,
                        PaidDays = paidDays,
                        UnpaidDays = unpaidDays,
                        Status = "Active",
                        HalfDaySession = leaveApplication.IsHalfDay
                            ? leaveApplication.HalfDaySession
                            : null,
                    }
                );

                remainingPaidDays -= paidDays;
            }

            if (leaveDays.Any())
            {
                await _leaveApplicationDayRepository.AddRangeAsync(leaveDays);
            }

            await _leaveApplicationDayRepository.SaveAsync();
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> RecalculateAllPaidLeaveBalances(int year)
        {
            var result = await _leaveSyncService.SyncAllAsync(
                year,
                new SyncRunRequest(
                    "Paid Leave Balance Register", User.Identity?.Name,
                    User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                )
            );
            TempData[result.Success ? "Success" : "Error"] = result.Message;
            return RedirectToAction(nameof(PaidLeaveBalanceRegister), new { year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> RollOverCarryForward(int year)
        {
            var result = await _leaveSyncService.RollOverCarryForwardAsync(
                year,
                new SyncRunRequest(
                    "Roll Over", User.Identity?.Name,
                    User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                )
            );
            TempData[result.Success ? "Success" : "Error"] = result.Message;
            return RedirectToAction(nameof(PaidLeaveBalanceRegister), new { year });
        }

        /// <summary>
        /// Re-evaluates all approved regular leaves in chronological order against the employee's total pool
        /// (Carry Forward + Annual Entitlement) so historical leaves automatically absorb updated balances.
        /// </summary>
        private async Task RecalculateEmployeePaidLeavesAsync(int employeeId, int financialYear)
        {
            var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(e =>
                e.Id == employeeId
            );
            if (employee == null || !employee.IsEligibleForPaidLeave)
                return;

            DateTime fyStart = new DateTime(
                financialYear,
                FinancialYearStartMonth,
                FinancialYearStartDay
            );
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            // 1. Total available pool
            decimal carryForward = await GetPaidLeaveCarryForwardDaysAsync(
                employeeId,
                financialYear
            );
            decimal proratedEntitlement = GetProratedPaidLeaveEntitlement(
                employee.JoiningDate,
                fyStart
            );
            decimal availablePool = carryForward + proratedEntitlement;

            // 2. Fetch all approved regular leaves ordered chronologically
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

            // 3. Watermark re-allocation
            foreach (var leave in approvedLeaves)
            {
                decimal requested = leave.NumberOfDays;
                decimal paid = Math.Min(requested, Math.Max(0, availablePool));
                decimal unpaid = Math.Max(0, requested - paid);

                leave.PaidDays = paid;
                leave.UnpaidDays = unpaid;
                availablePool -= paid;

                await _leaveApplicationRepository.UpdateAsync(leave);
                await RebuildLeaveApplicationDaysAsync(leave);
            }

            await _leaveApplicationRepository.SaveAsync();
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> GetPaidLeaveUsageBreakdown(int employeeId, int year)
        {
            bool isAdminOrHr =
                User.IsInRole("Admin") || User.IsInRole("HR") || User.IsInRole("Master");

            var employee = await _employeeRepository
                .Employees.AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == employeeId);

            if (employee == null)
            {
                return Json(new { success = false, message = "Employee not found." });
            }

            if (!isAdminOrHr)
            {
                var user = await _userManager.GetUserAsync(User);
                if (
                    user == null
                    || employee.ApplicationUserId != user.Id
                    || !employee.IsEligibleForPaidLeave
                )
                {
                    return Forbid();
                }
            }

            DateTime fyStart = new DateTime(year, FinancialYearStartMonth, FinancialYearStartDay);
            DateTime fyEnd = fyStart.AddYears(1).AddDays(-1);

            var approvedApplications = await _leaveApplicationRepository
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
       .OrderBy(l => l.FromDate)
       .ToListAsync();

            var approvedLeaves = approvedApplications
                .Select(l => new { Leave = l, Usage = LeaveUsageCalculator.GetUsage(l, fyStart, fyEnd) })
                .Where(x => x.Usage.Days > 0m)
                .Select(x => new
                {
                    id = x.Leave.Id,
                    applicationNumber = x.Leave.ApplicationNumber,
                    leaveType = x.Leave.LeaveType?.LeaveName ?? "Regular Leave",
                    fromDate = x.Leave.FromDate.ToString("dd-MMM-yyyy"),
                    toDate = x.Leave.ToDate.ToString("dd-MMM-yyyy"),
                    numberOfDays = x.Usage.Days,
                    paidDays = x.Usage.PaidDays,
                    unpaidDays = x.Usage.UnpaidDays,
                    approvedOn = x.Leave.ApprovedOn?.ToString("dd-MMM-yyyy") ?? "-",
                })
                .ToList();

            return Json(
               new
               {
                   success = true,
                   employeeName = employee.FullName,
                   employeeCode = employee.EmployeeCode,
                   totalPaidUsed = approvedLeaves.Sum(x => x.paidDays),
                   totalUnpaid = approvedLeaves.Sum(x => x.unpaidDays),
                   leaves = approvedLeaves,
               }
           );
        }

        #endregion Actions
    }
}

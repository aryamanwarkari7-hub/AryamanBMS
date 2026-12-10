using AryamanBMS.Business.Interfaces;
using AryamanBMS.Data;
using AryamanBMS.Services.Interfaces;
using AryamanBMS.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Controllers
{
    [Authorize]
    [Authorize(Roles = "Admin,HR,Master")]
    public class DashboardController : Controller
    {
        #region Actions

        private readonly ApplicationDbContext _context;
        private readonly IWorkingDayService _workingDayService;
        private readonly IProjectAccessService _projectAccessService;
        private readonly IAccountsFinanceDashboardService _accountsFinanceDashboardService;
        private readonly IGstDashboardService _gstDashboardService;

        public DashboardController(
            ApplicationDbContext context,
            IWorkingDayService workingDayService,
            IProjectAccessService projectAccessService,
            IAccountsFinanceDashboardService accountsFinanceDashboardService,
            IGstDashboardService gstDashboardService
        )
        {
            _context = context;
            _workingDayService = workingDayService;
            _projectAccessService = projectAccessService;
            _accountsFinanceDashboardService = accountsFinanceDashboardService;
            _gstDashboardService = gstDashboardService;
        }

        public async Task<IActionResult> Index(
            string? tab = null,
            int? day = null,
            int? month = null,
            int? year = null,
            string? viewType = null
        )
        {
            string activeTab = NormalizeTab(tab, User.IsInRole("Master"));

            DateTime today = DateTime.Today;
            DateTime monthStart = new(today.Year, today.Month, 1);
            DateTime nextMonth = monthStart.AddMonths(1);
            DateTime exitWindowEnd = today.AddDays(30);

            var model = new MainDashboardViewModel
            {
                ActiveTab = activeTab,
                Today = today,
                FinancialYear = GetFinancialYear(today),
            };

            if (activeTab != "all")
            {
                if (activeTab == "employees")
                {
                    model.EmployeeDashboard = await BuildEmployeeDashboardAsync(
                        today,
                        monthStart,
                        nextMonth,
                        exitWindowEnd
                    );
                }

                if (activeTab == "attendance")
                {
                    model.AttendanceDashboard = await BuildAttendanceDashboardAsync(
                        day,
                        month,
                        year
                    );
                }

                if (activeTab == "leaves")
                {
                    model.LeaveDashboard = await BuildLeaveDashboardAsync(
                        today,
                        monthStart,
                        nextMonth
                    );
                }

                if (activeTab == "salary")
                {
                    model.SalaryDashboard = await BuildSalaryDashboardAsync(
                        viewType ?? "Monthly",
                        month,
                        year
                    );
                }

                if (activeTab == "projects")
                {
                    model.ProjectOverviewDashboard = await BuildProjectOverviewDashboardAsync(
                        today
                    );
                }

                if (activeTab == "finance")
                {
                    model.AccountsFinanceDashboard = await BuildAccountsFinanceDashboardAsync(
                        month,
                        year
                    );
                }

                if (activeTab == "gst")
                {
                    model.GstDashboard = await BuildGstDashboardAsync(
                        month ?? 0,
                        year ?? 0
                    );
                }

                return View(model);
            }

            var latestPayrollPeriod = await _context
                .SalaryRecords.OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .Select(x => new { x.Month, x.Year })
                .FirstOrDefaultAsync();

            int payrollMonth = latestPayrollPeriod?.Month ?? today.Month;
            int payrollYear = latestPayrollPeriod?.Year ?? today.Year;

            model.Hr.TotalEmployees = await _context.Employees.CountAsync();
            model.Hr.ActiveEmployees = await _context.Employees.CountAsync(x => x.IsActive);
            model.Hr.InactiveEmployees = Math.Max(
                model.Hr.TotalEmployees - model.Hr.ActiveEmployees,
                0
            );

            model.Hr.OnLeaveToday = await _context.LeaveApplications.CountAsync(x =>
                x.Status == "Approved" && x.FromDate <= today && x.ToDate >= today
            );

            model.Hr.PresentToday = await _context.Attendances.CountAsync(x =>
                x.AttendanceDate == today && (x.Status == "P" || x.Status == "OD")
            );

            model.Hr.AbsentToday = await _context.Attendances.CountAsync(x =>
                x.AttendanceDate == today && x.Status == "A"
            );

            model.Hr.PendingLeaveApplications = await _context.LeaveApplications.CountAsync(x =>
                x.Status == "Pending"
            );

            model.Hr.PendingCompOffRequests = await _context.CompOffCredits.CountAsync(x =>
                x.Status == "Pending"
            );

            model.Hr.UpcomingExits = await _context.Employees.CountAsync(x =>
                x.LastWorkingDate.HasValue
                && x.LastWorkingDate.Value >= today
                && x.LastWorkingDate.Value <= exitWindowEnd
            );

            model.Payroll.CurrentMonth = payrollMonth;
            model.Payroll.CurrentYear = payrollYear;
            model.Payroll.CurrentMonthLabel = new DateTime(payrollYear, payrollMonth, 1).ToString(
                "MMM yyyy"
            );

            model.Projects.TotalProjects = await _context.Projects.CountAsync();
            model.Projects.ActiveProjects = await _context.Projects.CountAsync(x =>
                x.IsActive && x.Status != "Completed" && x.Status != "Cancelled"
            );

            model.Projects.OpenTasks = await _context.ProjectTasks.CountAsync(x =>
                x.IsActive && x.Status != "Completed"
            );

            model.Projects.OverdueTasks = await _context.ProjectTasks.CountAsync(x =>
                x.IsActive
                && x.Status != "Completed"
                && x.DueDate.HasValue
                && x.DueDate.Value < today
            );

            model.Projects.OpenRisks = await _context.ProjectRisks.CountAsync(x =>
                x.IsActive && x.RiskStatus == "Open"
            );

            model.Projects.PendingActionItems = await _context.ProjectMeetingActionItems.CountAsync(
                x => x.IsActive && x.ActionStatus != "Completed"
            );

            model.Finance.TotalInvoiced = await _context
                .Invoices.Where(x => !x.IsDeleted && x.InvoiceStatus != "Cancelled")
                .SumAsync(x => (decimal?)x.GrandTotal)
                ?? 0m;

            model.Finance.OutstandingReceivables = await _context
                .Invoices.Where(x =>
                    !x.IsDeleted && x.InvoiceStatus != "Cancelled" && x.BalanceAmount > 0
                )
                .SumAsync(x => (decimal?)x.BalanceAmount)
                ?? 0m;

            model.Finance.OverdueReceivables = await _context
                .Invoices.Where(x =>
                    !x.IsDeleted
                    && x.InvoiceStatus != "Cancelled"
                    && x.BalanceAmount > 0
                    && x.DueDate.HasValue
                    && x.DueDate.Value < today
                )
                .SumAsync(x => (decimal?)x.BalanceAmount)
                ?? 0m;

            model.Finance.CollectionThisMonth = await _context
                .PaymentReceipts.Where(x =>
                    x.IsActive
                    && !x.IsCancelled
                    && x.ReceiptDate >= monthStart
                    && x.ReceiptDate < nextMonth
                )
                .SumAsync(x => (decimal?)x.AmountReceived)
                ?? 0m;

            model.Finance.DraftInvoices = await _context.Invoices.CountAsync(x =>
                !x.IsDeleted && x.InvoiceStatus == "Draft"
            );

            model.Finance.PendingExpenseVouchers = await _context.ExpenseVouchers.CountAsync(x =>
                x.IsActive
                && !x.IsReversed
                && x.ApprovalStatus != "Posted"
                && x.ApprovalStatus != "Rejected"
            );

            model.Finance.AdvanceReceiptBalance = await _context
                .AdvanceReceipts.Where(x => !x.IsCancelled && x.AvailableBalance > 0)
                .SumAsync(x => (decimal?)x.AvailableBalance)
                ?? 0m;

            model.Finance.AssetBookValue = await _context
                .OfficeAssets.Where(x => x.IsActive)
                .SumAsync(x => (decimal?)x.WrittenDownValue)
                ?? 0m;

            model.Payroll.CurrentMonth = today.Month;
            model.Payroll.CurrentYear = today.Year;
            model.Payroll.CurrentMonthLabel = today.ToString("MMM yyyy");
            model.Payroll.ActiveAssetsCount = await _context.OfficeAssets.CountAsync(x =>
                x.IsActive
            );

            var currentSalaries = await _context
                .SalaryRecords.Where(x => x.Month == payrollMonth && x.Year == payrollYear)
                .Select(x => new { x.PaymentStatus, x.NetSalary })
                .ToListAsync();

            model.Payroll.PayrollEmployeesCount = currentSalaries.Count;
            model.Payroll.PayrollPaidCount = currentSalaries.Count(x =>
                string.Equals(x.PaymentStatus, "Paid", StringComparison.OrdinalIgnoreCase)
            );
            model.Payroll.PayrollPendingCount =
                model.Payroll.PayrollEmployeesCount - model.Payroll.PayrollPaidCount;
            model.Payroll.TotalNetPayroll = currentSalaries.Sum(x => x.NetSalary);
            model.Payroll.PayrollCompletionPercent =
                model.Payroll.PayrollEmployeesCount == 0
                    ? 0m
                    : Math.Round(
                        (decimal)model.Payroll.PayrollPaidCount
                            * 100m
                            / model.Payroll.PayrollEmployeesCount,
                        1
                    );

            model.Finance.NetGstPayable = await _context
                .GstMonthlySnapshots.OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .Select(x => x.NetGSTPayable)
                .FirstOrDefaultAsync();

            model.PendingApprovals =
                model.Hr.PendingLeaveApplications
                + model.Hr.PendingCompOffRequests
                + model.Finance.PendingExpenseVouchers;

            model.OverdueItems =
                model.Projects.OverdueTasks
                + await _context.ProjectRisks.CountAsync(x =>
                    x.IsActive
                    && x.RiskStatus == "Open"
                    && x.TargetResolutionDate.HasValue
                    && x.TargetResolutionDate.Value < today
                )
                + await _context.ProjectMeetingActionItems.CountAsync(x =>
                    x.IsActive
                    && x.ActionStatus != "Completed"
                    && x.DueDate.HasValue
                    && x.DueDate.Value < today
                );

            model.FinanceAttention =
                model.Finance.DraftInvoices
                + model.Finance.PendingExpenseVouchers
                + await _context.Invoices.CountAsync(x =>
                    !x.IsDeleted
                    && x.InvoiceStatus != "Cancelled"
                    && x.BalanceAmount > 0
                    && x.DueDate.HasValue
                    && x.DueDate.Value < today
                );

            model.RecentEmployees = await _context
                .Employees.OrderByDescending(x => x.Id)
                .Take(5)
                .Select(x => new DashboardListItem
                {
                    Title = ((x.FirstName ?? "") + " " + (x.LastName ?? "")).Trim(),
                    Subtitle = x.EmployeeCode,
                    Meta = x.JoiningDate.ToString("dd-MMM-yyyy"),
                    Badge = x.IsActive ? "Active" : "Inactive",
                    Controller = "Employee",
                    Action = "Details",
                    RouteId = x.Id,
                })
                .ToListAsync();

            var overdueTaskRows = await _context
                .ProjectTasks.Include(x => x.Project)
                .Where(x =>
                    x.IsActive
                    && x.Status != "Completed"
                    && x.DueDate.HasValue
                    && x.DueDate.Value < today
                )
                .OrderBy(x => x.DueDate)
                .Take(5)
                .Select(x => new
                {
                    x.Id,
                    x.TaskTitle,
                    ProjectName = x.Project != null ? x.Project.ProjectName : "",
                    DueDate = x.DueDate!.Value,
                    x.Priority,
                })
                .ToListAsync();

            model.OverdueTasks = overdueTaskRows
                .Select(x => new DashboardListItem
                {
                    Title = x.TaskTitle,
                    Subtitle = x.ProjectName,
                    Meta = (today.Date - x.DueDate.Date).Days + "d overdue",
                    Badge = x.Priority,
                    Controller = "ProjectTask",
                    Action = "Details",
                    RouteId = x.Id,
                })
                .ToList();

            model.PendingActionItemsList = await _context
                .ProjectMeetingActionItems.Include(x => x.Meeting)
                    .ThenInclude(m => m!.Project)
                .Where(x => x.IsActive && x.ActionStatus != "Completed")
                .OrderBy(x => x.DueDate ?? DateTime.MaxValue)
                .Take(5)
                .Select(x => new DashboardListItem
                {
                    Title = x.ActionTitle,
                    Subtitle =
                        x.Meeting != null && x.Meeting.Project != null
                            ? x.Meeting.Project.ProjectName
                            : "Meeting Action",
                    Meta = x.DueDate.HasValue
                        ? x.DueDate.Value.ToString("dd-MMM-yyyy")
                        : "No due date",
                    Badge = x.ActionStatus,
                    Controller = "MOM",
                    Action = "Details",
                    RouteId = x.MeetingId,
                })
                .ToListAsync();

            model.ActiveProjectHealth = await BuildActiveProjectHealthAsync(today);

            model.HighRisks = await _context
                .ProjectRisks.Include(x => x.Project)
                .Where(x => x.IsActive && x.RiskStatus == "Open")
                .OrderByDescending(x => x.RiskScore)
                .Take(5)
                .Select(x => new DashboardListItem
                {
                    Title = x.RiskTitle,
                    Subtitle = x.Project != null ? x.Project.ProjectName : "",
                    Meta = "Score " + x.RiskScore,
                    Badge = x.Severity,
                    Controller = "Risk",
                    Action = "Details",
                    RouteId = x.Id,
                })
                .ToListAsync();

            model.OverdueInvoices = await _context
                .Invoices.Include(x => x.Client)
                .Where(x =>
                    !x.IsDeleted
                    && x.InvoiceStatus != "Cancelled"
                    && x.BalanceAmount > 0
                    && x.DueDate.HasValue
                    && x.DueDate.Value < today
                )
                .OrderBy(x => x.DueDate)
                .Take(5)
                .Select(x => new DashboardListItem
                {
                    Title = x.InvoiceNo,
                    Subtitle = x.Client != null ? x.Client.ClientName : "",
                    Meta = x.BalanceAmount.ToString("N2"),
                    Badge = x.PaymentStatus,
                    Controller = "Invoice",
                    Action = "Details",
                    RouteId = x.InvoiceId,
                })
                .ToListAsync();

            model.PendingExpenses = await _context
                .ExpenseVouchers.Include(x => x.Category)
                .Where(x =>
                    x.IsActive
                    && !x.IsReversed
                    && x.ApprovalStatus != "Posted"
                    && x.ApprovalStatus != "Rejected"
                )
                .OrderByDescending(x => x.VoucherDate)
                .Take(5)
                .Select(x => new DashboardListItem
                {
                    Title = x.VoucherNumber,
                    Subtitle = x.Category != null ? x.Category.CategoryName : x.Description,
                    Meta = x.TotalAmount.ToString("N2"),
                    Badge = x.ApprovalStatus,
                    Controller = "ExpenseVoucher",
                    Action = "Details",
                    RouteId = x.ExpenseVoucherId,
                })
                .ToListAsync();

            model.ProjectStatusBuckets = await BuildProjectStatusBucketsAsync();
            model.ReceivableBuckets = await BuildReceivableBucketsAsync(today);
            model.DepartmentEmployeeBuckets = await BuildDepartmentEmployeeBucketsAsync();
            model.TaskHealthBuckets = await BuildTaskHealthBucketsAsync(today);
            model.MonthlyInvoiceCollectionBuckets = await BuildMonthlyInvoiceCollectionBucketsAsync(
                monthStart
            );
            model.FinancePressureBuckets = BuildFinancePressureBuckets(model);

            return View(model);
        }

        private static string NormalizeTab(string? tab, bool isMaster)
        {
            string normalized = (tab ?? "all").Trim().ToLowerInvariant();

            if (
                isMaster
                && (normalized == "employees" || normalized == "salary" || normalized == "gst")
            )
            {
                return "all";
            }

            return normalized switch
            {
                "employees"
                or "attendance"
                or "leaves"
                or "salary"
                or "projects"
                or "finance"
                or "gst" => normalized,
                _ => "all",
            };
        }

        private async Task<EmployeeDashboardViewModel> BuildEmployeeDashboardAsync(
            DateTime today,
            DateTime monthStart,
            DateTime nextMonth,
            DateTime exitWindowEnd
        )
        {
            int fyStartYear = today.Month >= 4 ? today.Year : today.Year - 1;
            DateTime fyStart = new(fyStartYear, 4, 1);
            DateTime fyEnd = fyStart.AddYears(1);

            var employees = await _context
                .Employees.AsNoTracking()
                .Include(x => x.Department)
                .Include(x => x.Designation)
                .Include(x => x.Documents)
                .ToListAsync();

            var empModel = new EmployeeDashboardViewModel
            {
                Today = today,
                FinancialYear = $"{fyStartYear}-{(fyStartYear + 1).ToString()[2..]}",
            };

            empModel.Headcount.TotalEmployees = employees.Count;
            empModel.Headcount.ActiveEmployees = employees.Count(x => x.IsActive);
            empModel.Headcount.InactiveEmployees = employees.Count(x => !x.IsActive);
            empModel.Headcount.JoinedThisMonth = employees.Count(x =>
                x.JoiningDate >= monthStart && x.JoiningDate < nextMonth
            );
            empModel.Headcount.JoinedThisFinancialYear = employees.Count(x =>
                x.JoiningDate >= fyStart && x.JoiningDate < fyEnd
            );
            empModel.Headcount.UpcomingExits = employees.Count(x =>
                x.LastWorkingDate.HasValue
                && x.LastWorkingDate.Value >= today
                && x.LastWorkingDate.Value <= exitWindowEnd
            );

            empModel.Compliance.MissingPan = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.PanNo)
            );
            empModel.Compliance.MissingAadhaar = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.AadhaarNo)
            );
            empModel.Compliance.MissingUan = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.UanNo)
            );
            empModel.Compliance.MissingEsic = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.EsicNo)
            );
            empModel.Compliance.MissingOfficialEmail = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.OfficialEmail)
            );
            empModel.Compliance.MissingMobileNumber = employees.Count(x =>
                string.IsNullOrWhiteSpace(x.MobileNumber)
            );
            empModel.Compliance.EmployeesWithoutDocuments = employees.Count(x =>
                x.Documents == null || !x.Documents.Any()
            );
            empModel.Compliance.MissingPanCardDoc = employees.Count(x =>
                x.Documents == null || !x.Documents.Any(d => d.DocumentType == "PAN Card")
            );
            empModel.Compliance.MissingAadhaarCardDoc = employees.Count(x =>
                x.Documents == null || !x.Documents.Any(d => d.DocumentType == "Aadhaar Card")
            );
            empModel.Compliance.MissingBankProofDoc = employees.Count(x =>
                x.Documents == null || !x.Documents.Any(d => d.DocumentType == "Bank Proof")
            );
            empModel.Compliance.MissingAddressProofDoc = employees.Count(x =>
                x.Documents == null || !x.Documents.Any(d => d.DocumentType == "Address Proof")
            );
            empModel.Compliance.MissingOfferLetterDoc = employees.Count(x =>
                x.Documents == null || !x.Documents.Any(d => d.DocumentType == "Offer Letter")
            );
            empModel.Compliance.MissingSignedNdaDoc = employees.Count(x =>
                x.Documents == null || !x.Documents.Any(d => d.DocumentType == "Signed NDA")
            );

            empModel.DepartmentBuckets = BuildEmpBuckets(
                employees
                    .Where(x => x.IsActive)
                    .GroupBy(x => x.Department?.DepartmentName ?? "Unassigned")
                    .Select(x => new EmployeeDashboardBucket
                    {
                        Label = x.Key,
                        Count = x.Count(),
                        CssClass = "bucket-info",
                    })
                    .OrderByDescending(x => x.Count)
                    .Take(6)
                    .ToList()
            );

            empModel.EmploymentTypeBuckets = BuildEmpBuckets(
                employees
                    .Where(x => x.IsActive)
                    .GroupBy(x =>
                        string.IsNullOrWhiteSpace(x.EmploymentType) ? "Not Set" : x.EmploymentType
                    )
                    .Select(x => new EmployeeDashboardBucket
                    {
                        Label = x.Key,
                        Count = x.Count(),
                        CssClass = "bucket-success",
                    })
                    .OrderByDescending(x => x.Count)
                    .ToList()
            );

            empModel.GenderBuckets = BuildEmpBuckets(
                employees
                    .Where(x => x.IsActive)
                    .GroupBy(x => string.IsNullOrWhiteSpace(x.Gender) ? "Not Set" : x.Gender)
                    .Select(x => new EmployeeDashboardBucket
                    {
                        Label = x.Key,
                        Count = x.Count(),
                        CssClass = "bucket-warning",
                    })
                    .OrderByDescending(x => x.Count)
                    .ToList()
            );

            empModel.RecentEmployees = employees
                .OrderByDescending(x => x.Id)
                .Take(5)
                .Select(ToEmpListItem)
                .ToList();

            empModel.UpcomingExits = employees
                .Where(x =>
                    x.LastWorkingDate.HasValue
                    && x.LastWorkingDate.Value >= today
                    && x.LastWorkingDate.Value <= exitWindowEnd
                )
                .OrderBy(x => x.LastWorkingDate)
                .Take(5)
                .Select(x =>
                {
                    var item = ToEmpListItem(x);
                    item.Meta = x.LastWorkingDate?.ToString("dd-MMM-yyyy") ?? "";
                    item.Badge = "Exit";
                    return item;
                })
                .ToList();

            empModel.MissingComplianceEmployees = employees
                .Where(x =>
                    string.IsNullOrWhiteSpace(x.PanNo)
                    || string.IsNullOrWhiteSpace(x.AadhaarNo)
                    || string.IsNullOrWhiteSpace(x.UanNo)
                    || string.IsNullOrWhiteSpace(x.EsicNo)
                    || string.IsNullOrWhiteSpace(x.OfficialEmail)
                    || string.IsNullOrWhiteSpace(x.MobileNumber)
                )
                .OrderBy(x => x.EmployeeCode)
                .Take(5)
                .Select(x =>
                {
                    var item = ToEmpListItem(x);
                    item.Meta = "Missing profile";
                    item.Badge = "Review";
                    return item;
                })
                .ToList();

            empModel.EmployeesWithoutDocuments = employees
                .Where(x => x.Documents == null || !x.Documents.Any())
                .OrderBy(x => x.EmployeeCode)
                .Take(5)
                .Select(x =>
                {
                    var item = ToEmpListItem(x);
                    item.Meta = "No docs";
                    item.Badge = "Docs";
                    return item;
                })
                .ToList();

            return empModel;
        }

        private async Task<AttendanceDashboardViewModel> BuildAttendanceDashboardAsync(
            int? day,
            int? month,
            int? year
        )
        {
            var today = DateTime.Today;
            int selectedMonth = month ?? today.Month;
            int selectedYear = year ?? today.Year;
            int totalDays = DateTime.DaysInMonth(selectedYear, selectedMonth);

            DateTime? selectedDate =
                day.HasValue && day.Value >= 1 && day.Value <= totalDays
                    ? new DateTime(selectedYear, selectedMonth, day.Value)
                    : null;

            var employees = await _context
                .Employees.AsNoTracking()
                .Where(e => e.IsActive)
                .OrderBy(e => e.FirstName)
                .ThenBy(e => e.LastName)
                .ToListAsync();

            var attendanceRecords = await _context
                .Attendances.AsNoTracking()
                .Include(a => a.Employee)
                .Where(a =>
                    a.AttendanceDate.Month == selectedMonth && a.AttendanceDate.Year == selectedYear
                )
                .ToListAsync();

            var attendanceByEmployeeDate = attendanceRecords
                .GroupBy(a => (a.EmployeeId, Date: a.AttendanceDate.Date))
                .ToDictionary(
                    g => g.Key,
                    g =>
                        g.OrderByDescending(a => a.CheckInTime.HasValue)
                            .ThenByDescending(a => a.Id)
                            .First()
                );

            var displayAttendanceRecords = new List<Models.AttendanceModel>();

            foreach (var employee in employees)
            {
                for (int calendarDay = 1; calendarDay <= totalDays; calendarDay++)
                {
                    var date = new DateTime(selectedYear, selectedMonth, calendarDay);

                    if (
                        attendanceByEmployeeDate.TryGetValue(
                            (employee.Id, date.Date),
                            out var record
                        )
                    )
                    {
                        displayAttendanceRecords.Add(record);
                        continue;
                    }

                    if (
                        date.Date > today.Date
                        || employee.JoiningDate.Date > date.Date
                        || (
                            employee.LastWorkingDate.HasValue
                            && employee.LastWorkingDate.Value.Date < date.Date
                        )
                    )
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

                    displayAttendanceRecords.Add(
                        new Models.AttendanceModel
                        {
                            EmployeeId = employee.Id,
                            Employee = employee,
                            AttendanceDate = date,
                            Status = status,
                            AttendanceValue = 0,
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

            var monthStart = new DateTime(selectedYear, selectedMonth, 1);
            var monthEnd = new DateTime(selectedYear, selectedMonth, totalDays);
            var defaultSummaryDate =
                monthStart > today ? monthStart
                : monthEnd > today ? today
                : monthEnd;

            DateTime summaryDate = selectedDate ?? defaultSummaryDate;

            var summaryRecords = displayAttendanceRecords
                .Where(a => a.AttendanceDate.Date == summaryDate.Date)
                .ToList();

            var missingEmployeeIds = summaryRecords
                .Where(a => a.Status == "M")
                .Select(a => a.EmployeeId)
                .Distinct()
                .ToHashSet();

            var vm = new AttendanceDashboardViewModel
            {
                Month = selectedMonth,
                Year = selectedYear,
                TotalDays = totalDays,
                SummaryDate = summaryDate,
                TotalActiveEmployees = employees.Count,
            };

            foreach (var employee in employees)
            {
                var empAtt = new EmployeeAttendanceViewModel
                {
                    EmployeeId = employee.Id,
                    EmployeeCode = employee.EmployeeCode ?? string.Empty,
                    EmployeeName = employee.FullName,
                };

                for (int calendarDay = 1; calendarDay <= totalDays; calendarDay++)
                {
                    var record = displayAttendanceRecords.FirstOrDefault(a =>
                        a.EmployeeId == employee.Id && a.AttendanceDate.Day == calendarDay
                    );

                    string status = record?.Status ?? "";
                    empAtt.DailyStatus[calendarDay] = status;

                    switch (status)
                    {
                        case "P":
                            empAtt.PresentCount++;
                            break;
                        case "A":
                            empAtt.AbsentCount++;
                            break;
                        case "M":
                            empAtt.MissingCount++;
                            break;
                        case "L":
                            empAtt.LeaveCount++;
                            break;
                        case "H":
                            empAtt.HolidayCount++;
                            break;
                        case "WO":
                            empAtt.WeekOffCount++;
                            break;
                        case "OD":
                            empAtt.OnDutyCount++;
                            break;
                    }
                }

                vm.Employees.Add(empAtt);
            }

            vm.PresentToday = summaryRecords.Count(a => a.Status == "P");
            vm.AbsentToday = summaryRecords.Count(a => a.Status == "A");
            vm.OnLeaveToday = summaryRecords.Count(a => a.Status == "L");
            vm.OnDutyToday = summaryRecords.Count(a => a.Status == "OD");
            vm.NotMarkedToday = missingEmployeeIds.Count;
            vm.MissingCheckoutCount = summaryRecords.Count(a =>
                a.CheckInTime.HasValue && !a.CheckOutTime.HasValue
            );
            vm.AttendancePercentage =
                employees.Count > 0
                    ? Math.Round((decimal)vm.PresentToday / employees.Count * 100, 2)
                    : 0;

            vm.StatusBuckets = BuildAttBuckets(
                new List<AttendanceDashboardBucket>
                {
                    new()
                    {
                        Label = "Present",
                        Count = vm.PresentToday,
                        CssClass = "bucket-success",
                    },
                    new()
                    {
                        Label = "Absent",
                        Count = vm.AbsentToday,
                        CssClass = "bucket-danger",
                    },
                    new()
                    {
                        Label = "Leave",
                        Count = vm.OnLeaveToday,
                        CssClass = "bucket-warning",
                    },
                    new()
                    {
                        Label = "On Duty",
                        Count = vm.OnDutyToday,
                        CssClass = "bucket-info",
                    },
                    new()
                    {
                        Label = "Missing",
                        Count = vm.NotMarkedToday,
                        CssClass = "bucket-danger",
                    },
                }
            );

            vm.MonthlyStatusBuckets = BuildAttBuckets(
                new List<AttendanceDashboardBucket>
                {
                    new()
                    {
                        Label = "Present",
                        Count = vm.Employees.Sum(x => x.PresentCount),
                        CssClass = "bucket-success",
                    },
                    new()
                    {
                        Label = "Absent",
                        Count = vm.Employees.Sum(x => x.AbsentCount),
                        CssClass = "bucket-danger",
                    },
                    new()
                    {
                        Label = "Missing",
                        Count = vm.Employees.Sum(x => x.MissingCount),
                        CssClass = "bucket-danger",
                    },
                    new()
                    {
                        Label = "Leave",
                        Count = vm.Employees.Sum(x => x.LeaveCount),
                        CssClass = "bucket-warning",
                    },
                    new()
                    {
                        Label = "Holiday",
                        Count = vm.Employees.Sum(x => x.HolidayCount),
                        CssClass = "bucket-info",
                    },
                    new()
                    {
                        Label = "Week Off",
                        Count = vm.Employees.Sum(x => x.WeekOffCount),
                        CssClass = "bucket-neutral",
                    },
                    new()
                    {
                        Label = "On Duty",
                        Count = vm.Employees.Sum(x => x.OnDutyCount),
                        CssClass = "bucket-info",
                    },
                }
            );

            for (int calendarDay = 1; calendarDay <= totalDays; calendarDay++)
            {
                var dayRecords = displayAttendanceRecords
                    .Where(a => a.AttendanceDate.Day == calendarDay)
                    .ToList();
                int dayPresent = dayRecords.Count(a => a.Status == "P");

                vm.DayTrends.Add(
                    new AttendanceDashboardDayTrend
                    {
                        Day = calendarDay,
                        PresentCount = dayPresent,
                        LeaveCount = dayRecords.Count(a => a.Status == "L"),
                        AbsentCount = dayRecords.Count(a => a.Status == "A"),
                        NotMarkedCount = dayRecords.Count(a => a.Status == "M"),
                        PresentPercent =
                            employees.Count > 0
                                ? Math.Round((decimal)dayPresent / employees.Count * 100, 2)
                                : 0,
                    }
                );
            }

            vm.NotMarkedEmployees = summaryRecords
                .Where(a => a.Status == "M" && a.Employee != null)
                .OrderBy(a => a.Employee!.FirstName)
                .Take(8)
                .Select(a =>
                    ToAttListItem(a.Employee!, "Missing", summaryDate.ToString("dd-MMM-yyyy"))
                )
                .ToList();

            vm.OnLeaveEmployees = summaryRecords
                .Where(a => a.Status == "L" && a.Employee != null)
                .OrderBy(a => a.Employee!.FirstName)
                .Take(8)
                .Select(a => ToAttListItem(a.Employee!, "Leave", a.Remarks))
                .ToList();

            vm.MissingCheckoutEmployees = summaryRecords
                .Where(a =>
                    a.CheckInTime.HasValue && !a.CheckOutTime.HasValue && a.Employee != null
                )
                .OrderBy(a => a.Employee!.FirstName)
                .Take(8)
                .Select(a =>
                    ToAttListItem(
                        a.Employee!,
                        "Missing checkout",
                        a.CheckInTime?.ToString("hh:mm tt")
                    )
                )
                .ToList();

            ViewBag.SelectedDay = day;
            ViewBag.SelectedMonth = selectedMonth;
            ViewBag.SelectedYear = selectedYear;
            ViewBag.SelectedDate = selectedDate;
            ViewBag.IsDailyView = selectedDate.HasValue;
            ViewBag.DailyAttendance = selectedDate.HasValue
                ? summaryRecords
                    .OrderBy(a => a.Employee!.FirstName)
                    .ThenBy(a => a.Employee!.LastName)
                    .ToList()
                : new List<Models.AttendanceModel>();

            return vm;
        }

        private static List<AttendanceDashboardBucket> BuildAttBuckets(
            List<AttendanceDashboardBucket> buckets
        )
        {
            int total = buckets.Sum(x => x.Count);
            foreach (var bucket in buckets)
            {
                bucket.Percent =
                    total == 0 ? 0 : Math.Round((decimal)bucket.Count / total * 100, 2);
            }
            return buckets;
        }

        private static AttendanceDashboardListItem ToAttListItem(
            Models.EmployeeModel emp,
            string badge,
            string? meta
        )
        {
            return new AttendanceDashboardListItem
            {
                EmployeeId = emp.Id,
                EmployeeCode = emp.EmployeeCode ?? string.Empty,
                EmployeeName = emp.FullName,
                Badge = badge,
                Meta = meta,
            };
        }

        private static List<EmployeeDashboardBucket> BuildEmpBuckets(
            List<EmployeeDashboardBucket> buckets
        )
        {
            int total = buckets.Sum(x => x.Count);
            foreach (var bucket in buckets)
            {
                bucket.Percent =
                    total == 0 ? 0 : Math.Round((decimal)bucket.Count * 100 / total, 2);
            }
            return buckets;
        }

        private static EmployeeDashboardListItem ToEmpListItem(Models.EmployeeModel employee)
        {
            return new EmployeeDashboardListItem
            {
                EmployeeId = employee.Id,
                EmployeeCode = employee.EmployeeCode ?? string.Empty,
                EmployeeName = employee.FullName,
                Subtitle = employee.Department?.DepartmentName
                    ?? employee.Designation?.DesignationName
                    ?? "Unassigned",
                Meta = employee.JoiningDate.ToString("dd-MMM-yyyy"),
                Badge = employee.IsActive ? "Active" : "Inactive",
            };
        }

        private async Task<List<DashboardBucket>> BuildDepartmentEmployeeBucketsAsync()
        {
            var employees = await _context
                .Employees.Include(x => x.Department)
                .Where(x => x.IsActive)
                .Select(x => new
                {
                    DepartmentName = x.Department != null
                        ? x.Department.DepartmentName
                        : "Unassigned",
                })
                .ToListAsync();

            var raw = employees
                .GroupBy(x => x.DepartmentName)
                .Select(x => new DashboardBucket
                {
                    Label = x.Key,
                    Count = x.Count(),
                    CssClass = "bucket-info",
                })
                .OrderByDescending(x => x.Count)
                .Take(5)
                .ToList();

            int total = raw.Sum(x => x.Count);

            foreach (var item in raw)
            {
                item.Percent = total == 0 ? 0 : Math.Round((decimal)item.Count * 100 / total, 2);
            }

            return raw;
        }

        private async Task<List<DashboardBucket>> BuildProjectStatusBucketsAsync()
        {
            var raw = await _context
                .Projects.GroupBy(x => x.Status)
                .Select(x => new DashboardBucket { Label = x.Key, Count = x.Count() })
                .ToListAsync();

            int total = raw.Sum(x => x.Count);

            foreach (var item in raw)
            {
                item.Percent = total == 0 ? 0 : Math.Round((decimal)item.Count * 100 / total, 2);
                item.CssClass = GetStatusClass(item.Label);
            }

            return raw;
        }

        private async Task<List<DashboardBucket>> BuildTaskHealthBucketsAsync(DateTime today)
        {
            int completed = await _context.ProjectTasks.CountAsync(x =>
                x.IsActive && x.Status == "Completed"
            );

            int overdue = await _context.ProjectTasks.CountAsync(x =>
                x.IsActive
                && x.Status != "Completed"
                && x.DueDate.HasValue
                && x.DueDate.Value < today
            );

            int inProgress = await _context.ProjectTasks.CountAsync(x =>
                x.IsActive
                && x.Status == "In Progress"
                && !(x.DueDate.HasValue && x.DueDate.Value < today)
            );

            int notStarted = await _context.ProjectTasks.CountAsync(x =>
                x.IsActive
                && x.Status == "Not Started"
                && !(x.DueDate.HasValue && x.DueDate.Value < today)
            );

            var buckets = new List<DashboardBucket>
            {
                new()
                {
                    Label = "Completed",
                    Count = completed,
                    CssClass = "bucket-success",
                },
                new()
                {
                    Label = "In Progress",
                    Count = inProgress,
                    CssClass = "bucket-info",
                },
                new()
                {
                    Label = "Not Started",
                    Count = notStarted,
                    CssClass = "bucket-neutral",
                },
                new()
                {
                    Label = "Overdue",
                    Count = overdue,
                    CssClass = "bucket-danger",
                },
            };

            int total = buckets.Sum(x => x.Count);

            foreach (var item in buckets)
            {
                item.Percent = total == 0 ? 0 : Math.Round((decimal)item.Count * 100 / total, 2);
            }

            return buckets;
        }

        private async Task<List<DashboardBucket>> BuildReceivableBucketsAsync(DateTime today)
        {
            var invoices = await _context
                .Invoices.Where(x =>
                    !x.IsDeleted
                    && x.InvoiceStatus != "Cancelled"
                    && x.BalanceAmount > 0
                    && x.DueDate.HasValue
                )
                .Select(x => new { x.BalanceAmount, x.DueDate })
                .ToListAsync();

            decimal total = invoices.Sum(x => x.BalanceAmount);

            var buckets = new List<DashboardBucket>
            {
                CreateReceivableBucket(
                    "0-30",
                    invoices
                        .Where(x => (today - x.DueDate!.Value).Days <= 30)
                        .Sum(x => x.BalanceAmount),
                    total,
                    "bucket-info"
                ),
                CreateReceivableBucket(
                    "31-60",
                    invoices
                        .Where(x => (today - x.DueDate!.Value).Days is > 30 and <= 60)
                        .Sum(x => x.BalanceAmount),
                    total,
                    "bucket-warning"
                ),
                CreateReceivableBucket(
                    "61-90",
                    invoices
                        .Where(x => (today - x.DueDate!.Value).Days is > 60 and <= 90)
                        .Sum(x => x.BalanceAmount),
                    total,
                    "bucket-danger"
                ),
                CreateReceivableBucket(
                    "90+",
                    invoices
                        .Where(x => (today - x.DueDate!.Value).Days > 90)
                        .Sum(x => x.BalanceAmount),
                    total,
                    "bucket-critical"
                ),
            };

            return buckets;
        }

        private async Task<List<DashboardBucket>> BuildMonthlyInvoiceCollectionBucketsAsync(
            DateTime currentMonthStart
        )
        {
            DateTime firstMonth = currentMonthStart.AddMonths(-5);
            DateTime nextMonth = currentMonthStart.AddMonths(1);

            var invoiceRows = await _context
                .Invoices.Where(x =>
                    !x.IsDeleted
                    && x.InvoiceStatus != "Cancelled"
                    && x.InvoiceDate >= firstMonth
                    && x.InvoiceDate < nextMonth
                )
                .Select(x => new { x.InvoiceDate, x.GrandTotal })
                .ToListAsync();

            var receiptRows = await _context
                .PaymentReceipts.Where(x =>
                    x.IsActive
                    && !x.IsCancelled
                    && x.ReceiptDate >= firstMonth
                    && x.ReceiptDate < nextMonth
                )
                .Select(x => new { x.ReceiptDate, x.AmountReceived })
                .ToListAsync();

            decimal maxAmount = Math.Max(
                invoiceRows
                    .GroupBy(x => new DateTime(x.InvoiceDate.Year, x.InvoiceDate.Month, 1))
                    .Select(x => x.Sum(y => y.GrandTotal))
                    .DefaultIfEmpty(0m)
                    .Max(),
                receiptRows
                    .GroupBy(x => new DateTime(x.ReceiptDate.Year, x.ReceiptDate.Month, 1))
                    .Select(x => x.Sum(y => y.AmountReceived))
                    .DefaultIfEmpty(0m)
                    .Max()
            );

            var buckets = new List<DashboardBucket>();

            for (int i = 0; i < 6; i++)
            {
                DateTime month = firstMonth.AddMonths(i);
                decimal invoiced = invoiceRows
                    .Where(x =>
                        x.InvoiceDate.Year == month.Year && x.InvoiceDate.Month == month.Month
                    )
                    .Sum(x => x.GrandTotal);
                decimal collected = receiptRows
                    .Where(x =>
                        x.ReceiptDate.Year == month.Year && x.ReceiptDate.Month == month.Month
                    )
                    .Sum(x => x.AmountReceived);

                buckets.Add(
                    new DashboardBucket
                    {
                        Label = month.ToString("MMM"),
                        Amount = invoiced,
                        SecondaryAmount = collected,
                        Percent = maxAmount == 0 ? 0 : Math.Round(invoiced * 100 / maxAmount, 2),
                        Count =
                            maxAmount == 0 ? 0 : (int)Math.Round(collected * 100 / maxAmount, 0),
                    }
                );
            }

            return buckets;
        }

        private static List<DashboardBucket> BuildFinancePressureBuckets(
            MainDashboardViewModel model
        )
        {
            var buckets = new List<DashboardBucket>
            {
                new()
                {
                    Label = "Outstanding",
                    Amount = model.Finance.OutstandingReceivables,
                    CssClass = "bucket-info",
                },
                new()
                {
                    Label = "Advance",
                    Amount = model.Finance.AdvanceReceiptBalance,
                    CssClass = "bucket-success",
                },
                new()
                {
                    Label = "GST Payable",
                    Amount = model.Finance.NetGstPayable,
                    CssClass = "bucket-warning",
                },
                new()
                {
                    Label = "Overdue",
                    Amount = model.Finance.OverdueReceivables,
                    CssClass = "bucket-danger",
                },
            };

            decimal total = buckets.Sum(x => Math.Abs(x.Amount));

            foreach (var item in buckets)
            {
                item.Percent = total == 0 ? 0 : Math.Round(Math.Abs(item.Amount) * 100 / total, 2);
            }

            return buckets;
        }

        private static DashboardBucket CreateReceivableBucket(
            string label,
            decimal amount,
            decimal total,
            string cssClass
        )
        {
            return new DashboardBucket
            {
                Label = label,
                Amount = amount,
                Percent = total == 0 ? 0 : Math.Round(amount * 100 / total, 2),
                CssClass = cssClass,
            };
        }

        private static string GetFinancialYear(DateTime date)
        {
            int startYear = date.Month >= 4 ? date.Year : date.Year - 1;
            int endYear = startYear + 1;

            return $"{startYear}-{endYear.ToString()[2..]}";
        }

        private static string GetStatusClass(string status)
        {
            return status switch
            {
                "Completed" => "bucket-success",
                "In Progress" => "bucket-info",
                "Planning" => "bucket-warning",
                "On Hold" => "bucket-danger",
                _ => "bucket-neutral",
            };
        }

        private async Task<List<ProjectHealthRow>> BuildActiveProjectHealthAsync(DateTime today)
        {
            var projects = await _context
                .Projects.Where(p =>
                    p.IsActive && p.Status != "Completed" && p.Status != "Cancelled"
                )
                .OrderBy(p => p.ProjectName)
                .Select(p => new
                {
                    p.Id,
                    p.ProjectName,
                    p.Status,
                    TotalTasks = _context.ProjectTasks.Count(t =>
                        t.IsActive && t.ProjectId == p.Id
                    ),
                    CompletedTasks = _context.ProjectTasks.Count(t =>
                        t.IsActive && t.ProjectId == p.Id && t.Status == "Completed"
                    ),
                    OverdueTasks = _context.ProjectTasks.Count(t =>
                        t.IsActive
                        && t.ProjectId == p.Id
                        && t.Status != "Completed"
                        && t.DueDate.HasValue
                        && t.DueDate.Value < today
                    ),
                    OpenRisks = _context.ProjectRisks.Count(r =>
                        r.IsActive && r.ProjectId == p.Id && r.RiskStatus == "Open"
                    ),
                })
                .Take(6)
                .ToListAsync();

            return projects
                .Select(p => new ProjectHealthRow
                {
                    ProjectId = p.Id,
                    ProjectName = p.ProjectName,
                    Status = p.Status,
                    TotalTasks = p.TotalTasks,
                    CompletedTasks = p.CompletedTasks,
                    OverdueTasks = p.OverdueTasks,
                    OpenRisks = p.OpenRisks,
                    CompletionPercent =
                        p.TotalTasks == 0
                            ? 0m
                            : Math.Round((decimal)p.CompletedTasks * 100m / p.TotalTasks, 0),
                })
                .ToList();
        }

        private async Task<LeaveDashboardViewModel> BuildLeaveDashboardAsync(
            DateTime today,
            DateTime monthStart,
            DateTime nextMonth
        )
        {
            DateTime upcomingEnd = today.AddDays(30);
            DateTime compOffExpiryEnd = today.AddDays(15);
            int fyStartYear = today.Month >= 4 ? today.Year : today.Year - 1;

            var applications = await _context
                .LeaveApplications.AsNoTracking()
                .Include(x => x.Employee)
                .Include(x => x.LeaveType)
                .ToListAsync();

            var compOffCredits = await _context
                .CompOffCredits.AsNoTracking()
                .Include(x => x.Employee)
                .ToListAsync();

            var compOffUsages = await _context
                .CompOffUsages.AsNoTracking()
                .ToListAsync();

            var leaveModel = new LeaveDashboardViewModel
            {
                Today = today,
                FinancialYear = $"{fyStartYear}-{(fyStartYear + 1).ToString()[2..]}",
            };

            leaveModel.Summary.TotalThisMonth = applications.Count(x =>
                x.AppliedOn >= monthStart && x.AppliedOn < nextMonth
            );
            leaveModel.Summary.PendingApplications = applications.Count(x => x.Status == "Pending");
            leaveModel.Summary.ApprovedThisMonth = applications.Count(x =>
                x.Status == "Approved"
                && x.ApprovedOn.HasValue
                && x.ApprovedOn.Value >= monthStart
                && x.ApprovedOn.Value < nextMonth
            );
            leaveModel.Summary.RejectedThisMonth = applications.Count(x =>
                x.Status == "Rejected"
                && x.ApprovedOn.HasValue
                && x.ApprovedOn.Value >= monthStart
                && x.ApprovedOn.Value < nextMonth
            );
            leaveModel.Summary.CancelledThisMonth = applications.Count(x =>
                x.Status == "Cancelled"
                && x.CancellationReviewedOn.HasValue
                && x.CancellationReviewedOn.Value >= monthStart
                && x.CancellationReviewedOn.Value < nextMonth
            );
            leaveModel.Summary.CancellationRequests = applications.Count(x =>
                x.CancellationStatus == "Pending"
            );
            leaveModel.Summary.OnLeaveToday = applications.Count(x =>
                x.Status == "Approved" && x.FromDate <= today && x.ToDate >= today
            );
            leaveModel.Summary.UpcomingLeaves = applications.Count(x =>
                x.Status == "Approved" && x.FromDate > today && x.FromDate <= upcomingEnd
            );

            leaveModel.CompOff.PendingRequests = compOffCredits.Count(x => x.Status == "Pending");
            leaveModel.CompOff.ApprovedAvailableCredits = compOffCredits.Count(x =>
                x.Status == "Available" && x.ExpiryDate >= today && x.CreditDays > x.UsedDays
            );
            leaveModel.CompOff.ExpiringSoon = compOffCredits.Count(x =>
                x.Status == "Available"
                && x.ExpiryDate >= today
                && x.ExpiryDate <= compOffExpiryEnd
                && x.CreditDays > x.UsedDays
            );
            leaveModel.CompOff.UsedThisMonth = compOffUsages
                .Where(x => !x.IsReversed && x.UsedOn >= monthStart && x.UsedOn < nextMonth)
                .Sum(x => x.UsedDays);

            leaveModel.StatusBuckets = BuildLeaveBuckets(
                applications
                    .GroupBy(x => x.Status)
                    .Select(x => new LeaveDashboardBucket
                    {
                        Label = x.Key,
                        Count = x.Count(),
                        CssClass = x.Key switch
                        {
                            "Approved" => "bucket-success",
                            "Pending" => "bucket-warning",
                            "Rejected" => "bucket-danger",
                            "Cancelled" => "bucket-neutral",
                            _ => "bucket-info",
                        },
                    })
                    .OrderByDescending(x => x.Count)
                    .ToList()
            );

            leaveModel.LeaveTypeBuckets = BuildLeaveBuckets(
                applications
                    .Where(x => x.Status == "Approved")
                    .GroupBy(x => x.LeaveType != null ? x.LeaveType.LeaveName : "Unassigned")
                    .Select(x => new LeaveDashboardBucket
                    {
                        Label = x.Key,
                        Count = x.Count(),
                        Days = x.Sum(y => y.NumberOfDays),
                        CssClass = "bucket-info",
                    })
                    .OrderByDescending(x => x.Days)
                    .Take(6)
                    .ToList()
            );

            leaveModel.PendingApplications = applications
                .Where(x => x.Status == "Pending")
                .OrderBy(x => x.AppliedOn)
                .Take(5)
                .Select(ToLeaveListItem)
                .ToList();

            leaveModel.OnLeaveToday = applications
                .Where(x => x.Status == "Approved" && x.FromDate <= today && x.ToDate >= today)
                .OrderBy(x => x.ToDate)
                .Take(5)
                .Select(x =>
                {
                    var item = ToLeaveListItem(x);
                    item.Meta = $"Until {x.ToDate:dd-MMM-yyyy}";
                    item.Badge = "On Leave";
                    return item;
                })
                .ToList();

            leaveModel.UpcomingLeaves = applications
                .Where(x =>
                    x.Status == "Approved" && x.FromDate > today && x.FromDate <= upcomingEnd
                )
                .OrderBy(x => x.FromDate)
                .Take(5)
                .Select(x =>
                {
                    var item = ToLeaveListItem(x);
                    item.Meta = $"{x.FromDate:dd-MMM} to {x.ToDate:dd-MMM}";
                    item.Badge = "Upcoming";
                    return item;
                })
                .ToList();

            leaveModel.CancellationRequests = applications
                .Where(x => x.CancellationStatus == "Pending")
                .OrderBy(x => x.CancellationRequestedOn)
                .Take(5)
                .Select(x =>
                {
                    var item = ToLeaveListItem(x);
                    item.Meta = x.CancellationRequestedOn?.ToString("dd-MMM-yyyy") ?? "";
                    item.Badge = "Cancel";
                    return item;
                })
                .ToList();

            leaveModel.ExpiringCompOffCredits = compOffCredits
                .Where(x =>
                    x.Status == "Available"
                    && x.ExpiryDate >= today
                    && x.ExpiryDate <= compOffExpiryEnd
                    && x.CreditDays > x.UsedDays
                )
                .OrderBy(x => x.ExpiryDate)
                .Take(5)
                .Select(x => new LeaveDashboardListItem
                {
                    EmployeeId = x.EmployeeId,
                    EmployeeName = x.Employee?.FullName ?? "-",
                    Subtitle = $"{x.CreditDays - x.UsedDays:0.##} day(s) available",
                    Meta = x.ExpiryDate.ToString("dd-MMM-yyyy"),
                    Badge = "Expiring",
                })
                .ToList();

            return leaveModel;
        }

        private static List<LeaveDashboardBucket> BuildLeaveBuckets(
            List<LeaveDashboardBucket> buckets
        )
        {
            decimal total = buckets.Sum(x => x.Days > 0 ? x.Days : x.Count);
            foreach (var bucket in buckets)
            {
                decimal value = bucket.Days > 0 ? bucket.Days : bucket.Count;
                bucket.Percent = total == 0 ? 0 : Math.Round(value * 100 / total, 2);
            }
            return buckets;
        }

        private static LeaveDashboardListItem ToLeaveListItem(Models.LeaveApplicationModel app)
        {
            return new LeaveDashboardListItem
            {
                LeaveApplicationId = app.Id,
                EmployeeId = app.EmployeeId,
                EmployeeName = app.Employee?.FullName ?? "-",
                Subtitle = app.LeaveType?.LeaveName ?? "Leave",
                Meta = $"{app.FromDate:dd-MMM} to {app.ToDate:dd-MMM}",
                Badge = app.Status,
            };
        }

        private async Task<SalaryDashboardViewModel> BuildSalaryDashboardAsync(
            string viewType,
            int? month,
            int? year
        )
        {
            int selectedMonth =
                month.HasValue && month.Value >= 1 && month.Value <= 12
                    ? month.Value
                    : DateTime.Today.Month;
            int selectedYear = year ?? DateTime.Today.Year;
            bool isYearly = string.Equals(viewType, "Yearly", StringComparison.OrdinalIgnoreCase);
            string normalizedView = isYearly ? "Yearly" : "Monthly";

            var yearSalaries = await _context
                .SalaryRecords.AsNoTracking()
                .Include(x => x.Employee)
                .Where(x => x.Year == selectedYear)
                .ToListAsync();

            var selectedSalaries = isYearly
                ? yearSalaries
                : yearSalaries.Where(x => x.Month == selectedMonth).ToList();

            int totalRecords = selectedSalaries.Count;
            int paidCount = selectedSalaries.Count(x =>
                string.Equals(x.PaymentStatus, "Paid", StringComparison.OrdinalIgnoreCase)
            );
            int pendingCount = totalRecords - paidCount;
            int finalizedCount = selectedSalaries.Count(x =>
                string.Equals(x.PayrollStatus, "Finalized", StringComparison.OrdinalIgnoreCase)
            );
            int verifiedCount = selectedSalaries.Count(x =>
                string.Equals(x.PayrollStatus, "Verified", StringComparison.OrdinalIgnoreCase)
            );
            int draftCount = selectedSalaries.Count(x =>
                string.Equals(x.PayrollStatus, "Draft", StringComparison.OrdinalIgnoreCase)
            );
            int payslipReleasedCount = selectedSalaries.Count(x => x.IsPayslipReleased);
            int payslipPendingCount = selectedSalaries.Count(x =>
                string.Equals(x.PayrollStatus, "Finalized", StringComparison.OrdinalIgnoreCase)
                && !x.IsPayslipReleased
            );

            var salModel = new SalaryDashboardViewModel
            {
                ViewType = normalizedView,
                Month = selectedMonth,
                Year = selectedYear,
                TotalEmployees = selectedSalaries.Select(x => x.EmployeeId).Distinct().Count(),
                PaidCount = paidCount,
                PendingCount = pendingCount,
                FinalizedCount = finalizedCount,
                VerifiedCount = verifiedCount,
                DraftCount = draftCount,
                PayslipReleasedCount = payslipReleasedCount,
                PayslipPendingCount = payslipPendingCount,
                TotalGrossSalary = selectedSalaries.Sum(x => x.GrossSalary),
                TotalNetSalary = selectedSalaries.Sum(x => x.NetSalary),
                TotalDeductions = selectedSalaries.Sum(x => x.TotalDeductions),
                PayrollCompletionPercentage =
                    totalRecords > 0 ? Math.Round((decimal)paidCount / totalRecords * 100, 2) : 0,
                PayslipReleasePercentage =
                    totalRecords > 0
                        ? Math.Round((decimal)payslipReleasedCount / totalRecords * 100, 2)
                        : 0,
                FinalizationPercentage =
                    totalRecords > 0
                        ? Math.Round((decimal)finalizedCount / totalRecords * 100, 2)
                        : 0,
                TotalBasic = selectedSalaries.Sum(x => x.BasicSalary),
                TotalHRA = selectedSalaries.Sum(x => x.HRA),
                TotalDA = selectedSalaries.Sum(x => x.DA),
                TotalOtherAllowances = selectedSalaries.Sum(x =>
                    x.Conveyance
                    + x.MedicalAllowance
                    + x.EducationAllowance
                    + x.SpecialAllowance
                    + x.OtherAllowances
                ),
                TotalPF = selectedSalaries.Sum(x => x.PfDeduction),
                TotalESIC = selectedSalaries.Sum(x => x.EsicDeduction),
                TotalTDS = selectedSalaries.Sum(x => x.TdsDeduction),
                TotalOtherDeductions = selectedSalaries.Sum(x =>
                    x.ProfessionalTax + x.Advance + x.OtherDeductions
                ),
            };

            salModel.PaymentBuckets = BuildSalCountBuckets(
                new List<SalaryDashboardBucket>
                {
                    new() { Label = "Paid", Count = paidCount, CssClass = "bucket-success" },
                    new() { Label = "Pending", Count = pendingCount, CssClass = "bucket-warning" },
                }
            );

            salModel.PayrollStatusBuckets = BuildSalCountBuckets(
                new List<SalaryDashboardBucket>
                {
                    new() { Label = "Draft", Count = draftCount, CssClass = "bucket-neutral" },
                    new() { Label = "Verified", Count = verifiedCount, CssClass = "bucket-info" },
                    new() { Label = "Finalized", Count = finalizedCount, CssClass = "bucket-success" },
                }
            );

            salModel.PayComponentBuckets = BuildSalAmountBuckets(
                new List<SalaryDashboardBucket>
                {
                    new() { Label = "Basic", Amount = salModel.TotalBasic, CssClass = "bucket-success" },
                    new() { Label = "HRA", Amount = salModel.TotalHRA, CssClass = "bucket-info" },
                    new() { Label = "DA", Amount = salModel.TotalDA, CssClass = "bucket-warning" },
                    new() { Label = "Other", Amount = salModel.TotalOtherAllowances, CssClass = "bucket-neutral" },
                }
            );

            salModel.DeductionBuckets = BuildSalAmountBuckets(
                new List<SalaryDashboardBucket>
                {
                    new() { Label = "PF", Amount = salModel.TotalPF, CssClass = "bucket-info" },
                    new() { Label = "ESIC", Amount = salModel.TotalESIC, CssClass = "bucket-warning" },
                    new() { Label = "TDS", Amount = salModel.TotalTDS, CssClass = "bucket-danger" },
                    new() { Label = "Other", Amount = salModel.TotalOtherDeductions, CssClass = "bucket-neutral" },
                }
            );

            salModel.PendingPayments = selectedSalaries
                .Where(x => !string.Equals(x.PaymentStatus, "Paid", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x.NetSalary)
                .Take(8)
                .Select(ToSalListItem)
                .ToList();

            salModel.PendingFinalization = selectedSalaries
                .Where(x => !string.Equals(x.PayrollStatus, "Finalized", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Employee?.FirstName ?? "")
                .Take(8)
                .Select(ToSalListItem)
                .ToList();

            salModel.PendingPayslips = selectedSalaries
                .Where(x =>
                    string.Equals(x.PayrollStatus, "Finalized", StringComparison.OrdinalIgnoreCase)
                    && !x.IsPayslipReleased
                )
                .OrderBy(x => x.Employee?.FirstName ?? "")
                .Take(8)
                .Select(ToSalListItem)
                .ToList();

            if (isYearly)
            {
                salModel.MonthlySummaries = yearSalaries
                    .GroupBy(x => x.Month)
                    .OrderBy(x => x.Key)
                    .Select(group =>
                    {
                        int monthlyPaid = group.Count(x =>
                            string.Equals(x.PaymentStatus, "Paid", StringComparison.OrdinalIgnoreCase)
                        );
                        return new SalaryDashboardViewModel.MonthlySalarySummaryViewModel
                        {
                            Month = group.Key,
                            MonthName = new DateTime(selectedYear, group.Key, 1).ToString("MMMM"),
                            EmployeeCount = group.Select(x => x.EmployeeId).Distinct().Count(),
                            PaidCount = monthlyPaid,
                            PendingCount = group.Count() - monthlyPaid,
                            GrossSalary = group.Sum(x => x.GrossSalary),
                            NetSalary = group.Sum(x => x.NetSalary),
                        };
                    })
                    .ToList();
            }

            return salModel;
        }

        private static List<SalaryDashboardBucket> BuildSalCountBuckets(
            List<SalaryDashboardBucket> buckets
        )
        {
            int total = buckets.Sum(x => x.Count);
            foreach (var b in buckets)
            {
                b.Percent = total == 0 ? 0 : Math.Round((decimal)b.Count / total * 100, 2);
            }
            return buckets;
        }

        private static List<SalaryDashboardBucket> BuildSalAmountBuckets(
            List<SalaryDashboardBucket> buckets
        )
        {
            decimal total = buckets.Sum(x => x.Amount);
            foreach (var b in buckets)
            {
                b.Percent = total == 0 ? 0 : Math.Round(b.Amount / total * 100, 2);
            }
            return buckets;
        }

        private static SalaryDashboardListItem ToSalListItem(Models.SalaryRecordModel salary)
        {
            return new SalaryDashboardListItem
            {
                SalaryRecordId = salary.Id,
                EmployeeId = salary.EmployeeId,
                EmployeeName = salary.Employee?.FullName ?? "-",
                EmployeeCode = salary.Employee?.EmployeeCode ?? string.Empty,
                Meta = $"{salary.Month:00}/{salary.Year}",
                Badge = $"{salary.PayrollStatus} / {salary.PaymentStatus}",
                Amount = salary.NetSalary,
            };
        }

        private async Task<ProjectOverviewDashboardViewModel> BuildProjectOverviewDashboardAsync(
            DateTime today
        )
        {
            var upcomingEnd = today.AddDays(14);
            IQueryable<Models.ProjectModel> projectsQuery = _context
                .Projects.AsNoTracking()
                .Include(p => p.ProjectManager);

            projectsQuery = await _projectAccessService.ApplyProjectFilterAsync(User, projectsQuery);
            var allProjects = await projectsQuery.ToListAsync();
            var projects = allProjects.Where(p => p.IsActive).ToList();
            var projectIds = projects.Select(p => p.Id).ToList();

            var tasks = await _context
                .ProjectTasks.AsNoTracking()
                .Include(t => t.Project)
                .Where(t => t.IsActive && projectIds.Contains(t.ProjectId))
                .ToListAsync();

            var risks = await _context
                .ProjectRisks.AsNoTracking()
                .Include(r => r.Project)
                .Where(r => r.IsActive && projectIds.Contains(r.ProjectId))
                .ToListAsync();

            var meetings = await _context
                .ProjectMeetings.AsNoTracking()
                .Include(m => m.Project)
                .Where(m => m.IsActive && projectIds.Contains(m.ProjectId))
                .ToListAsync();

            var flows = await _context
                .ProjectFlows.AsNoTracking()
                .Include(f => f.Project)
                .Where(f => f.IsActive && projectIds.Contains(f.ProjectId))
                .ToListAsync();

            int completedTasks = tasks.Count(t =>
                string.Equals(t.Status, "Completed", StringComparison.OrdinalIgnoreCase)
            );
            int overdueTasks = tasks.Count(t =>
                t.DueDate.HasValue
                && t.DueDate.Value.Date < today
                && !string.Equals(t.Status, "Completed", StringComparison.OrdinalIgnoreCase)
            );
            int overdueProjects = projects.Count(p =>
                p.EndDate.HasValue
                && p.EndDate.Value.Date < today
                && !string.Equals(p.Status, "Completed", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(p.Status, "Cancelled", StringComparison.OrdinalIgnoreCase)
            );

            var projModel = new ProjectOverviewDashboardViewModel
            {
                TotalProjects = allProjects.Count,
                ActiveProjects = projects.Count(p =>
                    string.Equals(p.Status, "In Progress", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p.Status, "Planning", StringComparison.OrdinalIgnoreCase)
                ),
                CompletedProjects = projects.Count(p =>
                    string.Equals(p.Status, "Completed", StringComparison.OrdinalIgnoreCase)
                ),
                OnHoldProjects = projects.Count(p =>
                    string.Equals(p.Status, "On Hold", StringComparison.OrdinalIgnoreCase)
                ),
                OverdueProjects = overdueProjects,
                TotalTasks = tasks.Count,
                CompletedTasks = completedTasks,
                OpenTasks = tasks.Count - completedTasks,
                OverdueTasks = overdueTasks,
                OpenRisks = risks.Count(r =>
                    string.Equals(r.RiskStatus, "Open", StringComparison.OrdinalIgnoreCase)
                ),
                CriticalRisks = risks.Count(r =>
                    string.Equals(r.Severity, "Critical", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(r.RiskStatus, "Closed", StringComparison.OrdinalIgnoreCase)
                ),
                UpcomingMeetings = meetings.Count(m =>
                    m.MeetingDate.Date >= today
                    && m.MeetingDate.Date <= upcomingEnd
                    && !string.Equals(m.MeetingStatus, "Cancelled", StringComparison.OrdinalIgnoreCase)
                ),
                PendingMilestones = flows.Count(f =>
                    string.Equals(f.StageStatus, "Pending", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(f.StageStatus, "In Progress", StringComparison.OrdinalIgnoreCase)
                ),
                AverageProgress = tasks.Any()
                    ? Math.Round(tasks.Average(t => (decimal)t.ProgressPercent), 2)
                    : 0,
                TotalBudget = projects.Sum(p => p.Budget),
            };

            projModel.StatusBuckets = BuildProjBuckets(
                projects
                    .GroupBy(p => p.Status ?? "Unknown")
                    .Select(g => new ProjectOverviewBucket
                    {
                        Label = g.Key,
                        Count = g.Count(),
                        CssClass = GetProjBucketClass(g.Key),
                    })
                    .OrderByDescending(x => x.Count)
                    .ToList()
            );

            projModel.PriorityBuckets = BuildProjBuckets(
                projects
                    .GroupBy(p => p.Priority ?? "Unknown")
                    .Select(g => new ProjectOverviewBucket
                    {
                        Label = g.Key,
                        Count = g.Count(),
                        CssClass = GetProjBucketClass(g.Key),
                    })
                    .OrderByDescending(x => x.Count)
                    .ToList()
            );

            projModel.TaskStatusBuckets = BuildProjBuckets(
                tasks
                    .GroupBy(t => t.Status ?? "Unknown")
                    .Select(g => new ProjectOverviewBucket
                    {
                        Label = g.Key,
                        Count = g.Count(),
                        CssClass = GetProjBucketClass(g.Key),
                    })
                    .OrderByDescending(x => x.Count)
                    .ToList()
            );

            projModel.OverdueProjectList = projects
                .Where(p =>
                    p.EndDate.HasValue
                    && p.EndDate.Value.Date < today
                    && !string.Equals(p.Status, "Completed", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(p.Status, "Cancelled", StringComparison.OrdinalIgnoreCase)
                )
                .OrderBy(p => p.EndDate)
                .Take(8)
                .Select(p => new ProjectOverviewListItem
                {
                    Id = p.Id,
                    ProjectId = p.Id,
                    Title = p.ProjectName,
                    Subtitle = p.ProjectCode,
                    Meta = p.EndDate?.ToString("dd-MMM-yyyy") ?? "",
                    Badge = p.Status,
                })
                .ToList();

            projModel.OverdueTaskList = tasks
                .Where(t =>
                    t.DueDate.HasValue
                    && t.DueDate.Value.Date < today
                    && !string.Equals(t.Status, "Completed", StringComparison.OrdinalIgnoreCase)
                )
                .OrderBy(t => t.DueDate)
                .Take(8)
                .Select(t => new ProjectOverviewListItem
                {
                    Id = t.Id,
                    ProjectId = t.ProjectId,
                    Title = t.TaskTitle,
                    Subtitle = t.Project?.ProjectName,
                    Meta = t.DueDate?.ToString("dd-MMM-yyyy") ?? "",
                    Badge = t.Status,
                })
                .ToList();

            projModel.CriticalRiskList = risks
                .Where(r =>
                    string.Equals(r.Severity, "Critical", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(r.RiskStatus, "Closed", StringComparison.OrdinalIgnoreCase)
                )
                .OrderByDescending(r => r.RiskScore)
                .Take(8)
                .Select(r => new ProjectOverviewListItem
                {
                    Id = r.Id,
                    ProjectId = r.ProjectId,
                    Title = r.RiskTitle,
                    Subtitle = r.Project?.ProjectName,
                    Meta = $"Score {r.RiskScore}",
                    Badge = r.RiskStatus,
                })
                .ToList();

            projModel.UpcomingMeetingList = meetings
                .Where(m =>
                    m.MeetingDate.Date >= today
                    && m.MeetingDate.Date <= upcomingEnd
                    && !string.Equals(m.MeetingStatus, "Cancelled", StringComparison.OrdinalIgnoreCase)
                )
                .OrderBy(m => m.MeetingDate)
                .Take(8)
                .Select(m => new ProjectOverviewListItem
                {
                    Id = m.Id,
                    ProjectId = m.ProjectId,
                    Title = m.MeetingTitle,
                    Subtitle = m.Project?.ProjectName,
                    Meta = m.MeetingDate.ToString("dd-MMM-yyyy"),
                    Badge = m.MeetingStatus,
                })
                .ToList();

            return projModel;
        }

        private static List<ProjectOverviewBucket> BuildProjBuckets(
            List<ProjectOverviewBucket> buckets
        )
        {
            int total = buckets.Sum(x => x.Count);
            foreach (var b in buckets)
            {
                b.Percent = total == 0 ? 0 : Math.Round((decimal)b.Count / total * 100, 2);
            }
            return buckets;
        }

        private static string GetProjBucketClass(string value)
        {
            return value switch
            {
                "Completed" => "bucket-success",
                "In Progress" => "bucket-info",
                "Planning" => "bucket-warning",
                "On Hold" => "bucket-danger",
                "Cancelled" => "bucket-neutral",
                "Critical" => "bucket-danger",
                "High" => "bucket-warning",
                "Medium" => "bucket-info",
                "Low" => "bucket-success",
                "Not Started" => "bucket-neutral",
                _ => "bucket-info",
            };
        }

        private async Task<AccountsFinanceDashboardViewModel> BuildAccountsFinanceDashboardAsync(
            int? month,
            int? year
        )
        {
            var data = await _accountsFinanceDashboardService.GetAsync(month, year);

            static List<AccountsFinanceBucket> MapBuckets(
                IEnumerable<Models.AccountsFinanceBucketData> src
            ) =>
                src.Select(x => new AccountsFinanceBucket
                {
                    Label = x.Label,
                    Count = x.Count,
                    Amount = x.Amount,
                    Percent = x.Percent,
                    CssClass = x.CssClass,
                }).ToList();

            static List<AccountsFinanceListItem> MapItems(
                IEnumerable<Models.AccountsFinanceListItemData> src
            ) =>
                src.Select(x => new AccountsFinanceListItem
                {
                    Id = x.Id,
                    Title = x.Title,
                    Subtitle = x.Subtitle,
                    Meta = x.Meta,
                    Badge = x.Badge,
                    Amount = x.Amount,
                }).ToList();

            return new AccountsFinanceDashboardViewModel
            {
                Month = data.Month,
                Year = data.Year,
                PeriodLabel = data.PeriodLabel,
                TotalInvoiced = data.TotalInvoiced,
                TotalCollected = data.TotalCollected,
                OutstandingReceivables = data.OutstandingReceivables,
                OverdueReceivables = data.OverdueReceivables,
                DraftInvoices = data.DraftInvoices,
                IssuedInvoices = data.IssuedInvoices,
                OverdueInvoices = data.OverdueInvoices,
                AdvanceBalance = data.AdvanceBalance,
                PendingExpenses = data.PendingExpenses,
                PaidExpenses = data.PaidExpenses,
                ExpenseGSTInput = data.ExpenseGSTInput,
                SalesGSTOutput = data.SalesGSTOutput,
                NetGSTPayable = data.NetGSTPayable,
                CreditNoteTotal = data.CreditNoteTotal,
                DebitNoteTotal = data.DebitNoteTotal,
                AssetCount = data.AssetCount,
                AssetValue = data.AssetValue,
                AssignedAssets = data.AssignedAssets,
                IdleAssets = data.IdleAssets,
                InvoiceStatusBuckets = MapBuckets(data.InvoiceStatusBuckets),
                PaymentStatusBuckets = MapBuckets(data.PaymentStatusBuckets),
                ExpenseStatusBuckets = MapBuckets(data.ExpenseStatusBuckets),
                AssetStatusBuckets = MapBuckets(data.AssetStatusBuckets),
                OverdueInvoiceList = MapItems(data.OverdueInvoiceList),
                PendingExpenseList = MapItems(data.PendingExpenseList),
                RecentReceipts = MapItems(data.RecentReceipts),
                AdvanceReceiptList = MapItems(data.AdvanceReceiptList),
            };
        }

        private async Task<GstDashboardViewModel> BuildGstDashboardAsync(int month, int year)
        {
            if (month < 1 || month > 12)
            {
                month = DateTime.Today.Month;
            }
            if (year < 2000 || year > DateTime.Today.Year + 1)
            {
                year = DateTime.Today.Year;
            }

            var gstModel = await _gstDashboardService.GetDashboardAsync(month, year);
            if (gstModel != null)
            {
                return gstModel;
            }

            int fyStart = month >= 4 ? year : year - 1;
            return new GstDashboardViewModel
            {
                Month = month,
                Year = year,
                FinancialYear = $"{fyStart}-{(fyStart + 1) % 100:D2}",
                Gstr1Status = "Pending",
                Gstr3BStatus = "Pending",
                ChallanStatus = "Pending",
            };
        }
        #endregion
    }
}

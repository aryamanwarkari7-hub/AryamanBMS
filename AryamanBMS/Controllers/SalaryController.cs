using System.Security.Claims;
using AryamanBMS.Business.Interfaces;
using AryamanBMS.Business.Services;
using AryamanBMS.Data;
using AryamanBMS.Extensions;
using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using AryamanBMS.Services;
using AryamanBMS.Services.Interface;
using AryamanBMS.Services.Interfaces;
using AryamanBMS.ViewModels;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Controllers
{
    [Authorize]
    public class SalaryController : Controller
    {
        #region Actions

        private readonly ISalaryRecordRepository _salaryRecordRepository;
        private readonly IEmployeeRepository _employeeRepository;
        private readonly UserManager<ApplicationUserModel> _userManager;
        private readonly ApplicationDbContext _context;
        private readonly INotificationService _notificationService;
        private readonly ILogger<SalaryController> _logger;

        // Service
        private readonly ISalaryExcelImportService _salaryExcelImportService;
        private readonly ISalaryAttendanceSummaryService _salaryAttendanceSummaryService;
        private readonly ILeaveAttendanceSalarySyncService _leaveSyncService;

        public SalaryController(
            ISalaryRecordRepository salaryRecordRepository,
            IEmployeeRepository employeeRepository,
            UserManager<ApplicationUserModel> userManager,
            ISalaryExcelImportService salaryExcelImportService,
            ISalaryAttendanceSummaryService salaryAttendanceSummaryService,
            ILeaveAttendanceSalarySyncService leaveSyncService,
            ApplicationDbContext context,
            INotificationService notificationService,
            ILogger<SalaryController> logger
        )
        {
            _salaryRecordRepository = salaryRecordRepository;
            _employeeRepository = employeeRepository;
            _userManager = userManager;
            _salaryExcelImportService = salaryExcelImportService;
            _salaryAttendanceSummaryService = salaryAttendanceSummaryService;
            _leaveSyncService = leaveSyncService;
            _context = context;
            _notificationService = notificationService;
            _logger = logger;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR,Master")]
        public async Task<IActionResult> SyncLeaveAttendance(int? month = null, int? year = null)
        {
            int targetMonth = month ?? DateTime.Today.Month;
            int calendarYear = year ?? DateTime.Today.Year;
            int financialYear = targetMonth < 4 ? calendarYear - 1 : calendarYear;

            var result = await _leaveSyncService.SyncAllAsync(
                financialYear,
                new SyncRunRequest("Salary", User.Identity?.Name, User.FindFirstValue(ClaimTypes.NameIdentifier))
            );
            TempData[result.Success ? "Success" : "Error"] = result.Message;
            return RedirectToAction(
                nameof(Index),
                new { month = targetMonth, year = calendarYear }
            );
        }

        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Index(
            int? month,
            int? year,
            int page = 1,
            string? dashboardFilter = null,
            string? employeeSearch = null,
            string? payrollStatus = null,
            string? paymentStatus = null
        )
        {
            const int pageSize = 10;

            int selectedMonth =
                month.HasValue && month.Value >= 1 && month.Value <= 12
                    ? month.Value
                    : DateTime.Today.Month;

            int selectedYear = year ?? DateTime.Today.Year;
            var selectedPeriod = new DateTime(selectedYear, selectedMonth, 1);

            var currentPeriod = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

            if (selectedPeriod > currentPeriod)
            {
                ViewBag.EmptyMessage =
                    $"Salary records are not available for "
                    + $"{selectedPeriod:MMMM yyyy} because this is a future payroll period.";
            }
            else
            {
                ViewBag.EmptyMessage =
                    $"No salary records found for {selectedPeriod:MMMM yyyy}. "
                    + "Please export the salary template, complete it, and import the final salary Excel.";
            }

            var filteredQuery = _salaryRecordRepository
                .SalaryRecords.AsNoTracking()
                .Include(x => x.Employee)
                .Where(x => x.Month == selectedMonth && x.Year == selectedYear);

            if (!string.IsNullOrWhiteSpace(dashboardFilter))
            {
                switch (dashboardFilter.Trim().ToLowerInvariant())
                {
                    case "paid":
                        filteredQuery = filteredQuery.Where(x => x.PaymentStatus == "Paid");
                        break;
                    case "pending":
                        filteredQuery = filteredQuery.Where(x => x.PaymentStatus != "Paid");
                        break;
                    case "finalized":
                        filteredQuery = filteredQuery.Where(x => x.PayrollStatus == "Finalized");
                        break;
                    case "payslip-released":
                        filteredQuery = filteredQuery.Where(x => x.IsPayslipReleased);
                        break;
                    case "payslip-pending":
                        filteredQuery = filteredQuery.Where(x =>
                            x.PayrollStatus == "Finalized" && !x.IsPayslipReleased
                        );
                        break;
                }
            }

            employeeSearch = employeeSearch?.Trim();
            string[] payrollStatuses = ["Draft", "Generated", "Verified", "Finalized", "Reopened"];
            string[] paymentStatuses = ["Pending", "Processing", "Paid"];
            payrollStatus = Array.Find(payrollStatuses, status =>
                string.Equals(status, payrollStatus, StringComparison.OrdinalIgnoreCase));
            paymentStatus = Array.Find(paymentStatuses, status =>
                string.Equals(status, paymentStatus, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(employeeSearch))
            {
                filteredQuery = filteredQuery.Where(x => x.Employee != null &&
                    ((x.Employee.EmployeeCode ?? "").Contains(employeeSearch) ||
                     ((x.Employee.FirstName ?? "") + " " + (x.Employee.MiddleName ?? "") + " " +
                      (x.Employee.LastName ?? "")).Replace("  ", " ").Contains(employeeSearch)));
            }

            if (payrollStatus != null)
                filteredQuery = filteredQuery.Where(x => x.PayrollStatus == payrollStatus);

            if (paymentStatus != null)
                filteredQuery = filteredQuery.Where(x => x.PaymentStatus == paymentStatus);

            string? dashboardFilterLabel = dashboardFilter?.Trim().ToLowerInvariant() switch
            {
                "paid" => "Paid salaries",
                "pending" => "Salaries awaiting payment",
                "finalized" => "Finalized payroll",
                "payslip-released" => "Released payslips",
                "payslip-pending" => "Finalized payroll awaiting payslip release",
                _ => null,
            };

            if (selectedPeriod <= currentPeriod &&
                (!string.IsNullOrEmpty(employeeSearch) || payrollStatus != null ||
                 paymentStatus != null || dashboardFilterLabel != null))
            {
                ViewBag.EmptyMessage = "No salary records match the selected filters.";
            }

            var query = filteredQuery.OrderBy(x => x.Employee!.EmployeeCode).ThenBy(x => x.Id);

            var routeValues = new Dictionary<string, string>
            {
                ["month"] = selectedMonth.ToString(),
                ["year"] = selectedYear.ToString(),
            };

            if (!string.IsNullOrWhiteSpace(dashboardFilter))
            {
                routeValues["dashboardFilter"] = dashboardFilter;
            }

            if (!string.IsNullOrEmpty(employeeSearch))
                routeValues["employeeSearch"] = employeeSearch;
            if (payrollStatus != null)
                routeValues["payrollStatus"] = payrollStatus;
            if (paymentStatus != null)
                routeValues["paymentStatus"] = paymentStatus;

            ViewBag.EmployeeSearch = employeeSearch;
            ViewBag.PayrollStatuses = payrollStatuses;
            ViewBag.PaymentStatuses = paymentStatuses;
            ViewBag.PayrollStatus = payrollStatus;
            ViewBag.PaymentStatus = paymentStatus;
            ViewBag.DashboardFilter = dashboardFilter;
            ViewBag.DashboardFilterLabel = dashboardFilterLabel;

            var model = await query.ToPagedListAsync(page, pageSize, routeValues);

            model.Pagination.ControllerName = "Salary";
            model.Pagination.ActionName = nameof(Index);

            ViewBag.Month = selectedMonth;
            ViewBag.Year = selectedYear;

            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public IActionResult Generate(int month, int year)
        {
            TempData["Error"] =
                "Salary generation is disabled. Please upload the final salary Excel.";

            return RedirectToAction(nameof(Index), new { month, year });
        }

        [HttpGet]
        [Authorize(Roles = "Admin,HR")]
        public IActionResult Edit(int id)
        {
            TempData["Warning"] =
                "To correct salary figures, export a fresh salary workbook and import the original download.";

            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public IActionResult Edit(SalaryRecordModel salary)
        {
            TempData["Warning"] =
                "To correct salary figures, export a fresh salary workbook and import the original download.";

            return RedirectToAction(nameof(Details), new { id = salary.Id });
        }

        private static bool CanDeleteSalaryRecord(SalaryRecordModel salary)
        {
            return salary.PaymentStatus == "Pending"
                && salary.PayrollStatus is "Draft" or "Generated" or "Verified" or "Reopened" or "Re-import required"
                && !salary.IsPayslipReleased;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> DeleteSalaryRecord(int id)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable);

            var salary = await _salaryRecordRepository.SalaryRecords
                .SingleOrDefaultAsync(x => x.Id == id);

            if (salary == null)
            {
                return NotFound();
            }

            if (CanDeleteSalaryRecord(salary)
                && !await _context.Set<SalaryPaymentBatchItemModel>().AnyAsync(item => item.SalaryRecordId == id))
            {
                await _salaryRecordRepository.DeleteAsync(salary);
                await _salaryRecordRepository.SaveAsync();
                await transaction.CommitAsync();

                TempData["Success"] = "Salary record deleted.";
            }
            else
            {
                TempData["Error"] = "Only editable unpaid salary records without a released payslip or batch history can be deleted.";
            }

            return RedirectToAction(nameof(Index), new { month = salary.Month, year = salary.Year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> ClearMonthImport(int month, int year)
        {
            if (month < 1 || month > 12 || year < 1 || year > 9999)
            {
                return BadRequest("Select a valid salary month and year.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable);

            var salaries = await _salaryRecordRepository.SalaryRecords
                .Where(x => x.Month == month
                    && x.Year == year
                    && (x.SalaryImportBatchId != null
                        || (x.SourceFileName != null && x.SourceFileName != "")))
                .ToListAsync();

            if (salaries.Count == 0)
            {
                TempData["Warning"] = "There are no imported salary records for this month.";
            }
            else if (salaries.Any(salary => !CanDeleteSalaryRecord(salary))
                || await _context.Set<SalaryPaymentBatchItemModel>().AnyAsync(item =>
                    _context.SalaryRecords.Any(salary => salary.Id == item.SalaryRecordId
                        && salary.Month == month && salary.Year == year
                        && (salary.SalaryImportBatchId != null
                            || (salary.SourceFileName != null && salary.SourceFileName != "")))))
            {
                TempData["Error"] = "This month contains protected salary records. The month import was kept.";
            }
            else
            {
                foreach (var salary in salaries)
                {
                    await _salaryRecordRepository.DeleteAsync(salary);
                }

                await _salaryRecordRepository.SaveAsync();
                await transaction.CommitAsync();

                TempData["Success"] = $"Cleared {salaries.Count} imported salary record(s).";
            }

            return RedirectToAction(nameof(Index), new { month, year });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> MarkPaid(
            int id, int month, int year, [FromServices] SalaryAdvanceRecoveryService recovery, int page = 1)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable);
            var salary = await _salaryRecordRepository.GetByIdAsync(id);

            if (salary == null)
            {
                return NotFound();
            }

            if (salary.PayrollStatus != "Finalized" || salary.PaymentStatus != "Pending" || salary.NetSalary < 0m)
            {
                TempData["Error"] = "Only finalized salaries with Pending payment can be marked paid here.";

                return RedirectToAction(
                    nameof(Index),
                    new
                    {
                        month,
                        year,
                        page,
                    }
                );
            }

            var recoveryError = await recovery.PostSalaryAsync(salary);
            if (recoveryError != null)
            {
                TempData["Error"] = recoveryError;
                return RedirectToAction(nameof(Index), new { month, year, page });
            }

            string previousPaymentStatus = salary.PaymentStatus;

            salary.PaymentStatus = "Paid";
            salary.PaidOn = DateTime.Now;
            salary.PaidByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            await _salaryRecordRepository.UpdateAsync(salary);
            await _salaryRecordRepository.SaveAsync();
            await transaction.CommitAsync();

            if (!string.Equals(previousPaymentStatus, "Paid", StringComparison.OrdinalIgnoreCase))
            {
                await NotifyEmployeeSalaryAsync(
                    salary,
                    notificationType: "SalaryPaid",
                    title: "Salary Paid",
                    message: $"Salary for {GetMonthName(salary.Month)} {salary.Year} "
                        + $"has been paid. Net salary: ₹{salary.NetSalary:N2}.",
                    actionUrl: "/Salary/MySalary"
                );
            }

            TempData["Success"] = "Salary marked as paid.";

            return RedirectToAction(
                nameof(Index),
                new
                {
                    month,
                    year,
                    page,
                }
            );
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Verify(int id, int month, int year, int page = 1)
        {
            var salary = await _salaryRecordRepository.GetByIdAsync(id);

            if (salary == null)
            {
                return NotFound();
            }

            if (salary.PayrollStatus is "Finalized")
            {
                TempData["Error"] = "Finalized payroll is already locked.";
            }
            else if (salary.PayrollStatus == "Re-import required")
            {
                TempData["Error"] = "Export and import a fresh salary workbook before verifying this record.";
            }
            else
            {
                salary.PayrollStatus = "Verified";
                salary.VerifiedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                salary.VerifiedOn = DateTime.Now;

                await _salaryRecordRepository.UpdateAsync(salary);
                await _salaryRecordRepository.SaveAsync();

                TempData["Success"] = "Salary record verified.";
            }

            return RedirectToAction(
                nameof(Index),
                new
                {
                    month,
                    year,
                    page,
                }
            );
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> FinalizePayroll(int id, int month, int year, int page = 1)
        {
            var salary = await _salaryRecordRepository.GetByIdAsync(id);

            if (salary == null)
            {
                return NotFound();
            }

            if (salary.PayrollStatus != "Verified")
            {
                TempData["Error"] = "Only verified salary records can be finalized.";

                return RedirectToAction(
                    nameof(Index),
                    new
                    {
                        month,
                        year,
                        page,
                    }
                );
            }

            salary.PayrollStatus = "Finalized";
            salary.FinalizedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            salary.FinalizedOn = DateTime.Now;

            await _salaryRecordRepository.UpdateAsync(salary);
            await _salaryRecordRepository.SaveAsync();

            TempData["Success"] = "Salary record finalized.";

            return RedirectToAction(
                nameof(Index),
                new
                {
                    month,
                    year,
                    page,
                }
            );
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Reopen(
            int id,
            int month,
            int year,
            string reopenReason,
            int page = 1
        )
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable);
            var salary = await _salaryRecordRepository.GetByIdAsync(id);

            if (salary == null)
            {
                return NotFound();
            }

            if (salary.PayrollStatus != "Finalized")
            {
                TempData["Error"] = "Only finalized salary records can be reopened.";
            }
            else if (salary.PaymentStatus != "Pending")
            {
                TempData["Error"] = "Resolve the payment batch before reopening this salary. Paid salary records stay closed.";
            }
            else if (string.IsNullOrWhiteSpace(reopenReason))
            {
                TempData["Error"] = "Reopen reason is required.";
            }
            else
            {
                salary.PayrollStatus = "Reopened";
                salary.ReopenReason = reopenReason.Trim();
                salary.ReopenedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                salary.ReopenedOn = DateTime.Now;
                salary.IsPayslipReleased = false;

                await _salaryRecordRepository.UpdateAsync(salary);
                await _salaryRecordRepository.SaveAsync();
                await transaction.CommitAsync();

                TempData["Success"] = "Salary record reopened.";
            }

            return RedirectToAction(
                nameof(Index),
                new
                {
                    month,
                    year,
                    page,
                }
            );
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> ReleasePayslip(int id, int month, int year, int page = 1)
        {
            var salary = await _salaryRecordRepository.GetByIdAsync(id);

            if (salary == null)
            {
                return NotFound();
            }

            if (salary.PayrollStatus != "Finalized")
            {
                TempData["Error"] = "Payslip can be released only after payroll is finalized.";
            }
            else
            {
                bool wasPayslipReleased = salary.IsPayslipReleased;

                salary.IsPayslipReleased = true;
                salary.PayslipReleasedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                salary.PayslipReleasedOn = DateTime.Now;

                await _salaryRecordRepository.UpdateAsync(salary);
                await _salaryRecordRepository.SaveAsync();

                if (!wasPayslipReleased)
                {
                    await NotifyEmployeeSalaryAsync(
                        salary,
                        notificationType: "PayslipReleased",
                        title: "Payslip Released",
                        message: $"Your payslip for {GetMonthName(salary.Month)} {salary.Year} "
                            + "has been released.",
                        actionUrl: $"/Salary/Payslip/{salary.Id}"
                    );
                }

                TempData["Success"] = "Payslip released.";
            }

            return RedirectToAction(
                nameof(Index),
                new
                {
                    month,
                    year,
                    page,
                }
            );
        }

        //

        [Authorize(Roles = "Admin,HR")]
        public IActionResult Dashboard(
            string viewType = "Monthly",
            int? month = null,
            int? year = null
        )
        {
            return RedirectToAction("Index", "Dashboard", new { tab = "salary" });
        }

        // private static List<SalaryDashboardBucket> BuildSalaryBuckets(
        //     List<SalaryDashboardBucket> buckets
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

        // private static List<SalaryDashboardBucket> BuildSalaryAmountBuckets(
        //     List<SalaryDashboardBucket> buckets
        // )
        // {
        //     decimal total = buckets.Sum(x => x.Amount);

        //     foreach (var bucket in buckets)
        //     {
        //         bucket.Percent = total == 0 ? 0 : Math.Round(bucket.Amount / total * 100, 2);
        //     }

        //     return buckets;
        // }

        // private static SalaryDashboardListItem ToSalaryDashboardListItem(SalaryRecordModel salary)
        // {
        //     return new SalaryDashboardListItem
        //     {
        //         SalaryRecordId = salary.Id,
        //         EmployeeId = salary.EmployeeId,
        //         EmployeeName = salary.Employee?.FullName ?? "-",
        //         EmployeeCode = salary.Employee?.EmployeeCode ?? string.Empty,
        //         Meta = $"{salary.Month:00}/{salary.Year}",
        //         Badge = $"{salary.PayrollStatus} / {salary.PaymentStatus}",
        //         Amount = salary.NetSalary,
        //     };
        // }

        [HttpGet]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> Details(int id)
        {
            var salary = await _salaryRecordRepository.GetByIdAsync(id);

            if (salary == null)
            {
                return NotFound();
            }

            return View(salary);
        }

        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> ExportExcel(
        int month,
        int year,
        [FromServices] SalaryTemplateFiles templates,
        [FromServices] SalaryAdvanceRecoveryService recovery,
        [FromServices] SalaryWorkbookVerificationService workbookVerification,
        string? templateVersion = null)
        {
            if (month == 0)
            {
                month = DateTime.Today.Month;
            }

            if (year == 0)
            {
                year = DateTime.Today.Year;
            }

            var templatePath = templates.ResolvePath(templateVersion);
            if (templatePath == null)
            {
                TempData["Error"] = "The selected salary template version is unavailable.";
                return RedirectToAction(nameof(Index), new { month, year });
            }

            if (!System.IO.File.Exists(templatePath))
            {
                TempData["Error"] =
                    "Salary Excel template not found. Please add SalaryTemplate.xlsx in wwwroot/templates.";

                return RedirectToAction(nameof(Index), new { month, year });
            }

            var attendanceSummary = await _salaryAttendanceSummaryService.GetMonthlySummaryAsync(
                month,
                year
            );

            var employeeIds = attendanceSummary.Select(item => item.EmployeeId).ToList();
            var scheduledRecoveries = await recovery.PreviewAsync(employeeIds, month, year);
            var employees = await _employeeRepository.Employees.AsNoTracking()
                .Where(employee => employeeIds.Contains(employee.Id))
                .ToDictionaryAsync(employee => employee.Id);

            var previousSalaryRecords = await _salaryRecordRepository.SalaryRecords.ToListAsync();

            var selectedPeriodEnd = new DateTime(year, month, DateTime.DaysInMonth(year, month));
            var selectedPeriodStart = new DateTime(year, month, 1);

            var salaryStructures = await _context
                .EmployeeSalaryStructures.AsNoTracking()
                .Where(x => x.IsActive || x.IsSuperseded)
                .ToListAsync();

            using var workbook = new XLWorkbook(templatePath);

            var worksheet = workbook.Worksheet("Salary");

            // Helper cells used by Excel formulas
            worksheet.Cell("AB1").Value = month;
            worksheet.Cell("AB2").Value = year;
            worksheet.Cell("AB3").Value = DateTime.DaysInMonth(year, month);

            if (string.IsNullOrEmpty(templateVersion))
            {
                worksheet.Cell("F4").FormulaA1 = "D4/$AB$3*E4";
            }

            int startRow = 4;
            int maxRows = 200;

            // Clear input columns only. Do not clear formula columns.
            for (int clearRow = startRow; clearRow <= maxRows; clearRow++)
            {
                worksheet.Cell(clearRow, 1).Clear(XLClearOptions.Contents); // S. No.
                worksheet.Cell(clearRow, 2).Clear(XLClearOptions.Contents); // Emp ID
                worksheet.Cell(clearRow, 3).Clear(XLClearOptions.Contents); // DB Name
                worksheet.Cell(clearRow, 4).Clear(XLClearOptions.Contents); // Actual Salary
                worksheet.Cell(clearRow, 5).Clear(XLClearOptions.Contents); // Pay Days
                worksheet.Cell(clearRow, 18).Clear(XLClearOptions.Contents); // Advance
                worksheet.Cell(clearRow, 20).Clear(XLClearOptions.Contents); // Remark
                worksheet.Cell(clearRow, 24).Clear(XLClearOptions.Contents); // Gender
            }

            int row = startRow;
            int serialNo = 1;

            int[] formulaColumns = { 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 19, 21, 22, 23 };

            foreach (var item in attendanceSummary)
            {
                if (!employees.TryGetValue(item.EmployeeId, out var employee))
                {
                    continue;
                }

                var latestSalary = previousSalaryRecords
                    .Where(s =>
                        s.EmployeeId == employee.Id
                        && (s.Year < year || (s.Year == year && s.Month <= month))
                    )
                    .OrderByDescending(s => s.Year)
                    .ThenByDescending(s => s.Month)
                    .ThenByDescending(s => s.ImportedOn)
                    .FirstOrDefault();

                var periodStructures = salaryStructures
                    .Where(x =>
                        x.EmployeeId == employee.Id
                        && x.EffectiveFrom.Date <= selectedPeriodEnd
                        && (
                            !x.EffectiveTo.HasValue
                            || x.EffectiveTo.Value.Date >= selectedPeriodStart
                        )
                        && (x.IsActive || x.IsSuperseded)
                    )
                    .OrderByDescending(x => x.EffectiveFrom)
                    .ThenByDescending(x => x.Id)
                    .ToList();
                if (periodStructures.Select(structure => structure.ActualSalary).Distinct().Skip(1).Any()
                    && !(latestSalary is { PaymentStatus: "Paid" }
                        && latestSalary.Month == month && latestSalary.Year == year))
                {
                    TempData["Error"] = $"Employee {employee.EmployeeCode} has multiple rates in the selected month. Reconcile the mid-month revision before export.";
                    return RedirectToAction(nameof(Index), new { month, year });
                }

                var latestSalaryStructure = periodStructures.FirstOrDefault();
                var fallbackStructure = latestSalaryStructure == null
                    ? salaryStructures
                        .Where(x =>
                            x.EmployeeId == employee.Id
                            && x.IsActive
                            && x.EffectiveFrom.Date <= selectedPeriodEnd
                        )
                        .OrderByDescending(x => x.EffectiveFrom)
                        .ThenByDescending(x => x.Id)
                        .FirstOrDefault()
                    : null;

                decimal actualSalary = latestSalaryStructure?.ActualSalary
                    ?? fallbackStructure?.ActualSalary
                    ?? latestSalary?.ActualSalary
                    ?? 0;

                string? rateNote = fallbackStructure != null
                    ? $"Salary rate fallback: structure effective {fallbackStructure.EffectiveFrom:dd MMM yyyy} does not cover this period."
                    : latestSalaryStructure == null && latestSalary != null
                        ? $"Salary rate fallback: using the salary record for {latestSalary.Month:00}/{latestSalary.Year}."
                        : latestSalaryStructure == null
                            ? "Missing salary rate: no applicable structure or salary history."
                            : null;
                if (actualSalary == 0m)
                {
                    rateNote = string.IsNullOrEmpty(rateNote)
                        ? "Actual Salary is zero. Review before finalizing payroll."
                        : rateNote + " Actual Salary is zero.";
                }

                worksheet.Cell(row, 1).Value = serialNo;
                worksheet.Cell(row, 2).Value = employee.EmployeeCode;
                worksheet.Cell(row, 3).Value = employee.FullName;
                worksheet.Cell(row, 4).Value = actualSalary;
                worksheet.Cell(row, 5).Value = item.PayDays;
                worksheet.Cell(row, 18).Value = latestSalary is { PaymentStatus: "Paid" }
                    && latestSalary.Month == month && latestSalary.Year == year
                    ? latestSalary.Advance
                    : scheduledRecoveries.GetValueOrDefault(employee.Id);
                worksheet.Cell(row, 20).Value = rateNote ?? "";
                worksheet.Cell(row, 24).Value = employee.Gender ?? "";

                foreach (int formulaColumn in formulaColumns)
                {
                    var templateCell = worksheet.Cell(startRow, formulaColumn);

                    var targetCell = worksheet.Cell(row, formulaColumn);

                    if (templateCell.HasFormula)
                    {
                        targetCell.FormulaR1C1 = templateCell.FormulaR1C1;
                    }
                }

                row++;
                serialNo++;
            }
            int totalRow = row;

            worksheet.Cell(totalRow, 3).Value = "Grand Total";

            // Sum numeric columns
            int[] sumColumns =
            {
                4, // Actual Salary
                5, // Pay Days
                6, // Gross Salary
                7, // BASIC
                8, // HRA
                9, // Conveyance
                10, // Medical Allowance
                11, // Education Allowance
                12, // Special Allowance
                13, // TOTAL
                14, // Gross - Conveyance
                15, // PF Employee
                16, // ESIC Employee
                17, // Professional Tax
                18, // Advance
                19, // Total Payable
                21, // PF Employer
                22, // ESIC Employer
                23, // CTC
            };

            foreach (var col in sumColumns)
            {
                string columnLetter = worksheet.Column(col).ColumnLetter();

                worksheet.Cell(totalRow, col).FormulaA1 =
                    $"=SUM({columnLetter}{startRow}:{columnLetter}{totalRow - 1})";
            }

            // Style Grand Total row
            var totalRange = worksheet.Range(totalRow, 1, totalRow, 24);

            totalRange.Style.Font.Bold = true;
            totalRange.Style.Fill.BackgroundColor = XLColor.LightGray;
            totalRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;

            worksheet.Columns().AdjustToContents();
            if (!worksheet.IsProtected)
            {
                worksheet.Protect();
            }

            var exportId = Guid.NewGuid().ToString("N");
            workbook.CustomProperties.Add("SalaryExportId", exportId);
            using var stream = new MemoryStream();

            workbook.SaveAs(stream);

            var workbookBytes = stream.ToArray();

            await workbookVerification.RegisterAsync(
                workbookBytes,
                exportId,
                month,
                year,
                templateVersion,
                HttpContext.RequestAborted);

            string fileName = $"Salary_Template_{month}_{year}.xlsx";

            return File(
                workbookBytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName
            );
        }

        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Payslip(int id)
        {
            var salary = await _salaryRecordRepository.SalaryRecords
    .Include(x => x.Employee).ThenInclude(employee => employee!.Department)
    .Include(x => x.Employee).ThenInclude(employee => employee!.Designation)
    .FirstOrDefaultAsync(x => x.Id == id);

            if (salary == null)
            {
                return NotFound();
            }

            bool isAdminOrHr = User.IsInRole("Admin") || User.IsInRole("HR");

            bool isEmployeeOnly = User.IsInRole("Employee") && !isAdminOrHr;

            if (!isAdminOrHr && !isEmployeeOnly)
            {
                return Forbid();
            }

            if (isEmployeeOnly)
            {
                if (!salary.IsPayslipReleased)
                {
                    TempData["Error"] = "Payslip has not been released yet.";

                    return RedirectToAction(nameof(MySalary));
                }

                var userId = User.FindFirst(
                    System.Security.Claims.ClaimTypes.NameIdentifier
                )?.Value;

                var employee = await _employeeRepository.Employees.FirstOrDefaultAsync(x =>
                    x.ApplicationUserId == userId
                );

                if (employee == null || salary.EmployeeId != employee.Id)
                {
                    return Forbid();
                }

                if (!salary.EmployeeViewedPayslipOn.HasValue)
                {
                    salary.EmployeeViewedPayslipOn = DateTime.Now;
                    await _salaryRecordRepository.UpdateAsync(salary);
                    await _salaryRecordRepository.SaveAsync();
                }
            }

            return View(salary);
        }

        [Authorize(Roles = "Employee,Admin,HR,Master")]
        public async Task<IActionResult> MyPayslip()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = _employeeRepository.Employees.FirstOrDefault(x =>
                x.ApplicationUserId == user.Id
            );

            if (employee == null)
            {
                return NotFound();
            }

            var salary = _salaryRecordRepository
                .SalaryRecords.Where(x => x.EmployeeId == employee.Id && x.IsPayslipReleased)
                .OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .FirstOrDefault();

            if (salary == null)
            {
                TempData["Error"] = "No released payslips found.";
                return RedirectToAction(nameof(MySalary));
            }

            return RedirectToAction(nameof(Payslip), new { id = salary.Id });
        }

        [Authorize(Roles = "Employee,Admin,HR,Master")]
        public async Task<IActionResult> MySalary()
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
            {
                return RedirectToAction("Login", "Account");
            }

            var employee = _employeeRepository.Employees.FirstOrDefault(x =>
                x.ApplicationUserId == user.Id
            );

            if (employee == null)
            {
                TempData["Error"] = "Employee profile not found.";

                return RedirectToAction("MyDashboard", "Employee");
            }

            var salaries = _salaryRecordRepository
                .SalaryRecords.AsNoTracking()
                .Where(x => x.EmployeeId == employee.Id && x.IsPayslipReleased)
                .OrderByDescending(x => x.Year)
                .ThenByDescending(x => x.Month)
                .ToList();

            return View(salaries);
        }

        private async Task NotifyEmployeeSalaryAsync(
            SalaryRecordModel salary,
            string notificationType,
            string title,
            string message,
            string actionUrl
        )
        {
            try
            {
                string? recipientUserId = salary.Employee?.ApplicationUserId;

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
                    "SalaryRecord",
                    salary.Id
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
                    referenceType: "SalaryRecord",
                    referenceId: salary.Id,
                    actionUrl: actionUrl
                );
            }
            catch (Exception ex)
            {
                // Salary actions must remain successful even if notification creation fails.
                _logger.LogWarning(
                    ex,
                    "Salary notification failed. Type: {NotificationType}, SalaryRecordId: {SalaryRecordId}",
                    notificationType,
                    salary.Id
                );
            }
        }

        private static string GetMonthName(int month)
        {
            return new System.Globalization.CultureInfo("en-US").DateTimeFormat.GetMonthName(month);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> ImportExcel(IFormFile file, int month, int year)
        {
            if (month is < 1 or > 12 || year is < 1 or > 9999)
            {
                return BadRequest("Select a valid payroll month and year.");
            }

            var attendanceSummary = await _salaryAttendanceSummaryService
                .GetMonthlySummaryAsync(month, year);

            var currentAttendance = attendanceSummary.ToDictionary(
                employee => employee.EmployeeId,
                employee => new SalaryAttendanceSnapshot(
                    employee.PayDays, employee.PresentCount, employee.PaidLeaveCount,
                    employee.UnpaidLeaveCount, employee.WeekOffCount, employee.HolidayCount,
                    employee.OnDutyCount, employee.MarkedAbsentCount));

            await using var stream = file?.OpenReadStream();

            var result = await _salaryExcelImportService.ImportAsync(
                stream,
                file?.FileName,
                file?.Length ?? 0,
                file?.ContentType,
                month,
                year,
                currentAttendance);

            if (result.HasErrors)
            {
                TempData["Error"] = string.Join(Environment.NewLine, result.Errors);
            }

            TempData["Success"] = result.Message;

            await NotifySalaryImportUsersAsync(
                result.HasErrors ? "Salary Import Failed" : "Salary Import Completed",
                result.HasErrors
                    ? string.Join(Environment.NewLine, result.Errors.Take(3))
                    : result.Message,
                result.HasErrors ? "SalaryImportFailed" : "SalaryImportSucceeded",
                month,
                year
            );

            return RedirectToAction(nameof(Index), new { month, year });
        }

        [Authorize(Roles = "Admin,HR")]
        public async Task<IActionResult> AttendanceSummary(int month, int year)
        {
            if (month == 0)
            {
                month = DateTime.Today.Month;
            }

            if (year == 0)
            {
                year = DateTime.Today.Year;
            }

            var summary = await _salaryAttendanceSummaryService.GetMonthlySummaryAsync(month, year);

            ViewBag.Month = month;
            ViewBag.Year = year;

            return View(summary);
        }

        private async Task NotifySalaryImportUsersAsync(
            string title,
            string message,
            string notificationType,
            int month,
            int year
        )
        {
            var recipients = new Dictionary<string, ApplicationUserModel>();

            foreach (var role in new[] { "Admin", "HR" })
            {
                foreach (var user in await _userManager.GetUsersInRoleAsync(role))
                {
                    recipients[user.Id] = user;
                }
            }

            foreach (var user in recipients.Values.Where(x => x.IsActive))
            {
                await _notificationService.CreateAsync(
                    user.Id,
                    title,
                    message,
                    notificationType,
                    "SalaryImport",
                    year * 100 + month,
                    $"/Salary?month={month}&year={year}"
                );
            }
        }
        #endregion
    }
}

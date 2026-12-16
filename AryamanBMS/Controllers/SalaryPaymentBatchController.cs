using AryamanBMS.Business.Services;
using AryamanBMS.Repositories.Interfaces;
using AryamanBMS.Models;
using AryamanBMS.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace AryamanBMS.Controllers
{
    [Authorize(Roles = "Admin,HR")]
    public class SalaryPaymentBatchController : Controller
    {
        #region Actions

        private readonly ISalaryPaymentBatchRepository _repository;
        private readonly SalaryPaymentBatchService _batchService;
        private readonly UserManager<ApplicationUserModel> _userManager;
        private readonly INotificationService _notificationService;
        private readonly ILogger<SalaryPaymentBatchController> _logger;

        public SalaryPaymentBatchController(
            ISalaryPaymentBatchRepository repository,
            SalaryPaymentBatchService batchService,
            UserManager<ApplicationUserModel> userManager,
            INotificationService notificationService,
            ILogger<SalaryPaymentBatchController> logger)
        {
            _repository = repository;
            _batchService = batchService;
            _userManager = userManager;
            _notificationService = notificationService;
            _logger = logger;
        }

        public async Task<IActionResult> Index(int? recordId = null)
        {
            var batches =
                await _repository.Batches
                    .AsNoTracking()
                    .Where(x => !recordId.HasValue || x.SalaryPaymentBatchId == recordId.Value)
                    .OrderByDescending(x => x.Year)
                    .ThenByDescending(x => x.Month)
                    .ThenByDescending(x => x.CreatedOn)
                    .ToListAsync();

            return View(batches);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateBatch(
            int month,
            int year,
            string? bankAccount)
        {
            var error = await _batchService.CreateAsync(
                month, year, bankAccount, User.FindFirstValue(ClaimTypes.NameIdentifier));
            TempData[error == null ? "Success" : "Error"] = error ?? "Salary payment batch created.";
            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        public async Task<IActionResult> Details(int id)
        {
            var batch = await _repository.Batches.AsNoTracking()
                .Include(x => x.Items).ThenInclude(x => x.SalaryRecord).ThenInclude(x => x.Employee)
                .SingleOrDefaultAsync(x => x.SalaryPaymentBatchId == id);
            return batch == null ? NotFound() : View(batch);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkPaid(int id, int[] salaryIds, string? transactionReference)
        {
            var (error, paid) = await _batchService.CompleteAsync(
                id, salaryIds, transactionReference, null, User.FindFirstValue(ClaimTypes.NameIdentifier));
            foreach (var salary in paid)
            {
                await NotifyEmployeeSalaryPaidAsync(salary);
            }
            TempData[error == null ? "Success" : "Error"] = error ?? "Selected salaries marked paid.";
            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelRemaining(int id, string? cancellationReason)
        {
            var (error, _) = await _batchService.CompleteAsync(
                id, [], null, cancellationReason ?? "", User.FindFirstValue(ClaimTypes.NameIdentifier));
            TempData[error == null ? "Success" : "Error"] = error ?? "Unpaid batch members returned to Pending.";
            return RedirectToAction(nameof(Details), new { id });
        }

        private async Task NotifyEmployeeSalaryPaidAsync(
            SalaryRecordModel salary)
        {
            try
            {
                string? recipientUserId =
                    salary.Employee?.ApplicationUserId;

                if (string.IsNullOrWhiteSpace(recipientUserId))
                {
                    return;
                }

                var recipient =
                    await _userManager.FindByIdAsync(recipientUserId);

                if (recipient == null || !recipient.IsActive)
                {
                    return;
                }

                bool exists =
                    await _notificationService.ExistsAsync(
                        recipient.Id,
                        "SalaryPaid",
                        "SalaryRecord",
                        salary.Id);

                if (exists)
                {
                    return;
                }

                await _notificationService.CreateAsync(
                    userId: recipient.Id,
                    title: "Salary Paid",
                    message:
                        $"Salary for {GetMonthName(salary.Month)} {salary.Year} " +
                        $"has been paid. Net salary: ₹{salary.NetSalary:N2}.",
                    notificationType: "SalaryPaid",
                    referenceType: "SalaryRecord",
                    referenceId: salary.Id,
                    actionUrl: "/Salary/MySalary");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Salary payment notification failed for SalaryRecordId: {SalaryRecordId}",
                    salary.Id);
            }
        }

        private static string GetMonthName(int month)
        {
            return new System.Globalization.CultureInfo("en-US")
                .DateTimeFormat.GetMonthName(month);
        }
        #endregion
    }
}

using AryamanBMS.Business.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AryamanBMS.Controllers
{
    [Authorize(Roles = "Admin")]
    public class PasswordChangeLogController : Controller
    {
        private readonly IPasswordChangeLogService
            _passwordChangeLogService;

        public PasswordChangeLogController(
            IPasswordChangeLogService passwordChangeLogService)
        {
            _passwordChangeLogService =
                passwordChangeLogService;
        }

        public async Task<IActionResult> Index(
            string? searchText, string? changeType, DateTime? changedFrom, DateTime? changedTo)
        {
            var logs = await _passwordChangeLogService.GetAllAsync();
            var results = logs.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(searchText))
            {
                var term = searchText.Trim();
                results = results.Where(log =>
                    (log.UserName ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (log.Email ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (log.ChangedByUserName ?? "").Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            if (changeType is "SelfChange" or "AdminReset")
                results = results.Where(log => log.ChangeType == changeType);

            if (changedFrom.HasValue)
                results = results.Where(log => log.ChangedOn.Date >= changedFrom.Value.Date);

            if (changedTo.HasValue)
                results = results.Where(log => log.ChangedOn.Date <= changedTo.Value.Date);

            return View(results.ToList());
        }
    }
}
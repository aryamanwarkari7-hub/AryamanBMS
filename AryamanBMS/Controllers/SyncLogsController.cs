using System.Text.Json;
using AryamanBMS.Data;
using AryamanBMS.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Controllers
{
    [Authorize(Roles = "Admin")]
    public class SyncLogsController(ApplicationDbContext context) : Controller
    {
        [HttpGet]
        public async Task<IActionResult> Index(
            int? financialYear, string? status, string? source, int page = 1
        )
        {
            var logs = context.SyncRunLogs.AsNoTracking();
            ViewBag.FinancialYears = await logs.Select(x => x.FinancialYear)
                .Distinct().OrderByDescending(x => x).ToListAsync();
            ViewBag.Sources = await logs.Select(x => x.StartedFrom)
                .Distinct().OrderBy(x => x).ToListAsync();
            ViewBag.FinancialYear = financialYear;
            ViewBag.Status = status;
            ViewBag.Source = source;

            var routeValues = new Dictionary<string, string>();
            if (financialYear.HasValue)
            {
                logs = logs.Where(x => x.FinancialYear == financialYear.Value);
                routeValues["financialYear"] = financialYear.Value.ToString();
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                logs = logs.Where(x => x.Status == status);
                routeValues["status"] = status;
            }

            if (!string.IsNullOrWhiteSpace(source))
            {
                logs = logs.Where(x => x.StartedFrom == source);
                routeValues["source"] = source;
            }

            return View(await logs.OrderByDescending(x => x.StartedOn)
                .ThenByDescending(x => x.Id).ToPagedListAsync(page, 20, routeValues));
        }

        [HttpGet]
        public async Task<IActionResult> Details(long id)
        {
            var log = await context.SyncRunLogs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
            if (log == null)
            {
                return NotFound();
            }

            ViewBag.ReviewItems = log.DetailsJson == null
                ? Array.Empty<string>()
                : JsonSerializer.Deserialize<string[]>(log.DetailsJson) ?? Array.Empty<string>();
            return View(log);
        }
    }
}

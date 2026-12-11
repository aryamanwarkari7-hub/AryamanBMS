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
            int? financialYear, string? status, string? source, int page = 1,
            DateOnly? fromDate = null, DateOnly? toDate = null, string? startedBy = null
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

            startedBy = startedBy?.Trim();
            ViewBag.FromDate = fromDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            ViewBag.ToDate = toDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            ViewBag.StartedBy = startedBy;

            var routeValues = new Dictionary<string, string>();
            if (fromDate.HasValue)
                routeValues["fromDate"] = ViewBag.FromDate;
            if (toDate.HasValue)
                routeValues["toDate"] = ViewBag.ToDate;

            if (fromDate.HasValue && toDate.HasValue && fromDate.Value > toDate.Value)
                ModelState.AddModelError(nameof(toDate), "The end date must be on or after the start date.");

            if (!ModelState.IsValid)
            {
                logs = logs.Where(x => false);
            }
            else
            {
                // Sync timestamps are stored in UTC. Filter by the IST calendar date shown in the table.
                const int istOffsetMinutes = 330;
                if (fromDate is DateOnly start && start > DateOnly.MinValue)
                {
                    var startUtc = start.ToDateTime(TimeOnly.MinValue).AddMinutes(-istOffsetMinutes);
                    logs = logs.Where(x => x.StartedOn >= startUtc);
                }

                if (toDate is DateOnly end && end < DateOnly.MaxValue)
                {
                    var endUtc = end.AddDays(1).ToDateTime(TimeOnly.MinValue).AddMinutes(-istOffsetMinutes);
                    logs = logs.Where(x => x.StartedOn < endUtc);
                }
            }

            if (!string.IsNullOrEmpty(startedBy))
            {
                logs = logs.Where(x => (x.StartedBy ?? x.StartedByUserId ?? "").Contains(startedBy));
                routeValues["startedBy"] = startedBy;
            }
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

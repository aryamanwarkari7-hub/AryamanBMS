using System.Globalization;
using System.Security.Claims;
using AryamanBMS.Repositories.Interfaces;
using AryamanBMS.Services.Interfaces;
using AryamanBMS.Services;
using AryamanBMS.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Controllers
{
    [Authorize]
    public class CommandPaletteController(
        IProjectRepository projectRepository,
        IProjectTaskRepository taskRepository,
        IEmployeeRepository employeeRepository,
        ILeaveApplicationRepository leaveApplicationRepository,
        IProjectAccessService projectAccessService,
        ISalaryRecordRepository salaryRecordRepository,
        ApplicationDbContext context,
        CommandPaletteRecordSearch recordSearch) : Controller
    {
        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Search(
            string? q, string? type, CancellationToken cancellationToken,
            string? module = null, DateOnly? date = null)
        {
            var term = q?.Trim() ?? "";
            if (term.Length < 2 || term.Length > 80)
            {
                return Json(Array.Empty<object>());
            }

            // Limit each lookup to the requested result type and module.
            bool Wants(string resultType, string resultModule) =>
                (string.IsNullOrEmpty(type) || type == resultType)
                && (string.IsNullOrEmpty(module) || module == resultModule);

            var results = new List<object>();
            // Use the same accessible active projects for both project and task results.
            if (Wants("project", "projects") || Wants("task", "projects"))
            {
                var projects = await projectAccessService.ApplyProjectFilterAsync(
                    User,
                    projectRepository.Projects.AsNoTracking().Where(project => project.IsActive));

                if (Wants("project", "projects"))
                {
                    var matchingProjects = await projects
                        .Where(project => project.ProjectCode.Contains(term) || project.ProjectName.Contains(term))
                        .OrderByDescending(project => project.ProjectCode == term)
                        .ThenByDescending(project => project.ProjectName == term)
                        .ThenBy(project => project.ProjectCode)
                        .ThenBy(project => project.Id)
                        .Select(project => new { project.Id, project.ProjectCode, project.ProjectName })
                        .Take(6)
                        .ToListAsync(cancellationToken);

                    results.AddRange(matchingProjects.Select(project => new
                    {
                        type = "project",
                        exactMatch = project.ProjectCode == term || project.ProjectName == term,
                        label = project.ProjectName,
                        section = project.ProjectCode,
                        href = Url.Action("Dashboard", "Project", new { id = project.Id })
                    }));
                }

                if (Wants("task", "projects"))
                {
                    var matchingTasks = await (
                        from task in taskRepository.ProjectTasks.AsNoTracking()
                        join project in projects on task.ProjectId equals project.Id
                        where task.IsActive && (task.TaskCode.Contains(term) || task.TaskTitle.Contains(term))
                        orderby (task.TaskCode == term) descending, task.TaskCode, task.Id
                        select new { task.Id, task.TaskCode, task.TaskTitle, project.ProjectName })
                        .Take(6)
                        .ToListAsync(cancellationToken);

                    results.AddRange(matchingTasks.Select(task => new
                    {
                        type = "task",
                        exactMatch = task.TaskCode == term,
                        label = $"{task.TaskCode} · {task.TaskTitle}",
                        section = task.ProjectName,
                        href = Url.Action("Details", "ProjectTask", new { id = task.Id })
                    }));
                }

            }

            // Employee Details is available only to these management roles.
            bool canBrowseEmployees = User.IsInRole("Admin") || User.IsInRole("HR") || User.IsInRole("Master");
            if (canBrowseEmployees && (Wants("employee", "administration") || Wants("attendance", "administration")))
            {
                var employees = employeeRepository.Employees.AsNoTracking()
                    .Where(employee =>
                        (employee.EmployeeCode ?? "").Contains(term)
                        || (employee.OfficialEmail ?? "").Contains(term)
                        || ((employee.FirstName ?? "") + " " + (employee.LastName ?? "")).Contains(term)
                        || ((employee.FirstName ?? "") + " " + (employee.MiddleName ?? "") + " " +
                            (employee.LastName ?? "")).Replace("  ", " ").Contains(term));

                if (type == "attendance")
                {
                    employees = employees.Where(employee => employee.IsActive);
                }

                var matchingEmployees = await employees
                    .OrderByDescending(employee => employee.EmployeeCode == term)
                    .ThenBy(employee => employee.EmployeeCode)
                    .ThenBy(employee => employee.Id)
                    .Take(6)
                    .ToListAsync(cancellationToken);

                var dateValue = date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                foreach (var employee in matchingEmployees)
                {
                    if (Wants("employee", "administration"))
                    {
                        results.Add(new
                        {
                            type = "employee",
                            exactMatch = employee.EmployeeCode == term,
                            label = employee.FullName,
                            section = employee.EmployeeCode,
                            href = Url.Action("Details", "Employee", new { id = employee.Id })
                        });
                    }

                    // Link to the selected employee's register, optionally filtered to a single date.
                    if (employee.IsActive && Wants("attendance", "administration"))
                    {
                        results.Add(new
                        {
                            type = "attendance",
                            exactMatch = employee.EmployeeCode == term,
                            label = employee.FullName,
                            section = string.Join(" · ", new[] { employee.EmployeeCode, dateValue }
                            .Where(value => !string.IsNullOrWhiteSpace(value))),
                            href = Url.Action("Register", "Attendance", new
                            {
                                employeeId = employee.Id,
                                searchText = employee.EmployeeCode ?? employee.FullName,
                                fromDate = dateValue,
                                toDate = dateValue
                            })
                        });
                    }
                }
            }

            if (Wants("leave", "administration") && (canBrowseEmployees || User.IsInRole("Employee")))
            {
                var applications = leaveApplicationRepository.LeaveApplications.AsNoTracking();

                // Employee accounts can only discover applications linked to their own employee record.
                if (!canBrowseEmployees)
                {
                    var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
                    var ownEmployeeId = await employeeRepository.Employees.AsNoTracking()
                        .Where(employee => userId != null && employee.ApplicationUserId == userId)
                        .Select(employee => (int?)employee.Id)
                        .FirstOrDefaultAsync(cancellationToken);
                    applications = applications.Where(application => application.EmployeeId == ownEmployeeId);
                }

                var matchingApplications = await applications
                    .Where(application => application.ApplicationNumber.StartsWith(term))
                    .OrderByDescending(application => application.ApplicationNumber == term)
                    .ThenBy(application => application.ApplicationNumber)
                    .ThenBy(application => application.Id)
                    .Select(application => new
                    {
                        application.Id,
                        application.ApplicationNumber,
                        application.Employee,
                        application.FromDate,
                        application.ToDate,
                        application.Status,
                        LeaveType = application.LeaveType != null
                        ? application.LeaveType.LeaveName
                        : null
                    })
                    .Take(6)
                    .ToListAsync(cancellationToken);

                results.AddRange(matchingApplications.Select(application =>
        {
            var from = application.FromDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
            var to = application.ToDate.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
            var dateLabel = from == to ? from : $"{from} – {to}";

            // Show enough context to identify the request before opening it.
            var detail = string.Join(" · ", new[]
            {
                application.Employee?.FullName,
                application.LeaveType,
                dateLabel,
                application.Status
            }.Where(value => !string.IsNullOrWhiteSpace(value)));

            return new
            {
                type = "leave",
                exactMatch = application.ApplicationNumber == term,
                label = application.ApplicationNumber,
                section = detail,
                href = Url.Action("Details", "LeaveApplication", new { id = application.Id })
            };
        }));
            }

            // Look up a specific run for users who can open Sync Logs.
            if (Wants("sync", "master-setup")
                && User.IsInRole("Admin")
                && term.StartsWith("sync ", StringComparison.OrdinalIgnoreCase))
            {
                var runNumber = term["sync ".Length..].Trim();
                if (runNumber.StartsWith('#'))
                {
                    runNumber = runNumber[1..].Trim();
                }

                if (long.TryParse(runNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var runId)
                    && runId > 0)
                {
                    var run = await context.SyncRunLogs.AsNoTracking()
                        .Where(log => log.Id == runId)
                        .Select(log => new { log.Id, log.Status, log.StartedOn, log.StartedFrom })
                        .SingleOrDefaultAsync(cancellationToken);

                    if (run != null)
                    {
                        // Sync Log timestamps are stored in UTC and displayed in IST.
                        var startedOn = run.StartedOn.AddMinutes(330)
                            .ToString("dd MMM yyyy hh:mm tt", CultureInfo.InvariantCulture);

                        results.Add(new
                        {
                            type = "sync",
                            exactMatch = true,
                            label = $"Sync Run #{run.Id}",
                            section = $"{run.Status} · {startedOn} IST · {run.StartedFrom}",
                            href = Url.Action("Details", "SyncLogs", new { id = run.Id })
                        });
                    }
                }
            }

            // Salary Details is available to Admin and HR.
            if (Wants("salary", "administration")
                && (User.IsInRole("Admin") || User.IsInRole("HR"))
                && term.StartsWith("salary ", StringComparison.OrdinalIgnoreCase))
            {
                // Read the last two words as the pay period so employee names can contain spaces.
                var searchParts = term.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (searchParts.Length >= 4
                    && DateTime.TryParseExact(
                        $"{searchParts[^2]} {searchParts[^1]}",
                        new[] { "MMM yyyy", "MMMM yyyy" },
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var payPeriod))
                {
                    var employeeSearch = string.Join(" ", searchParts[1..^2]);

                    var matchingRecords = await salaryRecordRepository.SalaryRecords.AsNoTracking()
                        .Where(record =>
                            record.Month == payPeriod.Month
                            && record.Year == payPeriod.Year
                            && record.Employee != null
                            && (
                                record.Employee.EmployeeCode == employeeSearch
                                || ((record.Employee.FirstName ?? "") + " " +
                                    (record.Employee.LastName ?? "")).Contains(employeeSearch)
                                || ((record.Employee.FirstName ?? "") + " " +
                                    (record.Employee.MiddleName ?? "") + " " +
                                    (record.Employee.LastName ?? "")).Replace("  ", " ").Contains(employeeSearch)
                            ))
                        .OrderByDescending(record => record.Employee!.EmployeeCode == employeeSearch)
                        .ThenBy(record => record.Employee!.EmployeeCode)
                        .ThenBy(record => record.Id)
                        .Select(record => new
                        {
                            record.Id,
                            record.Employee,
                            record.PayrollStatus
                        })
                        .Take(6)
                        .ToListAsync(cancellationToken);

                    var periodLabel = payPeriod.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

                    results.AddRange(matchingRecords.Select(record => new
                    {
                        type = "salary",
                        exactMatch = string.Equals(
                            record.Employee!.EmployeeCode, employeeSearch, StringComparison.OrdinalIgnoreCase),
                        label = record.Employee.FullName,
                        section = $"{record.Employee.EmployeeCode} · {periodLabel} · {record.PayrollStatus}",
                        href = Url.Action("Details", "Salary", new { id = record.Id })
                    }));
                }
            }

            // Personal payslip search only returns released records owned by the signed-in user.
            var payslipUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);

            if (Wants("payslip", "my-workspace")
                && (User.IsInRole("Employee") || User.IsInRole("Admin") || User.IsInRole("HR"))
                && !string.IsNullOrWhiteSpace(payslipUserId)
                && term.StartsWith("payslip ", StringComparison.OrdinalIgnoreCase)
                && DateTime.TryParseExact(
                    term["payslip ".Length..].Trim(),
                    new[] { "MMM yyyy", "MMMM yyyy" },
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var payslipPeriod))
            {
                var payslip = await salaryRecordRepository.SalaryRecords.AsNoTracking()
                    .Where(record =>
                        record.IsPayslipReleased
                        && record.Month == payslipPeriod.Month
                        && record.Year == payslipPeriod.Year
                        && record.Employee != null
                        && record.Employee.ApplicationUserId == payslipUserId)
                    .OrderByDescending(record => record.Id)
                    .Select(record => new { record.Id })
                    .FirstOrDefaultAsync(cancellationToken);

                if (payslip != null)
                {
                    var periodLabel = payslipPeriod.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

                    results.Add(new
                    {
                        type = "payslip",
                        exactMatch = true,
                        label = $"My Payslip · {periodLabel}",
                        section = "Released",
                        href = Url.Action("Payslip", "Salary", new { id = payslip.Id })
                    });
                }
            }

            var (additionalMatches, isPartial) = await recordSearch.SearchAsync(
    User, term, type, module, cancellationToken);

            if (isPartial)
            {
                Response.Headers["X-Command-Palette-Partial"] = "true";
            }
            results.AddRange(additionalMatches.Select(match => new
            {
                type = match.Type,
                label = match.Label,
                section = match.Detail,
                exactMatch = match.ExactMatch,
                href = Url.Action(match.Action, match.Controller, match.RouteValues)
            }));

            return Json(results);
        }
    }
}

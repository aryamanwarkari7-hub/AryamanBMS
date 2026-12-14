using AryamanBMS.Business.Interfaces;
using AryamanBMS.Models;
using AryamanBMS.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;
namespace AryamanBMS.Business.Services
{
    public class DailyWorkReportService : IDailyWorkReportService
    {
        private readonly IDailyWorkReportRepository _reportRepository;

        public DailyWorkReportService(IDailyWorkReportRepository reportRepository)
        {
            _reportRepository = reportRepository;
        }

        public async Task<DailyWorkReportModel?> GetReportByIdAsync(int id)
        {
            return await _reportRepository.GetByIdAsync(id, asNoTracking: true);
        }

        public async Task<DailyWorkReportModel?> GetReportByEmployeeAndDateAsync(
            int employeeId,
            DateTime date
        )
        {
            return await _reportRepository.GetByEmployeeAndDateAsync(employeeId, date);
        }

        public async Task<List<DailyWorkReportModel>> GetEmployeeReportsAsync(
            int employeeId,
            DateTime? fromDate = null,
            DateTime? toDate = null
        )
        {
            return await _reportRepository.GetByEmployeeAsync(employeeId, fromDate, toDate);
        }

        public async Task<List<DailyWorkReportModel>> GetTeamReportsAsync(
            int? employeeId = null,
            int? projectId = null,
            DateTime? fromDate = null,
            DateTime? toDate = null
        )
        {
            return await _reportRepository.GetReportsAsync(employeeId, projectId, fromDate, toDate);
        }

        public async Task<List<DailyWorkReportPlanModel>> GetPreviousPlansToImportAsync(
            int employeeId,
            DateTime date
        )
        {
            return await _reportRepository.GetMostRecentPreviousPlansAsync(employeeId, date);
        }

        public async Task<(
            bool Success,
            string? Error,
            DailyWorkReportModel? Report
        )> SaveReportAsync(DailyWorkReportModel model, string currentUserId, bool submitForReview = false)
        {
            if (model.EmployeeId <= 0)
            {
                return (false, "A valid employee record is required.", null);
            }

            model.ReportDate = model.ReportDate.Date;

            // Ensure unique report per day
            int? excludeId = model.DailyWorkReportId > 0 ? model.DailyWorkReportId : null;
            if (
                await _reportRepository.ExistsForDateAsync(
                    model.EmployeeId,
                    model.ReportDate,
                    excludeId
                )
            )
            {
                return (
                    false,
                    $"A Daily Work Report already exists for {model.ReportDate:dd-MM-yyyy}.",
                    null
                );
            }

            // Remove completely empty rows from details
            model.WorkDetails ??= new List<DailyWorkReportDetailModel>();
            model.NextDayPlans ??= new List<DailyWorkReportPlanModel>();

            // Remove completely empty rows from details
            var validDetails = model
                .WorkDetails.Where(x =>
                    !string.IsNullOrWhiteSpace(x.ProjectName)
                    || !string.IsNullOrWhiteSpace(x.Description)
                    || !string.IsNullOrWhiteSpace(x.Activity)
                )
                .ToList();

            for (int i = 0; i < validDetails.Count; i++)
            {
                validDetails[i].SortOrder = i + 1;
                validDetails[i].ProjectName = string.IsNullOrWhiteSpace(validDetails[i].ProjectName)
                    ? "General"
                    : validDetails[i].ProjectName.Trim();
                validDetails[i].Activity = validDetails[i].Activity?.Trim() ?? string.Empty;
            }
            model.WorkDetails = validDetails;

            // Remove completely empty rows from plans
            var validPlans = model
                .NextDayPlans.Where(x =>
                    !string.IsNullOrWhiteSpace(x.ProjectName)
                    || !string.IsNullOrWhiteSpace(x.Activity)
                    || !string.IsNullOrWhiteSpace(x.Description)
                    || !string.IsNullOrWhiteSpace(x.Dependencies)
                    || !string.IsNullOrWhiteSpace(x.Issues)
                    || x.EstimatedEffortHours > 0
                )
                .ToList();

            for (int i = 0; i < validPlans.Count; i++)
            {
                validPlans[i].SortOrder = i + 1;
                validPlans[i].ProjectName = validPlans[i].ProjectName?.Trim() ?? string.Empty;
                validPlans[i].Activity = validPlans[i].Activity?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(validPlans[i].Priority))
                {
                    validPlans[i].Priority = "Medium";
                }
            }
            model.NextDayPlans = validPlans;

            if (model.DailyWorkReportId > 0)
            {
                model.UpdatedOn = DateTime.Now;
                try
                {
                    var updated = await _reportRepository.UpdateAsync(
                        model, submitForReview ? currentUserId : null);
                    return (true, null, updated);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return (false, "The report changed while you were editing it. Reload it before saving again.", null);
                }
            }
            else
            {
                model.CreatedByUserId = currentUserId;
                model.CreatedOn = DateTime.Now;
                var created = await _reportRepository.CreateAsync(model);
                return (true, null, created);
            }
        }

        public async Task<(bool Success, string? Error)> ChangeEditWorkflowAsync(
            int reportId,
            int expectedVersion,
            string action,
            string actorUserId,
            int? actorEmployeeId,
            bool isAdmin,
            string? reason = null)
        {
            var report = await _reportRepository.GetByIdAsync(reportId, asNoTracking: true);
            if (report == null || !report.IsActive)
            {
                return (false, "Daily Work Report not found.");
            }

            bool isUnlockRequest = action == "RequestUnlock";
            if (string.IsNullOrWhiteSpace(actorUserId) ||
                (isUnlockRequest ? actorEmployeeId != report.EmployeeId : !isAdmin))
            {
                return (false, "You do not have permission to change this report's edit status.");
            }

            if (report.EditWorkflowVersion != expectedVersion)
            {
                return (false, "The report status changed. Reload the report and try again.");
            }

            string currentStatus = report.GetEditStatus(DateTime.Today);
            string? newStatus = (action, currentStatus) switch
            {
                ("RequestUnlock", "Locked") => "UnlockRequested",
                ("Unlock", "UnlockRequested") => "Unlocked",
                ("Lock", "InReview") => "Locked",
                ("ReturnForChanges", "InReview") => "Unlocked",
                _ => null
            };

            if (newStatus == null)
            {
                return (false, "This action is unavailable for the report's current status.");
            }

            string? requestReason = isUnlockRequest ? reason?.Trim() : report.UnlockRequestReason;
            if (isUnlockRequest && (string.IsNullOrEmpty(requestReason) || requestReason.Length > 500))
            {
                return (false, "Enter an unlock reason of up to 500 characters.");
            }

            bool updated = await _reportRepository.UpdateEditWorkflowAsync(
                reportId, expectedVersion, newStatus, requestReason, actorUserId);

            return updated
                ? (true, null)
                : (false, "The report status changed. Reload the report and try again.");
        }

        public async Task<bool> DeleteReportAsync(int id, string currentUserId, bool isAdmin)
        {
            var report = await _reportRepository.GetByIdAsync(id);
            if (report == null)
                return false;

            if (!isAdmin && report.CreatedByUserId != currentUserId)
            {
                return false; // Unauthorized
            }

            await _reportRepository.DeleteAsync(id);
            return true;
        }
    }
}

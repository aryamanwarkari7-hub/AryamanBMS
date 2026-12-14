using AryamanBMS.Models;

namespace AryamanBMS.Business.Interfaces
{
    public interface IDailyWorkReportService
    {
        Task<DailyWorkReportModel?> GetReportByIdAsync(int id);
        Task<DailyWorkReportModel?> GetReportByEmployeeAndDateAsync(int employeeId, DateTime date);
        Task<List<DailyWorkReportModel>> GetEmployeeReportsAsync(
            int employeeId,
            DateTime? fromDate = null,
            DateTime? toDate = null
        );
        Task<List<DailyWorkReportModel>> GetTeamReportsAsync(
            int? employeeId = null,
            int? projectId = null,
            DateTime? fromDate = null,
            DateTime? toDate = null
        );
        Task<List<DailyWorkReportPlanModel>> GetPreviousPlansToImportAsync(
            int employeeId,
            DateTime date
        );
        Task<(bool Success, string? Error, DailyWorkReportModel? Report)> SaveReportAsync(
            DailyWorkReportModel model,
            string currentUserId,
            bool submitForReview = false
        );
        Task<bool> DeleteReportAsync(int id, string currentUserId, bool isAdmin);

        Task<(bool Success, string? Error)> ChangeEditWorkflowAsync(
    int reportId,
    int expectedVersion,
    string action,
    string actorUserId,
    int? actorEmployeeId,
    bool isAdmin,
    string? reason = null);
    }
}

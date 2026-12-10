namespace AryamanBMS.Business.Interfaces
{
    public sealed record SyncRunRequest(string Source, string? UserName, string? UserId);

    public class LeaveSyncResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int EmployeesProcessed { get; set; }
        public int LeavesRecalculated { get; set; }
        public int AttendanceRecordsSynced { get; set; }
        public int SalaryRecordsSynced { get; set; }
        public List<string> Details { get; set; } = new();
    }

    public interface ILeaveAttendanceSalarySyncService
    {
        /// <summary>
        /// Recalculates and synchronizes leaves, attendance, and salary records
        /// for all active employees for the given financial year.
        /// </summary>
        Task<LeaveSyncResult> SyncAllAsync(int financialYear, SyncRunRequest request);

        /// <summary>
        /// Recalculates and synchronizes leaves, attendance, and salary records
        /// for a single employee for the given financial year.
        /// </summary>
        Task<LeaveSyncResult> SyncEmployeeAsync(int employeeId, int financialYear);

        /// <summary>
        /// Rolls over unused paid leave balances from the previous financial year into
        /// the target financial year for all eligible employees and re-syncs.
        /// </summary>
        Task<LeaveSyncResult> RollOverCarryForwardAsync(int targetFinancialYear, SyncRunRequest request);
    }
}

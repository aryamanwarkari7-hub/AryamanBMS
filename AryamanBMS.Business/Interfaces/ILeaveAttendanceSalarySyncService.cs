namespace AryamanBMS.Business.Interfaces
{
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
        Task<LeaveSyncResult> SyncAllAsync(int financialYear);

        /// <summary>
        /// Recalculates and synchronizes leaves, attendance, and salary records
        /// for a single employee for the given financial year.
        /// </summary>
        Task<LeaveSyncResult> SyncEmployeeAsync(int employeeId, int financialYear);
    }
}

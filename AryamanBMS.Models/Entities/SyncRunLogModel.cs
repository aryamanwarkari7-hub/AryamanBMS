using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AryamanBMS.Models
{
    [Table("TableSyncRunLog")]
    public class SyncRunLogModel
    {
        public long Id { get; set; }
        public int FinancialYear { get; set; }

        [MaxLength(80)]
        public string StartedFrom { get; set; } = string.Empty;

        [MaxLength(255)]
        public string? StartedBy { get; set; }

        [MaxLength(255)]
        public string? StartedByUserId { get; set; }

        public DateTime StartedOn { get; set; }
        public DateTime? FinishedOn { get; set; }

        [MaxLength(40)]
        public string Status { get; set; } = "Running";

        [MaxLength(80)]
        public string Stage { get; set; } = "Starting";

        public int EmployeesTotal { get; set; }
        public int EmployeesProcessed { get; set; }
        public int CarryForwardEmployees { get; set; }
        public int LeavesRecalculated { get; set; }
        public int AttendanceRecordsSynced { get; set; }
        public int SalaryRecordsSynced { get; set; }
        public int ReviewItemCount { get; set; }
        public string? Message { get; set; }
        public string? DetailsJson { get; set; }
    }
}

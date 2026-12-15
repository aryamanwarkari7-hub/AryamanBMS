using System.ComponentModel.DataAnnotations;

namespace AryamanBMS.Models;

public sealed class AttendanceEntryModel
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public int? AttendanceId { get; set; }
    public DateTime AttendanceDate { get; set; }

    [MaxLength(30)]
    public string EntryType { get; set; } = string.Empty;

    [MaxLength(500)]
    public string Message { get; set; } = string.Empty;

    [MaxLength(150)]
    public string? SiteOrClient { get; set; }

    public DateTime? RequestedCheckIn { get; set; }
    public DateTime? RequestedCheckOut { get; set; }

    [MaxLength(20)]
    public string Status { get; set; } = "Note";

    [MaxLength(450)]
    public string CreatedByUserId { get; set; } = string.Empty;

    public DateTime CreatedOn { get; set; }
}

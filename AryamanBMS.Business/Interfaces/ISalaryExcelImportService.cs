using AryamanBMS.Models;

namespace AryamanBMS.Business.Interfaces
{
    public interface ISalaryExcelImportService
    {
        Task<SalaryImportResult> ImportAsync(
            Stream? stream,
            string? fileName,
            long fileLength,
            string? contentType,
            int month,
            int year,
            IReadOnlyDictionary<int, SalaryAttendanceSnapshot> currentAttendance);
    }
}

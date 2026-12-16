namespace AryamanBMS.Models;

public sealed record SalaryWorkbookExport(
    string ExportId,
    string WorkbookHash,
    int Month,
    int Year,
    string? TemplateVersion);

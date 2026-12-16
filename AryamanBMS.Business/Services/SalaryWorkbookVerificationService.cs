using System.Security.Cryptography;
using System.Text.Json;
using AryamanBMS.Models;

namespace AryamanBMS.Business.Services;

public sealed class SalaryWorkbookVerificationService(string directory)
{
    public async Task RegisterAsync(
        byte[] workbookBytes,
        string exportId,
        int month,
        int year,
        string? templateVersion,
        CancellationToken cancellationToken)
    {
        var hash = Convert.ToHexString(SHA256.HashData(workbookBytes));
        var export = new SalaryWorkbookExport(exportId, hash, month, year, templateVersion);

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{hash}.json");
        var temporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var output = File.Create(temporaryPath))
            {
                await JsonSerializer.SerializeAsync(output, export, cancellationToken: cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public async Task<string?> VerifyAsync(
        byte[] workbookBytes,
        int month,
        int year,
        CancellationToken cancellationToken)
    {
        var hash = Convert.ToHexString(SHA256.HashData(workbookBytes));
        var path = Path.Combine(directory, $"{hash}.json");

        if (!File.Exists(path))
        {
            return "Use the original workbook downloaded from Salary Register.";
        }

        await using var input = File.OpenRead(path);
        var export = await JsonSerializer.DeserializeAsync<SalaryWorkbookExport>(
            input, cancellationToken: cancellationToken);

        if (export == null || export.WorkbookHash != hash)
        {
            return "The workbook export could not be verified. Export the salary workbook again.";
        }

        if (export.Month != month || export.Year != year)
        {
            var exportedPeriod = new DateTime(export.Year, export.Month, 1);
            return $"This workbook is for {exportedPeriod:MMMM yyyy}. Select that period in Salary Register.";
        }

        return null;
    }
}

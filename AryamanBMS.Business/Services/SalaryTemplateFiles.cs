using ClosedXML.Excel;

namespace AryamanBMS.Business.Services;

public sealed class SalaryTemplateFiles(string directory, string defaultPath)
{
    private static readonly int[] FormulaColumns = [6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 19, 21, 22, 23];

    public string[] List(bool includeInactive = false)
    {
        return Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*.xlsx")
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => name.Length > 53 && name[14] == '-' && name[47] == '-')
                .Where(name => includeInactive || !File.Exists(VersionPath(name) + ".inactive"))
                .OrderByDescending(name => name, StringComparer.Ordinal)
                .ToArray()
            : [];
    }

    private string VersionPath(string version) => Path.Combine(directory, version);

    public string DisplayName(string version)
    {
        var path = VersionPath(version) + ".name";
        return File.Exists(path) ? File.ReadAllText(path) : version[48..^5];
    }

    public string? ResolvePath(string? version, bool includeInactive = false) =>
        string.IsNullOrEmpty(version) ? defaultPath
            : List(includeInactive).Contains(version, StringComparer.Ordinal) ? VersionPath(version) : null;

    public List<(string Column, string Heading, string? Formula)> Preview(string path)
    {
        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheet("Salary");
        return Enumerable.Range(1, 24).Select(column =>
        {
            var cell = sheet.Cell(4, column);
            return (cell.Address.ColumnLetter, sheet.Cell(3, column).GetString(),
                cell.HasFormula ? cell.FormulaA1 : null);
        }).ToList();
    }

    public void SetActive(string path, bool active)
    {
        var markerPath = path + ".inactive";
        if (active)
        {
            File.Delete(markerPath);
        }
        else
        {
            using var marker = new FileStream(markerPath, FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete);
        }
    }

    public Task RenameAsync(string path, string name, CancellationToken cancellationToken) =>
        WriteAtomicallyAsync(path + ".name", stream =>
            stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(name), cancellationToken).AsTask(), cancellationToken);

    public async Task<string?> SaveAsync(Stream input, string originalName, string name, CancellationToken cancellationToken)
    {
        await using var contents = new MemoryStream();
        await input.CopyToAsync(contents, cancellationToken);
        contents.Position = 0;

        try
        {
            using var workbook = new XLWorkbook(contents);
            var sheet = workbook.Worksheets.FirstOrDefault(item =>
                string.Equals(item.Name, "Salary", StringComparison.OrdinalIgnoreCase));
            if (sheet == null || FormulaColumns.Any(column => !sheet.Cell(4, column).HasFormula))
            {
                return "Use the Salary worksheet with all payroll formulas in row 4.";
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
        {
            return "The Excel template could not be opened.";
        }

        var label = new string(Path.GetFileNameWithoutExtension(originalName)
            .Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').Take(50).ToArray());
        var version = $"{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}-{(label.Length == 0 ? "SalaryTemplate" : label)}.xlsx";
        var path = VersionPath(version);
        Directory.CreateDirectory(directory);

        await RenameAsync(path, name, cancellationToken);
        try
        {
            contents.Position = 0;
            await WriteAtomicallyAsync(path, stream => contents.CopyToAsync(stream, cancellationToken), cancellationToken);
        }
        catch
        {
            File.Delete(path + ".name");
            throw;
        }

        return null;
    }

    private static async Task WriteAtomicallyAsync(string path, Func<Stream, Task> write, CancellationToken cancellationToken)
    {
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = File.Create(temporaryPath))
            {
                await write(stream);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static string VersionDate(string version) =>
        DateTime.ParseExact(
            version[..14],
            "yyyyMMddHHmmss",
            System.Globalization.CultureInfo.InvariantCulture)
        .ToString("dd MMM yyyy, HH:mm") + " UTC";
}

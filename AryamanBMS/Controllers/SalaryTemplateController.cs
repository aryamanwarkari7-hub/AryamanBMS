using AryamanBMS.Business.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AryamanBMS.Controllers;

[Authorize(Roles = "Admin,HR")]
public class SalaryTemplateController(SalaryTemplateFiles templates) : Controller
{
    private const int MaxTemplateBytes = 5 * 1024 * 1024;

    [HttpGet]
    public IActionResult Index()
    {
        var activeVersions = templates.List().ToHashSet(StringComparer.Ordinal);
        ViewBag.ActiveVersions = activeVersions;
        return View(templates.List(includeInactive: true));
    }

    [HttpGet]
    public IActionResult Preview(string? version)
    {
        var path = templates.ResolvePath(version, includeInactive: true);
        if (path == null)
        {
            return NotFound();
        }

        try
        {
            ViewBag.TemplateName = string.IsNullOrEmpty(version)
                ? "Default salary template"
                : templates.DisplayName(version);
            ViewBag.TemplateVersion = version;
            return View(templates.Preview(path));
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
        {
            return UploadError("The selected salary template could not be opened.");
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult SetActive(string? version, bool? active)
    {
        var path = ResolveUploadedVersion(version);
        if (active == null || path == null)
        {
            return BadRequest();
        }

        templates.SetActive(path, active.Value);
        TempData["Success"] = active.Value ? "Salary template activated." : "Salary template deactivated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rename(
    string? version,
    string? templateName,
    CancellationToken cancellationToken)
    {
        var path = ResolveUploadedVersion(version);
        if (path == null)
        {
            return NotFound();
        }

        templateName = templateName?.Trim();
        if (string.IsNullOrWhiteSpace(templateName) || templateName.Length > 80)
        {
            TempData["Error"] = "Enter a template name of up to 80 characters.";
            return RedirectToAction(nameof(Preview), new { version });
        }

        await templates.RenameAsync(path, templateName, cancellationToken);

        TempData["Success"] = "Salary template renamed.";
        return RedirectToAction(nameof(Preview), new { version });
    }

    private string? ResolveUploadedVersion(string? version) =>
        string.IsNullOrEmpty(version) ? null : templates.ResolvePath(version, includeInactive: true);

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(MaxTemplateBytes + 65536)]
    public async Task<IActionResult> Upload(IFormFile? template, string? templateName, CancellationToken cancellationToken)
    {
        templateName = templateName?.Trim();

        if (string.IsNullOrWhiteSpace(templateName) || templateName.Length > 80)
        {
            return UploadError("Enter a template name of up to 80 characters.");
        }

        if (template == null || template.Length == 0 || template.Length > MaxTemplateBytes
            || !string.Equals(Path.GetExtension(template.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            return UploadError("Choose an Excel template (.xlsx) up to 5 MB.");
        }

        await using var input = template.OpenReadStream();
        var error = await templates.SaveAsync(input, template.FileName, templateName, cancellationToken);
        if (error != null)
        {
            return UploadError(error);
        }

        TempData["Success"] = "Salary template version added.";
        return RedirectToAction(nameof(Index));
    }

    private IActionResult UploadError(string message)
    {
        TempData["Error"] = message;
        return RedirectToAction(nameof(Index));
    }
}

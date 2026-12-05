namespace ScormFactory.Core;

public sealed record ProjectValidationReport(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<string, string> PageStatuses);

public sealed class ProjectValidator
{
    private readonly CourseRenderService _renderer;

    public ProjectValidator(CourseRenderService? renderer = null) =>
        _renderer = renderer ?? new CourseRenderService();

    public async Task<ProjectValidationReport> ValidateAsync(
        OpenProject project, string? templateFolder, CancellationToken cancellationToken = default,
        string? templateLibraryFolder = null)
    {
        var rendered = await _renderer.RenderAsync(
            project.Json, templateFolder, cancellationToken, project.Folder, templateLibraryFolder);
        var errors = rendered.Errors.ToList();
        var warnings = rendered.Warnings.ToList();
        var pageStatuses = new Dictionary<string, string>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(project.OutputFolder))
        {
            errors.Add("An output folder is not selected.");
        }
        else
        {
            try
            {
                if (new[] { templateFolder, templateLibraryFolder }.Any(folder =>
                        !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder) &&
                        PathSafety.IsSameOrInside(project.OutputFolder, folder)))
                {
                    errors.Add("The output folder must not be the template folder or inside it.");
                }
                else
                {
                    ProjectStore.ValidateOutputFolder(project.OutputFolder);
                }
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                errors.Add($"Output folder is unavailable: {ex.Message}");
            }
        }

        if (rendered.Course is not null)
        {
            var sharedAssetFailure = rendered.Errors.Any(error =>
                error.StartsWith("Shared asset", StringComparison.Ordinal) ||
                error.StartsWith("Cannot read the template folder", StringComparison.Ordinal));
            foreach (var page in rendered.Course.Pages)
            {
                var hasPageError = rendered.Errors.Any(error =>
                    error.Contains($"Page '{page.Id}'", StringComparison.Ordinal) ||
                    error.Contains($"Template '{page.TemplateId}'", StringComparison.Ordinal));
                var hasPageWarning = rendered.Warnings.Any(warning =>
                    warning.Contains($"Page '{page.Id}'", StringComparison.Ordinal));
                if (rendered.Success)
                    pageStatuses[page.Id] = hasPageWarning ? "Valid with warnings" : "Valid";
                else
                    pageStatuses[page.Id] = hasPageError || sharedAssetFailure ? "Invalid" : "Not validated";
            }
        }

        return new ProjectValidationReport(errors.Count == 0, errors, warnings, pageStatuses);
    }
}

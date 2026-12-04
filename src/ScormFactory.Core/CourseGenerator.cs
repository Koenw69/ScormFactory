using System.Text;
using System.Text.Json;

namespace ScormFactory.Core;

public sealed record GenerationResult(
    bool Success,
    string? VersionFolder,
    string? IndexPath,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors);

/// <summary>
/// Validates and renders every page in memory first, then writes a new version-* folder.
/// Never touches previous versions or template files. Only one generation runs at a time.
/// </summary>
public sealed class CourseGenerator
{
    public const string AssetsFolderName = "assets";
    public static readonly string[] SharedAssets = { "styles.css", "course.js" };

    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CourseRenderService _renderer = new();

    public async Task<GenerationResult> GenerateAsync(
        string courseJson, string? templateFolder, string? outputRoot, CancellationToken cancellationToken = default,
        string? projectFolder = null)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return Fail("A generation is already in progress.");

        try
        {
            return await GenerateCoreAsync(courseJson, templateFolder, outputRoot, cancellationToken, projectFolder).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<GenerationResult> GenerateCoreAsync(
        string courseJson, string? templateFolder, string? outputRoot, CancellationToken ct, string? projectFolder)
    {
        if (string.IsNullOrWhiteSpace(templateFolder))
            return Fail("The template folder is not configured. See the README section 'Template folder configuration'.");
        if (!Directory.Exists(templateFolder))
            return Fail($"The configured template folder does not exist or is not accessible: {templateFolder}");
        if (string.IsNullOrWhiteSpace(outputRoot))
            return Fail("No output folder selected. Choose an output folder first.");
        if (!Directory.Exists(outputRoot))
            return Fail($"The output folder does not exist or is not accessible: {outputRoot}");
        if (PathSafety.IsSameOrInside(outputRoot, templateFolder))
            return Fail("The output folder must not be the template folder or inside it.");

        var renderedCourse = await _renderer.RenderAsync(courseJson, templateFolder, ct, projectFolder).ConfigureAwait(false);
        if (!renderedCourse.Success)
            return new GenerationResult(false, null, null, renderedCourse.Warnings, renderedCourse.Errors);
        var course = renderedCourse.Course!;
        var warnings = renderedCourse.Warnings.ToList();

        var metadataValues = new Dictionary<string, object>
        {
            ["schemaVersion"] = course.SchemaVersion,
            ["course"] = new { title = course.Title, identifier = course.Identifier, language = course.Language },
            ["generatedAtUtc"] = DateTime.UtcNow.ToString("O"),
            ["pages"] = course.Pages.Select((p, i) =>
            {
                var values = new Dictionary<string, object>
                {
                    ["position"] = i + 1, ["id"] = p.Id, ["templateId"] = p.TemplateId,
                    ["file"] = renderedCourse.Pages[i].FileName
                };
                if (p.TemplateVersion is not null) values["templateVersion"] = p.TemplateVersion;
                return values;
            }).ToArray()
        };
        if (renderedCourse.LibraryVersion is not null)
            metadataValues["library"] = renderedCourse.LibraryVersion;
        var metadata = JsonSerializer.Serialize(metadataValues, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        // Write into a brand-new version folder; clean up only that folder on failure.
        string? versionFolder = null;
        try
        {
            versionFolder = CreateVersionFolder(outputRoot);
            foreach (var page in renderedCourse.Pages)
                await File.WriteAllTextAsync(Path.Combine(versionFolder, page.FileName), page.Html, Utf8, ct).ConfigureAwait(false);
            foreach (var (name, bytes) in renderedCourse.Assets)
                await File.WriteAllBytesAsync(Path.Combine(versionFolder, name), bytes, ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(versionFolder, "course-metadata.json"), metadata, Utf8, ct).ConfigureAwait(false);

            return new GenerationResult(true, versionFolder, Path.Combine(versionFolder, "index.html"), warnings, Array.Empty<string>());
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or OperationCanceledException)
        {
            if (versionFolder is not null)
            {
                try { Directory.Delete(versionFolder, true); } catch { /* best effort, only our own folder */ }
            }
            var message = ex is UnauthorizedAccessException
                ? $"Permission denied writing to the output folder: {ex.Message}"
                : ex is OperationCanceledException ? "Generation was cancelled." : $"Failed to write output: {ex.Message}";
            return new GenerationResult(false, null, null, warnings, new[] { message });
        }
    }

    private static string CreateVersionFolder(string outputRoot)
    {
        var baseName = "version-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff");
        for (var n = 0; ; n++)
        {
            var path = Path.Combine(outputRoot, n == 0 ? baseName : $"{baseName}-{n + 1}");
            if (Directory.Exists(path) || File.Exists(path)) continue;
            Directory.CreateDirectory(path);
            return path;
        }
    }

    private static GenerationResult Fail(string message) =>
        new(false, null, null, Array.Empty<string>(), new[] { message });
}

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

    public async Task<GenerationResult> GenerateAsync(
        string courseJson, string? templateFolder, string? outputRoot, CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return Fail("A generation is already in progress.");

        try
        {
            return await GenerateCoreAsync(courseJson, templateFolder, outputRoot, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<GenerationResult> GenerateCoreAsync(
        string courseJson, string? templateFolder, string? outputRoot, CancellationToken ct)
    {
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(templateFolder))
            return Fail("The template folder is not configured. See the README section 'Template folder configuration'.");
        if (!Directory.Exists(templateFolder))
            return Fail($"The configured template folder does not exist or is not accessible: {templateFolder}");
        if (string.IsNullOrWhiteSpace(outputRoot))
            return Fail("No output folder selected. Choose an output folder first.");
        if (!Directory.Exists(outputRoot))
            return Fail($"The output folder does not exist or is not accessible: {outputRoot}");
        if (IsSameOrInside(outputRoot, templateFolder))
            return Fail("The output folder must not be the template folder or inside it.");

        CourseDefinition course;
        try
        {
            course = CourseParser.Parse(courseJson);
        }
        catch (CourseValidationException ex)
        {
            return new GenerationResult(false, null, null, warnings, ex.Errors);
        }

        // Page filenames and collisions.
        var fileNames = new List<string>();
        var errors = new List<string>();
        var usedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < course.Pages.Count; i++)
        {
            var name = i == 0 ? "index.html" : course.Pages[i].Id + ".html";
            if (usedNames.TryGetValue(name, out var other))
                errors.Add($"Page '{course.Pages[i].Id}' would generate '{name}', which collides with page '{other}'.");
            else
                usedNames[name] = course.Pages[i].Id;
            fileNames.Add(name);
        }
        if (errors.Count > 0)
            return new GenerationResult(false, null, null, warnings, errors);

        // Read templates and assets.
        var templates = new Dictionary<string, string>(StringComparer.Ordinal);
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            foreach (var id in course.Pages.Select(p => p.TemplateId).Distinct(StringComparer.Ordinal))
            {
                var path = Path.Combine(templateFolder, id + ".html");
                if (!File.Exists(path))
                    errors.Add($"Template '{id}' was not found. Expected file: {path}");
                else
                    templates[id] = await File.ReadAllTextAsync(path, Utf8, ct).ConfigureAwait(false);
            }
            foreach (var asset in SharedAssets)
            {
                var path = Path.Combine(templateFolder, AssetsFolderName, asset);
                if (!File.Exists(path))
                    errors.Add($"Shared asset '{asset}' was not found. Expected file: {path}");
                else
                    assets[asset] = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            }
            var assetsFolder = Path.Combine(templateFolder, AssetsFolderName);
            if (Directory.Exists(assetsFolder))
            {
                var assetNames = new HashSet<string>(assets.Keys, StringComparer.OrdinalIgnoreCase);
                foreach (var path in Directory.EnumerateFiles(assetsFolder).OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (!Path.GetExtension(path).Equals(".js", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var name = Path.GetFileName(path);
                    if (assets.ContainsKey(name))
                        continue;
                    if (!assetNames.Add(name))
                    {
                        errors.Add($"Shared asset '{name}' collides with another asset filename.");
                        continue;
                    }
                    assets[name] = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return Fail($"Cannot read the template folder (check permissions): {ex.Message}");
        }
        if (errors.Count > 0)
            return new GenerationResult(false, null, null, warnings, errors);

        // Render everything before writing anything.
        var rendered = new List<string>();
        try
        {
            for (var i = 0; i < course.Pages.Count; i++)
            {
                var page = course.Pages[i];
                var system = new Dictionary<string, string>
                {
                    ["courseTitle"] = course.Title,
                    ["language"] = course.Language,
                    ["pagePosition"] = $"Page {i + 1} of {course.Pages.Count}",
                    [TemplateRenderer.TrustedHtmlSystemKey] = NavigationBuilder.Build(fileNames, i)
                };
                var result = TemplateRenderer.Render(templates[page.TemplateId], page.TemplateId, page.Id, page.Content, system);
                rendered.Add(result.Html);
                foreach (var key in page.Content.Keys.Where(k => !result.UsedContentKeys.Contains(k)))
                    warnings.Add($"Page '{page.Id}': content field '{key}' is not used by template '{page.TemplateId}'.");
            }
        }
        catch (CourseValidationException ex)
        {
            return new GenerationResult(false, null, null, warnings, ex.Errors);
        }

        var metadata = JsonSerializer.Serialize(new
        {
            schemaVersion = course.SchemaVersion,
            course = new { title = course.Title, identifier = course.Identifier, language = course.Language },
            generatedAtUtc = DateTime.UtcNow.ToString("O"),
            pages = course.Pages.Select((p, i) => new
            {
                position = i + 1,
                id = p.Id,
                templateId = p.TemplateId,
                file = fileNames[i]
            }).ToArray()
        }, new JsonSerializerOptions { WriteIndented = true });

        // Write into a brand-new version folder; clean up only that folder on failure.
        string? versionFolder = null;
        try
        {
            versionFolder = CreateVersionFolder(outputRoot);
            for (var i = 0; i < rendered.Count; i++)
                await File.WriteAllTextAsync(Path.Combine(versionFolder, fileNames[i]), rendered[i], Utf8, ct).ConfigureAwait(false);
            foreach (var (name, bytes) in assets)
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

    private static bool IsSameOrInside(string candidate, string parent)
    {
        static string Norm(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
        var c = Norm(candidate);
        var p = Norm(parent);
        var cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return c.Equals(p, cmp) || c.StartsWith(p + Path.DirectorySeparatorChar, cmp);
    }

    private static GenerationResult Fail(string message) =>
        new(false, null, null, Array.Empty<string>(), new[] { message });
}

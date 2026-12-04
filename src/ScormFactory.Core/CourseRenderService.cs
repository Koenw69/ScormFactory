using System.Text;

namespace ScormFactory.Core;

public sealed record RenderedCoursePage(string PageId, string TemplateId, string FileName, string Html);

public sealed record CourseRenderResult(
    CourseDefinition? Course,
    IReadOnlyList<RenderedCoursePage> Pages,
    IReadOnlyDictionary<string, byte[]> Assets,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors)
{
    public bool Success => Course is not null && Errors.Count == 0;
}

/// <summary>Renders a complete course using the same template contract as course export.</summary>
public sealed class CourseRenderService
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public async Task<CourseRenderResult> RenderAsync(
        string courseJson, string? templateFolder, CancellationToken cancellationToken = default)
    {
        var warnings = new List<string>();
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(templateFolder))
            return Fail("The template folder is not configured. See the README section 'Template folder configuration'.");
        if (!Directory.Exists(templateFolder))
            return Fail($"The configured template folder does not exist or is not accessible: {templateFolder}");

        CourseDefinition course;
        try
        {
            course = CourseParser.Parse(courseJson);
        }
        catch (CourseValidationException ex)
        {
            return new CourseRenderResult(null, Array.Empty<RenderedCoursePage>(),
                new Dictionary<string, byte[]>(), warnings, ex.Errors);
        }

        var fileNames = new List<string>();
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
            return Failure(course, warnings, errors);

        var templates = new Dictionary<string, string>(StringComparer.Ordinal);
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            foreach (var id in course.Pages.Select(page => page.TemplateId).Distinct(StringComparer.Ordinal))
            {
                var path = Path.Combine(templateFolder, id + ".html");
                if (!File.Exists(path))
                    errors.Add($"Template '{id}' was not found. Expected file: {path}");
                else
                    templates[id] = await File.ReadAllTextAsync(path, Utf8, cancellationToken).ConfigureAwait(false);
            }

            foreach (var asset in CourseGenerator.SharedAssets)
            {
                var path = Path.Combine(templateFolder, CourseGenerator.AssetsFolderName, asset);
                if (!File.Exists(path))
                    errors.Add($"Shared asset '{asset}' was not found. Expected file: {path}");
                else
                    assets[asset] = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            }

            var assetsFolder = Path.Combine(templateFolder, CourseGenerator.AssetsFolderName);
            if (Directory.Exists(assetsFolder))
            {
                var assetNames = new HashSet<string>(assets.Keys, StringComparer.OrdinalIgnoreCase);
                foreach (var path in Directory.EnumerateFiles(assetsFolder).OrderBy(path => path, StringComparer.Ordinal))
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
                    assets[name] = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return Failure(course, warnings,
                new[] { $"Cannot read the template folder (check permissions): {ex.Message}" });
        }
        if (errors.Count > 0)
            return Failure(course, warnings, errors);

        var pages = new List<RenderedCoursePage>();
        try
        {
            for (var i = 0; i < course.Pages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = course.Pages[i];
                var system = new Dictionary<string, string>
                {
                    ["courseTitle"] = course.Title,
                    ["language"] = course.Language,
                    ["pagePosition"] = $"Page {i + 1} of {course.Pages.Count}",
                    [TemplateRenderer.TrustedHtmlSystemKey] = NavigationBuilder.Build(fileNames, i)
                };
                var rendered = TemplateRenderer.Render(
                    templates[page.TemplateId], page.TemplateId, page.Id, page.Content, system);
                pages.Add(new RenderedCoursePage(page.Id, page.TemplateId, fileNames[i], rendered.Html));
                foreach (var key in page.Content.Keys.Where(key => !rendered.UsedContentKeys.Contains(key)))
                    warnings.Add($"Page '{page.Id}': content field '{key}' is not used by template '{page.TemplateId}'.");
            }
        }
        catch (CourseValidationException ex)
        {
            return Failure(course, warnings, ex.Errors);
        }

        return new CourseRenderResult(course, pages, assets, warnings, Array.Empty<string>());
    }

    private static CourseRenderResult Fail(string message) =>
        new(null, Array.Empty<RenderedCoursePage>(), new Dictionary<string, byte[]>(),
            Array.Empty<string>(), new[] { message });

    private static CourseRenderResult Failure(
        CourseDefinition course, IReadOnlyList<string> warnings, IReadOnlyList<string> errors) =>
        new(course, Array.Empty<RenderedCoursePage>(), new Dictionary<string, byte[]>(), warnings, errors);
}

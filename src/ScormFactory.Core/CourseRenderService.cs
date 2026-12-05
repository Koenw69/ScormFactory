using System.Text;
using System.Net;

namespace ScormFactory.Core;

public sealed record RenderedCoursePage(string PageId, string TemplateId, string FileName, string Html)
{
    public IReadOnlyList<string> RequiredResources { get; init; } = Array.Empty<string>();
}

public sealed record RenderedPackageVersion(string Id, string Version, string Fingerprint);
public sealed record RenderedLibraryVersion(string SnapshotFingerprint, IReadOnlyDictionary<string, RenderedPackageVersion> Packages);

public sealed record CourseRenderResult(
    CourseDefinition? Course,
    IReadOnlyList<RenderedCoursePage> Pages,
    IReadOnlyDictionary<string, byte[]> Assets,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Errors)
{
    public bool Success => Course is not null && Errors.Count == 0;
    public RenderedLibraryVersion? LibraryVersion { get; init; }
}

/// <summary>Renders a complete course using the same template contract as course export.</summary>
public sealed class CourseRenderService
{
    private static readonly UTF8Encoding Utf8 = new(false);

    public async Task<CourseRenderResult> RenderAsync(
        string courseJson, string? templateFolder, CancellationToken cancellationToken = default,
        string? projectFolder = null, string? templateLibraryFolder = null)
    {
        var warnings = new List<string>();
        var errors = new List<string>();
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
        VersionedTemplateRenderer? versioned = null;
        var legacyPages = course.Pages.Any(page => page.TemplateVersion is null);
        var versionedPages = course.Pages.Any(page => page.TemplateVersion is not null);
        var libraryFolder = templateLibraryFolder ?? templateFolder;
        try
        {
            if (legacyPages)
            {
                if (string.IsNullOrWhiteSpace(templateFolder))
                    return Fail("The legacy template folder is not configured. See the README section 'Template folder configuration'.");
                if (!Directory.Exists(templateFolder))
                    return Fail($"The configured legacy template folder does not exist or is not accessible: {templateFolder}");
            }
            if (versionedPages)
            {
                if (string.IsNullOrWhiteSpace(libraryFolder))
                    return Fail("The Template Library folder is not configured. Choose one in Tools > Application Settings.");
                if (!Directory.Exists(libraryFolder))
                    return Fail($"The configured Template Library folder does not exist or is not accessible: {libraryFolder}");
                versioned = await VersionedTemplateRenderer.LoadAsync(libraryFolder, cancellationToken).ConfigureAwait(false);
            }
            foreach (var id in course.Pages.Where(page => page.TemplateVersion is null)
                         .Select(page => page.TemplateId).Distinct(StringComparer.Ordinal))
            {
                var path = Path.Combine(templateFolder!, id + ".html");
                if (!File.Exists(path))
                    errors.Add($"Template '{id}' was not found. Expected file: {path}");
                else
                    templates[id] = await File.ReadAllTextAsync(path, Utf8, cancellationToken).ConfigureAwait(false);
            }

            foreach (var asset in course.Pages.Any(page => page.TemplateVersion is null)
                         ? CourseGenerator.SharedAssets : Array.Empty<string>())
            {
                var path = Path.Combine(templateFolder!, CourseGenerator.AssetsFolderName, asset);
                if (!File.Exists(path))
                    errors.Add($"Shared asset '{asset}' was not found. Expected file: {path}");
                else
                    assets[asset] = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            }

            var assetsFolder = legacyPages ? Path.Combine(templateFolder!, CourseGenerator.AssetsFolderName) : null;
            if (assetsFolder is not null && Directory.Exists(assetsFolder))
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
        catch (CourseValidationException ex)
        {
            return Failure(course, warnings, ex.Errors);
        }
        if (errors.Count > 0)
            return Failure(course, warnings, errors);

        var pages = new List<RenderedCoursePage>();
        try
        {
            var quizPages = course.Pages
                .Where(item => item.TemplateVersion is not null &&
                    item.TemplateId.Equals("QUIZ-01", StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Id)
                .ToArray();
            var quizCount = quizPages.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var quizIds = string.Join(",", quizPages);
            for (var i = 0; i < course.Pages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = course.Pages[i];
                var navigation = NavigationBuilder.Build(fileNames, i);
                if (page.TemplateVersion is null && versioned is not null)
                    navigation += $"<span hidden data-scorm-course data-course=\"{WebUtility.HtmlEncode(course.Identifier)}\" " +
                        $"data-total=\"{quizCount}\" data-pages=\"{WebUtility.HtmlEncode(quizIds)}\"></span>";
                var system = new Dictionary<string, string>
                {
                    ["courseTitle"] = course.Title,
                    ["language"] = course.Language,
                    ["courseIdentifier"] = course.Identifier,
                    ["pageId"] = page.Id,
                    ["quizPageCount"] = quizCount,
                    ["quizPageIds"] = quizIds,
                    ["pagePosition"] = $"Page {i + 1} of {course.Pages.Count}",
                    [TemplateRenderer.TrustedHtmlSystemKey] = navigation
                };
                var rendered = page.TemplateVersion is null
                    ? TemplateRenderer.Render(templates[page.TemplateId], page.TemplateId, page.Id, page.Content, system)
                    : versioned!.Render(page, system, projectFolder);
                pages.Add(new RenderedCoursePage(page.Id, page.TemplateId, fileNames[i], rendered.Html)
                {
                    RequiredResources = rendered.RequiredResources ?? Array.Empty<string>()
                });
                foreach (var key in page.Content.Keys.Where(key => !rendered.UsedContentKeys.Contains(key)))
                    warnings.Add($"Page '{page.Id}': content field '{key}' is not used by template '{page.TemplateId}'.");
            }
            if (versioned is not null)
            {
                foreach (var (name, bytes) in versioned.Assets)
                {
                    var existingName = assets.Keys.FirstOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (existingName is not null &&
                        (existingName != name || !assets[existingName].SequenceEqual(bytes)))
                        throw new CourseValidationException(new[] { $"Asset '{name}' collides with an existing asset." });
                    if (existingName is null) assets.Add(name, bytes);
                }
                var names = fileNames.Concat(assets.Keys).ToArray();
                if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
                    names.Contains("course-metadata.json", StringComparer.OrdinalIgnoreCase))
                    throw new CourseValidationException(new[] { "Generated page or asset filenames collide." });
                foreach (var page in pages.Where(page => course.Pages.Any(source =>
                             source.Id == page.PageId && source.TemplateVersion is not null)))
                    VersionedTemplateRenderer.ValidateOutput(page.Html, names, page.PageId, page.RequiredResources);
            }
        }
        catch (CourseValidationException ex)
        {
            return Failure(course, warnings, ex.Errors);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            return Failure(course, warnings, new[] { $"Versioned template rendering failed: {ex.Message}" });
        }

        return new CourseRenderResult(course, pages, assets, warnings, Array.Empty<string>())
        {
            LibraryVersion = versioned?.LibraryVersion
        };
    }

    private static CourseRenderResult Fail(string message) =>
        new(null, Array.Empty<RenderedCoursePage>(), new Dictionary<string, byte[]>(),
            Array.Empty<string>(), new[] { message });

    private static CourseRenderResult Failure(
        CourseDefinition course, IReadOnlyList<string> warnings, IReadOnlyList<string> errors) =>
        new(course, Array.Empty<RenderedCoursePage>(), new Dictionary<string, byte[]>(), warnings, errors);
}

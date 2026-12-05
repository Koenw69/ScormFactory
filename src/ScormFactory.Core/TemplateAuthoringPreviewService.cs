using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace ScormFactory.Core;

public sealed record TemplateAuthoringPreviewResult(
    string? Html,
    IReadOnlyDictionary<string, byte[]> Assets,
    ImmutableArray<string> Diagnostics)
{
    public bool Success => Html is not null && Diagnostics.IsEmpty;
}

public sealed record TemplateAuthoringPreviewContext(
    string CourseTitle,
    string CourseIdentifier,
    string Language,
    string PageId,
    string PagePosition,
    string QuizPageCount,
    string QuizPageIds);

public sealed class TemplateAuthoringPreviewService
{
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowDuplicateProperties = false };

    public ImmutableArray<string> ValidateFixtures(
        TemplateLibrarySnapshot library,
        string packageDirectory,
        TemplatePackageIdentity identity,
        IReadOnlyDictionary<string, string> workingContents)
    {
        try
        {
            var (snapshot, template) = CreateWorkingSnapshot(library, packageDirectory, identity, workingContents);
            VersionedTemplateRenderer.FromSnapshot(snapshot).ValidateFixtures(template);
            return [];
        }
        catch (CourseValidationException ex)
        {
            return ex.Errors.ToImmutableArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                   InvalidDataException or ArgumentException or InvalidOperationException or
                                   NotSupportedException)
        {
            return [$"Template validation failed: {ex.Message}"];
        }
    }

    public TemplateAuthoringPreviewResult Render(
        TemplateLibrarySnapshot library,
        string packageDirectory,
        TemplatePackageIdentity identity,
        IReadOnlyDictionary<string, string> workingContents,
        string contentJson,
        string? projectFolder = null,
        TemplateAuthoringPreviewContext? context = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (snapshot, template) = CreateWorkingSnapshot(library, packageDirectory, identity, workingContents);
            using var contentDocument = JsonDocument.Parse(contentJson, JsonOptions);
            if (contentDocument.RootElement.ValueKind != JsonValueKind.Object)
                throw new CourseValidationException(["Preview content must be a JSON object."]);

            context ??= new TemplateAuthoringPreviewContext(
                "Template Preview", "template-preview", "en", "template-preview",
                "Page 1 of 1", "0", "");
            var content = contentDocument.RootElement.Clone();
            var page = new CoursePage(
                context.PageId,
                template.Identity.Id,
                new Dictionary<string, string>())
            {
                TemplateVersion = template.Identity.Version,
                StructuredContent = content
            };
            var system = new Dictionary<string, string>
            {
                ["courseTitle"] = context.CourseTitle,
                ["language"] = context.Language,
                ["courseIdentifier"] = context.CourseIdentifier,
                ["pageId"] = page.Id,
                ["quizPageCount"] = context.QuizPageCount,
                ["quizPageIds"] = context.QuizPageIds,
                ["pagePosition"] = context.PagePosition,
                [TemplateRenderer.TrustedHtmlSystemKey] = NavigationBuilder.Build(["index.html"], 0)
            };
            var renderer = VersionedTemplateRenderer.FromSnapshot(snapshot);
            var rendered = renderer.Render(page, system, projectFolder);
            VersionedTemplateRenderer.ValidateOutput(rendered.Html, renderer.Assets.Keys.Append("index.html"),
                page.Id, rendered.RequiredResources ?? Array.Empty<string>());
            cancellationToken.ThrowIfCancellationRequested();
            return new TemplateAuthoringPreviewResult(rendered.Html,
                renderer.Assets.ToDictionary(item => item.Key, item => item.Value.ToArray(),
                    StringComparer.OrdinalIgnoreCase), []);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (CourseValidationException ex)
        {
            return new TemplateAuthoringPreviewResult(null, ImmutableDictionary<string, byte[]>.Empty,
                ex.Errors.ToImmutableArray());
        }
        catch (JsonException ex)
        {
            return new TemplateAuthoringPreviewResult(null, ImmutableDictionary<string, byte[]>.Empty,
                [$"Preview JSON is invalid: {ex.Message}"]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                                   ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return new TemplateAuthoringPreviewResult(null, ImmutableDictionary<string, byte[]>.Empty,
                [$"Template preview failed: {ex.Message}"]);
        }
    }

    private static (TemplateLibrarySnapshot Snapshot, TemplatePackage Template) CreateWorkingSnapshot(
        TemplateLibrarySnapshot library,
        string packageDirectory,
        TemplatePackageIdentity identity,
        IReadOnlyDictionary<string, string> workingContents)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (!library.ScanSucceeded)
            throw new CourseValidationException(library.Errors);

        var template = TemplatePackageDraftStore.CreatePreviewPackage(packageDirectory, identity, workingContents);
        var packages = library.Packages
            .Where(package => !SameIdentity(package.Identity, identity))
            .Append(template)
            .ToImmutableArray();
        var fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(library.Fingerprint + template.Fingerprint)));
        return (library with { Fingerprint = fingerprint, Packages = packages }, template);
    }

    private static bool SameIdentity(TemplatePackageIdentity left, TemplatePackageIdentity right) =>
        string.Equals(left.Kind, right.Kind, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Id, right.Id, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Version, right.Version, StringComparison.Ordinal);
}

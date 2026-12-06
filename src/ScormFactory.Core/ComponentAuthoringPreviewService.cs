using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace ScormFactory.Core;

public sealed class ComponentAuthoringPreviewService
{
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowDuplicateProperties = false };

    public TemplateAuthoringPreviewResult RenderInTemplate(
        TemplateLibrarySnapshot library,
        string packageDirectory,
        TemplatePackageIdentity identity,
        IReadOnlyDictionary<string, string> workingContents,
        TemplatePackageIdentity templateIdentity,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!library.ScanSucceeded) throw new CourseValidationException(library.Errors);
            if (identity.Kind != "component" || templateIdentity.Kind != "template")
                throw new InvalidDataException("A component and a template are required.");
            var component = TemplatePackageDraftStore.CreatePreviewPackage(packageDirectory, identity, workingContents);
            var snapshot = library with
            {
                Packages = library.Packages.Where(package => !SameIdentity(package.Identity, identity))
                    .Append(component).ToImmutableArray()
            };
            var templates = snapshot.Packages.Where(package => SameIdentity(package.Identity, templateIdentity)).ToArray();
            if (templates.Length != 1)
                throw new InvalidDataException($"Template '{templateIdentity}' is missing or ambiguous.");
            var template = templates[0];
            var closure = VersionedTemplateRenderer.ResolveComponentClosure(snapshot, [template]);
            if (!closure.Any(package => SameIdentity(package.Identity, identity)))
                throw new InvalidDataException($"Template '{templateIdentity}' does not depend on '{identity}'.");
            var example = Encoding.UTF8.GetString(template.FileContents[template.Files["examples.standard"][0]].AsSpan());
            return new TemplateAuthoringPreviewService().Render(snapshot, template.Directory, template.Identity,
                ImmutableDictionary<string, string>.Empty, example, template.Directory,
                cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (CourseValidationException ex)
        {
            return new TemplateAuthoringPreviewResult(null, ImmutableDictionary<string, byte[]>.Empty,
                ex.Errors.ToImmutableArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                   InvalidDataException or ArgumentException or InvalidOperationException or
                                   NotSupportedException or KeyNotFoundException)
        {
            return new TemplateAuthoringPreviewResult(null, ImmutableDictionary<string, byte[]>.Empty,
                [$"Component preview failed: {ex.Message}"]);
        }
    }

    public TemplateAuthoringPreviewResult Render(
        TemplateLibrarySnapshot library,
        string packageDirectory,
        TemplatePackageIdentity identity,
        IReadOnlyDictionary<string, string> workingContents,
        string parametersJson,
        CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!library.ScanSucceeded)
                throw new CourseValidationException(library.Errors);
            if (identity.Kind != "component")
                throw new InvalidDataException("A component package is required.");
            var component = TemplatePackageDraftStore.CreatePreviewPackage(packageDirectory, identity, workingContents);
            using var parameters = JsonDocument.Parse(parametersJson, JsonOptions);
            var content = JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement>
            {
                ["parameters"] = parameters.RootElement.Clone()
            });
            var wrapperId = new TemplatePackageIdentity("template", "component-preview", "1.0.0");
            var html = $"<h1>Component Preview</h1>{{{{ component.render \"{identity.Id}@{identity.Version}\" \"parameters\" }}}}";
            const string schema = """{"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","required":["parameters"],"properties":{"parameters":{}}}""";
            var files = ImmutableDictionary<string, ImmutableArray<string>>.Empty
                .Add("html", ["preview.sbn"])
                .Add("schema", ["schema.json"]);
            var contents = ImmutableDictionary<string, ImmutableArray<byte>>.Empty
                .Add("preview.sbn", Encoding.UTF8.GetBytes(html).ToImmutableArray())
                .Add("schema.json", Encoding.UTF8.GetBytes(schema).ToImmutableArray());
            var wrapper = new TemplatePackage(wrapperId, packageDirectory, "Component preview", "Preview host",
                true, files, [identity], []) { FileContents = contents };
            var packages = library.Packages.Where(package =>
                    !SameIdentity(package.Identity, identity) && !SameIdentity(package.Identity, wrapperId))
                .Append(component).Append(wrapper).ToImmutableArray();
            var snapshot = library with { Packages = packages };
            var renderer = VersionedTemplateRenderer.FromSnapshot(snapshot);
            var page = new CoursePage("component-preview", wrapperId.Id, new Dictionary<string, string>())
            {
                TemplateVersion = wrapperId.Version,
                StructuredContent = content
            };
            var system = new Dictionary<string, string>
            {
                ["courseTitle"] = "Component Preview",
                ["language"] = "en",
                ["courseIdentifier"] = "component-preview",
                ["pageId"] = page.Id,
                ["quizPageCount"] = "0",
                ["quizPageIds"] = "",
                ["pagePosition"] = "Page 1 of 1",
                [TemplateRenderer.TrustedHtmlSystemKey] = NavigationBuilder.Build(["index.html"], 0)
            };
            var rendered = renderer.Render(page, system, packageDirectory);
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                   InvalidDataException or ArgumentException or InvalidOperationException or
                                   NotSupportedException)
        {
            return new TemplateAuthoringPreviewResult(null, ImmutableDictionary<string, byte[]>.Empty,
                [$"Component preview failed: {ex.Message}"]);
        }
    }

    private static bool SameIdentity(TemplatePackageIdentity left, TemplatePackageIdentity right) =>
        string.Equals(left.Kind, right.Kind, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Id, right.Id, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Version, right.Version, StringComparison.Ordinal);
}

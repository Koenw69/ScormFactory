using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace ScormFactory.Core;

public sealed record TemplateValidationResult(
    TemplatePackageIdentity Identity,
    bool Eligible,
    ImmutableArray<string> Errors);

internal static class TemplateValidation
{
    private static readonly string[] BrowserChecks = ["javascript", "accessibility", "responsive", "runtime"];
    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false };

    public static ImmutableArray<TemplateValidationResult> Evaluate(TemplateLibrarySnapshot snapshot)
    {
        var results = ImmutableArray.CreateBuilder<TemplateValidationResult>();
        foreach (var package in snapshot.Packages.Where(package => package.Identity.Kind == "template"))
        {
            var errors = new List<string>();
            if (!package.Enabled) errors.Add("Template is disabled.");
            errors.AddRange(package.Errors);
            if (!snapshot.ScanSucceeded) errors.AddRange(snapshot.Errors);
            if (errors.Count == 0)
            {
                try
                {
                    VersionedTemplateRenderer.FromSnapshot(snapshot).ValidateFixtures(package);
                    CheckBrowserEvidence(snapshot, package);
                }
                catch (CourseValidationException ex) { errors.AddRange(ex.Errors); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                           InvalidDataException or ArgumentException or InvalidOperationException)
                {
                    errors.Add($"Template validation failed: {ex.Message}");
                }
            }
            results.Add(new TemplateValidationResult(package.Identity, errors.Count == 0, errors.ToImmutableArray()));
        }
        return results.ToImmutable();
    }

    private static void CheckBrowserEvidence(TemplateLibrarySnapshot snapshot, TemplatePackage package)
    {
        var path = Path.Combine(package.Directory, "validation.json");
        if (!File.Exists(path))
            throw new InvalidDataException("Browser validation evidence is missing.");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Browser validation evidence cannot be a symbolic link.");
        using var report = JsonDocument.Parse(File.ReadAllBytes(path), Options);
        var root = report.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("formatVersion", out var version) || version.ValueKind != JsonValueKind.String ||
            version.GetString() != "1.0" ||
            !root.TryGetProperty("snapshotFingerprint", out var fingerprint) || fingerprint.ValueKind != JsonValueKind.String ||
            fingerprint.GetString() != snapshot.Fingerprint ||
            !root.TryGetProperty("checks", out var checks) || checks.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Browser validation evidence is invalid or stale for the current snapshot.");
        foreach (var check in BrowserChecks)
        {
            if (!checks.TryGetProperty(check, out var item) || item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("passed", out var passed) || passed.ValueKind != JsonValueKind.True ||
                !item.TryGetProperty("tool", out var tool) || tool.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(tool.GetString()) ||
                !item.TryGetProperty("version", out var toolVersion) || toolVersion.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(toolVersion.GetString()))
                throw new InvalidDataException($"Browser validation evidence for '{check}' is missing or failed.");
        }
    }

    public static string Catalogue(TemplateLibrarySnapshot snapshot, ImmutableArray<TemplateValidationResult> results)
    {
        var entries = new List<object>();
        foreach (var result in results.Where(result => result.Eligible))
        {
            var package = snapshot.Packages.Single(item => item.Identity == result.Identity);
            var components = VersionedTemplateRenderer.ResolveComponentClosure(snapshot, [package]);
            var minimal = ReadJson(package, "examples.minimal");
            entries.Add(new
            {
                id = package.Identity.Id,
                version = package.Identity.Version,
                name = package.Name,
                description = package.Description,
                schema = ReadJson(package, "schema"),
                dependencies = package.Dependencies.Select(dependency =>
                    new { kind = dependency.Kind, id = dependency.Id, version = dependency.Version }).ToArray(),
                examples = new
                {
                    standard = ReadJson(package, "examples.standard"),
                    minimal,
                    extensive = ReadJson(package, "examples.extensive")
                },
                projectExample = new
                {
                    schemaVersion = CourseParser.StructuredSchemaVersion,
                    course = new { title = "Example course", identifier = "example-course", language = "en" },
                    pages = new[]
                    {
                        new { id = "page-1", templateId = package.Identity.Id, templateVersion = package.Identity.Version, content = minimal }
                    }
                },
                components = components.Select(component => new
                {
                    kind = component.Identity.Kind,
                    id = component.Identity.Id,
                    version = component.Identity.Version,
                    name = component.Name,
                    description = component.Description,
                    schema = ReadJson(component, "schema"),
                    example = ReadJson(component, "example"),
                    dependencies = component.Dependencies.Select(dependency =>
                        new { kind = dependency.Kind, id = dependency.Id, version = dependency.Version }).ToArray()
                }).ToArray(),
                guidance = package.Identity.Id.Equals("QUIZ-01", StringComparison.OrdinalIgnoreCase)
                    ? new[] { "Choice IDs must be unique within each quiz page." }
                    : Array.Empty<string>()
            });
        }
        using var projectSchema = JsonDocument.Parse("""
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "type": "object",
              "required": ["schemaVersion", "course", "pages"],
              "properties": {
                "schemaVersion": { "const": "1.1" },
                "course": {
                  "type": "object",
                  "required": ["title", "identifier", "language"],
                  "properties": {
                    "title": { "type": "string", "pattern": "\\S" },
                    "identifier": { "type": "string", "pattern": "^[A-Za-z0-9_-]+$" },
                    "language": { "type": "string", "pattern": "^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$" }
                  }
                },
                "pages": {
                  "type": "array", "minItems": 1,
                  "items": {
                    "type": "object",
                    "required": ["id", "templateId", "templateVersion", "content"],
                    "properties": {
                      "id": { "type": "string", "pattern": "^[A-Za-z0-9_-]+$" },
                      "templateId": { "type": "string", "pattern": "^[A-Za-z0-9_-]+$" },
                      "templateVersion": { "type": "string", "pattern": "^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)$" },
                      "content": { "type": "object" }
                    }
                  }
                }
              }
            }
            """, Options);
        return JsonSerializer.Serialize(new
        {
            formatVersion = "1.0",
            snapshotFingerprint = snapshot.Fingerprint,
            supportedProjectSchemaVersions = new[] { CourseParser.SupportedSchemaVersion, CourseParser.StructuredSchemaVersion },
            catalogueProjectSchemaVersion = CourseParser.StructuredSchemaVersion,
            projectSchema = projectSchema.RootElement,
            projectGuidance = new[]
            {
                "Use schemaVersion 1.1 and select an exact templateId and templateVersion from this catalogue for each page.",
                "Each page ID must be unique within the project; validate content against the selected template schema.",
                "Media paths in example content are placeholders relative to the project folder; provide the corresponding local files.",
                "Image sources must use safe project-relative paths to existing PNG, JPEG, GIF, or WebP files; symbolic links are not allowed.",
                "Schema version 1.0 is supported for legacy templates only; catalogue templates require version 1.1."
            },
            validationEvidence = "Eligibility uses passing fixtures and current author-recorded validation evidence; it is not independent certification.",
            templates = entries
        });
    }

    private static JsonElement ReadJson(TemplatePackage package, string key)
    {
        using var document = JsonDocument.Parse(package.FileContents[package.Files[key][0]].ToArray(), Options);
        return document.RootElement.Clone();
    }
}

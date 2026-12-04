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
            using var schema = JsonDocument.Parse(package.FileContents[package.Files["schema"][0]].ToArray(), Options);
            entries.Add(new
            {
                id = package.Identity.Id,
                version = package.Identity.Version,
                name = package.Name,
                description = package.Description,
                schema = schema.RootElement.Clone(),
                dependencies = package.Dependencies.Select(dependency =>
                    new { kind = dependency.Kind, id = dependency.Id, version = dependency.Version }).ToArray()
            });
        }
        return JsonSerializer.Serialize(new
        {
            formatVersion = "1.0",
            snapshotFingerprint = snapshot.Fingerprint,
            templates = entries
        });
    }
}

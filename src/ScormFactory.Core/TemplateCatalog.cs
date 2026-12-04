using System.Text.RegularExpressions;

namespace ScormFactory.Core;

public sealed record TemplateInfo(
    string TemplateId,
    string? FilePath,
    bool IsAvailable,
    IReadOnlyList<string> RequiredContentFields,
    IReadOnlyList<string> AvailableTemplateIds,
    string? Error);

/// <summary>Reports template files and content placeholders that can be verified from the template HTML.</summary>
public sealed class TemplateCatalog
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]+$", RegexOptions.Compiled);
    private static readonly Regex ContentPlaceholder = new(@"\{\{content\.([A-Za-z0-9_]+)\}\}", RegexOptions.Compiled);

    public async Task<TemplateInfo> GetInfoAsync(string? templateFolder, string templateId)
    {
        if (!IdPattern.IsMatch(templateId))
            return Unavailable(templateId, null, "Template ID is invalid.");
        if (string.IsNullOrWhiteSpace(templateFolder))
            return Unavailable(templateId, null, "Template folder is not configured.");
        if (!Directory.Exists(templateFolder))
            return Unavailable(templateId, null, $"Template folder is unavailable: {templateFolder}");

        IReadOnlyList<string> available;
        try
        {
            available = Directory.EnumerateFiles(templateFolder, "*.html", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileNameWithoutExtension)
                .Where(id => id is not null && IdPattern.IsMatch(id))
                .Select(id => id!)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unavailable(templateId, null, $"Template folder cannot be read: {ex.Message}");
        }

        var path = Path.Combine(templateFolder, templateId + ".html");
        if (!File.Exists(path))
            return new TemplateInfo(templateId, path, false, Array.Empty<string>(), available,
                $"Template file is not available: {path}");

        try
        {
            var html = await File.ReadAllTextAsync(path);
            var fields = ContentPlaceholder.Matches(html)
                .Select(match => match.Groups[1].Value)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(key => key, StringComparer.Ordinal)
                .ToArray();
            return new TemplateInfo(templateId, path, true, fields, available, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new TemplateInfo(templateId, path, false, Array.Empty<string>(), available,
                $"Template file cannot be read: {ex.Message}");
        }
    }

    private static TemplateInfo Unavailable(string templateId, string? path, string error) =>
        new(templateId, path, false, Array.Empty<string>(), Array.Empty<string>(), error);
}

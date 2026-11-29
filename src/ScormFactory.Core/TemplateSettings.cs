using System.Text.Json;

namespace ScormFactory.Core;

/// <summary>Reads the central per-platform template folder configuration (templatesettings.json).</summary>
public static class TemplateSettings
{
    public static string? ResolveFolder(string settingsJson, bool isWindows)
    {
        using var doc = JsonDocument.Parse(settingsJson);
        var key = isWindows ? "windows" : "macOS";
        if (doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty(key, out var el)
            && el.ValueKind == JsonValueKind.String)
        {
            var value = el.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        return null;
    }
}

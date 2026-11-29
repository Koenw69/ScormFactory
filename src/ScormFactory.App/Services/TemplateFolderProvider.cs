using ScormFactory.Core;

namespace ScormFactory.App.Services;

public sealed record TemplateFolderInfo(string? Folder, string? Error);

/// <summary>
/// Reads the central template folder setting from Resources/Raw/templatesettings.json
/// (separate "windows" and "macOS" entries) and checks that the folder is readable.
/// </summary>
public sealed class TemplateFolderProvider
{
    public async Task<TemplateFolderInfo> GetAsync()
    {
        string? folder;
        try
        {
            using var stream = await FileSystem.OpenAppPackageFileAsync("templatesettings.json");
            using var reader = new StreamReader(stream);
            folder = TemplateSettings.ResolveFolder(await reader.ReadToEndAsync(), OperatingSystem.IsWindows());
        }
        catch (Exception ex)
        {
            return new(null, $"Template settings (templatesettings.json) could not be read: {ex.Message}");
        }

        var platform = OperatingSystem.IsWindows() ? "windows" : "macOS";
        if (folder is null)
            return new(null, $"No template folder is configured for {platform}. Set the \"{platform}\" value in src/ScormFactory.App/Resources/Raw/templatesettings.json and rebuild (see README).");
        if (!Directory.Exists(folder))
            return new(folder, $"The configured template folder does not exist or this app has no permission to access it: {folder}" + AccessHint());

        try
        {
            _ = Directory.EnumerateFileSystemEntries(folder).FirstOrDefault();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new(folder, $"The template folder cannot be read: {ex.Message}" + AccessHint());
        }
        return new(folder, null);
    }

    private static string AccessHint() => OperatingSystem.IsMacCatalyst()
        ? " On macOS the sandboxed app needs a read-only entitlement for this path (Platforms/MacCatalyst/Entitlements.plist)."
        : string.Empty;
}

using ScormFactory.Core;

namespace ScormFactory.App.Services;

public sealed record TemplateFolderInfo(string? Folder, string? Error);

/// <summary>
/// Resolves the application-selected template folder, falling back to the packaged
/// per-platform setting for existing installations.
/// </summary>
public sealed class TemplateFolderProvider
{
    public async Task<TemplateFolderInfo> GetAsync(string? configuredFolder = null)
    {
        var folder = configuredFolder;
        if (folder is null)
        {
            try
            {
                using var stream = await FileSystem.OpenAppPackageFileAsync("templatesettings.json");
                using var reader = new StreamReader(stream);
                folder = TemplateSettings.ResolveFolder(await reader.ReadToEndAsync(), OperatingSystem.IsWindows());
            }
            catch (Exception ex)
            {
                return new(null, $"Template settings could not be read: {ex.Message}");
            }
        }

        if (folder is null)
            return new(null, "No Template Library folder is configured. Choose one in Tools > Application Settings.");
        if (!Directory.Exists(folder))
            return new(folder, $"The configured Template Library folder does not exist or this app has no permission to access it: {folder}" + AccessHint());

        try
        {
            _ = Directory.EnumerateFileSystemEntries(folder).FirstOrDefault();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new(folder, $"The Template Library folder cannot be read: {ex.Message}" + AccessHint());
        }
        return new(folder, null);
    }

    private static string AccessHint() => OperatingSystem.IsMacCatalyst()
        ? " Select the folder through Application Settings to grant the app access."
        : string.Empty;
}

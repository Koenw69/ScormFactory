#if MACCATALYST
using Foundation;
using UIKit;
#endif

namespace ScormFactory.App.Services;

/// <summary>Platform-specific opening of the generated course and its folder.</summary>
public sealed class FileOpener : IFileOpener
{
    public async Task<string?> OpenFileAsync(string path)
    {
        if (!File.Exists(path)) return $"File not found: {path}";
        return await OpenUriAsync(path);
    }

    public async Task<string?> OpenFolderAsync(string path)
    {
        if (!Directory.Exists(path)) return $"Folder not found: {path}";
        return await OpenUriAsync(path);
    }

    private static async Task<string?> OpenUriAsync(string path)
    {
        try
        {
#if MACCATALYST
            var url = NSUrl.FromFilename(path);
            var ok = await UIApplication.SharedApplication.OpenUrlAsync(url, new UIApplicationOpenUrlOptions());
            return ok ? null : $"macOS could not open: {path}";
#elif WINDOWS
            var info = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true };
            System.Diagnostics.Process.Start(info);
            await Task.CompletedTask;
            return null;
#else
            await Task.CompletedTask;
            return "Opening files is not supported on this platform.";
#endif
        }
        catch (Exception ex)
        {
            return $"Could not open {path}: {ex.Message}";
        }
    }
}

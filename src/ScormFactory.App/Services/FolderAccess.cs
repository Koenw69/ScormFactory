using CommunityToolkit.Maui.Storage;
#if MACCATALYST
using Foundation;
#endif

namespace ScormFactory.App.Services;

/// <summary>
/// Remembers the output root. On Mac Catalyst the stored path alone does not grant access to a sandboxed app,
/// so a security-scoped bookmark is stored and resolved again on start-up.
/// </summary>
public sealed class FolderAccess : IFolderAccess
{
    private const string PathKey = "OutputRootPath";
    private const string BookmarkKey = "OutputRootBookmark";

    public string? RestoreOutputRoot(out string? error)
    {
        error = null;
        var path = Preferences.Default.Get<string?>(PathKey, null);
        if (string.IsNullOrEmpty(path)) return null;

#if MACCATALYST
        var b64 = Preferences.Default.Get<string?>(BookmarkKey, null);
        if (string.IsNullOrEmpty(b64))
        {
            error = "The remembered output folder has no stored authorization. Please choose it again.";
            return null;
        }
        var data = NSData.FromArray(Convert.FromBase64String(b64));
        var url = NSUrl.FromBookmarkData(data, NSUrlBookmarkResolutionOptions.WithSecurityScope, null, out var stale, out var nsError);
        if (url is null || nsError is not null)
        {
            error = "Access to the remembered output folder is no longer authorized. Please choose it again.";
            return null;
        }
        if (!url.StartAccessingSecurityScopedResource())
        {
            error = "macOS denied access to the remembered output folder. Please choose it again.";
            return null;
        }
        if (stale) StoreBookmark(url);
        path = url.Path ?? path;
#endif
        if (!Directory.Exists(path))
        {
            error = $"The remembered output folder no longer exists: {path}";
            return null;
        }
        return path;
    }

    public async Task<string?> PickOutputRootAsync()
    {
        var result = await FolderPicker.Default.PickAsync(CancellationToken.None);
        if (!result.IsSuccessful) return null;

        var path = result.Folder.Path;
#if MACCATALYST
        var nsUrl = NSUrl.FromFilename(path);
        nsUrl.StartAccessingSecurityScopedResource();
        StoreBookmark(nsUrl);
#endif
        Preferences.Default.Set(PathKey, path);
        return path;
    }

#if MACCATALYST
    private static void StoreBookmark(NSUrl url)
    {
        var data = url.CreateBookmarkData(NSUrlBookmarkCreationOptions.WithSecurityScope, null, null, out var err);
        if (data is not null && err is null)
            Preferences.Default.Set(BookmarkKey, Convert.ToBase64String(data.ToArray()));
    }
#endif
}

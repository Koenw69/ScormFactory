using CommunityToolkit.Maui.Storage;
#if MACCATALYST
using Foundation;
#endif

namespace ScormFactory.App.Services;

public sealed class FolderAccess : IFolderAccess
{
    public async Task<string?> PickOutputRootAsync()
    {
        var result = await FolderPicker.Default.PickAsync(CancellationToken.None);
        if (!result.IsSuccessful) return null;
        var path = result.Folder.Path;
#if MACCATALYST
        var url = NSUrl.FromFilename(path);
        var data = url.CreateBookmarkData(NSUrlBookmarkCreationOptions.WithSecurityScope, null, null, out var error);
        if (data is null || error is not null || !url.StartAccessingSecurityScopedResource())
            throw new IOException($"Could not authorize access to {path}: {error}");
#endif
        return path;
    }
}

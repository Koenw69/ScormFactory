using CommunityToolkit.Maui.Storage;
#if MACCATALYST
using Foundation;
#endif

namespace ScormFactory.App.Services;

public sealed class FolderAccess : IFolderAccess
{
    public Task<string?> PickOutputRootAsync() => PickAsync(null);

    public Task<string?> PickProjectsRootAsync(string initialPath) => PickAsync(initialPath);

    public Task<string?> PickTemplateRootAsync() => PickAsync(null);

    private static async Task<string?> PickAsync(string? initialPath)
    {
        var result = initialPath is null
            ? await FolderPicker.Default.PickAsync(CancellationToken.None)
            : await FolderPicker.Default.PickAsync(initialPath, CancellationToken.None);
        if (!result.IsSuccessful)
        {
            if (result.Exception is not null && result.Exception is not OperationCanceledException)
                throw result.Exception;
            return null;
        }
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

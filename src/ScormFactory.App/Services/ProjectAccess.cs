using ScormFactory.Core;
#if MACCATALYST
using Foundation;
#endif

namespace ScormFactory.App.Services;

public sealed class ProjectAccess
{
    private readonly ApplicationSettingsStore _store = new(Path.Combine(FileSystem.AppDataDirectory, "settings.json"));
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    public ApplicationSettings Settings { get; private set; } = new();
    public bool Available { get; private set; }

    public async Task InitializeAsync()
    {
        Settings = await _store.LoadAsync();
        Settings.RecentProjects = Settings.RecentProjects.OrderByDescending(p => p.LastOpened).ToList();
        Available = true;
    }

    public async Task SaveAsync()
    {
        if (!Available)
            throw new InvalidOperationException("Application settings could not be loaded; settings cannot be saved.");
        await _saveGate.WaitAsync();
        try { await _store.SaveAsync(Settings); }
        finally { _saveGate.Release(); }
    }

    public async Task RememberAccessAsync(string path)
    {
#if MACCATALYST
        var url = NSUrl.FromFilename(path);
        var data = url.CreateBookmarkData(NSUrlBookmarkCreationOptions.WithSecurityScope, null, null, out var error);
        if (data is null || error is not null)
            throw new IOException($"Could not save access to {path}: {error}");
        Settings.Bookmarks[path] = Convert.ToBase64String(data.ToArray());
        await SaveAsync();
        if (!url.StartAccessingSecurityScopedResource())
            throw new IOException($"macOS denied access to {path}.");
#else
        await Task.CompletedTask;
#endif
    }

    public async Task RestoreAccessAsync(string path)
    {
#if MACCATALYST
        if (!Settings.Bookmarks.TryGetValue(path, out var bookmark))
            throw new IOException($"No saved authorization for {path}. Please select it again.");
        NSData data;
        try { data = NSData.FromArray(Convert.FromBase64String(bookmark)); }
        catch (FormatException ex) { throw new IOException($"Invalid saved authorization for {path}. Please select it again.", ex); }
        var url = NSUrl.FromBookmarkData(data, NSUrlBookmarkResolutionOptions.WithSecurityScope, null, out var stale, out var error);
        if (url is null || error is not null || !url.StartAccessingSecurityScopedResource())
            throw new IOException($"Access to {path} is no longer authorized. Please select it again.");
        if (!string.Equals(url.Path, path, StringComparison.Ordinal))
            throw new IOException($"The selected item has moved from {path}. Please select it again.");
        if (stale) await RememberAccessAsync(path);
#else
        await Task.CompletedTask;
#endif
    }
}

namespace ScormFactory.App.Services;

public interface IFolderAccess
{
    /// <summary>Restores the remembered output root and (on macOS) re-acquires security-scoped access. Returns null if none usable.</summary>
    string? RestoreOutputRoot(out string? error);

    /// <summary>Shows the folder picker, persists the choice and returns the path (null if cancelled).</summary>
    Task<string?> PickOutputRootAsync();
}

public interface IFileOpener
{
    /// <summary>Returns an error message, or null on success.</summary>
    Task<string?> OpenFileAsync(string path);
    Task<string?> OpenFolderAsync(string path);
}

namespace ScormFactory.App.Services;

public interface IFolderAccess
{
    /// <summary>Shows the folder picker and returns the path (null if cancelled).</summary>
    Task<string?> PickOutputRootAsync();
    Task<string?> PickProjectsRootAsync(string initialPath);
    Task<string?> PickTemplateRootAsync();
}

public interface IFileOpener
{
    /// <summary>Returns an error message, or null on success.</summary>
    Task<string?> OpenFileAsync(string path);
    Task<string?> OpenFolderAsync(string path);
}

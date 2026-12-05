using System.Text.Json;

namespace ScormFactory.Core;

public sealed record RecentProject(string Name, string FilePath, DateTimeOffset LastOpened);

public sealed class ApplicationSettings
{
    public List<RecentProject> RecentProjects { get; set; } = new();
    public Dictionary<string, string> Bookmarks { get; set; } = new();
    public WorkspacePreferences Workspace { get; set; } = new();
    public string? TemplateLibraryFolder { get; set; }
}

public sealed class WorkspacePreferences
{
    public string LayoutMode { get; set; } = "Split";
    public double SidebarWidth { get; set; } = 260;
    public double ExplorerHeight { get; set; } = 280;
    public double? EditorColumnWidth { get; set; }
}

public sealed class ApplicationSettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _path;
    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public ApplicationSettingsStore(string path) => _path = Path.GetFullPath(path);

    public async Task<ApplicationSettings> LoadAsync()
    {
        if (!File.Exists(_path)) return new ApplicationSettings();
        var json = await File.ReadAllTextAsync(_path);
        var settings = JsonSerializer.Deserialize<ApplicationSettings>(json)
            ?? throw new JsonException("Application settings must be an object.");
        if (settings.RecentProjects is null || settings.Bookmarks is null || settings.Workspace is null ||
            settings.TemplateLibraryFolder is not null && string.IsNullOrWhiteSpace(settings.TemplateLibraryFolder) ||
            settings.RecentProjects.Any(p => p is null || string.IsNullOrWhiteSpace(p.FilePath) || string.IsNullOrWhiteSpace(p.Name)))
            throw new JsonException("Application settings contain invalid entries.");
        var workspace = settings.Workspace;
        if (workspace.LayoutMode is not ("JSON" or "Split" or "Preview") ||
            !double.IsFinite(workspace.SidebarWidth) || workspace.SidebarWidth is < 190 or > 440 ||
            !double.IsFinite(workspace.ExplorerHeight) || workspace.ExplorerHeight is < 140 or > 1000 ||
            workspace.EditorColumnWidth is { } editorWidth &&
            (!double.IsFinite(editorWidth) || editorWidth is < 220 or > 5000))
            throw new JsonException("Application settings contain invalid workspace preferences.");
        return settings;
    }

    public async Task SaveAsync(ApplicationSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        await AtomicFile.WriteAsync(_path, JsonSerializer.Serialize(settings, Options));
    }

    public static void RecordOpen(ApplicationSettings settings, OpenProject project)
    {
        settings.RecentProjects.RemoveAll(p => PathComparer.Equals(p.FilePath, project.FilePath));
        settings.RecentProjects.Add(new RecentProject(project.Name, project.FilePath, DateTimeOffset.UtcNow));
        settings.RecentProjects = settings.RecentProjects.OrderByDescending(p => p.LastOpened).ToList();
    }

    public static bool UpdateRecentProjectName(ApplicationSettings settings, OpenProject project)
    {
        var index = settings.RecentProjects.FindIndex(p => PathComparer.Equals(p.FilePath, project.FilePath));
        if (index < 0 || settings.RecentProjects[index].Name == project.Name) return false;
        settings.RecentProjects[index] = settings.RecentProjects[index] with { Name = project.Name };
        return true;
    }

    public static void Remove(ApplicationSettings settings, string path) =>
        settings.RecentProjects.RemoveAll(p => PathComparer.Equals(p.FilePath, path));
}

using System.Text.Json;

namespace ScormFactory.Core;

public sealed record RecentProject(string Name, string FilePath, DateTimeOffset LastOpened);

public sealed class ApplicationSettings
{
    public List<RecentProject> RecentProjects { get; set; } = new();
    public Dictionary<string, string> Bookmarks { get; set; } = new();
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
        if (settings.RecentProjects is null || settings.Bookmarks is null ||
            settings.RecentProjects.Any(p => p is null || string.IsNullOrWhiteSpace(p.FilePath) || string.IsNullOrWhiteSpace(p.Name)))
            throw new JsonException("Application settings contain invalid entries.");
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

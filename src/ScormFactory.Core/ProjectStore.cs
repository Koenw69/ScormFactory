using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScormFactory.Core;

public sealed record OpenProject(string FilePath, CourseDefinition Course, string Json, string? OutputFolder)
{
    public string Folder => Path.GetDirectoryName(FilePath)!;
    public string Name => Course.Title;
}

public sealed class ProjectStore
{
    public async Task<OpenProject> OpenAsync(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var json = await File.ReadAllTextAsync(fullPath);
        var course = CourseParser.Parse(json);
        using var document = JsonDocument.Parse(json);
        var output = document.RootElement.TryGetProperty("projectSettings", out var settings) &&
                     settings.TryGetProperty("outputFolder", out var folder)
            ? folder.GetString() : null;
        return new OpenProject(fullPath, course, json, output);
    }

    public async Task<OpenProject> SetOutputFolderAsync(OpenProject project, string folder)
    {
        if (!Path.IsPathFullyQualified(folder))
            throw new ArgumentException("The output folder must be an absolute path.", nameof(folder));
        folder = Path.GetFullPath(folder);
        ValidateOutputFolder(folder);

        var current = await File.ReadAllTextAsync(project.FilePath);
        if (!string.Equals(current, project.Json, StringComparison.Ordinal))
            throw new IOException("The project file changed since it was opened. Reopen it before saving.");

        var root = JsonNode.Parse(current)!.AsObject();
        var settings = root["projectSettings"]?.AsObject();
        if (settings is null)
            root["projectSettings"] = settings = new JsonObject();
        settings["outputFolder"] = folder;
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var course = CourseParser.Parse(json);
        await AtomicFile.WriteAsync(project.FilePath, json);
        return new OpenProject(project.FilePath, course, json, folder);
    }

    public static void ValidateOutputFolder(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new IOException($"The configured output folder is not an absolute path on this device: {path}");
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"The output folder does not exist or is not accessible: {path}");
        var probe = Path.Combine(path, ".scormfactory-access-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        }
        finally
        {
            if (File.Exists(probe)) File.Delete(probe);
        }
    }
}

internal static class AtomicFile
{
    public static async Task WriteAsync(string path, string content)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllTextAsync(temp, content, new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

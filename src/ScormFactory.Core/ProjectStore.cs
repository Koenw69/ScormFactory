using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ScormFactory.Core;

public sealed record OpenProject(string FilePath, CourseDefinition Course, string Json, string? OutputFolder)
{
    public string Folder => Path.GetDirectoryName(FilePath)!;
    public string Name => Course.Title;
    public string OriginalJson { get; init; } = Json;
}

public sealed class ProjectStore
{
    public async Task<OpenProject> CreateAsync(string projectsFolder, string customer, string name)
    {
        ValidateName(customer, "Customer name");
        ValidateName(name, "Project name");
        var root = Path.GetFullPath(projectsFolder);
        if (!string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(root)), "Projects", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Select a folder named Projects.", nameof(projectsFolder));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Projects folder does not exist: {root}");
        RejectLink(root);
        var directory = Path.Combine(root, customer);
        Directory.CreateDirectory(directory);
        RejectLink(directory);
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = "1.1",
            course = new { title = name, identifier = "course-" + Guid.NewGuid().ToString("N"), language = "en" },
            pages = new[] { new
            {
                id = "welcome", templateId = "INF-01", templateVersion = "1.0.0",
                content = new { title = name, body = "Add your content here." }
            } }
        }, new JsonSerializerOptions { WriteIndented = true });
        return await WriteNewAsync(Path.Combine(directory, name + ".json"), json);
    }

    public async Task<OpenProject> SaveCopyAsync(OpenProject project, string name)
    {
        ValidateLocation(project.FilePath);
        ValidateName(name, "Project name");
        return await WriteNewAsync(Path.Combine(project.Folder, name + ".json"), project.Json);
    }

    public static void ValidateLocation(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var customer = Path.GetDirectoryName(fullPath);
        var root = customer is null ? null : Path.GetDirectoryName(customer);
        if (customer is null || root is null ||
            !string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(root)), "Projects", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Projects must be stored as Projects/customer/project.json. Move the project and its media into a customer folder before opening it.");
        RejectLink(root);
        RejectLink(customer);
        if (File.Exists(fullPath)) RejectLink(fullPath);
    }

    private static void ValidateName(string name, string label)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.') ||
            name is "." or ".." || name.Any(ch => ch < 32 || "<>:\"/\\|?*".Contains(ch)) ||
            Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new ArgumentException($"{label} is not a valid folder or file name.");
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Symbolic links are not allowed for project folders or files: {path}");
    }

    private async Task<OpenProject> WriteNewAsync(string path, string json)
    {
        CourseParser.Parse(json);
        var temp = Path.Combine(Path.GetDirectoryName(path)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                await writer.WriteAsync(json);
            File.Move(temp, path);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return await OpenAsync(path);
    }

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

        var root = JsonNode.Parse(project.Json)!.AsObject();
        var settings = root["projectSettings"]?.AsObject();
        if (settings is null)
            root["projectSettings"] = settings = new JsonObject();
        settings["outputFolder"] = folder;
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var course = CourseParser.Parse(json);
        return await SaveAsync(project with { Json = json, Course = course, OutputFolder = folder });
    }

    public string GetPageJson(OpenProject project, string pageId)
    {
        using var document = JsonDocument.Parse(project.Json);
        foreach (var page in document.RootElement.GetProperty("pages").EnumerateArray())
            if (page.GetProperty("id").GetString() == pageId) return page.GetRawText();
        throw new ArgumentException($"Page '{pageId}' does not exist in this project.", nameof(pageId));
    }

    public OpenProject UpdatePage(OpenProject project, string pageId, string pageJson)
    {
        var updatedPage = CourseParser.ParsePage(pageJson, project.Course.SchemaVersion);
        if (!string.Equals(updatedPage.Id, pageId, StringComparison.Ordinal))
            throw new CourseValidationException(new[] { "A page ID cannot be changed in its page editor." });

        var root = JsonNode.Parse(project.Json)!.AsObject();
        var pages = root["pages"]!.AsArray();
        var pageIndex = -1;
        for (var index = 0; index < pages.Count; index++)
        {
            if (pages[index]?["id"]?.GetValue<string>() != pageId) continue;
            pageIndex = index;
            break;
        }
        if (pageIndex < 0)
            throw new ArgumentException($"Page '{pageId}' does not exist in this project.", nameof(pageId));

        pages[pageIndex] = JsonNode.Parse(pageJson);
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return project with { Json = json, Course = CourseParser.Parse(json) };
    }

    public OpenProject UpdatePageSettings(
        OpenProject project, string pageId, string templateId, IReadOnlyDictionary<string, string> contentValues)
    {
        var root = JsonNode.Parse(project.Json)!.AsObject();
        var pages = root["pages"]!.AsArray();
        var page = pages.FirstOrDefault(item => item?["id"]?.GetValue<string>() == pageId)?.AsObject()
            ?? throw new ArgumentException($"Page '{pageId}' does not exist in this project.", nameof(pageId));
        var content = page["content"]!.AsObject();
        if (page.ContainsKey("templateVersion") && page["templateId"]?.GetValue<string>() != templateId)
            throw new CourseValidationException(new[] { "Change a versioned template ID and version together in the JSON editor." });
        var changed = page["templateId"]?.GetValue<string>() != templateId;
        foreach (var (key, value) in contentValues)
        {
            if (!content.ContainsKey(key))
                throw new ArgumentException($"Content field '{key}' does not exist on page '{pageId}'.", nameof(contentValues));
            changed |= content[key]?.GetValue<string>() != value;
        }
        if (!changed) return project;
        foreach (var (key, value) in contentValues)
            content[key] = value;
        page["templateId"] = templateId;
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return project with { Json = json, Course = CourseParser.Parse(json) };
    }

    public OpenProject UpdateCourseSettings(
        OpenProject project, string title, string identifier, string language)
    {
        var root = JsonNode.Parse(project.Json)!.AsObject();
        var course = root["course"]!.AsObject();
        course["title"] = title;
        course["identifier"] = identifier;
        course["language"] = language;
        var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return project with { Json = json, Course = CourseParser.Parse(json) };
    }

    public async Task<OpenProject> SaveAsync(OpenProject project)
    {
        CourseParser.Parse(project.Json);
        var current = await File.ReadAllTextAsync(project.FilePath);
        if (!string.Equals(current, project.OriginalJson, StringComparison.Ordinal))
            throw new IOException("The project file changed since it was opened. Reopen it before saving.");
        if (!string.Equals(project.Json, project.OriginalJson, StringComparison.Ordinal))
            await AtomicFile.WriteAsync(project.FilePath, project.Json);
        return project with { OriginalJson = project.Json };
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
    public static async Task WriteAsync(
        string path, byte[] contents, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new IOException($"The file has no parent directory: {path}");
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The file was removed before it could be saved.", fullPath);
        var temp = Path.Combine(directory,
            "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(contents, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.Move(temp, fullPath, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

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

using System.Text.Json;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class ProjectManagementTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sf-project-" + Guid.NewGuid().ToString("N"));
    private readonly ProjectStore _projects = new();

    public ProjectManagementTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task OutputFolderSavePreservesLearningContentAndReloads()
    {
        var path = Path.Combine(_root, "course.json");
        var output = Path.Combine(_root, "output");
        Directory.CreateDirectory(output);
        var original = """
            {
              "schemaVersion": "1.0",
              "metadata": { "agent": "content-author", "custom": [1, true] },
              "course": { "title": "Course", "identifier": "course", "language": "en" },
              "pages": [{ "id": "intro", "templateId": "text-page", "content": { "body": "Existing content" } }]
            }
            """;
        await File.WriteAllTextAsync(path, original);

        var opened = await _projects.OpenAsync(path);
        var saved = await _projects.SetOutputFolderAsync(opened, output);
        var reloaded = await _projects.OpenAsync(path);
        using var savedDocument = JsonDocument.Parse(await File.ReadAllTextAsync(path));

        Assert.Equal(Path.GetFullPath(path), saved.FilePath);
        Assert.Equal(Path.GetFullPath(output), reloaded.OutputFolder);
        Assert.Equal("Existing content", savedDocument.RootElement.GetProperty("pages")[0]
            .GetProperty("content").GetProperty("body").GetString());
        Assert.Equal("content-author", savedDocument.RootElement.GetProperty("metadata").GetProperty("agent").GetString());
        Assert.True(savedDocument.RootElement.GetProperty("metadata").GetProperty("custom")[1].GetBoolean());
        Assert.Equal(Path.GetFullPath(output), savedDocument.RootElement.GetProperty("projectSettings")
            .GetProperty("outputFolder").GetString());
    }

    [Fact]
    public async Task ExistingProjectWithoutSettingsStillOpens()
    {
        var path = Path.Combine(_root, "legacy.json");
        await File.WriteAllTextAsync(path, """
            {"schemaVersion":"1.0","course":{"title":"Legacy","identifier":"legacy","language":"en"},
             "pages":[{"id":"one","templateId":"text-page","content":{"body":"ok"}}]}
            """);

        var project = await _projects.OpenAsync(path);
        Assert.Equal("Legacy", project.Name);
        Assert.Null(project.OutputFolder);
    }

    [Fact]
    public void InvalidProjectSettingsAreRejected()
    {
        var json = """
            {"schemaVersion":"1.0","projectSettings":{"outputFolder":42},
             "course":{"title":"Bad","identifier":"bad","language":"en"},
             "pages":[{"id":"one","templateId":"text-page","content":{"body":"ok"}}]}
            """;

        var error = Assert.Throws<CourseValidationException>(() => CourseParser.Parse(json));
        Assert.Contains(error.Errors, e => e.Contains("projectSettings.outputFolder", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RelativeConfiguredOutputCanBeOpenedAndRepaired()
    {
        var path = Path.Combine(_root, "relative-output.json");
        await File.WriteAllTextAsync(path, """
            {"schemaVersion":"1.0","projectSettings":{"outputFolder":"old-machine-output"},
             "course":{"title":"Portable","identifier":"portable","language":"en"},
             "pages":[{"id":"one","templateId":"text-page","content":{"body":"ok"}}]}
            """);
        var output = Path.Combine(_root, "new-output");
        Directory.CreateDirectory(output);

        var opened = await _projects.OpenAsync(path);
        Assert.Equal("old-machine-output", opened.OutputFolder);
        Assert.Throws<IOException>(() => ProjectStore.ValidateOutputFolder(opened.OutputFolder!));
        var saved = await _projects.SetOutputFolderAsync(opened, output);
        Assert.Equal(Path.GetFullPath(output), saved.OutputFolder);
    }

    [Fact]
    public async Task RecentProjectsAreUniqueSortedAndRemovable()
    {
        var firstPath = Path.Combine(_root, "first.json");
        var secondPath = Path.Combine(_root, "second.json");
        var settings = new ApplicationSettings();
        ApplicationSettingsStore.RecordOpen(settings,
            new OpenProject(firstPath, CourseParser.Parse(ProjectJson("First")), ProjectJson("First"), null));
        await Task.Delay(2);
        ApplicationSettingsStore.RecordOpen(settings,
            new OpenProject(secondPath, CourseParser.Parse(ProjectJson("Second")), ProjectJson("Second"), null));
        ApplicationSettingsStore.RecordOpen(settings,
            new OpenProject(firstPath, CourseParser.Parse(ProjectJson("First renamed")), ProjectJson("First renamed"), null));

        Assert.Equal(new[] { firstPath, secondPath }, settings.RecentProjects.Select(p => p.FilePath));
        Assert.Equal("First renamed", settings.RecentProjects[0].Name);
        ApplicationSettingsStore.Remove(settings, firstPath);
        Assert.Single(settings.RecentProjects);
        Assert.Equal(secondPath, settings.RecentProjects[0].FilePath);
    }

    [Fact]
    public async Task ApplicationSettingsPersistRecentProjects()
    {
        var settingsPath = Path.Combine(_root, "app", "settings.json");
        var store = new ApplicationSettingsStore(settingsPath);
        var settings = new ApplicationSettings();
        var projectPath = Path.Combine(_root, "course.json");
        var json = ProjectJson("Saved project");
        ApplicationSettingsStore.RecordOpen(settings,
            new OpenProject(projectPath, CourseParser.Parse(json), json, null));

        await store.SaveAsync(settings);
        var reloaded = await store.LoadAsync();

        var recent = Assert.Single(reloaded.RecentProjects);
        Assert.Equal("Saved project", recent.Name);
        Assert.Equal(projectPath, recent.FilePath);
        Assert.True(File.Exists(settingsPath));
    }

    private static string ProjectJson(string title) => JsonSerializer.Serialize(new
    {
        schemaVersion = "1.0",
        course = new { title, identifier = "course", language = "en" },
        pages = new[] { new { id = "one", templateId = "text-page", content = new { body = "ok" } } }
    });
}

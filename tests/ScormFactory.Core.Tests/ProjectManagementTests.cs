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
    public async Task NewProjectsCreateAndReuseCustomerFoldersWithoutOverwriting()
    {
        var root = Path.Combine(_root, "Projects");
        Directory.CreateDirectory(root);
        var first = await _projects.CreateAsync(root, "Customer A", "Project 1");
        var second = await _projects.CreateAsync(root, "Customer A", "Project 2");
        Assert.Equal(Path.Combine(root, "Customer A", "Project 1.json"), first.FilePath);
        Assert.Equal("Project 2", second.Course.Title);
        Assert.Equal("INF-01", first.Course.Pages[0].TemplateId);
        ProjectStore.ValidateLocation(first.FilePath);
        var before = await File.ReadAllTextAsync(first.FilePath);
        await Assert.ThrowsAsync<IOException>(() => _projects.CreateAsync(root, "Customer A", "Project 1"));
        Assert.Equal(before, await File.ReadAllTextAsync(first.FilePath));
        var copy = await _projects.SaveCopyAsync(first, "Copy");
        Assert.Equal(first.Json, copy.Json);
        Assert.Equal(Path.Combine(root, "Customer A", "Copy.json"), copy.FilePath);
    }

    [Theory]
    [InlineData("../other", "project")]
    [InlineData("customer", "../project")]
    [InlineData("customer", "CON")]
    [InlineData("customer", "project.")]
    [InlineData("customer", " ")]
    public async Task NewProjectsRejectUnsafeNames(string customer, string name)
    {
        var root = Path.Combine(_root, "Projects");
        Directory.CreateDirectory(root);
        await Assert.ThrowsAsync<ArgumentException>(() => _projects.CreateAsync(root, customer, name));
        Assert.Empty(Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public async Task ProjectLocationsRequireProjectsCustomerAndRejectLinkedCustomers()
    {
        var root = Path.Combine(_root, "Projects");
        Directory.CreateDirectory(root);
        Assert.Throws<IOException>(() => ProjectStore.ValidateLocation(Path.Combine(_root, "course.json")));
        await Assert.ThrowsAsync<ArgumentException>(() => _projects.CreateAsync(_root, "Customer", "Course"));
        if (OperatingSystem.IsWindows()) return;
        var target = Path.Combine(_root, "outside");
        Directory.CreateDirectory(target);
        Directory.CreateSymbolicLink(Path.Combine(root, "linked"), target);
        await Assert.ThrowsAsync<IOException>(() => _projects.CreateAsync(root, "linked", "Course"));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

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
    public async Task PageUpdateAndSavePreserveUnknownAndUnrelatedProjectData()
    {
        var path = Path.Combine(_root, "page-edit.json");
        var original = """
            {
              "schemaVersion": "1.0",
              "metadata": { "owner": "author", "flag": true },
              "course": { "title": "Course", "identifier": "course", "language": "en" },
              "pages": [
                { "id": "one", "templateId": "text-page", "customPage": { "keep": 5 },
                  "content": { "body": "Before", "unknown": "keep" } },
                { "id": "two", "templateId": "text-page", "content": { "body": "Untouched" } }
              ]
            }
            """;
        await File.WriteAllTextAsync(path, original);
        var project = await _projects.OpenAsync(path);
        var fragment = _projects.GetPageJson(project, "one");
        Assert.Contains("\"customPage\"", fragment);

        var changedPage = """
            {"id":"one","templateId":"new-template","customPage":{"keep":5},
             "content":{"body":"After","unknown":"keep","added":"value"}}
            """;
        var edited = _projects.UpdatePage(project, "one", changedPage);

        Assert.Equal(original, await File.ReadAllTextAsync(path));
        Assert.Equal("Before", project.Course.Pages[0].Content["body"]);
        Assert.Equal("After", edited.Course.Pages[0].Content["body"]);
        Assert.Equal("Untouched", edited.Course.Pages[1].Content["body"]);

        var saved = await _projects.SaveAsync(edited);
        var reloaded = await _projects.OpenAsync(path);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var pages = document.RootElement.GetProperty("pages");
        Assert.Equal("After", reloaded.Course.Pages[0].Content["body"]);
        Assert.Equal("Untouched", reloaded.Course.Pages[1].Content["body"]);
        Assert.Equal("author", document.RootElement.GetProperty("metadata").GetProperty("owner").GetString());
        Assert.True(document.RootElement.GetProperty("metadata").GetProperty("flag").GetBoolean());
        Assert.Equal(5, pages[0].GetProperty("customPage").GetProperty("keep").GetInt32());
        Assert.Equal("keep", pages[0].GetProperty("content").GetProperty("unknown").GetString());
        Assert.Equal("value", pages[0].GetProperty("content").GetProperty("added").GetString());
        Assert.Equal(saved.Json, saved.OriginalJson);
    }

    [Fact]
    public async Task SettingsUpdatesSaveSupportedFieldsAndPreserveUnknownData()
    {
        var path = Path.Combine(_root, "settings-edit.json");
        var original = """
            {
              "schemaVersion": "1.0",
              "metadata": { "keep": true },
              "course": { "title": "Course", "identifier": "course", "language": "en", "customCourse": 17 },
              "pages": [
                { "id": "one", "templateId": "text-page", "customPage": "keep",
                  "content": { "title": "Before", "body": "Body", "custom": "keep" } },
                { "id": "two", "templateId": "text-page", "content": { "body": "Untouched" } }
              ]
            }
            """;
        await File.WriteAllTextAsync(path, original);
        var project = await _projects.OpenAsync(path);

        var pageEdited = _projects.UpdatePageSettings(project, "one", "new-template",
            new Dictionary<string, string> { ["title"] = "After" });
        var courseEdited = _projects.UpdateCourseSettings(pageEdited, "New title", "new-course", "nl-NL");
        await _projects.SaveAsync(courseEdited);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var root = document.RootElement;

        Assert.Equal("New title", root.GetProperty("course").GetProperty("title").GetString());
        Assert.Equal("new-course", root.GetProperty("course").GetProperty("identifier").GetString());
        Assert.Equal("nl-NL", root.GetProperty("course").GetProperty("language").GetString());
        Assert.Equal(17, root.GetProperty("course").GetProperty("customCourse").GetInt32());
        Assert.True(root.GetProperty("metadata").GetProperty("keep").GetBoolean());
        Assert.Equal("keep", root.GetProperty("pages")[0].GetProperty("customPage").GetString());
        Assert.Equal("new-template", root.GetProperty("pages")[0].GetProperty("templateId").GetString());
        Assert.Equal("After", root.GetProperty("pages")[0].GetProperty("content").GetProperty("title").GetString());
        Assert.Equal("Body", root.GetProperty("pages")[0].GetProperty("content").GetProperty("body").GetString());
        Assert.Equal("keep", root.GetProperty("pages")[0].GetProperty("content").GetProperty("custom").GetString());
        Assert.Equal("Untouched", root.GetProperty("pages")[1].GetProperty("content").GetProperty("body").GetString());
    }

    [Fact]
    public async Task SettingsUpdatesRejectInvalidValuesAndUnknownPageContentKeys()
    {
        var path = Path.Combine(_root, "invalid-settings-edit.json");
        var original = ProjectJson("Course");
        await File.WriteAllTextAsync(path, original);
        var project = await _projects.OpenAsync(path);

        Assert.Throws<CourseValidationException>(() =>
            _projects.UpdateCourseSettings(project, "Course", "course", "not a language"));
        Assert.Throws<ArgumentException>(() =>
            _projects.UpdatePageSettings(project, "one", "text-page",
                new Dictionary<string, string> { ["not-present"] = "value" }));
        Assert.Equal(original, project.Json);
        Assert.Equal(original, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task InvalidPageEditCannotReplaceModelOrWriteProject()
    {
        var path = Path.Combine(_root, "invalid-page-edit.json");
        var original = """
            {"schemaVersion":"1.0","course":{"title":"Course","identifier":"course","language":"en"},
             "pages":[{"id":"one","templateId":"text-page","content":{"body":"Before"}}]}
            """;
        await File.WriteAllTextAsync(path, original);
        var project = await _projects.OpenAsync(path);

        Assert.Throws<CourseValidationException>(() => _projects.UpdatePage(project, "one", "{ invalid"));
        Assert.Throws<CourseValidationException>(() => _projects.UpdatePage(project, "one", """
            {"id":"one","templateId":"text-page","content":{"body":42}}
            """));
        Assert.Throws<CourseValidationException>(() => _projects.UpdatePage(project, "one", """
            {"id":"renamed","templateId":"text-page","content":{"body":"changed"}}
            """));
        Assert.Equal("Before", project.Course.Pages[0].Content["body"]);
        Assert.Equal(original, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task InvalidProjectJsonCannotOverwriteValidFile()
    {
        var path = Path.Combine(_root, "invalid-save.json");
        var original = ProjectJson("Valid project");
        await File.WriteAllTextAsync(path, original);
        var project = await _projects.OpenAsync(path);
        var invalid = project with { Json = "{ invalid" };

        await Assert.ThrowsAsync<CourseValidationException>(() => _projects.SaveAsync(invalid));

        Assert.Equal(original, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task PageSaveDetectsExternalChangesAndRetainsDirtyModel()
    {
        var path = Path.Combine(_root, "external-page-edit.json");
        var original = """
            {"schemaVersion":"1.0","course":{"title":"Course","identifier":"course","language":"en"},
             "pages":[{"id":"one","templateId":"text-page","content":{"body":"Before"}}]}
            """;
        await File.WriteAllTextAsync(path, original);
        var project = await _projects.OpenAsync(path);
        var edited = _projects.UpdatePage(project, "one", """
            {"id":"one","templateId":"text-page","content":{"body":"In memory"}}
            """);
        await File.WriteAllTextAsync(path, original + Environment.NewLine);

        var error = await Assert.ThrowsAsync<IOException>(() => _projects.SaveAsync(edited));
        Assert.Contains("changed since it was opened", error.Message);
        Assert.Equal("In memory", edited.Course.Pages[0].Content["body"]);
        Assert.Equal(original + Environment.NewLine, await File.ReadAllTextAsync(path));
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
    public void UpdatingRecentProjectNamePreservesItsLastOpenedTimestamp()
    {
        var path = Path.Combine(_root, "course.json");
        var json = ProjectJson("Before");
        var opened = new RecentProject("Before", path, DateTimeOffset.UtcNow.AddDays(-1));
        var settings = new ApplicationSettings { RecentProjects = new List<RecentProject> { opened } };
        var renamed = new OpenProject(path, CourseParser.Parse(ProjectJson("After")), ProjectJson("After"), null);

        Assert.True(ApplicationSettingsStore.UpdateRecentProjectName(settings, renamed));
        var updated = Assert.Single(settings.RecentProjects);
        Assert.Equal("After", updated.Name);
        Assert.Equal(opened.LastOpened, updated.LastOpened);
        Assert.False(ApplicationSettingsStore.UpdateRecentProjectName(settings, renamed));
    }

    [Fact]
    public async Task ApplicationSettingsPersistRecentProjects()
    {
        var settingsPath = Path.Combine(_root, "app", "settings.json");
        var store = new ApplicationSettingsStore(settingsPath);
        var settings = new ApplicationSettings
        {
            Bookmarks = new Dictionary<string, string> { ["template"] = "bookmark" },
            TemplateLibraryFolder = Path.Combine(_root, "TemplateLibrary"),
            Workspace = new WorkspacePreferences
            {
                LayoutMode = "Preview",
                SidebarWidth = 320,
                ExplorerHeight = 360,
                EditorColumnWidth = 410
            }
        };
        var projectPath = Path.Combine(_root, "course.json");
        var json = ProjectJson("Saved project");
        ApplicationSettingsStore.RecordOpen(settings,
            new OpenProject(projectPath, CourseParser.Parse(json), json, null));

        await store.SaveAsync(settings);
        var reloaded = await store.LoadAsync();

        var recent = Assert.Single(reloaded.RecentProjects);
        Assert.Equal("Saved project", recent.Name);
        Assert.Equal(projectPath, recent.FilePath);
        Assert.Equal("bookmark", reloaded.Bookmarks["template"]);
        Assert.Equal(Path.Combine(_root, "TemplateLibrary"), reloaded.TemplateLibraryFolder);
        Assert.Equal("Preview", reloaded.Workspace.LayoutMode);
        Assert.Equal(320, reloaded.Workspace.SidebarWidth);
        Assert.Equal(360, reloaded.Workspace.ExplorerHeight);
        Assert.Equal(410, reloaded.Workspace.EditorColumnWidth);
        Assert.True(File.Exists(settingsPath));
    }

    [Fact]
    public async Task LegacySettingsWithoutWorkspacePreferencesUseDefaults()
    {
        var settingsPath = Path.Combine(_root, "legacy-settings.json");
        await File.WriteAllTextAsync(settingsPath, """{"RecentProjects":[],"Bookmarks":{}}""");

        var settings = await new ApplicationSettingsStore(settingsPath).LoadAsync();

        Assert.Equal("Split", settings.Workspace.LayoutMode);
        Assert.Equal(260, settings.Workspace.SidebarWidth);
        Assert.Equal(280, settings.Workspace.ExplorerHeight);
        Assert.Null(settings.Workspace.EditorColumnWidth);
        Assert.Null(settings.TemplateLibraryFolder);
    }

    [Fact]
    public async Task BlankTemplateLibraryFolderIsRejectedInApplicationSettings()
    {
        var settingsPath = Path.Combine(_root, "invalid-template-folder-settings.json");
        await File.WriteAllTextAsync(settingsPath,
            """{"RecentProjects":[],"Bookmarks":{},"TemplateLibraryFolder":"  "}""");

        await Assert.ThrowsAsync<JsonException>(() => new ApplicationSettingsStore(settingsPath).LoadAsync());
    }

    [Fact]
    public async Task InvalidWorkspacePreferencesAreRejected()
    {
        var settingsPath = Path.Combine(_root, "invalid-settings.json");
        await File.WriteAllTextAsync(settingsPath,
            """{"RecentProjects":[],"Bookmarks":{},"Workspace":{"LayoutMode":"Unknown","SidebarWidth":260,"ExplorerHeight":280}}""");

        await Assert.ThrowsAsync<JsonException>(() => new ApplicationSettingsStore(settingsPath).LoadAsync());
    }

    private static string ProjectJson(string title) => JsonSerializer.Serialize(new
    {
        schemaVersion = "1.0",
        course = new { title, identifier = "course", language = "en" },
        pages = new[] { new { id = "one", templateId = "text-page", content = new { body = "ok" } } }
    });
}

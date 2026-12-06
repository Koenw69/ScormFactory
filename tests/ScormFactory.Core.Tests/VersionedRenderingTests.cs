using System.IO.Compression;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Json.Schema;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class VersionedRenderingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scorm-render-" + Guid.NewGuid().ToString("N"));
    private readonly string _library;
    private readonly string _output;

    public VersionedRenderingTests()
    {
        _library = Path.Combine(_root, "library");
        _output = Path.Combine(_root, "output");
        Directory.CreateDirectory(_output);
        var source = Path.Combine(AppContext.BaseDirectory, "Samples", "TemplateLibrary");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(_library, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }

    }

    public void Dispose() => Directory.Delete(_root, true);

    private static string Project(string content, string templateId = "INF-01") => """
        {"schemaVersion":"1.1","course":{"title":"Course","identifier":"course","language":"en"},
         "pages":[{"id":"one","templateId":"TEMPLATE","templateVersion":"1.0.0","content":CONTENT}]}
        """.Replace("CONTENT", content, StringComparison.Ordinal)
          .Replace("TEMPLATE", templateId, StringComparison.Ordinal);

    private string Fixture(string file) => File.ReadAllText(Path.Combine(
        _library, "templates", "INF-01", "1.0.0", file));
    private string Fixture(string templateId, string file) => File.ReadAllText(Path.Combine(
        _library, "templates", templateId, "1.0.0", file));

    private static void CopyDirectory(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    [Fact]
    public async Task ComponentPreviewRendersUnsavedMarkupAndResourcesWithoutChangingLibrary()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var component = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "component" && package.Identity.Id == "accordion"));
        var draft = await new TemplatePackageDraftStore(Path.Combine(_root, "drafts"), "component")
            .CreateWorkingCopyAsync(component.Directory, component.Identity);
        var example = File.ReadAllText(Path.Combine(draft.Directory, "example.json"));
        var source = File.ReadAllText(Path.Combine(draft.Directory, "accordion.sbn"));
        var result = new ComponentAuthoringPreviewService().Render(snapshot, draft.Directory,
            draft.Identity, new Dictionary<string, string> { ["accordion.sbn"] = source + "\n<p>Unsaved component</p>" },
            example);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Contains("Unsaved component", result.Html);
        Assert.Contains(result.Assets.Keys, name => name.EndsWith(".js", StringComparison.Ordinal));
        Assert.Equal(source, File.ReadAllText(Path.Combine(component.Directory, "accordion.sbn")));
        Assert.Equal(source, File.ReadAllText(Path.Combine(draft.Directory, "accordion.sbn")));
    }

    [Fact]
    public async Task ComponentPreviewRejectsInvalidParameters()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var component = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "component" && package.Identity.Id == "accordion"));
        var result = new ComponentAuthoringPreviewService().Render(snapshot, component.Directory,
            component.Identity, new Dictionary<string, string>(), "{}");
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, error => error.Contains("schema", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ComponentPreviewInCompatibleTemplateUsesWorkingChanges()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var component = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "component" && package.Identity.Id == "accordion"));
        var source = File.ReadAllText(Path.Combine(component.Directory, "accordion.sbn"));
        var result = new ComponentAuthoringPreviewService().RenderInTemplate(snapshot, component.Directory,
            component.Identity, new Dictionary<string, string> { ["accordion.sbn"] = source + "\n<p>Working change</p>" },
            new TemplatePackageIdentity("template", "INT-01", "1.0.0"));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Contains("Working change", result.Html);
        Assert.Equal(source, File.ReadAllText(Path.Combine(component.Directory, "accordion.sbn")));

        var incompatible = new ComponentAuthoringPreviewService().RenderInTemplate(snapshot, component.Directory,
            component.Identity, new Dictionary<string, string>(),
            new TemplatePackageIdentity("template", "INF-01", "1.0.0"));
        Assert.False(incompatible.Success);
        Assert.Contains(incompatible.Diagnostics, message => message.Contains("does not depend on"));
    }

    [Fact]
    public async Task ComponentPreviewReportsMissingDependenciesWithoutChangingLibrary()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var component = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "component" && package.Identity.Id == "accordion"));
        var metadata = JsonNode.Parse(File.ReadAllText(Path.Combine(component.Directory, "metadata.json")))!.AsObject();
        metadata["dependencies"] = JsonNode.Parse("""[{"kind":"component","id":"missing","version":"1.0.0"}]""");
        var example = File.ReadAllText(Path.Combine(component.Directory, "example.json"));
        var result = new ComponentAuthoringPreviewService().Render(snapshot, component.Directory, component.Identity,
            new Dictionary<string, string> { ["metadata.json"] = metadata.ToJsonString() }, example);
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, message => message.Contains("component/missing/1.0.0"));
    }

    [Fact]
    public async Task ComponentPreviewReportsCircularDependencies()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var component = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "component" && package.Identity.Id == "accordion"));
        var metadata = JsonNode.Parse(File.ReadAllText(Path.Combine(component.Directory, "metadata.json")))!.AsObject();
        metadata["dependencies"] = JsonNode.Parse("""[{"kind":"component","id":"accordion","version":"1.0.0"}]""");
        var result = new ComponentAuthoringPreviewService().Render(snapshot, component.Directory, component.Identity,
            new Dictionary<string, string> { ["metadata.json"] = metadata.ToJsonString() },
            File.ReadAllText(Path.Combine(component.Directory, "example.json")));
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, message => message.Contains("Circular", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ComponentDependencyReportShowsPathsVersionsCyclesAndReferences()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var accordion = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "component" && package.Identity.Id == "accordion"));
        var changed = accordion with
        {
            Dependencies = ImmutableArray.Create(
                new TemplatePackageIdentity("component", "image", "9.0.0"),
                accordion.Identity)
        };
        var report = ComponentDependencyAnalysis.Analyze(snapshot, changed);
        Assert.Contains(report.Dependencies, line => line.Contains("image/9.0.0") && line.Contains("1.0.0"));
        Assert.Contains(report.Dependencies, line => line.Contains("circular", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.References, identity => identity.Id == "INT-01");
    }

    [Fact]
    public async Task ComponentImpactIncludesTransitiveReferences()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var accordion = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity is { Kind: "component", Id: "accordion" }));
        var steps = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity is { Kind: "component", Id: "steps" })) with
        {
            Dependencies = [accordion.Identity]
        };
        var template = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity is { Kind: "template", Id: "INF-01" })) with
        {
            Dependencies = [steps.Identity]
        };
        var packages = snapshot.Packages.Select(package =>
                package.Identity == steps.Identity ? steps :
                package.Identity == template.Identity ? template : package)
            .ToImmutableArray();
        var impacted = ComponentDependencyAnalysis.Analyze(snapshot with { Packages = packages }, accordion)
            .References;

        Assert.Contains(steps.Identity, impacted);
        Assert.Contains(template.Identity, impacted);
    }

    [Fact]
    public async Task ComponentDependencyReportShowsTransitiveDisabledDependency()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var accordion = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "component" && package.Identity.Id == "accordion"));
        var image = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "component" && package.Identity.Id == "image"));
        var steps = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "component" && package.Identity.Id == "steps"));
        var changed = accordion with { Dependencies = [image.Identity] };
        var updated = snapshot with
        {
            Packages = snapshot.Packages.Select(package =>
                package.Identity == image.Identity ? image with { Dependencies = [steps.Identity] } :
                package.Identity == steps.Identity ? steps with { Enabled = false } : package).ToImmutableArray()
        };
        var report = ComponentDependencyAnalysis.Analyze(updated, changed);
        Assert.Contains(report.Dependencies, line => line.Contains("image/1.0.0") &&
            line.Contains("steps/1.0.0") && line.Contains("disabled"));
    }

    [Fact]
    public void ReadyToCopyResourcesAndTestProjectsMatchTheirSources()
    {
        var resources = Path.Combine(AppContext.BaseDirectory, "Ready to Copy");
        var samples = Path.Combine(AppContext.BaseDirectory, "Samples");
        AssertDirectoriesEqual(Path.Combine(samples, "TemplateLibrary"),
            Path.Combine(resources, "SCORM Factory", "Templates", "TemplateLibrary"));
        AssertDirectoriesEqual(Path.Combine(samples, "Templates"),
            Path.Combine(resources, "SCORM Factory", "Templates"), "TemplateLibrary");
        AssertDirectoriesEqual(Path.Combine(resources, "SCORM Factory Test"),
            Path.Combine(resources, "SCORM Factory", "Projects", "development tests"));
    }

    private static void AssertDirectoriesEqual(string expected, string actual, string? excludedDirectory = null)
    {
        static string[] Paths(string root, string? excluded) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path))
            .Where(path => excluded is null || !path.StartsWith(excluded + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();
        var expectedPaths = Paths(expected, null);
        Assert.Equal(expectedPaths, Paths(actual, excludedDirectory));
        foreach (var path in expectedPaths)
            Assert.Equal(File.ReadAllBytes(Path.Combine(expected, path)), File.ReadAllBytes(Path.Combine(actual, path)));
    }

    [Theory]
    [InlineData("Text Only.json")]
    [InlineData("Text and Image.json")]
    [InlineData("Process Steps.json")]
    [InlineData("Legacy Two Page.json")]
    [InlineData("Accordion.json")]
    [InlineData("Single Choice.json")]
    public async Task ReadyToCopyProjectsRenderAndPackageWithSuppliedFactory(string name)
    {
        var resources = Path.Combine(AppContext.BaseDirectory, "Ready to Copy");
        var source = Path.Combine(resources, "SCORM Factory Test");
        var projects = Path.Combine(_root, "Projects", "development tests");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(projects, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        var path = Path.Combine(projects, name);
        ProjectStore.ValidateLocation(path);
        var project = await new ProjectStore().OpenAsync(path);
        var templates = Path.Combine(resources, "SCORM Factory", "Templates");
        var preview = await new CourseRenderService().RenderAsync(project.Json, templates, projectFolder: project.Folder);
        var result = await new CourseGenerator().GenerateAsync(project.Json, templates, _output, projectFolder: project.Folder);
        Assert.True(preview.Success, string.Join("; ", preview.Errors));
        Assert.True(result.Success, string.Join("; ", result.Errors));
        foreach (var page in preview.Pages)
            Assert.Equal(page.Html, await File.ReadAllTextAsync(Path.Combine(result.VersionFolder!, page.FileName)));
        foreach (var (asset, contents) in preview.Assets)
            Assert.Equal(contents, await File.ReadAllBytesAsync(Path.Combine(result.VersionFolder!, asset)));
        var zip = Path.Combine(_output, "test.zip");
        Scorm12Packager.CreatePackage(result.VersionFolder!, zip);
        using var archive = ZipFile.OpenRead(zip);
        using var manifestStream = archive.GetEntry("imsmanifest.xml")!.Open();
        var manifest = XDocument.Load(manifestStream);
        XNamespace imscp = "http://www.imsproject.org/xsd/imscp_rootv1p1p2";
        XNamespace adlcp = "http://www.adlnet.org/xsd/adlcp_rootv1p2";
        Assert.Equal("1.2", manifest.Root!.Element(imscp + "metadata")!.Element(imscp + "schemaversion")!.Value);
        var resource = manifest.Root.Element(imscp + "resources")!.Element(imscp + "resource")!;
        Assert.Equal("sco", resource.Attribute(adlcp + "scormtype")!.Value);
        Assert.Equal("index.html", resource.Attribute("href")!.Value);
        var listedFiles = resource.Elements(imscp + "file").Select(file => file.Attribute("href")!.Value).ToHashSet();
        foreach (var file in preview.Pages.Select(page => page.FileName).Concat(preview.Assets.Keys))
        {
            Assert.Contains(file, listedFiles);
            Assert.NotNull(archive.GetEntry(file));
        }
        if (name == "Text and Image.json")
            Assert.Contains(archive.Entries, entry => entry.Name.StartsWith("media-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NewlyCreatedProjectRendersWithReadyToCopyFactory()
    {
        var root = Path.Combine(_root, "Projects");
        Directory.CreateDirectory(root);
        var project = await new ProjectStore().CreateAsync(root, "Customer A", "New course");
        var templates = Path.Combine(AppContext.BaseDirectory, "Ready to Copy", "SCORM Factory", "Templates");
        var preview = await new CourseRenderService().RenderAsync(project.Json, templates, projectFolder: project.Folder);
        var result = await new CourseGenerator().GenerateAsync(project.Json, templates, _output, projectFolder: project.Folder);
        Assert.True(preview.Success, string.Join("; ", preview.Errors));
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(preview.Pages[0].Html, await File.ReadAllTextAsync(result.IndexPath!));
    }

    [Theory]
    [InlineData("sample-inf02-course.json")]
    [InlineData("sample-inf14-course.json")]
    public async Task CopiedLibraryFolderRendersAndExportsSampleProjects(string projectFile)
    {
        var configuredFolder = Path.Combine(_root, "configured");
        Directory.CreateDirectory(configuredFolder);
        Directory.Move(_library, Path.Combine(configuredFolder, "TemplateLibrary"));
        var samples = Path.Combine(AppContext.BaseDirectory, "Samples");
        var json = await File.ReadAllTextAsync(Path.Combine(samples, projectFile));

        var preview = await new CourseRenderService().RenderAsync(json, configuredFolder, projectFolder: samples);
        var generated = await new CourseGenerator().GenerateAsync(json, configuredFolder, _output, projectFolder: samples);

        Assert.True(preview.Success, string.Join("; ", preview.Errors));
        Assert.True(generated.Success, string.Join("; ", generated.Errors));
        Assert.Equal(preview.Pages[0].Html, await File.ReadAllTextAsync(generated.IndexPath!));
        if (projectFile == "sample-inf02-course.json")
            Assert.Contains(preview.Assets.Keys, name => name.StartsWith("media-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelectedLibraryRootDoesNotBreakLegacyTemplateProjects()
    {
        var legacyFolder = Path.Combine(_root, "legacy-templates");
        var legacySamples = Path.Combine(AppContext.BaseDirectory, "Samples", "Templates");
        foreach (var file in Directory.EnumerateFiles(legacySamples, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(legacyFolder, Path.GetRelativePath(legacySamples, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }

        var samples = Path.Combine(AppContext.BaseDirectory, "Samples");
        var versionedJson = await File.ReadAllTextAsync(Path.Combine(samples, "sample-inf01-course.json"));
        var legacyJson = await File.ReadAllTextAsync(Path.Combine(samples, "sample-course.json"));
        var renderer = new CourseRenderService();

        var versionedPreview = await renderer.RenderAsync(
            versionedJson, legacyFolder, templateLibraryFolder: _library);
        var versionedExport = await new CourseGenerator().GenerateAsync(
            versionedJson, legacyFolder, _output, templateLibraryFolder: _library);
        var legacyPreview = await renderer.RenderAsync(
            legacyJson, legacyFolder, templateLibraryFolder: _library);

        Assert.True(versionedPreview.Success, string.Join("; ", versionedPreview.Errors));
        Assert.True(versionedExport.Success, string.Join("; ", versionedExport.Errors));
        Assert.Equal(versionedPreview.Pages[0].Html, await File.ReadAllTextAsync(versionedExport.IndexPath!));
        Assert.True(legacyPreview.Success, string.Join("; ", legacyPreview.Errors));

        var unsafeOutput = Path.Combine(_library, "generated");
        Directory.CreateDirectory(unsafeOutput);
        var unsafeExport = await new CourseGenerator().GenerateAsync(
            versionedJson, legacyFolder, unsafeOutput, templateLibraryFolder: _library);
        Assert.False(unsafeExport.Success);
        Assert.Contains("must not be the template folder", unsafeExport.Errors[0]);
        Assert.Empty(Directory.GetFileSystemEntries(unsafeOutput));
    }

    [Theory]
    [InlineData("examples/standard.json")]
    [InlineData("examples/minimal.json")]
    [InlineData("examples/extensive.json")]
    public async Task ValidFixturesRenderThroughPreviewAndExport(string fixture)
    {
        var json = Project(Fixture(fixture));
        var preview = await new CourseRenderService().RenderAsync(json, _library);
        var generated = await new CourseGenerator().GenerateAsync(json, _library, _output);
        Assert.True(preview.Success, string.Join("; ", preview.Errors));
        Assert.True(generated.Success, string.Join("; ", generated.Errors));
        if (fixture == "examples/minimal.json")
            Assert.DoesNotContain("class=\"introduction\"", preview.Pages[0].Html);
        else
            Assert.Contains("class=\"introduction\"", preview.Pages[0].Html);
        Assert.Equal(preview.Pages[0].Html, await File.ReadAllTextAsync(generated.IndexPath!));
        foreach (var asset in preview.Assets)
            Assert.Equal(asset.Value, await File.ReadAllBytesAsync(Path.Combine(generated.VersionFolder!, asset.Key)));
        using var metadata = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(generated.VersionFolder!, "course-metadata.json")));
        Assert.Equal("1.0.0", metadata.RootElement.GetProperty("pages")[0].GetProperty("templateVersion").GetString());
        var library = metadata.RootElement.GetProperty("library");
        Assert.StartsWith("sha256:", library.GetProperty("snapshotFingerprint").GetString());
        Assert.StartsWith("sha256:", library.GetProperty("packages").GetProperty("runtime").GetProperty("fingerprint").GetString());
        var zip = Path.Combine(_output, "course.zip");
        Scorm12Packager.CreatePackage(generated.VersionFolder!, zip);
        using var archive = ZipFile.OpenRead(zip);
        Assert.NotNull(archive.GetEntry("imsmanifest.xml"));
        Assert.NotNull(archive.GetEntry("course.js"));
        Assert.NotNull(archive.GetEntry("theme.css"));
    }

    [Fact]
    public async Task TemplateAuthoringPreviewUsesUnsavedOverlayAndMatchesCourseRenderer()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var source = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "template" && package.Identity.Id == "INF-01"));
        var draftStore = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"));
        var draft = await draftStore.CreateWorkingCopyAsync(source.Directory, source.Identity);
        var workingContents = draft.Files.ToDictionary(
            path => path,
            path => File.ReadAllText(Path.Combine(draft.Directory, path)),
            StringComparer.Ordinal);
        var content = System.Text.Encoding.UTF8.GetString(
            source.FileContents[source.Files["examples.standard"][0]].AsSpan());
        var context = new TemplateAuthoringPreviewContext(
            "Course", "course", "en", "one", "Page 1 of 1", "0", "");
        var service = new TemplateAuthoringPreviewService();

        var preview = service.Render(snapshot, draft.Directory, draft.Identity, workingContents, content,
            _root, context);
        var course = await new CourseRenderService().RenderAsync(
            Project(content), null, projectFolder: _root, templateLibraryFolder: _library);

        Assert.True(preview.Success, string.Join("; ", preview.Diagnostics));
        Assert.True(course.Success, string.Join("; ", course.Errors));
        Assert.Equal(course.Pages[0].Html, preview.Html);

        var htmlPath = source.Files["html"][0];
        var originalDraftHtml = workingContents[htmlPath];
        var originalLibraryHtml = await File.ReadAllTextAsync(Path.Combine(source.Directory, htmlPath));
        workingContents[htmlPath] = originalDraftHtml.Replace(
            "{{ content.title }}", "Unsaved {{ content.title }}", StringComparison.Ordinal);

        var overlaid = service.Render(snapshot, draft.Directory, draft.Identity, workingContents, content,
            _root, context);

        Assert.True(overlaid.Success, string.Join("; ", overlaid.Diagnostics));
        Assert.Contains("Unsaved Welcome", overlaid.Html);
        Assert.Equal(originalDraftHtml, await File.ReadAllTextAsync(Path.Combine(draft.Directory, htmlPath)));
        Assert.Equal(originalLibraryHtml, await File.ReadAllTextAsync(Path.Combine(source.Directory, htmlPath)));

        var invalid = service.Render(snapshot, draft.Directory, draft.Identity, workingContents, "{", _root, context);
        Assert.False(invalid.Success);
        Assert.Null(invalid.Html);
        Assert.Contains(invalid.Diagnostics, diagnostic => diagnostic.Contains("Preview JSON is invalid", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TemplateAuthoringPreviewValidatesAllFixtures()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var source = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "template" && package.Identity.Id == "INF-01"));
        var draft = await new TemplatePackageDraftStore(Path.Combine(_root, "drafts"))
            .CreateWorkingCopyAsync(source.Directory, source.Identity);
        var workingContents = draft.Files.ToDictionary(
            path => path,
            path => File.ReadAllText(Path.Combine(draft.Directory, path)),
            StringComparer.Ordinal);

        var diagnostics = new TemplateAuthoringPreviewService().ValidateFixtures(
            snapshot, draft.Directory, draft.Identity, workingContents);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task TemplateAuthoringPreviewResolvesMediaFromThePackageWithoutAProject()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var source = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity.Kind == "template" && package.Identity.Id == "INF-02"));
        var draft = await new TemplatePackageDraftStore(Path.Combine(_root, "drafts"))
            .CreateWorkingCopyAsync(source.Directory, source.Identity);
        var workingContents = draft.Files.ToDictionary(
            path => path,
            path => File.ReadAllText(Path.Combine(draft.Directory, path)),
            StringComparer.Ordinal);
        var contentPath = source.Files["examples.standard"][0];
        var content = System.Text.Encoding.UTF8.GetString(source.FileContents[contentPath].AsSpan());

        var preview = new TemplateAuthoringPreviewService().Render(
            snapshot, draft.Directory, draft.Identity, workingContents, content, draft.Directory);

        Assert.True(preview.Success, string.Join("; ", preview.Diagnostics));
        Assert.Contains(preview.Assets.Keys, name => name.StartsWith("media-", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(source.Directory, "media", "workspace.png")));
    }

    [Theory]
    [InlineData("INF-02", "examples/standard.json")]
    [InlineData("INF-02", "examples/minimal.json")]
    [InlineData("INF-02", "examples/extensive.json")]
    [InlineData("INF-14", "examples/standard.json")]
    [InlineData("INF-14", "examples/minimal.json")]
    [InlineData("INF-14", "examples/extensive.json")]
    [InlineData("INT-01", "examples/standard.json")]
    [InlineData("INT-01", "examples/minimal.json")]
    [InlineData("INT-01", "examples/extensive.json")]
    [InlineData("QUIZ-01", "examples/standard.json")]
    [InlineData("QUIZ-01", "examples/minimal.json")]
    [InlineData("QUIZ-01", "examples/extensive.json")]
    public async Task VersionedTemplatesRenderExamplesWithReusableComponents(string templateId, string fixture)
    {
        var sourceFolder = Path.Combine(_library, "templates", templateId, "1.0.0");
        var result = await new CourseRenderService().RenderAsync(
            Project(Fixture(templateId, fixture), templateId), _library, projectFolder: sourceFolder);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains("<h1>", result.Pages[0].Html);
        Assert.Contains(templateId switch
        {
            "INT-01" => "accordion.css",
            "QUIZ-01" => "quiz.css",
            _ => "shared.css"
        }, result.Pages[0].Html);
        Assert.True(result.LibraryVersion!.Packages.ContainsKey($"template/{templateId}/1.0.0"));
        if (templateId == "INF-02")
        {
            Assert.Contains("<figure", result.Pages[0].Html);
            Assert.Contains("media-", result.Pages[0].Html);
            Assert.Contains(result.Assets.Keys, name => name.StartsWith("media-", StringComparison.Ordinal));
            Assert.True(result.LibraryVersion.Packages.ContainsKey("component/image/1.0.0"));
        }
        else if (templateId == "INF-14")
        {
            Assert.Contains("<ol class=\"process-steps\">", result.Pages[0].Html);
            Assert.Contains("<li>", result.Pages[0].Html);
            Assert.True(result.LibraryVersion.Packages.ContainsKey("component/steps/1.0.0"));
        }
        else if (templateId == "INT-01")
        {
            Assert.Contains("accordion.js", result.Assets.Keys);
            Assert.True(result.LibraryVersion.Packages.ContainsKey("component/accordion/1.0.0"));
        }
        else Assert.Contains("single-choice-quiz", result.Pages[0].Html);
    }

    [Fact]
    public async Task ComponentEditsAreReloadedWithoutRecompilingTheApplication()
    {
        var renderer = new CourseRenderService();
        var json = Project(Fixture("INF-14", "examples/minimal.json"), "INF-14");
        var library = Path.Combine(_library, "templates", "INF-14", "1.0.0");
        var first = await renderer.RenderAsync(json, _library, projectFolder: library);
        Assert.True(first.Success, string.Join("; ", first.Errors));
        File.AppendAllText(Path.Combine(_library, "components/steps/1.0.0/steps.sbn"), "\n<p>Component updated</p>");
        var second = await renderer.RenderAsync(json, _library, projectFolder: library);
        Assert.True(second.Success, string.Join("; ", second.Errors));
        Assert.DoesNotContain("Component updated", first.Pages[0].Html);
        Assert.Contains("Component updated", second.Pages[0].Html);
    }

    [Fact]
    public async Task ComponentsCanRenderExactTransitiveDependencies()
    {
        var imageMetadataPath = Path.Combine(_library, "components/image/1.0.0/metadata.json");
        var metadata = JsonNode.Parse(await File.ReadAllTextAsync(imageMetadataPath))!.AsObject();
        metadata["dependencies"] = new JsonArray
        {
            new JsonObject { ["kind"] = "component", ["id"] = "steps", ["version"] = "1.0.0" }
        };
        await File.WriteAllTextAsync(imageMetadataPath, metadata.ToJsonString());

        var imageSchemaPath = Path.Combine(_library, "components/image/1.0.0/schema.json");
        var imageSchema = JsonNode.Parse(await File.ReadAllTextAsync(imageSchemaPath))!.AsObject();
        imageSchema["properties"]!["steps"] = JsonNode.Parse("""
            {"type":"array","minItems":1,"items":{"type":"object","required":["title","body"],
             "properties":{"title":{"type":"string","minLength":1,"pattern":"\\S"},
             "body":{"type":"string","minLength":1,"pattern":"\\S"}},"additionalProperties":false}}
            """);
        await File.WriteAllTextAsync(imageSchemaPath, imageSchema.ToJsonString());

        var pageSchemaPath = Path.Combine(_library, "templates/INF-02/1.0.0/schema.json");
        var pageSchema = JsonNode.Parse(await File.ReadAllTextAsync(pageSchemaPath))!.AsObject();
        pageSchema["properties"]!["image"]!["properties"]!["steps"] = imageSchema["properties"]!["steps"]!.DeepClone();
        await File.WriteAllTextAsync(pageSchemaPath, pageSchema.ToJsonString());

        var examplePath = Path.Combine(_library, "components/image/1.0.0/example.json");
        var example = JsonNode.Parse(await File.ReadAllTextAsync(examplePath))!.AsObject();
        example["steps"] = new JsonArray(new JsonObject { ["title"] = "Nested", ["body"] = "Rendered by a child." });
        await File.WriteAllTextAsync(examplePath, example.ToJsonString());
        var templateFixture = JsonNode.Parse(Fixture("INF-02", "examples/standard.json"))!.AsObject();
        templateFixture["image"]!["steps"] = new JsonArray(new JsonObject
        {
            ["title"] = "Nested step",
            ["body"] = "Rendered through a transitive component."
        });
        var componentTemplatePath = Path.Combine(_library, "components/image/1.0.0/figure.sbn");
        await File.AppendAllTextAsync(componentTemplatePath,
            "\n{{ component.render \"steps@1.0.0\" \"steps\" }}");

        var result = await new CourseRenderService().RenderAsync(
            Project(templateFixture.ToJsonString(), "INF-02"), _library,
            projectFolder: Path.Combine(_library, "templates", "INF-02", "1.0.0"));
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains("Rendered through a transitive component", result.Pages[0].Html);
        Assert.Contains(result.Assets.Keys, name => name == "steps.css");
        Assert.True(result.LibraryVersion!.Packages.ContainsKey("component/steps/1.0.0"));
    }

    [Fact]
    public async Task UndeclaredPackageFixtureFilesAreIncludedInLibraryFingerprints()
    {
        using var library = new TemplateLibrary(_library);
        var initial = await library.GetSnapshotAsync();
        var media = Path.Combine(_library, "templates/INF-02/1.0.0/media/example.png");
        await File.AppendAllTextAsync(media, "changed");
        var changed = await library.GetSnapshotAsync();
        Assert.NotEqual(initial.Fingerprint, changed.Fingerprint);
    }

    [Theory]
    [InlineData("INF-02")]
    [InlineData("INF-14")]
    [InlineData("INT-01")]
    [InlineData("QUIZ-01")]
    public async Task PhaseThreeTemplatesRejectInvalidExamples(string templateId)
    {
        var result = await new CourseRenderService().RenderAsync(
            Project(Fixture(templateId, "tests/invalid.json"), templateId), _library,
            projectFolder: Path.Combine(_library, "templates", templateId, "1.0.0"));
        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("schema", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AccordionInstancesHaveDistinctControlsAndSafeInitiallyVisibleContent()
    {
        var page = Path.Combine(_library, "templates", "INT-01", "1.0.0", "page.sbn");
        await File.AppendAllTextAsync(page, "\n{{ component.render \"accordion@1.0.0\" \"sections\" }}");
        var json = Project("""
            {"title":"Info","sections":[{"title":"<Overview>","body":"<script>alert(1)</script>"},{"title":"Details","body":"More"}]}
            """, "INT-01");
        var rendered = await new CourseRenderService().RenderAsync(json, _library);
        Assert.True(rendered.Success, string.Join("; ", rendered.Errors));
        var document = new HtmlParser().ParseDocument(rendered.Pages[0].Html);
        var buttons = document.QuerySelectorAll(".accordion-trigger");
        Assert.Equal(4, buttons.Length);
        var ids = buttons.Select(button => button.GetAttribute("aria-controls")).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        foreach (var button in buttons)
        {
            var panel = document.GetElementById(button.GetAttribute("aria-controls")!);
            Assert.NotNull(panel);
            Assert.False(panel.HasAttribute("hidden"));
            Assert.Equal("true", button.GetAttribute("aria-expanded"));
        }
        Assert.Equal("<Overview>", buttons[0].TextContent);
        Assert.DoesNotContain("<script>alert(1)</script>", rendered.Pages[0].Html);
    }

    [Fact]
    public async Task QuizSampleRendersAllPagesAndPackagesSharedRuntimeResources()
    {
        var sample = Path.Combine(AppContext.BaseDirectory, "Samples", "sample-quiz01-course.json");
        var json = await File.ReadAllTextAsync(sample);
        var preview = await new CourseRenderService().RenderAsync(json, _library, projectFolder: Path.GetDirectoryName(sample));
        var generated = await new CourseGenerator().GenerateAsync(json, _library, _output, projectFolder: Path.GetDirectoryName(sample));
        Assert.True(preview.Success, string.Join("; ", preview.Errors));
        Assert.True(generated.Success, string.Join("; ", generated.Errors));
        Assert.Equal(2, preview.Pages.Count);
        Assert.All(preview.Pages, page =>
        {
            Assert.Contains("data-total=\"2\"", page.Html);
            Assert.Contains("data-pages=\"colors,process\"", page.Html);
            Assert.Contains("single-choice-quiz", page.Html);
        });
        Assert.Equal(preview.Pages[0].Html, await File.ReadAllTextAsync(generated.IndexPath!));
        Assert.Equal(preview.Pages[1].Html, await File.ReadAllTextAsync(Path.Combine(generated.VersionFolder!, "process.html")));
        Assert.Contains("quiz.css", preview.Assets.Keys);
        Assert.Contains("course.js", preview.Assets.Keys);
        var zip = Path.Combine(_output, "quiz.zip");
        Scorm12Packager.CreatePackage(generated.VersionFolder!, zip);
        using var archive = ZipFile.OpenRead(zip);
        Assert.NotNull(archive.GetEntry("imsmanifest.xml"));
        Assert.NotNull(archive.GetEntry("course.js"));
        Assert.NotNull(archive.GetEntry("quiz.css"));
    }

    [Fact]
    public async Task QuizRejectsDuplicateChoiceIdsWithPageAndJsonPath()
    {
        var json = Project("""
            {"title":"Check","question":"Choose one.","choices":[{"id":"same","text":"A","correct":true},{"id":"same","text":"B","correct":false}],"feedback":{"correct":"Yes","incorrect":"No"}}
            """, "QUIZ-01");
        var result = await new CourseRenderService().RenderAsync(json, _library);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("Page 'one'") && error.Contains("content.choices[1].id"));
    }

    [Fact]
    public async Task PhaseThreeComponentsDeduplicateIdenticalAssetsAndArePackaged()
    {
        var root = JsonNode.Parse("""{"schemaVersion":"1.1","course":{"title":"Both","identifier":"both","language":"en"},"pages":[]}""")!.AsObject();
        root["pages"]!.AsArray().Add(JsonNode.Parse(Project(Fixture("INF-02", "examples/standard.json"), "INF-02"))!["pages"]![0]!.DeepClone());
        var stepsPage = JsonNode.Parse(Project(Fixture("INF-14", "examples/standard.json"), "INF-14"))!["pages"]![0]!.DeepClone();
        stepsPage!["id"] = "steps";
        root["pages"]!.AsArray().Add(stepsPage);
        var result = await new CourseRenderService().RenderAsync(root.ToJsonString(), _library,
            projectFolder: Path.Combine(_library, "templates", "INF-02", "1.0.0"));
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Single(result.Assets.Keys, name => name == "shared.css");
        var generated = await new CourseGenerator().GenerateAsync(root.ToJsonString(), _library, _output,
            projectFolder: Path.Combine(_library, "templates", "INF-02", "1.0.0"));
        Assert.True(generated.Success, string.Join("; ", generated.Errors));
        var zip = Path.Combine(_output, "phase3.zip");
        Scorm12Packager.CreatePackage(generated.VersionFolder!, zip);
        using var archive = ZipFile.OpenRead(zip);
        Assert.NotNull(archive.GetEntry("shared.css"));
        Assert.Contains(archive.Entries, entry => entry.FullName.StartsWith("media-", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("/tmp/outside.png")]
    [InlineData("media/missing.png")]
    [InlineData("media/unsafe.svg")]
    [InlineData("media/wrong-type.png")]
    public async Task MediaReferencesMustBeLocalSafeAndMatchSupportedRasterFormats(string source)
    {
        Directory.CreateDirectory(Path.Combine(_root, "media"));
        await File.WriteAllTextAsync(Path.Combine(_root, "media/wrong-type.png"), "not a PNG");
        var content = JsonNode.Parse(Fixture("INF-02", "examples/minimal.json"))!.AsObject();
        content["image"]!["src"] = source;
        var result = await new CourseRenderService().RenderAsync(
            Project(content.ToJsonString(), "INF-02"), _library, projectFolder: _root);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("media", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ComponentSchemaIsAppliedInAdditionToPageSchema()
    {
        var path = Path.Combine(_library, "components/image/1.0.0/schema.json");
        var schema = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        schema["required"]!.AsArray().Add("caption");
        await File.WriteAllTextAsync(path, schema.ToJsonString());
        var result = await new CourseRenderService().RenderAsync(
            Project(Fixture("INF-02", "examples/standard.json"), "INF-02"), _library,
            projectFolder: Path.Combine(_library, "templates", "INF-02", "1.0.0"));
        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("Component") && error.Contains("caption"));
    }

    [Fact]
    public async Task ConflictingComponentResourceNamesFailInsteadOfOverwriting()
    {
        await File.AppendAllTextAsync(Path.Combine(_library, "components/steps/1.0.0/shared.css"), ".different { color: red; }");
        var root = JsonNode.Parse("""{"schemaVersion":"1.1","course":{"title":"Both","identifier":"both","language":"en"},"pages":[]}""")!.AsObject();
        root["pages"]!.AsArray().Add(JsonNode.Parse(Project(Fixture("INF-02", "examples/standard.json"), "INF-02"))!["pages"]![0]!.DeepClone());
        var stepsPage = JsonNode.Parse(Project(Fixture("INF-14", "examples/standard.json"), "INF-14"))!["pages"]![0]!.DeepClone();
        stepsPage!["id"] = "steps";
        root["pages"]!.AsArray().Add(stepsPage);
        var result = await new CourseRenderService().RenderAsync(root.ToJsonString(), _library,
            projectFolder: Path.Combine(_library, "templates", "INF-02", "1.0.0"));
        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("shared.css") && error.Contains("conflicting"));
    }

    [Fact]
    public async Task DisabledComponentDependencyFailsWithItsResolutionPath()
    {
        var path = Path.Combine(_library, "components/image/1.0.0/metadata.json");
        var metadata = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        metadata["enabled"] = false;
        await File.WriteAllTextAsync(path, metadata.ToJsonString());
        var result = await new CourseRenderService().RenderAsync(
            Project(Fixture("INF-02", "examples/standard.json"), "INF-02"), _library,
            projectFolder: Path.Combine(_library, "templates", "INF-02", "1.0.0"));
        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("INF-02") && error.Contains("image"));
    }

    [Fact]
    public async Task InvalidContentAndUnsafeMarkupAreRejectedBeforeWriting()
    {
        var invalid = await new CourseGenerator().GenerateAsync(Project(Fixture("tests/invalid.json")), _library, _output);
        Assert.False(invalid.Success);
        Assert.Contains(invalid.Errors, error => error.Contains("schema"));
        Assert.Empty(Directory.GetDirectories(_output));
        var layout = Path.Combine(_library, "layouts/basic/1.0.0/layout.sbn");
        File.AppendAllText(layout, "<script>alert(1)</script>");
        var unsafeOutput = await new CourseRenderService().RenderAsync(
            Project(Fixture("examples/minimal.json")), _library);
        Assert.False(unsafeOutput.Success);
        Assert.Contains(unsafeOutput.Errors, error => error.Contains("Inline scripts"));
    }

    [Fact]
    public async Task InputIsEncodedAndTemplateChangesApplyWithoutRecompilation()
    {
        var json = Project("""{"title":"<img src=x onerror=alert(1)>","body":"A & B {{ system.language }}"}""");
        var renderer = new CourseRenderService();
        var first = await renderer.RenderAsync(json, _library);
        Assert.True(first.Success, string.Join("; ", first.Errors));
        Assert.Contains("&lt;img", first.Pages[0].Html);
        Assert.Contains("A &amp; B {{ system.language }}", first.Pages[0].Html);
        var path = Path.Combine(_library, "templates/INF-01/1.0.0/page.sbn");
        File.AppendAllText(path, "\n<p>Changed externally</p>");
        var second = await renderer.RenderAsync(json, _library);
        Assert.True(second.Success, string.Join("; ", second.Errors));
        Assert.Contains("Changed externally", second.Pages[0].Html);
        Assert.DoesNotContain("Changed externally", first.Pages[0].Html);
    }

    [Fact]
    public async Task LayoutAndThemeChangesAreAppliedAndDeclaredAssetsAreReferenced()
    {
        var renderer = new CourseRenderService();
        var json = Project(Fixture("examples/minimal.json"));
        var first = await renderer.RenderAsync(json, _library);
        Assert.True(first.Success, string.Join("; ", first.Errors));
        File.AppendAllText(Path.Combine(_library, "themes/default/1.0.0/theme.css"), "\nbody { letter-spacing: 1px; }");
        File.AppendAllText(Path.Combine(_library, "layouts/basic/1.0.0/layout.sbn"), "\n<!-- layout changed -->");
        var second = await renderer.RenderAsync(json, _library);
        Assert.True(second.Success, string.Join("; ", second.Errors));
        Assert.Contains("layout changed", second.Pages[0].Html);
        Assert.NotEqual(first.Assets["theme.css"], second.Assets["theme.css"]);
        Assert.Contains("href=\"theme.css\"", second.Pages[0].Html);
        Assert.Contains("src=\"course.js\"", second.Pages[0].Html);
    }

    [Fact]
    public async Task AvenirReplyThemeCanBeSelectedWithoutChangingTheDefault()
    {
        var renderer = new CourseRenderService();
        var json = Project(Fixture("examples/minimal.json"));
        var defaultResult = await renderer.RenderAsync(json, _library);
        Assert.True(defaultResult.Success, string.Join("; ", defaultResult.Errors));
        var defaultCss = defaultResult.Assets["theme.css"];

        var themeSource = Path.Combine(AppContext.BaseDirectory, "Samples", "ThemePackages", "avenir-reply", "0.1.0");
        var themeDirectory = Path.Combine(_library, "themes", "avenir-reply", "0.1.0");
        Directory.CreateDirectory(themeDirectory);
        foreach (var file in Directory.EnumerateFiles(themeSource))
            File.Copy(file, Path.Combine(themeDirectory, Path.GetFileName(file)));

        var themeMetadataPath = Path.Combine(themeDirectory, "metadata.json");
        var themeMetadata = JsonNode.Parse(await File.ReadAllTextAsync(themeMetadataPath))!.AsObject();
        Assert.False(themeMetadata["enabled"]!.GetValue<bool>());
        themeMetadata["enabled"] = true;
        await File.WriteAllTextAsync(themeMetadataPath, themeMetadata.ToJsonString());

        var libraryConfigPath = Path.Combine(_library, "library.json");
        var libraryConfig = JsonNode.Parse(await File.ReadAllTextAsync(libraryConfigPath))!.AsObject();
        libraryConfig["theme"]!["id"] = "avenir-reply";
        libraryConfig["theme"]!["version"] = "0.1.0";
        await File.WriteAllTextAsync(libraryConfigPath, libraryConfig.ToJsonString());

        var avenirResult = await renderer.RenderAsync(json, _library);
        Assert.True(avenirResult.Success, string.Join("; ", avenirResult.Errors));
        Assert.NotEqual(defaultCss, avenirResult.Assets["theme.css"]);
        Assert.Contains("--ar-color-petrol: #004857;", System.Text.Encoding.UTF8.GetString(avenirResult.Assets["theme.css"]));
        Assert.Contains("href=\"theme.css\"", avenirResult.Pages[0].Html);

        libraryConfig["theme"]!["id"] = "default";
        libraryConfig["theme"]!["version"] = "1.0.0";
        await File.WriteAllTextAsync(libraryConfigPath, libraryConfig.ToJsonString());
        var restoredDefault = await renderer.RenderAsync(json, _library);
        Assert.True(restoredDefault.Success, string.Join("; ", restoredDefault.Errors));
        Assert.Equal(defaultCss, restoredDefault.Assets["theme.css"]);
    }

    [Fact]
    public async Task StagedVisualComponentsInheritAvenirTokensAndKeepTheirExistingVersions()
    {
        var themeSource = Path.Combine(AppContext.BaseDirectory, "Samples", "ThemePackages", "avenir-reply", "0.2.0");
        var themeDirectory = Path.Combine(_library, "themes", "avenir-reply", "0.2.0");
        CopyDirectory(themeSource, themeDirectory);
        var themeMetadataPath = Path.Combine(themeDirectory, "metadata.json");
        var themeMetadata = JsonNode.Parse(await File.ReadAllTextAsync(themeMetadataPath))!.AsObject();
        themeMetadata["enabled"] = true;
        await File.WriteAllTextAsync(themeMetadataPath, themeMetadata.ToJsonString());

        var libraryConfigPath = Path.Combine(_library, "library.json");
        var libraryConfig = JsonNode.Parse(await File.ReadAllTextAsync(libraryConfigPath))!.AsObject();
        libraryConfig["theme"]!["id"] = "avenir-reply";
        libraryConfig["theme"]!["version"] = "0.2.0";
        await File.WriteAllTextAsync(libraryConfigPath, libraryConfig.ToJsonString());

        foreach (var componentId in new[] { "image", "steps", "accordion" })
        {
            var componentSource = Path.Combine(AppContext.BaseDirectory, "Samples", "ComponentPackages", componentId, "1.1.0");
            var componentDirectory = Path.Combine(_library, "components", componentId, "1.1.0");
            CopyDirectory(componentSource, componentDirectory);
            var metadataPath = Path.Combine(componentDirectory, "metadata.json");
            var metadata = JsonNode.Parse(await File.ReadAllTextAsync(metadataPath))!.AsObject();
            metadata["enabled"] = true;
            await File.WriteAllTextAsync(metadataPath, metadata.ToJsonString());
        }

        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        Assert.True(snapshot.ScanSucceeded, string.Join("; ", snapshot.Errors));
        var themePackage = Assert.Single(snapshot.Packages.Where(package =>
            package.Identity is { Kind: "theme", Id: "avenir-reply", Version: "0.2.0" }));
        var themeCss = System.Text.Encoding.UTF8.GetString(
            themePackage.FileContents[themePackage.Files["css"][0]].AsSpan());
        Assert.DoesNotContain("overflow: clip", themeCss);
        Assert.Contains(snapshot.Packages, package =>
            package.Identity is { Kind: "component", Id: "image", Version: "1.0.0" });

        var expectedTokens = new Dictionary<string, (string CssFile, string Token)>
        {
            ["image"] = ("image.css", "--sf-image-text-columns"),
            ["steps"] = ("steps.css", "--sf-step-indent"),
            ["accordion"] = ("accordion.css", "--sf-color-border")
        };
        var previewService = new ComponentAuthoringPreviewService();
        foreach (var (componentId, expected) in expectedTokens)
        {
            var component = Assert.Single(snapshot.Packages.Where(package =>
                package.Identity is { Kind: "component", Version: "1.1.0" } &&
                package.Identity.Id == componentId));
            var existingVersion = Assert.Single(snapshot.Packages.Where(package =>
                package.Identity is { Kind: "component", Version: "1.0.0" } &&
                package.Identity.Id == componentId));
            foreach (var fileRole in new[] { "html", "schema", "example" })
            {
                var existingFile = Path.Combine(existingVersion.Directory, existingVersion.Files[fileRole][0]);
                var newFile = Path.Combine(component.Directory, component.Files[fileRole][0]);
                Assert.Equal(await File.ReadAllTextAsync(existingFile), await File.ReadAllTextAsync(newFile));
            }
            if (existingVersion.Files.TryGetValue("js", out var existingScripts))
            {
                var newScripts = component.Files["js"];
                Assert.Equal(existingScripts.Length, newScripts.Length);
                for (var index = 0; index < existingScripts.Length; index++)
                    Assert.Equal(
                        await File.ReadAllTextAsync(Path.Combine(existingVersion.Directory, existingScripts[index])),
                        await File.ReadAllTextAsync(Path.Combine(component.Directory, newScripts[index])));
            }
            var example = await File.ReadAllTextAsync(Path.Combine(component.Directory, "example.json"));
            var result = previewService.Render(snapshot, component.Directory, component.Identity,
                new Dictionary<string, string>(), example);

            Assert.True(result.Success, string.Join("; ", result.Diagnostics));
            Assert.Contains("theme.css", result.Assets.Keys);
            Assert.Contains(expected.CssFile, result.Assets.Keys);
            Assert.Contains(expected.Token,
                System.Text.Encoding.UTF8.GetString(result.Assets[expected.CssFile]));
            Assert.Contains("--sf-color-muted: var(--ar-color-muted);",
                System.Text.Encoding.UTF8.GetString(result.Assets["theme.css"]));
        }
    }

    [Fact]
    public async Task LegacyAndVersionedPagesCanShareOneCourse()
    {
        var legacySource = Path.Combine(AppContext.BaseDirectory, "Samples", "Templates");
        foreach (var file in Directory.EnumerateFiles(legacySource, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(_library, Path.GetRelativePath(legacySource, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        var root = JsonNode.Parse(Project(Fixture("examples/minimal.json")))!.AsObject();
        root["pages"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "legacy",
            ["templateId"] = "text-page",
            ["content"] = new JsonObject { ["title"] = "Legacy", ["introduction"] = "Intro", ["body"] = "Text" }
        });
        var result = await new CourseRenderService().RenderAsync(root.ToJsonString(), _library);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Equal(2, result.Pages.Count);
        Assert.Contains("href=\"legacy.html\"", result.Pages[0].Html);
        Assert.Contains("href=\"index.html\"", result.Pages[1].Html);
        Assert.Contains("theme.css", result.Assets.Keys);
        Assert.Contains("styles.css", result.Assets.Keys);
    }

    [Fact]
    public async Task MixedCourseCountsOnlyVersionedQuizPagesAndProvidesMetadataToLegacyFinish()
    {
        var legacySource = Path.Combine(AppContext.BaseDirectory, "Samples", "Templates");
        foreach (var file in Directory.EnumerateFiles(legacySource, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(_library, Path.GetRelativePath(legacySource, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        File.Copy(Path.Combine(_library, "text-page.html"), Path.Combine(_library, "QUIZ-01.html"));
        var root = JsonNode.Parse(Project(Fixture("QUIZ-01", "examples/minimal.json"), "QUIZ-01"))!.AsObject();
        root["pages"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "legacy",
            ["templateId"] = "QUIZ-01",
            ["content"] = new JsonObject { ["title"] = "Legacy", ["introduction"] = "Intro", ["body"] = "Text" }
        });

        var result = await new CourseRenderService().RenderAsync(root.ToJsonString(), _library);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains("data-total=\"1\"", result.Pages[0].Html);
        Assert.Contains("data-pages=\"one\"", result.Pages[0].Html);
        var legacy = new HtmlParser().ParseDocument(result.Pages[1].Html)
            .QuerySelector("[data-scorm-course]");
        Assert.NotNull(legacy);
        Assert.Equal("course", legacy.GetAttribute("data-course"));
        Assert.Equal("1", legacy.GetAttribute("data-total"));
        Assert.Equal("one", legacy.GetAttribute("data-pages"));
    }

    [Fact]
    public async Task MissingVariablesAndMissingOutputResourcesAreErrors()
    {
        var path = Path.Combine(_library, "templates/INF-01/1.0.0/page.sbn");
        File.AppendAllText(path, "\n{{ content.unknown }}");
        var missing = await new CourseRenderService().RenderAsync(Project(Fixture("examples/minimal.json")), _library);
        Assert.False(missing.Success);
        File.WriteAllText(path, "<h1>{{ content.title }}</h1><img src=\"missing.png\">");
        var resource = await new CourseRenderService().RenderAsync(Project(Fixture("examples/minimal.json")), _library);
        Assert.False(resource.Success);
        Assert.Contains(resource.Errors, error => error.Contains("missing.png"));
    }

    [Fact]
    public async Task LayoutMustLoadTheRequiredRuntimeAndStylesheet()
    {
        var path = Path.Combine(_library, "layouts/basic/1.0.0/layout.sbn");
        var layout = File.ReadAllText(path);
        File.WriteAllText(path, layout.Replace("{{ scripts }}", "<a href=\"course.js\">Runtime</a>"));
        var result = await new CourseRenderService().RenderAsync(Project(Fixture("examples/minimal.json")), _library);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("course.js") && error.Contains("not loaded"));
    }

    [Fact]
    public async Task MalformedHtmlAndWrongCaseReferencesAreRejected()
    {
        var path = Path.Combine(_library, "templates/INF-01/1.0.0/page.sbn");
        File.WriteAllText(path, "<h1>{{ content.title }}</h1><a href=\"INDEX.HTML\">Wrong case</a><p><div>Invalid nesting</p>");
        var result = await new CourseRenderService().RenderAsync(Project(Fixture("examples/minimal.json")), _library);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("INDEX.HTML"));
        Assert.Contains(result.Errors, error => error.Contains("HTML parse error"));
    }

    [Fact]
    public async Task StructuredBindingsSupportConditionalsAndIteration()
    {
        var schemaPath = Path.Combine(_library, "templates/INF-01/1.0.0/schema.json");
        File.WriteAllText(schemaPath, """
            {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object",
             "required":["title","items"],"properties":{"title":{"type":"string"},
             "items":{"type":"array","items":{"type":"string"}}},"additionalProperties":false}
            """);
        var template = Path.Combine(_library, "templates/INF-01/1.0.0/page.sbn");
        File.WriteAllText(template, "<h1>{{ content.title }}</h1><ul>{{ for item in content.items }}<li>{{ item }}</li>{{ end }}</ul>");
        var result = await new CourseRenderService().RenderAsync(Project("""{"title":"List","items":["<one>","two"]}"""), _library);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Contains("<li>&lt;one&gt;</li>", result.Pages[0].Html);
        Assert.Contains("<li>two</li>", result.Pages[0].Html);
    }

    [Fact]
    public async Task ExternalSchemaReferencesAndMalformedTemplatesFailClearly()
    {
        var schemaPath = Path.Combine(_library, "templates/INF-01/1.0.0/schema.json");
        File.WriteAllText(schemaPath, """
            {"$schema":"https://json-schema.org/draft/2020-12/schema","$ref":"https://example.com/schema"}
            """);
        var result = await new CourseRenderService().RenderAsync(Project(Fixture("examples/minimal.json")), _library);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("local fragments"));
        File.WriteAllText(schemaPath, """
            {"$schema":"https://json-schema.org/draft/2020-12/schema","$ref":"#/$defs/missing"}
            """);
        var unresolved = await new CourseRenderService().RenderAsync(Project(Fixture("examples/minimal.json")), _library);
        Assert.False(unresolved.Success);
        Assert.Contains(unresolved.Errors, e => e.Contains("schema", StringComparison.OrdinalIgnoreCase));
        File.WriteAllText(schemaPath, """
            {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object"}
            """);
        File.WriteAllText(Path.Combine(_library, "templates/INF-01/1.0.0/page.sbn"), "{{ if }}");
        var malformed = await new CourseRenderService().RenderAsync(Project(Fixture("examples/minimal.json")), _library);
        Assert.False(malformed.Success);
        Assert.Contains(malformed.Errors, e => e.Contains("template", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CatalogueRequiresCurrentEvidenceAndPassingFixtures()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var template = snapshot.Packages.Single(package => package.Identity.Id == "INF-01");
        var validation = (await library.GetValidationResultsAsync())
            .Single(result => result.Identity.Id == "INF-01");
        Assert.True(validation.Eligible, string.Join("; ", validation.Errors));
        File.Delete(Path.Combine(template.Directory, "validation.json"));
        var missing = await library.GetValidationResultsAsync();
        Assert.False(missing.Single(result => result.Identity.Id == "INF-01").Eligible);
        Assert.Contains(missing.Single(result => result.Identity.Id == "INF-01").Errors, e => e.Contains("evidence"));
        var checks = new Dictionary<string, object>();
        foreach (var name in new[] { "javascript", "accessibility", "responsive", "runtime" })
            checks[name] = new { passed = true, tool = "test harness", version = "1" };
        File.WriteAllText(Path.Combine(template.Directory, "validation.json"), JsonSerializer.Serialize(new
        {
            formatVersion = "1.0", snapshotFingerprint = snapshot.Fingerprint, checks
        }));
        using var catalogue = JsonDocument.Parse(await library.GetCatalogueJsonAsync());
        var entry = Assert.Single(catalogue.RootElement.GetProperty("templates").EnumerateArray(),
            item => item.GetProperty("id").GetString() == "INF-01");
        Assert.Equal("INF-01", entry.GetProperty("id").GetString());
        Assert.Equal("object", entry.GetProperty("schema").GetProperty("type").GetString());

        File.AppendAllText(Path.Combine(template.Directory, "page.sbn"), "\n<p>changed</p>");
        var stale = await library.GetValidationResultsAsync();
        Assert.False(stale.Single(result => result.Identity.Id == "INF-01").Eligible);
        Assert.Contains(stale.Single(result => result.Identity.Id == "INF-01").Errors, e => e.Contains("stale"));
        using var after = JsonDocument.Parse(await library.GetCatalogueJsonAsync());
        Assert.DoesNotContain(after.RootElement.GetProperty("templates").EnumerateArray(),
            item => item.GetProperty("id").GetString() == "INF-01");
    }

    [Fact]
    public async Task CatalogueIncludesValidatedTemplatesWithExactComponentDependencies()
    {
        using var library = new TemplateLibrary(_library);
        using var catalogue = JsonDocument.Parse(await library.GetCatalogueJsonAsync());
        var templates = catalogue.RootElement.GetProperty("templates").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetString()!, StringComparer.Ordinal);
        Assert.Equal(new[] { "INF-01", "INF-02", "INF-14", "INT-01", "QUIZ-01" }, templates.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("image", templates["INF-02"].GetProperty("dependencies")[0].GetProperty("id").GetString());
        Assert.Equal("1.0.0", templates["INF-02"].GetProperty("dependencies")[0].GetProperty("version").GetString());
        Assert.Equal("steps", templates["INF-14"].GetProperty("dependencies")[0].GetProperty("id").GetString());
        Assert.Equal("accordion", templates["INT-01"].GetProperty("dependencies")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task CatalogueContainsUsableProjectGuidanceExamplesAndComponentSchemas()
    {
        using var library = new TemplateLibrary(_library);
        var json = await library.GetCatalogueJsonAsync();
        using var catalogue = JsonDocument.Parse(json);
        var root = catalogue.RootElement;
        Assert.Equal("1.0", root.GetProperty("formatVersion").GetString());
        Assert.Equal("1.1", root.GetProperty("catalogueProjectSchemaVersion").GetString());
        Assert.Equal(new[] { "1.0", "1.1" },
            root.GetProperty("supportedProjectSchemaVersions").EnumerateArray().Select(value => value.GetString()));
        Assert.Contains("author-recorded", root.GetProperty("validationEvidence").GetString());
        Assert.DoesNotContain(_library, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("projectSettings", json, StringComparison.OrdinalIgnoreCase);
        var projectSchema = JsonSchema.FromText(root.GetProperty("projectSchema").GetRawText());
        var templates = root.GetProperty("templates").EnumerateArray().ToArray();
        Assert.Equal(5, templates.Length);
        foreach (var template in templates)
        {
            var id = template.GetProperty("id").GetString()!;
            var version = template.GetProperty("version").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(template.GetProperty("description").GetString()));
            var contentSchema = JsonSchema.FromText(template.GetProperty("schema").GetRawText());
            var exampleProject = template.GetProperty("projectExample");
            Assert.True(projectSchema.Evaluate(exampleProject).IsValid, id);
            Assert.Equal(version, CourseParser.Parse(exampleProject.GetRawText()).Pages[0].TemplateVersion);
            foreach (var example in template.GetProperty("examples").EnumerateObject())
            {
                Assert.True(contentSchema.Evaluate(example.Value).IsValid, $"{id}: {example.Name}");
                var projectJson = JsonSerializer.Serialize(new
                {
                    schemaVersion = "1.1",
                    course = new { title = "Example course", identifier = "course", language = "en" },
                    pages = new[] { new { id = "page", templateId = id, templateVersion = version, content = example.Value } }
                });
                using var project = JsonDocument.Parse(projectJson);
                Assert.True(projectSchema.Evaluate(project.RootElement).IsValid, $"{id}: {example.Name}");
                Assert.Equal(version, CourseParser.Parse(projectJson).Pages[0].TemplateVersion);
                var templateDirectory = Path.Combine(_library, "templates", id, version);
                var render = await new CourseRenderService().RenderAsync(projectJson, _library, projectFolder: templateDirectory);
                Assert.True(render.Success, $"{id}: {example.Name}: {string.Join("; ", render.Errors)}");
            }
            foreach (var component in template.GetProperty("components").EnumerateArray())
            {
                Assert.Equal("component", component.GetProperty("kind").GetString());
                var schema = JsonSchema.FromText(component.GetProperty("schema").GetRawText());
                Assert.True(schema.Evaluate(component.GetProperty("example")).IsValid);
            }
        }
        var quiz = templates.Single(template => template.GetProperty("id").GetString() == "QUIZ-01");
        Assert.Contains("unique", quiz.GetProperty("guidance")[0].GetString());
    }

    [Fact]
    public async Task CatalogueRejectsEvidenceWhenFixturesOrEnablementFail()
    {
        using var library = new TemplateLibrary(_library);
        var snapshot = await library.GetSnapshotAsync();
        var template = snapshot.Packages.Single(package => package.Identity.Id == "INF-01");
        var metadata = Path.Combine(template.Directory, "metadata.json");
        var json = JsonNode.Parse(File.ReadAllText(metadata))!.AsObject();
        json["enabled"] = false;
        File.WriteAllText(metadata, json.ToJsonString());
        Assert.Contains((await library.GetValidationResultsAsync())
            .Single(result => result.Identity.Id == "INF-01").Errors, error => error.Contains("disabled"));
        using (var disabled = JsonDocument.Parse(await library.GetCatalogueJsonAsync()))
            Assert.DoesNotContain(disabled.RootElement.GetProperty("templates").EnumerateArray(),
                item => item.GetProperty("id").GetString() == "INF-01");
        json["enabled"] = true;
        File.WriteAllText(metadata, json.ToJsonString());
        File.WriteAllText(Path.Combine(template.Directory, "tests", "invalid.json"), Fixture("examples/minimal.json"));
        var result = (await library.GetValidationResultsAsync())
            .Single(validation => validation.Identity.Id == "INF-01");
        Assert.False(result.Eligible);
        Assert.Contains(result.Errors, error => error.Contains("accepts its invalid fixture"));
        using var catalogue = JsonDocument.Parse(await library.GetCatalogueJsonAsync());
        Assert.DoesNotContain(catalogue.RootElement.GetProperty("templates").EnumerateArray(),
            item => item.GetProperty("id").GetString() == "INF-01");
    }

    [Fact]
    public void StructuredProjectsPreserveNestedDataAndLegacyProjectsRejectVersions()
    {
        var json = Project("""{"title":"Test","body":"Body","unknown":{"items":[1,2]}}""");
        var project = CourseParser.Parse(json);
        Assert.Equal("1.0.0", project.Pages[0].TemplateVersion);
        Assert.Equal(2, project.Pages[0].StructuredContent.GetProperty("unknown").GetProperty("items").GetArrayLength());
        Assert.Throws<CourseValidationException>(() => CourseParser.Parse(json.Replace("\"1.1\"", "\"1.0\"")));
    }

    [Fact]
    public async Task EditingStructuredPagePreservesOtherProjectData()
    {
        var path = Path.Combine(_root, "project.json");
        var json = Project("""{"title":"Test","body":"Body","extra":{"items":[1,2]}}""");
        await File.WriteAllTextAsync(path, json);
        var store = new ProjectStore();
        var project = await store.OpenAsync(path);
        var edited = store.UpdatePage(project, "one",
            """{"id":"one","templateId":"INF-01","templateVersion":"1.0.0","content":{"title":"Changed","body":"Body","extra":{"items":[1,2]}}}""");
        await store.SaveAsync(edited);
        var reopened = await store.OpenAsync(path);
        Assert.Equal("Changed", reopened.Course.Pages[0].Content["title"]);
        Assert.Equal(2, reopened.Course.Pages[0].StructuredContent.GetProperty("extra").GetProperty("items").GetArrayLength());
        Assert.Throws<CourseValidationException>(() => store.UpdatePageSettings(reopened, "one", "other", new Dictionary<string, string>()));
    }

    [Fact]
    public async Task GenerationDoesNotModifyProjectFile()
    {
        var path = Path.Combine(_root, "project.json");
        var original = Project(Fixture("examples/standard.json"));
        await File.WriteAllTextAsync(path, original);
        var project = await new ProjectStore().OpenAsync(path);
        var generated = await new CourseGenerator().GenerateAsync(project.Json, _library, _output);
        Assert.True(generated.Success, string.Join("; ", generated.Errors));
        Assert.Equal(original, await File.ReadAllTextAsync(path));
    }
}

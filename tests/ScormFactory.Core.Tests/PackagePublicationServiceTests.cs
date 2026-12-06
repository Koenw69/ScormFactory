using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class PackagePublicationServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scorm-publication-" + Guid.NewGuid().ToString("N"));
    private readonly string _libraryRoot;

    public PackagePublicationServiceTests()
    {
        _libraryRoot = Path.Combine(_root, "TemplateLibrary");
        CopyDirectory(Path.Combine(AppContext.BaseDirectory, "Samples", "TemplateLibrary"), _libraryRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task PublishCopiesWorkingChangesDisabledAndRefusesExistingIdentity()
    {
        using var session = new TemplateLibrarySession();
        await session.LoadValidatedAsync(_libraryRoot);
        var source = (await session.Library!.GetSnapshotAsync()).Packages.Single(package =>
            package.Identity is { Kind: "template", Id: "INF-01", Version: "1.0.0" });
        var drafts = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"));
        var draft = await drafts.DuplicateAsync(source.Directory, source.Identity, "PHASE5-TEST", "1.0.0");
        var htmlPath = source.Files["html"].Single();
        var html = File.ReadAllText(Path.Combine(draft.Directory, htmlPath));
        var workingContents = new Dictionary<string, string>
        {
            [htmlPath] = html + "\n<!-- working buffer -->"
        };
        var identity = draft.Identity;
        File.WriteAllText(Path.Combine(draft.Directory, "unlisted.txt"), "not part of the package contract");
        var service = new PackagePublicationService();

        await service.PublishAsync(session, draft.Directory, identity, workingContents);

        var publishedDirectory = Path.Combine(_libraryRoot, "templates", identity.Id, identity.Version);
        var publishedMetadata = JsonNode.Parse(File.ReadAllText(Path.Combine(publishedDirectory, "metadata.json")))!
            .AsObject();
        Assert.False(publishedMetadata["enabled"]!.GetValue<bool>());
        Assert.Contains("<!-- working buffer -->", File.ReadAllText(Path.Combine(publishedDirectory, htmlPath)));
        Assert.False(File.Exists(Path.Combine(publishedDirectory, "validation.json")));
        Assert.False(File.Exists(Path.Combine(publishedDirectory, "unlisted.txt")));
        Assert.True((await session.Library!.GetSnapshotAsync()).Packages.Single(package =>
            package.Identity == identity).MetadataValid);
        Assert.True(source.Enabled);
        await service.SetEnabledAsync(session, identity, enabled: true);
        var afterEnable = await session.Library!.GetSnapshotAsync();
        Assert.True(afterEnable.Packages.Single(package => package.Identity == identity).Enabled);
        using (var catalogue = JsonDocument.Parse(await session.Library.GetCatalogueJsonAsync()))
            Assert.DoesNotContain(catalogue.RootElement.GetProperty("templates").EnumerateArray(),
                item => item.GetProperty("id").GetString() == identity.Id);
        await Assert.ThrowsAsync<IOException>(() => service.PublishAsync(session, draft.Directory, identity));
        Assert.Contains("<!-- working buffer -->", File.ReadAllText(Path.Combine(publishedDirectory, htmlPath)));
    }

    [Fact]
    public async Task EditedTemplatePreviewPublishesAndRendersInExactVersionCourse()
    {
        using var session = new TemplateLibrarySession();
        await session.LoadValidatedAsync(_libraryRoot);
        var snapshot = await session.Library!.GetSnapshotAsync();
        var source = snapshot.Packages.Single(package =>
            package.Identity is { Kind: "template", Id: "INF-01", Version: "1.0.0" });
        var originalValidation = (await session.Library.GetValidationResultsAsync())
            .Single(result => result.Identity.Id == "INF-02");
        Assert.True(originalValidation.Eligible, string.Join("; ", originalValidation.Errors));
        var sourceHtml = await File.ReadAllTextAsync(Path.Combine(source.Directory, "page.sbn"));
        var drafts = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"));
        var draft = await drafts.CreateVersionAsync(source.Directory, source.Identity, "1.0.1");
        var editedHtml = sourceHtml.Replace("<h1>", "<h1>Test: ", StringComparison.Ordinal);
        Assert.NotEqual(sourceHtml, editedHtml);
        var overlay = new Dictionary<string, string> { ["page.sbn"] = editedHtml };
        var example = await File.ReadAllTextAsync(Path.Combine(draft.Directory, "examples", "standard.json"));

        var draftPreview = new TemplateAuthoringPreviewService().Render(
            snapshot, draft.Directory, draft.Identity, overlay, example);
        Assert.True(draftPreview.Success, string.Join("; ", draftPreview.Diagnostics));
        Assert.Contains("Test: Welcome", draftPreview.Html);
        Assert.Equal(sourceHtml, await File.ReadAllTextAsync(Path.Combine(source.Directory, "page.sbn")));
        Assert.Equal(sourceHtml, await File.ReadAllTextAsync(Path.Combine(draft.Directory, "page.sbn")));

        var publication = new PackagePublicationService();
        await publication.PublishAsync(session, draft.Directory, draft.Identity, overlay);
        var unrelatedValidation = (await session.Library!.GetValidationResultsAsync())
            .Single(result => result.Identity.Id == "INF-02");
        Assert.False(unrelatedValidation.Eligible);
        Assert.Contains(unrelatedValidation.Errors, error => error.Contains("stale"));
        await publication.SetEnabledAsync(session, draft.Identity, enabled: true);
        var newValidation = (await session.Library!.GetValidationResultsAsync())
            .Single(result => result.Identity == draft.Identity);
        Assert.False(newValidation.Eligible);
        Assert.Contains(newValidation.Errors, error => error.Contains("evidence"));

        var json = JsonNode.Parse(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Samples", "sample-inf01-course.json")))!.AsObject();
        json["pages"]![0]!["templateVersion"] = "1.0.1";
        var courseJson = json.ToJsonString();
        var preview = await new CourseRenderService().RenderAsync(courseJson, _libraryRoot);
        var output = Path.Combine(_root, "output");
        Directory.CreateDirectory(output);
        var generated = await new CourseGenerator().GenerateAsync(courseJson, _libraryRoot, output);
        Assert.True(preview.Success, string.Join("; ", preview.Errors));
        Assert.True(generated.Success, string.Join("; ", generated.Errors));
        Assert.Contains("Test: Welcome", preview.Pages[0].Html);
        Assert.Equal(preview.Pages[0].Html, await File.ReadAllTextAsync(generated.IndexPath!));

        var zip = Path.Combine(output, "course.zip");
        Scorm12Packager.CreatePackage(generated.VersionFolder!, zip);
        using var archive = ZipFile.OpenRead(zip);
        using var htmlStream = archive.GetEntry("index.html")!.Open();
        using var htmlReader = new StreamReader(htmlStream);
        Assert.Contains("Test: Welcome", await htmlReader.ReadToEndAsync());
        using var manifestStream = archive.GetEntry("imsmanifest.xml")!.Open();
        var manifest = XDocument.Load(manifestStream);
        XNamespace imscp = "http://www.imsproject.org/xsd/imscp_rootv1p1p2";
        var resource = manifest.Root!.Element(imscp + "resources")!.Element(imscp + "resource")!;
        Assert.Equal("index.html", resource.Attribute("href")!.Value);
        Assert.Equal(sourceHtml, await File.ReadAllTextAsync(Path.Combine(source.Directory, "page.sbn")));
    }

    [Fact]
    public async Task ReloadValidatedFailureKeepsTheOperationalLibraryInstance()
    {
        using var session = new TemplateLibrarySession();
        await session.LoadValidatedAsync(_libraryRoot);
        var active = session.Library;
        var originalRoot = session.Root;
        File.WriteAllText(Path.Combine(_libraryRoot, "library.json"), "{}");

        await Assert.ThrowsAsync<InvalidDataException>(() => session.ReloadValidatedAsync());

        Assert.Same(active, session.Library);
        Assert.Equal(originalRoot, session.Root);
    }

    [Fact]
    public async Task FailedPackageValidationDoesNotPublishOrChangeTheLibrary()
    {
        using var session = new TemplateLibrarySession();
        await session.LoadValidatedAsync(_libraryRoot);
        var before = await session.Library!.GetSnapshotAsync();
        var source = before.Packages.Single(package =>
            package.Identity is { Kind: "component", Id: "image", Version: "1.0.0" });
        var drafts = new TemplatePackageDraftStore(Path.Combine(_root, "component-drafts"), "component");
        var draft = await drafts.DuplicateAsync(source.Directory, source.Identity, "PHASE5-BAD", "1.0.0");
        var schemaPath = draft.Files.Single(path => path.EndsWith("schema.json", StringComparison.Ordinal));
        var invalidSchemaForExample = """{"type":"object","required":["phase5_missing"]}""";
        var service = new PackagePublicationService();

        await Assert.ThrowsAsync<CourseValidationException>(() => service.PublishAsync(session, draft.Directory,
            draft.Identity, new Dictionary<string, string> { [schemaPath] = invalidSchemaForExample }));

        Assert.False(Directory.Exists(Path.Combine(_libraryRoot, "components", draft.Identity.Id, draft.Identity.Version)));
        var after = await session.Library!.GetSnapshotAsync();
        Assert.Equal(before.Fingerprint, after.Fingerprint);
        Assert.True(Directory.Exists(draft.Directory));
    }

    [Fact]
    public async Task DisablingComponentWithEnabledDependentsIsRejectedWithoutChangingMetadata()
    {
        using var session = new TemplateLibrarySession();
        await session.LoadValidatedAsync(_libraryRoot);
        var snapshot = await session.Library!.GetSnapshotAsync();
        var component = snapshot.Packages.Single(package =>
            package.Identity is { Kind: "component", Id: "accordion", Version: "1.0.0" });
        var before = File.ReadAllBytes(Path.Combine(component.Directory, "metadata.json"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PackagePublicationService().SetEnabledAsync(session, component.Identity, enabled: false));

        Assert.Contains("depend on it", error.Message);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(component.Directory, "metadata.json")));
        Assert.True((await session.Library!.GetSnapshotAsync()).Packages.Single(package =>
            package.Identity == component.Identity).Enabled);
    }

    [Fact]
    public async Task FailedEnablementValidationLeavesPackageDisabled()
    {
        var componentDirectory = Path.Combine(_libraryRoot, "components", "image", "1.0.0");
        var metadataPath = Path.Combine(componentDirectory, "metadata.json");
        var metadata = JsonNode.Parse(File.ReadAllText(metadataPath))!.AsObject();
        metadata["enabled"] = false;
        File.WriteAllText(metadataPath, metadata.ToJsonString());
        var schemaPath = Path.Combine(componentDirectory, "schema.json");
        File.WriteAllText(schemaPath, """{"type":"object","required":["phase5_missing"]}""");

        using var session = new TemplateLibrarySession();
        await session.LoadValidatedAsync(_libraryRoot);
        var component = (await session.Library!.GetSnapshotAsync()).Packages.Single(package =>
            package.Identity is { Kind: "component", Id: "image", Version: "1.0.0" });

        await Assert.ThrowsAsync<CourseValidationException>(() =>
            new PackagePublicationService().SetEnabledAsync(session, component.Identity, enabled: true));

        var currentMetadata = JsonDocument.Parse(File.ReadAllText(metadataPath));
        Assert.False(currentMetadata.RootElement.GetProperty("enabled").GetBoolean());
        Assert.False((await session.Library!.GetSnapshotAsync()).Packages.Single(package =>
            package.Identity == component.Identity).Enabled);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}

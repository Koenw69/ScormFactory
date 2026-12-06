using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class TemplatePackageDraftStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scorm-template-drafts-" + Guid.NewGuid().ToString("N"));

    public TemplatePackageDraftStoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task CreateWritesStrictDisabledPackageWithValidationRequired()
    {
        var store = new TemplatePackageDraftStore(_root);
        var draft = await store.CreateAsync("custom-template", "Custom template", "A test template.");

        Assert.Equal(new TemplatePackageIdentity("template", "custom-template", "1.0.0"), draft.Identity);
        Assert.True(draft.IsValid, string.Join("; ", draft.Errors));
        using var metadata = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(draft.Directory, "metadata.json")));
        Assert.Equal("1.0", metadata.RootElement.GetProperty("formatVersion").GetString());
        Assert.False(metadata.RootElement.GetProperty("enabled").GetBoolean());
        Assert.Equal(
            ["formatVersion", "kind", "id", "version", "name", "description", "enabled", "files", "dependencies"],
            metadata.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.False(File.Exists(Path.Combine(draft.Directory, "validation.json")));
        Assert.Equal(draft.Identity, Assert.Single(store.GetDrafts()).Identity);
    }

    [Fact]
    public async Task DuplicateAndNewVersionUseNewIdentitiesWithoutTouchingSource()
    {
        var store = new TemplatePackageDraftStore(_root);
        var source = await store.CreateAsync("source", "Source", "Source package.");
        var metadataBefore = await File.ReadAllBytesAsync(Path.Combine(source.Directory, "metadata.json"));

        var duplicate = await store.DuplicateAsync(source.Directory, source.Identity, "copy", "1.0.0");
        var version = await store.CreateVersionAsync(source.Directory, source.Identity, "2.0.0");

        Assert.Equal("copy", duplicate.Identity.Id);
        Assert.Equal("2.0.0", version.Identity.Version);
        Assert.False(JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(duplicate.Directory, "metadata.json")))
            .RootElement.GetProperty("enabled").GetBoolean());
        Assert.Equal(metadataBefore, await File.ReadAllBytesAsync(Path.Combine(source.Directory, "metadata.json")));
        await Assert.ThrowsAsync<IOException>(() => store.CreateVersionAsync(source.Directory, source.Identity, "2.0.0"));
    }

    [Fact]
    public async Task WorkingCopyCanKeepTheActiveIdentityAndIsReused()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Samples", "TemplateLibrary", "templates", "INF-01", "1.0.0");
        var identity = new TemplatePackageIdentity("template", "INF-01", "1.0.0");
        var store = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"));

        var first = await store.CreateWorkingCopyAsync(source, identity);
        var second = await store.CreateWorkingCopyAsync(source, identity);

        Assert.Equal(identity, first.Identity);
        Assert.Equal(first.Directory, second.Directory);
        Assert.Contains("metadata.json", first.Files);
        Assert.Contains("page.sbn", first.Files);
        Assert.False(JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(first.Directory, "metadata.json")))
            .RootElement.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task ComponentDraftsFollowComponentContractAndRoundTrip()
    {
        var store = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"), "component");
        var draft = await store.CreateAsync("custom", "Custom", "Component draft.");
        Assert.Equal(new TemplatePackageIdentity("component", "custom", "1.0.0"), draft.Identity);
        Assert.True(draft.IsValid);
        Assert.Contains("example.json", draft.Files);
        Assert.Contains("page.sbn", draft.Files);
        var duplicate = await store.CreateVersionAsync(draft.Directory, draft.Identity, "1.0.1");
        Assert.Equal("1.0.1", duplicate.Identity.Version);
        await using var archive = new MemoryStream();
        await store.ExportAsync(draft.Directory, archive);
        var path = Path.Combine(_root, "component.zip");
        await File.WriteAllBytesAsync(path, archive.ToArray());
        var imported = await new TemplatePackageDraftStore(Path.Combine(_root, "imported"), "component")
            .ImportAsync(path);
        Assert.Equal(draft.Identity, imported.Identity);
        Assert.True(imported.IsValid);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new TemplatePackageDraftStore(Path.Combine(_root, "templates")).ImportAsync(path));
    }

    [Fact]
    public async Task InvalidComponentDraftKeepsSafeFilesAvailableForRepair()
    {
        var store = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"), "component");
        var draft = await store.CreateAsync("repair", "Repair", "Repair invalid data.");
        await File.WriteAllTextAsync(Path.Combine(draft.Directory, "example.json"), "{");
        var invalid = Assert.Single(store.GetDrafts());
        Assert.False(invalid.IsValid);
        Assert.Contains("example.json", invalid.Files);
        Assert.Contains("metadata.json", invalid.Files);
        await File.WriteAllTextAsync(Path.Combine(draft.Directory, "metadata.json"), "{");
        invalid = Assert.Single(store.GetDrafts());
        Assert.False(invalid.IsValid);
        Assert.Equal(new[] { "metadata.json" }, invalid.Files.ToArray());
    }

    [Fact]
    public async Task CreateRejectsAnIdentityAlreadyInTheActiveLibrary()
    {
        var store = new TemplatePackageDraftStore(_root);
        var activeIdentity = new TemplatePackageIdentity("template", "already-used", "1.0.0");

        await Assert.ThrowsAsync<IOException>(() => store.CreateAsync("already-used", "Used", "Already active.",
            [activeIdentity]));

        Assert.Empty(store.GetDrafts());
    }

    [Fact]
    public async Task ImportForcesDisabledAndDropsAuthorValidationEvidence()
    {
        var archive = CreateArchive("imported", enabled: true, includeValidation: true);
        var store = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"));

        var draft = await store.ImportAsync(archive);

        Assert.Equal("imported", draft.Identity.Id);
        Assert.False(JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(draft.Directory, "metadata.json")))
            .RootElement.GetProperty("enabled").GetBoolean());
        Assert.False(File.Exists(Path.Combine(draft.Directory, "validation.json")));
        Assert.True(draft.IsValid, string.Join("; ", draft.Errors));
    }

    [Fact]
    public async Task InvalidOrHostileArchiveLeavesNoPartialDraft()
    {
        var traversal = CreateArchive("traversal", maliciousPath: "package/../../outside.txt");
        var symlink = CreateArchive("symlink", symlinkEntry: true);
        var store = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"));

        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportAsync(traversal));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportAsync(symlink));

        Assert.Empty(store.GetDrafts());
        Assert.False(File.Exists(Path.Combine(_root, "outside.txt")));
        Assert.DoesNotContain(Directory.EnumerateDirectories(Path.Combine(_root, "drafts")),
            directory => Path.GetFileName(directory).StartsWith(".package-stage-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExportUsesSinglePackageWrapperAndRoundTrips()
    {
        var sourceStore = new TemplatePackageDraftStore(Path.Combine(_root, "source"));
        var source = await sourceStore.CreateAsync("roundtrip", "Round trip", "Export test.");
        var archive = new MemoryStream();
        await sourceStore.ExportAsync(source.Directory, archive);

        archive.Position = 0;
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
        Assert.Contains(zip.Entries, entry => entry.FullName == "package/metadata.json");
        Assert.DoesNotContain(zip.Entries, entry => entry.FullName == "metadata.json");
        zip.Dispose();

        archive.Position = 0;
        var archivePath = Path.Combine(_root, "roundtrip.zip");
        await File.WriteAllBytesAsync(archivePath, archive.ToArray());
        var targetStore = new TemplatePackageDraftStore(Path.Combine(_root, "target"));
        var imported = await targetStore.ImportAsync(archivePath);
        Assert.Equal(source.Identity, imported.Identity);
        Assert.True(imported.IsValid, string.Join("; ", imported.Errors));
    }

    [Fact]
    public async Task ImportRejectsUnknownMetadataPropertiesWithoutCreatingDraft()
    {
        var archive = CreateArchive("unknown", metadataSuffix: ",\"category\":\"extra\"");
        var store = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"));

        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportAsync(archive));

        Assert.Empty(store.GetDrafts());
    }

    [Fact]
    public async Task ImportRejectsArchiveEntryCountAboveTheLimit()
    {
        var archive = CreateArchive("too-many");
        using (var file = File.Open(archive, FileMode.Open, FileAccess.ReadWrite))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Update))
        {
            for (var index = zip.Entries.Count; index < 257; index++)
                AddEntry(zip, $"package/extras/{index}.txt", "x");
        }
        var store = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"));

        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportAsync(archive));

        Assert.Empty(store.GetDrafts());
    }

    [Fact]
    public async Task ImportRejectsOversizedArchiveFiles()
    {
        var archive = Path.Combine(_root, "oversized.zip");
        using (var file = File.Create(archive))
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("package/large.bin");
            using var stream = entry.Open();
            await stream.WriteAsync(new byte[20 * 1024 * 1024 + 1]);
        }
        var store = new TemplatePackageDraftStore(Path.Combine(_root, "drafts"));

        await Assert.ThrowsAsync<InvalidDataException>(() => store.ImportAsync(archive));

        Assert.Empty(store.GetDrafts());
    }

    private string CreateArchive(
        string id,
        bool enabled = false,
        bool includeValidation = false,
        string? maliciousPath = null,
        bool symlinkEntry = false,
        string metadataSuffix = "")
    {
        var path = Path.Combine(_root, id + "-" + Guid.NewGuid().ToString("N") + ".zip");
        using var file = File.Create(path);
        using var archive = new ZipArchive(file, ZipArchiveMode.Create);
        if (maliciousPath is not null)
            AddEntry(archive, maliciousPath, "outside");
        AddEntry(archive, "package/metadata.json", CreateMetadata(id, enabled, metadataSuffix));
        AddEntry(archive, "package/page.sbn", "<article>{{ content.title }}</article>");
        AddEntry(archive, "package/schema.json", """{"type":"object"}""");
        AddEntry(archive, "package/thumbnail.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        AddEntry(archive, "package/examples/standard.json", """{"title":"Standard"}""");
        AddEntry(archive, "package/examples/minimal.json", """{"title":"Minimal"}""");
        AddEntry(archive, "package/examples/extensive.json", """{"title":"Extensive"}""");
        AddEntry(archive, "package/examples/invalid.json", """{}""");
        if (includeValidation) AddEntry(archive, "package/validation.json", "{}");
        if (symlinkEntry)
        {
            var link = archive.CreateEntry("package/linked-file");
            link.ExternalAttributes = unchecked((int)(0xA000 << 16));
        }
        return path;
    }

    private static string CreateMetadata(string id, bool enabled, string suffix = "") => $$"""
        {
          "formatVersion":"1.0",
          "kind":"template",
          "id":"{{id}}",
          "version":"1.0.0",
          "name":"Test {{id}}",
          "description":"Test package.",
          "enabled":{{enabled.ToString().ToLowerInvariant()}},
          "files":{
            "html":"page.sbn",
            "schema":"schema.json",
            "thumbnail":"thumbnail.svg",
            "examples":{
              "standard":"examples/standard.json",
              "minimal":"examples/minimal.json",
              "extensive":"examples/extensive.json",
              "invalid":"examples/invalid.json"
            }
          },
          "dependencies":[]
        {{suffix}}
        }
        """;

    private static void AddEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name);
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes);
    }
}

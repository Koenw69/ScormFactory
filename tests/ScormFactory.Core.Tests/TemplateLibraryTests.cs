using System.Text.Json;
using System.Text.Json.Nodes;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class TemplateLibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scorm-library-" + Guid.NewGuid().ToString("N"));

    public TemplateLibraryTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "library.json"), """
            {"formatVersion":"1.0","layout":{"id":"basic","version":"1.0.0"},
             "theme":{"id":"default","version":"1.0.0"},"runtime":{"id":"scorm12","version":"1.0.0"}}
            """);
        AddPackage("layout", "basic");
        AddPackage("theme", "default");
        AddPackage("runtime", "scorm12");
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task DiscoversMultipleVersionsButDoesNotPublishUnvalidatedTemplates()
    {
        AddPackage("template", "INF-01", "1.0.0");
        AddPackage("template", "INF-01", "2.0.0");
        using var library = new TemplateLibrary(_root);
        var snapshot = await library.GetSnapshotAsync();

        Assert.True(snapshot.ScanSucceeded, string.Join("; ", snapshot.Errors));
        var templates = snapshot.Packages.Where(p => p.Identity.Kind == "template").ToArray();
        Assert.Equal(2, templates.Length);
        Assert.All(templates, template => Assert.True(template.Enabled && template.MetadataValid));
        Assert.All(templates, template => Assert.Equal("page.sbn", Assert.Single(template.Files["html"])));
        Assert.StartsWith("sha256:", snapshot.Fingerprint);
        using var catalogue = JsonDocument.Parse(await library.GetCatalogueJsonAsync());
        Assert.Equal("1.0", catalogue.RootElement.GetProperty("formatVersion").GetString());
        Assert.Equal(snapshot.Fingerprint, catalogue.RootElement.GetProperty("snapshotFingerprint").GetString());
        Assert.Empty(catalogue.RootElement.GetProperty("templates").EnumerateArray());
    }

    [Fact]
    public async Task NestedLibraryTakesPrecedenceAndReloadsWithoutFallingBackOnErrors()
    {
        AddPackage("template", "nested");
        using var library = new TemplateLibrary(_root);
        Assert.True((await library.GetSnapshotAsync()).ScanSucceeded);

        var nested = Path.Combine(_root, "TemplateLibrary");
        Directory.CreateDirectory(nested);
        File.Move(Path.Combine(_root, "library.json"), Path.Combine(nested, "library.json"));
        foreach (var kind in new[] { "layouts", "themes", "runtimes", "templates" })
            Directory.Move(Path.Combine(_root, kind), Path.Combine(nested, kind));
        File.WriteAllText(Path.Combine(_root, "library.json"), """{"formatVersion":"invalid"}""");

        var snapshot = await library.ReloadAsync();
        Assert.True(snapshot.ScanSucceeded, string.Join("; ", snapshot.Errors));
        Assert.Contains(snapshot.Packages, p => p.Identity.Id == "nested");

        File.WriteAllText(Path.Combine(nested, "library.json"), "{}");
        var invalid = await library.ReloadAsync();
        Assert.False(invalid.ScanSucceeded);
    }

    [Fact]
    public async Task NestedLibraryCannotBeASymbolicLink()
    {
        if (OperatingSystem.IsWindows()) return;
        var nested = Path.Combine(_root, "TemplateLibrary");
        Directory.CreateSymbolicLink(nested, _root);
        using var library = new TemplateLibrary(_root);
        var snapshot = await library.GetSnapshotAsync();
        Assert.Contains(snapshot.Errors, error => error.Contains("Symbolic links"));
    }

    [Fact]
    public async Task ReloadReflectsEditsDisablingAndMissingFilesWithoutMutatingPriorSnapshot()
    {
        var directory = AddPackage("template", "INF-01");
        using var library = new TemplateLibrary(_root);
        var before = await library.GetSnapshotAsync();
        var metadata = Path.Combine(directory, "metadata.json");
        var json = JsonNode.Parse(File.ReadAllText(metadata))!.AsObject();
        json["enabled"] = false;
        File.WriteAllText(metadata, json.ToJsonString());

        var disabled = await library.ReloadAsync();
        Assert.True(before.Packages.Single(p => p.Identity.Id == "INF-01").Enabled);
        Assert.False(disabled.Packages.Single(p => p.Identity.Id == "INF-01").Enabled);
        Assert.NotEqual(before.Fingerprint, disabled.Fingerprint);
        json["enabled"] = true;
        File.WriteAllText(metadata, json.ToJsonString());
        File.Delete(Path.Combine(directory, "page.sbn"));

        var missing = await library.ReloadAsync();
        Assert.NotEmpty(missing.Packages.Single(p => p.Identity.Id == "INF-01").Errors);
        using var catalogue = JsonDocument.Parse(await library.GetCatalogueJsonAsync());
        Assert.Empty(catalogue.RootElement.GetProperty("templates").EnumerateArray());
    }

    [Fact]
    public async Task InvalidMetadataAndVersionsProducePackageDiagnostics()
    {
        var malformed = AddPackage("template", "bad-json");
        File.WriteAllText(Path.Combine(malformed, "metadata.json"), "{");
        AddPackage("template", "bad-version", "01.0.0");
        var unknown = AddPackage("template", "extra");
        var metadata = Path.Combine(unknown, "metadata.json");
        var json = JsonNode.Parse(File.ReadAllText(metadata))!.AsObject();
        json["unknown"] = true;
        File.WriteAllText(metadata, json.ToJsonString());

        using var library = new TemplateLibrary(_root);
        var snapshot = await library.GetSnapshotAsync();
        Assert.True(snapshot.ScanSucceeded);
        Assert.All(snapshot.Packages.Where(p => p.Identity.Kind == "template"), p => Assert.False(p.MetadataValid));
        Assert.Contains(snapshot.Packages.Single(p => p.Identity.Id == "bad-version").Errors, e => e.Contains("identity"));
        Assert.Contains(snapshot.Packages.Single(p => p.Identity.Id == "extra").Errors, e => e.Contains("Unexpected"));
    }

    [Fact]
    public async Task DuplicateIdentitiesAreRejectedCaseInsensitively()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) return;
        AddPackage("template", "Example");
        AddPackage("template", "example");
        using var library = new TemplateLibrary(_root);
        var snapshot = await library.GetSnapshotAsync();
        var duplicates = snapshot.Packages.Where(p => p.Identity.Kind == "template").ToArray();
        Assert.Equal(2, duplicates.Length);
        Assert.All(duplicates, p => Assert.Contains(p.Errors, e => e.Contains("Duplicate package")));
    }

    [Fact]
    public async Task DependencyErrorsIncludeMissingDisabledAndCycles()
    {
        AddPackage("component", "a", dependencies: [Dependency("b")]);
        var b = AddPackage("component", "b", dependencies: [Dependency("a")]);
        AddPackage("template", "cycle", dependencies: [Dependency("a")]);
        AddPackage("template", "missing", dependencies: [Dependency("absent")]);
        using var library = new TemplateLibrary(_root);
        var cycle = await library.GetSnapshotAsync();
        Assert.Contains(cycle.Packages.Single(p => p.Identity.Id == "cycle").Errors, e =>
            e.Contains("Circular dependency") && e.Contains("component/a/1.0.0") && e.Contains("component/b/1.0.0"));
        Assert.Contains(cycle.Packages.Single(p => p.Identity.Id == "missing").Errors, e => e.Contains("absent"));

        var metadata = Path.Combine(b, "metadata.json");
        var json = JsonNode.Parse(File.ReadAllText(metadata))!.AsObject();
        json["enabled"] = false;
        File.WriteAllText(metadata, json.ToJsonString());
        var disabled = await library.ReloadAsync();
        Assert.Contains(disabled.Packages.Single(p => p.Identity.Id == "cycle").Errors, e => e.Contains("disabled"));
    }

    [Fact]
    public async Task InvalidLibraryConfigurationDoesNotReturnAnEmptySuccessCatalogue()
    {
        File.WriteAllText(Path.Combine(_root, "library.json"), """{"formatVersion":"1.0"}""");
        using var library = new TemplateLibrary(_root);
        var snapshot = await library.GetSnapshotAsync();
        Assert.False(snapshot.ScanSucceeded);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => library.GetCatalogueJsonAsync());
        Assert.Contains("library", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnavailableLibraryFolderIsReportedAndAnotherLibraryCanBeLoadedAndReloaded()
    {
        var unavailable = Path.Combine(_root, "unavailable");
        using (var missing = new TemplateLibrary(unavailable))
        {
            var snapshot = await missing.GetSnapshotAsync();
            Assert.False(snapshot.ScanSucceeded);
            Assert.Contains(snapshot.Errors, error => error.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
        }

        AddPackage("template", "local");
        using var local = new TemplateLibrary(_root);
        var localSnapshot = await local.GetSnapshotAsync();
        Assert.Contains(localSnapshot.Packages, package => package.Identity.Id == "local");

        var sampleRoot = Path.Combine(AppContext.BaseDirectory, "Samples", "TemplateLibrary");
        using var selected = new TemplateLibrary(sampleRoot);
        var selectedSnapshot = await selected.GetSnapshotAsync();
        Assert.True(selectedSnapshot.ScanSucceeded, string.Join("; ", selectedSnapshot.Errors));
        Assert.Equal(5, selectedSnapshot.Packages.Count(package => package.Identity.Kind == "template"));
        Assert.NotEqual(localSnapshot.Fingerprint, selectedSnapshot.Fingerprint);

        var reloaded = await selected.ReloadAsync();
        Assert.True(reloaded.ScanSucceeded, string.Join("; ", reloaded.Errors));
        Assert.Equal(selectedSnapshot.Fingerprint, reloaded.Fingerprint);
    }

    [Fact]
    public async Task LibrarySwitchIsTransactionalAcrossInvalidSelectionAndPersistenceFailure()
    {
        AddPackage("template", "local");
        using var session = new TemplateLibrarySession();
        await session.LoadAsync(_root);
        var originalLibrary = session.Library;

        var sampleRoot = Path.Combine(AppContext.BaseDirectory, "Samples", "TemplateLibrary");
        var settings = new ApplicationSettings();
        var settingsStore = new ApplicationSettingsStore(Path.Combine(_root, "app", "settings.json"));
        await session.SwitchAsync(sampleRoot, settings, () => settingsStore.SaveAsync(settings));

        Assert.Equal(Path.GetFullPath(sampleRoot), session.Root);
        Assert.Equal(Path.GetFullPath(sampleRoot), settings.TemplateLibraryFolder);
        Assert.NotSame(originalLibrary, session.Library);
        Assert.Equal(Path.GetFullPath(sampleRoot), (await settingsStore.LoadAsync()).TemplateLibraryFolder);
        Assert.True((await session.ReloadAsync()).ScanSucceeded);

        var activeLibrary = session.Library;
        var invalidRoot = Path.Combine(_root, "unavailable");
        var saveCalls = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => session.SwitchAsync(
            invalidRoot,
            settings,
            () =>
            {
                saveCalls++;
                return settingsStore.SaveAsync(settings);
            }));

        Assert.Equal(0, saveCalls);
        Assert.Same(activeLibrary, session.Library);
        Assert.Equal(Path.GetFullPath(sampleRoot), session.Root);
        Assert.Equal(Path.GetFullPath(sampleRoot), settings.TemplateLibraryFolder);
        Assert.Equal(Path.GetFullPath(sampleRoot), (await settingsStore.LoadAsync()).TemplateLibraryFolder);

        var blocker = Path.Combine(_root, "not-a-directory");
        File.WriteAllText(blocker, "block");
        var failingStore = new ApplicationSettingsStore(Path.Combine(blocker, "settings.json"));
        await Assert.ThrowsAsync<IOException>(() => session.SwitchAsync(
            _root,
            settings,
            () => failingStore.SaveAsync(settings)));

        Assert.Same(activeLibrary, session.Library);
        Assert.Equal(Path.GetFullPath(sampleRoot), session.Root);
        Assert.Equal(Path.GetFullPath(sampleRoot), settings.TemplateLibraryFolder);
        Assert.Equal(Path.GetFullPath(sampleRoot), (await settingsStore.LoadAsync()).TemplateLibraryFolder);
    }

    [Fact]
    public async Task ReloadCanLoadConfiguredLibraryThatWasUnavailableAtStartup()
    {
        var retryRoot = Path.Combine(_root, "becomes-available");
        using var session = new TemplateLibrarySession();

        await Assert.ThrowsAsync<InvalidDataException>(() => session.LoadValidatedAsync(retryRoot));
        Assert.Null(session.Library);
        Assert.Null(session.Root);

        Directory.CreateDirectory(retryRoot);
        File.WriteAllText(Path.Combine(retryRoot, "library.json"), """
            {"formatVersion":"1.0","layout":{"id":"basic","version":"1.0.0"},
             "theme":{"id":"default","version":"1.0.0"},"runtime":{"id":"scorm12","version":"1.0.0"}}
            """);
        AddPackageAt(retryRoot, "layout", "basic");
        AddPackageAt(retryRoot, "theme", "default");
        AddPackageAt(retryRoot, "runtime", "scorm12");
        AddPackageAt(retryRoot, "template", "recovered");

        var snapshot = await session.LoadValidatedAsync(retryRoot);
        Assert.True(snapshot.ScanSucceeded, string.Join("; ", snapshot.Errors));
        Assert.Equal(Path.GetFullPath(retryRoot), session.Root);
        Assert.Contains(snapshot.Packages, package => package.Identity.Id == "recovered");
    }

    [Fact]
    public async Task PathsAndDuplicateKeysAreRejected()
    {
        var directory = AddPackage("template", "unsafe");
        var metadata = Path.Combine(directory, "metadata.json");
        var json = JsonNode.Parse(File.ReadAllText(metadata))!.AsObject();
        json["files"]!["html"] = "../outside.sbn";
        File.WriteAllText(metadata, json.ToJsonString());
        var duplicate = AddPackage("template", "duplicate-keys");
        var duplicateMetadata = Path.Combine(duplicate, "metadata.json");
        var content = File.ReadAllText(duplicateMetadata);
        File.WriteAllText(duplicateMetadata, content.Replace("\"enabled\":true", "\"enabled\":true,\"enabled\":true"));
        using var library = new TemplateLibrary(_root);
        var snapshot = await library.GetSnapshotAsync();
        Assert.Contains(snapshot.Packages.Single(p => p.Identity.Id == "unsafe").Errors, e => e.Contains("Unsafe"));
        Assert.False(snapshot.Packages.Single(p => p.Identity.Id == "duplicate-keys").MetadataValid);
    }

    [Fact]
    public async Task SymbolicLinksCannotEscapePackageRoot()
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = AddPackage("template", "linked");
        var link = Path.Combine(directory, "page.sbn");
        File.Delete(link);
        File.CreateSymbolicLink(link, Path.Combine(_root, "library.json"));
        using var library = new TemplateLibrary(_root);
        var snapshot = await library.GetSnapshotAsync();
        Assert.Contains(snapshot.Packages.Single(p => p.Identity.Id == "linked").Errors, e => e.Contains("Symbolic links"));
    }

    [Fact]
    public async Task WatcherReloadsChangedFilesAndPublishesANewSnapshot()
    {
        var directory = AddPackage("template", "watched");
        using var library = new TemplateLibrary(_root);
        var before = await library.GetSnapshotAsync();
        File.WriteAllText(Path.Combine(directory, "page.sbn"), "modified page");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!timeout.IsCancellationRequested)
        {
            var current = library.CurrentSnapshot;
            if (current is not null && current.Fingerprint != before.Fingerprint)
            {
                Assert.True(current.ScanSucceeded, string.Join("; ", current.Errors));
                return;
            }
            await Task.Delay(50);
        }
        Assert.Fail("The filesystem watcher did not publish the changed library snapshot.");
    }

    [Fact]
    public async Task BrokenConfigurationAndDependencyRecoveryAreReportedOnReload()
    {
        var template = AddPackage("template", "dependent", dependencies: [Dependency("shared")]);
        using var library = new TemplateLibrary(_root);
        var missing = await library.GetSnapshotAsync();
        Assert.Contains(missing.Packages.Single(p => p.Identity.Id == "dependent").Errors, e => e.Contains("shared"));
        AddPackage("component", "shared");
        var recovered = await library.ReloadAsync();
        Assert.True(recovered.Packages.Single(p => p.Directory == template).MetadataValid);

        File.Delete(Path.Combine(_root, "library.json"));
        var failed = await library.ReloadAsync();
        Assert.False(failed.ScanSucceeded);
        await Assert.ThrowsAsync<InvalidOperationException>(() => library.GetCatalogueJsonAsync());
    }

    [Fact]
    public async Task CaseInsensitiveFileCollisionsAreRejected()
    {
        var directory = AddPackage("template", "files");
        var metadata = Path.Combine(directory, "metadata.json");
        var json = JsonNode.Parse(File.ReadAllText(metadata))!.AsObject();
        json["files"]!["css"] = new JsonArray("page.sbn", "PAGE.SBN");
        File.WriteAllText(metadata, json.ToJsonString());
        using var library = new TemplateLibrary(_root);
        var snapshot = await library.GetSnapshotAsync();
        Assert.Contains(snapshot.Packages.Single(p => p.Identity.Id == "files").Errors, e => e.Contains("colliding"));
    }

    private static object Dependency(string id) => new { kind = "component", id, version = "1.0.0" };

    private string AddPackage(string kind, string id, string version = "1.0.0", object[]? dependencies = null) =>
        AddPackageAt(_root, kind, id, version, dependencies);

    private static string AddPackageAt(
        string root, string kind, string id, string version = "1.0.0", object[]? dependencies = null)
    {
        var directory = Path.Combine(root, kind + "s", id, version);
        Directory.CreateDirectory(directory);
        object files = kind switch
        {
            "template" => new
            {
                html = "page.sbn", schema = "schema.json", thumbnail = "thumbnail.png",
                examples = new { standard = "standard.json", minimal = "minimal.json", extensive = "extensive.json", invalid = "invalid.json" }
            },
            "component" => new { html = "page.sbn", schema = "schema.json", example = "standard.json" },
            "layout" => new { html = "page.sbn" },
            "theme" => new { css = new[] { "theme.css" } },
            "runtime" => new { js = new[] { "runtime.js" } },
            _ => throw new ArgumentException("Unsupported kind", nameof(kind))
        };
        var metadata = new { formatVersion = "1.0", kind, id, version, name = id, description = "Example",
            enabled = true, files, dependencies = dependencies ?? [] };
        File.WriteAllText(Path.Combine(directory, "metadata.json"), JsonSerializer.Serialize(metadata));
        foreach (var file in new[] { "page.sbn", "schema.json", "thumbnail.png", "standard.json", "minimal.json",
                     "extensive.json", "invalid.json", "theme.css", "runtime.js" })
            File.WriteAllText(Path.Combine(directory, file), file.EndsWith(".json") ? "{}" : "content");
        return directory;
    }
}

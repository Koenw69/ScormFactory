using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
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

    private static string Project(string content) => """
        {"schemaVersion":"1.1","course":{"title":"Course","identifier":"course","language":"en"},
         "pages":[{"id":"one","templateId":"INF-01","templateVersion":"1.0.0","content":CONTENT}]}
        """.Replace("CONTENT", content, StringComparison.Ordinal);

    private string Fixture(string file) => File.ReadAllText(Path.Combine(
        _library, "templates", "INF-01", "1.0.0", file));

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
        Assert.True((await library.GetValidationResultsAsync()).Single().Eligible);
        File.Delete(Path.Combine(template.Directory, "validation.json"));
        var missing = await library.GetValidationResultsAsync();
        Assert.False(missing.Single().Eligible);
        Assert.Contains(missing.Single().Errors, e => e.Contains("evidence"));
        var checks = new Dictionary<string, object>();
        foreach (var name in new[] { "javascript", "accessibility", "responsive", "runtime" })
            checks[name] = new { passed = true, tool = "test harness", version = "1" };
        File.WriteAllText(Path.Combine(template.Directory, "validation.json"), JsonSerializer.Serialize(new
        {
            formatVersion = "1.0", snapshotFingerprint = snapshot.Fingerprint, checks
        }));
        using var catalogue = JsonDocument.Parse(await library.GetCatalogueJsonAsync());
        var entry = Assert.Single(catalogue.RootElement.GetProperty("templates").EnumerateArray());
        Assert.Equal("INF-01", entry.GetProperty("id").GetString());
        Assert.Equal("object", entry.GetProperty("schema").GetProperty("type").GetString());

        File.AppendAllText(Path.Combine(template.Directory, "page.sbn"), "\n<p>changed</p>");
        var stale = await library.GetValidationResultsAsync();
        Assert.False(stale.Single().Eligible);
        Assert.Contains(stale.Single().Errors, e => e.Contains("stale"));
        using var after = JsonDocument.Parse(await library.GetCatalogueJsonAsync());
        Assert.Empty(after.RootElement.GetProperty("templates").EnumerateArray());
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
        Assert.Contains((await library.GetValidationResultsAsync()).Single().Errors, error => error.Contains("disabled"));
        json["enabled"] = true;
        File.WriteAllText(metadata, json.ToJsonString());
        File.WriteAllText(Path.Combine(template.Directory, "tests", "invalid.json"), Fixture("examples/minimal.json"));
        var result = (await library.GetValidationResultsAsync()).Single();
        Assert.False(result.Eligible);
        Assert.Contains(result.Errors, error => error.Contains("accepts its invalid fixture"));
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

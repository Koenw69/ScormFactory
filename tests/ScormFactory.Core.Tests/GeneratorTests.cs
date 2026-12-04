using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class GeneratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sf-" + Guid.NewGuid().ToString("N"));
    private readonly string _templates;
    private readonly string _output;

    public GeneratorTests()
    {
        _templates = Path.Combine(_root, "templates");
        _output = Path.Combine(_root, "out");
        Directory.CreateDirectory(_output);
        var samples = Path.Combine(AppContext.BaseDirectory, "Samples", "Templates");
        Directory.CreateDirectory(Path.Combine(_templates, "assets"));
        File.Copy(Path.Combine(samples, "text-page.html"), Path.Combine(_templates, "text-page.html"));
        foreach (var a in CourseGenerator.SharedAssets)
            File.Copy(Path.Combine(samples, "assets", a), Path.Combine(_templates, "assets", a));
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static string SampleJson() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "sample-course.json"));

    private static string Json(params (string id, string title)[] pages)
    {
        var list = pages.Select(p => new
        {
            id = p.id,
            templateId = "text-page",
            content = new { title = p.title, introduction = "i", body = "b" }
        });
        return JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            course = new { title = "T", identifier = "t", language = "en" },
            pages = list
        });
    }

    private Task<GenerationResult> Gen(string json) => new CourseGenerator().GenerateAsync(json, _templates, _output);

    [Fact]
    public async Task SharedPreviewRendererProducesTheSamePagesAndAssetsAsExport()
    {
        var json = SampleJson();
        var rendered = await new CourseRenderService().RenderAsync(json, _templates);
        var generated = await Gen(json);

        Assert.True(rendered.Success, string.Join("; ", rendered.Errors));
        Assert.True(generated.Success, string.Join("; ", generated.Errors));
        Assert.Equal(
            new[] { "index.html", "summary.html" },
            rendered.Pages.Select(page => page.FileName).ToArray());
        foreach (var page in rendered.Pages)
            Assert.Equal(page.Html, await File.ReadAllTextAsync(Path.Combine(generated.VersionFolder!, page.FileName)));
        foreach (var (name, bytes) in rendered.Assets)
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(generated.VersionFolder!, name)));
    }

    [Fact]
    public async Task TemplateCatalogReportsAvailabilityAndRequiredContentFields()
    {
        var catalog = new TemplateCatalog();
        var info = await catalog.GetInfoAsync(_templates, "text-page");
        var missing = await catalog.GetInfoAsync(_templates, "missing");

        Assert.True(info.IsAvailable);
        Assert.Contains("text-page", info.AvailableTemplateIds);
        Assert.Contains("title", info.RequiredContentFields);
        Assert.Contains("body", info.RequiredContentFields);
        Assert.Null(info.Error);
        Assert.False(missing.IsAvailable);
        Assert.Contains("not available", missing.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProjectValidationReportsReadinessWithoutGeneratingCourseFiles()
    {
        var json = SampleJson();
        var projectPath = Path.Combine(_root, "course.json");
        await File.WriteAllTextAsync(projectPath, json);
        var project = new OpenProject(
            projectPath, CourseParser.Parse(json), json, _output)
        {
            OriginalJson = json
        };
        var validator = new ProjectValidator();

        var valid = await validator.ValidateAsync(project, _templates);
        var missingOutput = await validator.ValidateAsync(project with { OutputFolder = null }, _templates);
        var unavailableOutput = await validator.ValidateAsync(
            project with { OutputFolder = Path.Combine(_root, "missing-output") }, _templates);
        var unsafeOutput = await validator.ValidateAsync(project with { OutputFolder = _templates }, _templates);
        var missingTemplates = await validator.ValidateAsync(project, Path.Combine(_root, "missing-templates"));
        var invalidJson = await validator.ValidateAsync(project with { Json = "{ invalid" }, _templates);
        var missingTemplateJson = json.Replace("\"text-page\"", "\"missing-template\"", StringComparison.Ordinal);
        var missingTemplate = await validator.ValidateAsync(project with { Json = missingTemplateJson }, _templates);

        Assert.True(valid.IsValid, string.Join("; ", valid.Errors));
        Assert.Equal(project.Course.Pages.Count, valid.PageStatuses.Count);
        Assert.All(valid.PageStatuses.Values, status => Assert.StartsWith("Valid", status));
        Assert.Contains("An output folder is not selected.", missingOutput.Errors);
        Assert.Contains(unavailableOutput.Errors, error => error.Contains("Output folder is unavailable", StringComparison.Ordinal));
        Assert.Contains("The output folder must not be the template folder or inside it.", unsafeOutput.Errors);
        Assert.Contains(missingTemplates.Errors, error => error.Contains("template folder", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(invalidJson.Errors, error => error.Contains("Invalid JSON", StringComparison.Ordinal));
        Assert.Contains("Invalid", missingTemplate.PageStatuses.Values);
        Assert.Equal(json, await File.ReadAllTextAsync(projectPath));
        Assert.Empty(Directory.GetFileSystemEntries(_output));
    }

    [Fact]
    public async Task GeneratesTwoSeparatePagesWithLinks()
    {
        var r = await Gen(SampleJson());
        Assert.True(r.Success, string.Join("; ", r.Errors));
        var dir = r.VersionFolder!;
        Assert.Equal(
            new[] { "course-metadata.json", "course.js", "index.html", "styles.css", "summary.html" },
            Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.StartsWith("version-", Path.GetFileName(dir));

        var index = File.ReadAllText(Path.Combine(dir, "index.html"));
        var summary = File.ReadAllText(Path.Combine(dir, "summary.html"));
        Assert.Contains("href=\"summary.html\"", index);
        Assert.DoesNotContain("Previous", index);
        Assert.Contains("href=\"index.html\"", summary);
        Assert.DoesNotContain("class=\"nav-link nav-next\"", summary);
        Assert.Contains("Finish course", summary);
        Assert.Contains("Page 1 of 2", index);
        Assert.Contains("Page 2 of 2", summary);
        Assert.Contains("<html lang=\"en\">", index);

        foreach (var page in new[] { index, summary })
        {
            Assert.Contains("href=\"styles.css\"", page);
            Assert.Contains("src=\"course.js\"", page);
            Assert.DoesNotContain("{{", page);
            Assert.DoesNotContain("://", page);
            Assert.DoesNotContain("..", page);
        }
        Assert.True(File.Exists(Path.Combine(dir, "styles.css")));

        var meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "course-metadata.json"))).RootElement;
        Assert.Equal("index.html", meta.GetProperty("pages")[0].GetProperty("file").GetString());
        Assert.Equal("summary.html", meta.GetProperty("pages")[1].GetProperty("file").GetString());
    }

    [Fact]
    public async Task CreatesScorm12ZipWithRootManifestAndSingleScoResource()
    {
        var generated = await Gen(SampleJson());
        Assert.True(generated.Success, string.Join("; ", generated.Errors));
        var packagePath = Path.Combine(_output, "course-scorm12.zip");

        Assert.Equal(packagePath, Scorm12Packager.CreatePackage(generated.VersionFolder!, packagePath));
        Assert.Equal(packagePath, Scorm12Packager.CreatePackage(generated.VersionFolder!, packagePath));

        using var archive = ZipFile.OpenRead(packagePath);
        Assert.Contains(archive.Entries, entry => entry.FullName == "imsmanifest.xml");
        Assert.Contains(archive.Entries, entry => entry.FullName == "index.html");
        Assert.Contains(archive.Entries, entry => entry.FullName == "summary.html");
        Assert.Contains(archive.Entries, entry => entry.FullName == "course.js");

        using var manifestStream = archive.GetEntry("imsmanifest.xml")!.Open();
        var manifest = XDocument.Load(manifestStream);
        XNamespace imscp = "http://www.imsproject.org/xsd/imscp_rootv1p1p2";
        XNamespace adlcp = "http://www.adlnet.org/xsd/adlcp_rootv1p2";
        Assert.Equal("1.2", manifest.Root!.Element(imscp + "metadata")!.Element(imscp + "schemaversion")!.Value);
        var resource = manifest.Root.Element(imscp + "resources")!.Element(imscp + "resource")!;
        Assert.Equal("sco", resource.Attribute(adlcp + "scormtype")!.Value);
        Assert.Equal("index.html", resource.Attribute("href")!.Value);
        Assert.Equal("summary.html", resource.Elements(imscp + "file").Single(e => e.Attribute("href")!.Value == "summary.html").Attribute("href")!.Value);
    }

    [Fact]
    public async Task AdditionalJavaScriptAssetsAreCopiedAndDeclaredInPackage()
    {
        File.WriteAllText(Path.Combine(_templates, "assets", "scorm.js"), "window.scormLoaded = true;");
        File.WriteAllText(Path.Combine(_templates, "assets", "other.js"), "window.otherLoaded = true;");
        var templatePath = Path.Combine(_templates, "text-page.html");
        File.WriteAllText(templatePath, File.ReadAllText(templatePath).Replace(
            "<script src=\"course.js\" defer></script>",
            "<script src=\"course.js\" defer></script>\n  <script src=\"scorm.js\" defer></script>"));

        var generated = await Gen(SampleJson());
        Assert.True(generated.Success, string.Join("; ", generated.Errors));
        Assert.Contains("src=\"scorm.js\"", File.ReadAllText(generated.IndexPath!));
        Assert.Equal("window.scormLoaded = true;", File.ReadAllText(Path.Combine(generated.VersionFolder!, "scorm.js")));
        var packagePath = Path.Combine(_output, "course.zip");
        Scorm12Packager.CreatePackage(generated.VersionFolder!, packagePath);

        using var archive = ZipFile.OpenRead(packagePath);
        using var manifestStream = archive.GetEntry("imsmanifest.xml")!.Open();
        var manifest = XDocument.Load(manifestStream);
        XNamespace imscp = "http://www.imsproject.org/xsd/imscp_rootv1p1p2";
        var files = manifest.Descendants(imscp + "file").Select(e => e.Attribute("href")!.Value).ToArray();
        foreach (var name in new[] { "scorm.js", "other.js" })
        {
            Assert.NotNull(archive.GetEntry(name));
            Assert.Contains(name, files);
        }
    }

    [Fact]
    public async Task CaseInsensitiveAssetCollisionFailsBeforeWriting()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return;

        File.WriteAllText(Path.Combine(_templates, "assets", "COURSE.JS"), "other");
        var result = await Gen(SampleJson());
        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Contains("collides"));
        Assert.Empty(Directory.GetDirectories(_output));
    }

    [Fact]
    public async Task MiddlePageHasPreviousAndNext_SinglePageOnlyFinish()
    {
        var r = await Gen(Json(("a", "A"), ("b", "B"), ("c", "C")));
        var mid = File.ReadAllText(Path.Combine(r.VersionFolder!, "b.html"));
        Assert.Contains("href=\"index.html\"", mid);
        Assert.Contains("href=\"c.html\"", mid);
        Assert.DoesNotContain("Finish course", mid);

        var single = await Gen(Json(("only", "A")));
        var html = File.ReadAllText(Path.Combine(single.VersionFolder!, "index.html"));
        Assert.Contains("Finish course", html);
        Assert.DoesNotContain("nav-link", html);
    }

    [Fact]
    public async Task ContentIsEncodedAndPlaceholdersStayLiteral()
    {
        var json = Json(("a", "<script>alert(1)</script> {{system.courseTitle}} & {{content.body}}"));
        var r = await Gen(json);
        Assert.True(r.Success);
        var html = File.ReadAllText(Path.Combine(r.VersionFolder!, "index.html"));
        Assert.DoesNotContain("<script>alert", html);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; {{system.courseTitle}} &amp; {{content.body}}", html);
    }

    [Fact]
    public async Task MissingTemplateAndMissingContentFail()
    {
        var r = await Gen(Json(("a", "A")).Replace("text-page", "nope"));
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Contains("'nope'"));

        var r2 = await Gen(Json(("a", "A")).Replace("\"body\"", "\"other\""));
        Assert.False(r2.Success);
        Assert.Contains(r2.Errors, e => e.Contains("'body'"));
        Assert.Empty(Directory.GetDirectories(_output));
    }

    [Fact]
    public async Task UnusedContentFieldWarns()
    {
        var r = await Gen(Json(("a", "A")).Replace("\"body\"", "\"extra\":\"x\",\"body\""));
        Assert.True(r.Success);
        Assert.Contains(r.Warnings, w => w.Contains("'extra'"));
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("a", "index")]
    [InlineData("a", "b", "B")]
    public async Task DuplicateIdsAndCollisionsRejected(params string[] ids)
    {
        var pages = ids.Select(i => (i, "T")).ToArray();
        var r = await Gen(Json(pages));
        Assert.False(r.Success);
        Assert.Empty(Directory.GetDirectories(_output));
    }

    [Fact]
    public async Task CaseInsensitiveCollisionWithIndexRejected()
    {
        var r = await Gen(Json(("a", "A"), ("INDEX", "B")));
        Assert.False(r.Success);
        Assert.Contains(r.Errors, e => e.Contains("collides"));
    }

    [Fact]
    public async Task PreviousVersionsUnchangedAndNewFolderEachTime()
    {
        var first = await Gen(SampleJson());
        var before = File.ReadAllText(Path.Combine(first.VersionFolder!, "index.html"));
        var second = await Gen(SampleJson());
        Assert.NotEqual(first.VersionFolder, second.VersionFolder);
        Assert.Equal(before, File.ReadAllText(Path.Combine(first.VersionFolder!, "index.html")));
        Assert.Equal(2, Directory.GetDirectories(_output).Length);
    }

    [Fact]
    public async Task FailedGenerationNeverSucceedsAndKeepsExistingFiles()
    {
        File.WriteAllText(Path.Combine(_output, "keep.txt"), "x");
        var r = await Gen("{ not json");
        Assert.False(r.Success);
        Assert.Null(r.IndexPath);
        Assert.True(File.Exists(Path.Combine(_output, "keep.txt")));
        Assert.Empty(Directory.GetDirectories(_output));
    }

    [Fact]
    public async Task OutputInsideTemplateFolderRejected()
    {
        var inner = Path.Combine(_templates, "out");
        Directory.CreateDirectory(inner);
        var r1 = await new CourseGenerator().GenerateAsync(SampleJson(), _templates, inner);
        var r2 = await new CourseGenerator().GenerateAsync(SampleJson(), _templates, _templates);
        Assert.False(r1.Success);
        Assert.False(r2.Success);
    }

    [Fact]
    public async Task MissingConfigurationReportedClearly()
    {
        var r = await new CourseGenerator().GenerateAsync(SampleJson(), null, _output);
        Assert.Contains("not configured", r.Errors[0]);
        var r2 = await new CourseGenerator().GenerateAsync(SampleJson(), Path.Combine(_root, "missing"), _output);
        Assert.False(r2.Success);
    }

    [Fact]
    public async Task ConcurrentGenerationRejected()
    {
        var gen = new CourseGenerator();
        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => gen.GenerateAsync(SampleJson(), _templates, _output))));
        Assert.Contains(results, r => r.Success);
        Assert.Equal(results.Count(r => r.Success), Directory.GetDirectories(_output).Length);
    }

    [Fact]
    public void ParserRejectsBadInput()
    {
        Assert.Throws<CourseValidationException>(() => CourseParser.Parse(SampleJson().Replace("\"1.0\"", "\"2.0\"")));
        Assert.Throws<CourseValidationException>(() => CourseParser.Parse(SampleJson().Replace("\"language\": \"en\"", "\"language\": \"en\", \"language\": \"nl\"")));
        Assert.Throws<CourseValidationException>(() => CourseParser.Parse(SampleJson().Replace("\"Welcome\"", "5")));
        Assert.Throws<CourseValidationException>(() => CourseParser.Parse(SampleJson().Replace("my-first-course", "bad id")));
        Assert.Throws<CourseValidationException>(() => CourseParser.Parse(SampleJson().Replace("text-page", "../x")));
        Assert.Throws<CourseValidationException>(() => CourseParser.Parse(SampleJson().Replace("\"en\"", "\"en\\\" x\"")));
    }

    [Fact]
    public void TemplateSettingsResolve()
    {
        const string s = "{\"windows\":\"C:\\\\T\",\"macOS\":\"\"}";
        Assert.Equal("C:\\T", TemplateSettings.ResolveFolder(s, true));
        Assert.Null(TemplateSettings.ResolveFolder(s, false));
    }
}

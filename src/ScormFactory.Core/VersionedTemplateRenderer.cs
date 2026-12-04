using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Dom.Events;
using AngleSharp.Html.Parser;
using Json.Schema;
using Scriban;
using Scriban.Runtime;

namespace ScormFactory.Core;

internal sealed class VersionedTemplateRenderer
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly TemplateLibrarySnapshot _snapshot;
    private readonly TemplatePackage _layout;
    private readonly Dictionary<string, byte[]> _assets;
    private readonly Dictionary<string, byte[]> _baseAssets;

    public IReadOnlyDictionary<string, byte[]> Assets => _assets;
    public IEnumerable<string> RequiredResources => _baseAssets.Keys;
    public RenderedLibraryVersion LibraryVersion => new(_snapshot.Fingerprint,
        _snapshot.Selections.ToDictionary(selection => selection.Key, selection =>
        {
            var package = Resolve(_snapshot, selection.Value);
            return new RenderedPackageVersion(package.Identity.Id, package.Identity.Version, package.Fingerprint);
        }, StringComparer.Ordinal));

    private VersionedTemplateRenderer(TemplateLibrarySnapshot snapshot, TemplatePackage layout,
        Dictionary<string, byte[]> assets)
    {
        _snapshot = snapshot;
        _layout = layout;
        _assets = assets;
        _baseAssets = new Dictionary<string, byte[]>(assets, StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<VersionedTemplateRenderer> LoadAsync(string folder, CancellationToken cancellationToken)
    {
        using var library = new TemplateLibrary(folder);
        var snapshot = await library.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return FromSnapshot(snapshot);
    }

    public static VersionedTemplateRenderer FromSnapshot(TemplateLibrarySnapshot snapshot)
    {
        if (!snapshot.ScanSucceeded) throw new CourseValidationException(snapshot.Errors);
        var layout = Resolve(snapshot, snapshot.Selections["layout"]);
        var theme = Resolve(snapshot, snapshot.Selections["theme"]);
        var runtime = Resolve(snapshot, snapshot.Selections["runtime"]);
        if (new[] { layout, theme, runtime }.Any(package => package.Dependencies.Length != 0))
            throw new CourseValidationException(new[] { "Layout, theme, or runtime components require Phase 3." });
        var assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        AddAssets(assets, layout);
        AddAssets(assets, theme);
        AddAssets(assets, runtime);
        return new VersionedTemplateRenderer(snapshot, layout, assets);
    }

    public void ValidateFixtures(TemplatePackage template)
    {
        var system = new Dictionary<string, string>
        {
            ["courseTitle"] = "Validation course",
            ["language"] = "en",
            ["pagePosition"] = "Page 1 of 1",
            [TemplateRenderer.TrustedHtmlSystemKey] = NavigationBuilder.Build(["index.html"], 0)
        };
        foreach (var name in new[] { "standard", "minimal", "extensive", "invalid" })
        {
            using var document = JsonDocument.Parse(Text(template, "examples." + name));
            var content = document.RootElement.Clone();
            var page = new CoursePage("validation", template.Identity.Id, new Dictionary<string, string>())
            {
                TemplateVersion = template.Identity.Version,
                StructuredContent = content
            };
            if (name == "invalid")
            {
                try { Render(page, system); }
                catch (CourseValidationException ex) when (ex.Errors.Any(error => error.Contains("Content does not match", StringComparison.Ordinal)))
                {
                    continue;
                }
                throw new CourseValidationException(new[] { $"Template '{template.Identity}' accepts its invalid fixture." });
            }
            var html = Render(page, system).Html;
            ValidateOutput(html, _assets.Keys.Append("index.html"), page.Id, RequiredResources);
        }
    }

    public RenderedPage Render(CoursePage page, IReadOnlyDictionary<string, string> system)
    {
        var template = Resolve(_snapshot, new TemplatePackageIdentity("template", page.TemplateId, page.TemplateVersion!));
        if (template.Dependencies.Length != 0)
            throw Error(page, "Components are not supported until Phase 3.");
        var pageAssets = new Dictionary<string, byte[]>(_baseAssets, StringComparer.OrdinalIgnoreCase);
        AddAssets(pageAssets, template);
        AddAssets(_assets, template);
        var schemaText = Text(template, "schema");
        using var schemaDocument = JsonDocument.Parse(schemaText);
        CheckSchema(schemaDocument.RootElement);
        EvaluationResults result;
        try
        {
            var schema = JsonSchema.FromText(schemaText);
            result = schema.Evaluate(page.StructuredContent, new EvaluationOptions { OutputFormat = OutputFormat.List });
        }
        catch (Exception ex) when (ex is JsonSchemaException or RefResolutionException or JsonException)
        {
            throw Error(page, $"Invalid template schema: {ex.Message}");
        }
        if (!result.IsValid)
        {
            var diagnostics = result.Details?.Where(detail => !detail.IsValid && detail.Errors is not null)
                .SelectMany(detail => detail.Errors!.Select(error => $"{detail.InstanceLocation}: {error.Value}")).ToArray() ?? [];
            throw Error(page, "Content does not match the template schema. " + string.Join(" ", diagnostics));
        }

        var content = new ScriptObject();
        if (schemaDocument.RootElement.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
            foreach (var property in properties.EnumerateObject()) content.SetValue(property.Name, null, false);
        foreach (var property in page.StructuredContent.EnumerateObject())
            content.SetValue(property.Name, ToScriptValue(property.Value), false);
        var pageGlobals = new ScriptObject();
        pageGlobals.SetValue("content", content, true);
        var pageHtml = RenderTemplate(Text(template, "html"), template, pageGlobals);

        var systemObject = new ScriptObject();
        systemObject.SetValue("course_title", WebUtility.HtmlEncode(system["courseTitle"]), true);
        systemObject.SetValue("language", WebUtility.HtmlEncode(system["language"]), true);
        systemObject.SetValue("page_position", WebUtility.HtmlEncode(system["pagePosition"]), true);
        var layoutGlobals = new ScriptObject();
        layoutGlobals.SetValue("system", systemObject, true);
        layoutGlobals.SetValue("page_html", pageHtml, true);
        layoutGlobals.SetValue("navigation", system[TemplateRenderer.TrustedHtmlSystemKey], true);
        layoutGlobals.SetValue("stylesheets", string.Join("\n", pageAssets.Keys
            .Where(name => Path.GetExtension(name).Equals(".css", StringComparison.OrdinalIgnoreCase))
            .Select(name => $"<link rel=\"stylesheet\" href=\"{WebUtility.HtmlEncode(name)}\">")), true);
        layoutGlobals.SetValue("scripts", string.Join("\n", pageAssets.Keys
            .Where(name => Path.GetExtension(name).Equals(".js", StringComparison.OrdinalIgnoreCase))
            .Select(name => $"<script src=\"{WebUtility.HtmlEncode(name)}\" defer></script>")), true);
        var html = RenderTemplate(Text(_layout, "html"), _layout, layoutGlobals);
        return new RenderedPage(html, page.Content.Keys.ToHashSet(StringComparer.Ordinal));
    }

    public static void ValidateOutput(string html, IEnumerable<string> allowedFiles, string pageId,
        IEnumerable<string> requiredResources)
    {
        var errors = new List<string>();
        var parser = new HtmlParser();
        parser.Error += (_, error) =>
            errors.Add(error is HtmlErrorEvent parseError ? $"HTML parse error: {parseError.Message}." : "HTML parse error.");
        var document = parser.ParseDocument(html);
        if (document.Doctype is null || document.DocumentElement is null ||
            string.IsNullOrWhiteSpace(document.DocumentElement.GetAttribute("lang")) ||
            document.QuerySelector("title") is null || document.QuerySelector("main") is null ||
            document.QuerySelector("meta[name=viewport]") is null ||
            document.QuerySelector("main h1") is null ||
            document.QuerySelector("nav.course-nav") is null ||
            document.QuerySelector(".completion-status[role=status]") is null)
            errors.Add("Output must have a doctype, language, title, viewport, main heading, navigation, and completion status.");
        var allowed = allowedFiles.ToHashSet(StringComparer.Ordinal);
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in document.All)
        {
            if (element.LocalName is "style" or "iframe" or "object" or "embed" or "base" or "form")
                errors.Add($"Unsupported output element '{element.LocalName}'.");
            if (element.LocalName == "meta" && element.HasAttribute("http-equiv"))
                errors.Add("HTTP-equivalent metadata is not permitted.");
            if (element.LocalName == "script" && (element.HasAttribute("src") == false || !string.IsNullOrWhiteSpace(element.TextContent)))
                errors.Add("Inline scripts are not permitted.");
            foreach (var attribute in element.Attributes)
            {
                if (attribute.Name.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                    attribute.Name is "style" or "srcdoc" or "srcset" or "action" or "formaction" or "poster")
                    errors.Add($"Unsupported output attribute '{attribute.Name}'.");
                if (attribute.Name is not ("src" or "href")) continue;
                var target = attribute.Value;
                if (target.StartsWith('#') && document.GetElementById(target[1..]) is not null) continue;
                if (target.Contains('/') || target.Contains('\\') || target.Contains(':') || target.Contains('%') ||
                    target.Contains('?') || target.Contains('#') || !allowed.Contains(target))
                    errors.Add($"Unresolved or unsafe output reference '{target}'.");
                else referenced.Add(target);
            }
        }
        foreach (var resource in requiredResources)
        {
            var linked = Path.GetExtension(resource).Equals(".css", StringComparison.OrdinalIgnoreCase)
                ? document.QuerySelectorAll("link[href]").Any(element =>
                    element.GetAttribute("href") == resource &&
                    (element.GetAttribute("rel") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Contains("stylesheet", StringComparer.OrdinalIgnoreCase))
                : document.QuerySelectorAll("script[src]").Any(element => element.GetAttribute("src") == resource);
            if (!referenced.Contains(resource) || !linked)
                errors.Add($"Required resource '{resource}' is not loaded by the layout.");
        }
        if (errors.Count != 0) throw new CourseValidationException(errors.Select(error => $"Page '{pageId}': {error}").ToArray());
    }

    private static string RenderTemplate(string source, TemplatePackage package, ScriptObject globals)
    {
        var parsed = Template.Parse(source, package.Directory);
        if (parsed.HasErrors)
            throw new CourseValidationException(parsed.Messages.Select(message => $"Template '{package.Identity}': {message}").ToArray());
        var context = new TemplateContext(new ScriptObject()) { StrictVariables = true, EnableRelaxedMemberAccess = false, LoopLimit = 10000 };
        context.PushGlobal(globals);
        try { return parsed.Render(context); }
        catch (Scriban.Syntax.ScriptRuntimeException ex)
        {
            throw new CourseValidationException(new[] { $"Template '{package.Identity}': {ex.Message}" });
        }
    }

    private static object? ToScriptValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => WebUtility.HtmlEncode(element.GetString()),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.Null => null,
        JsonValueKind.Array => new ScriptArray(element.EnumerateArray().Select(ToScriptValue)),
        JsonValueKind.Object => ToScriptObject(element),
        _ => throw new InvalidDataException("Unsupported JSON content value.")
    };

    private static ScriptObject ToScriptObject(JsonElement element)
    {
        var result = new ScriptObject();
        foreach (var property in element.EnumerateObject())
            result.SetValue(property.Name, ToScriptValue(property.Value), true);
        return result;
    }

    private static void CheckSchema(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("$schema", out var dialect) ||
            dialect.ValueKind != JsonValueKind.String || dialect.GetString() != "https://json-schema.org/draft/2020-12/schema")
            throw new CourseValidationException(new[] { "Template schema must declare JSON Schema Draft 2020-12." });
        CheckReferences(schema);
    }

    private static void CheckReferences(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name is "$ref" or "$dynamicRef" &&
                    (property.Value.ValueKind != JsonValueKind.String || !property.Value.GetString()!.StartsWith('#')))
                    throw new CourseValidationException(new[] { "Template schema references must be local fragments." });
                if (property.Name == "$id")
                    throw new CourseValidationException(new[] { "Template schema must not declare external identifiers." });
                CheckReferences(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CheckReferences(item);
    }

    private static TemplatePackage Resolve(TemplateLibrarySnapshot snapshot, TemplatePackageIdentity identity)
    {
        var matches = snapshot.Packages.Where(p =>
            string.Equals(p.Identity.Kind, identity.Kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.Identity.Id, identity.Id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.Identity.Version, identity.Version, StringComparison.Ordinal)).Take(2).ToArray();
        if (matches.Length != 1 || !matches[0].Enabled || !matches[0].MetadataValid)
            throw new CourseValidationException(new[] { $"Package '{identity}' is missing, disabled, or invalid." });
        return matches[0];
    }

    private static string Text(TemplatePackage package, string key) =>
        Utf8.GetString(package.FileContents[package.Files[key][0]].AsSpan());

    private static void AddAssets(Dictionary<string, byte[]> assets, TemplatePackage package)
    {
        foreach (var key in new[] { "css", "js" })
        {
            if (!package.Files.TryGetValue(key, out var files)) continue;
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                var bytes = package.FileContents[file].ToArray();
                if (key == "css" && Regex.IsMatch(Utf8.GetString(bytes), @"@import\b|url\s*\(", RegexOptions.IgnoreCase))
                    throw new CourseValidationException(new[] { $"Stylesheet '{name}' contains unsupported external references." });
                if (assets.TryGetValue(name, out var existing))
                {
                    var existingName = assets.Keys.First(key => key.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (existingName != name || !existing.SequenceEqual(bytes))
                        throw new CourseValidationException(new[] { $"Asset '{name}' has a conflicting name or contents." });
                }
                assets[name] = bytes;
            }
        }
    }

    private static CourseValidationException Error(CoursePage page, string message) =>
        new(new[] { $"Page '{page.Id}', template '{page.TemplateId}@{page.TemplateVersion}': {message}" });
}

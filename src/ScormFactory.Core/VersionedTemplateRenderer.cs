using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    private readonly IReadOnlyList<TemplatePackage> _sharedComponentRoots;
    private readonly Dictionary<string, TemplatePackage> _usedPackages = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, byte[]> Assets => _assets;
    public RenderedLibraryVersion LibraryVersion
    {
        get
        {
            var packages = new Dictionary<string, RenderedPackageVersion>(StringComparer.Ordinal);
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var selection in _snapshot.Selections)
            {
                var package = Resolve(_snapshot, selection.Value);
                if (_usedPackages.ContainsKey(IdentityKey(package.Identity)))
                {
                    packages[selection.Key] = new RenderedPackageVersion(package.Identity.Id, package.Identity.Version, package.Fingerprint);
                    selected.Add(IdentityKey(package.Identity));
                }
            }
            foreach (var package in _usedPackages.Values)
                if (!selected.Contains(IdentityKey(package.Identity)))
                    packages[IdentityKey(package.Identity)] =
                        new RenderedPackageVersion(package.Identity.Id, package.Identity.Version, package.Fingerprint);
            return new RenderedLibraryVersion(_snapshot.Fingerprint, packages);
        }
    }

    private VersionedTemplateRenderer(TemplateLibrarySnapshot snapshot, TemplatePackage layout,
        Dictionary<string, byte[]> assets, IReadOnlyList<TemplatePackage> sharedComponentRoots)
    {
        _snapshot = snapshot;
        _layout = layout;
        _assets = assets;
        _baseAssets = new Dictionary<string, byte[]>(assets, StringComparer.OrdinalIgnoreCase);
        _sharedComponentRoots = sharedComponentRoots;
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
        var sharedRoots = new[] { layout, theme, runtime };
        var sharedComponents = ResolveComponentClosure(snapshot, sharedRoots);
        var assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in sharedRoots.Concat(sharedComponents))
            AddAssets(assets, package);
        var renderer = new VersionedTemplateRenderer(snapshot, layout, assets, sharedRoots);
        foreach (var package in sharedRoots.Concat(sharedComponents))
            renderer.TrackPackage(package);
        renderer.ValidateComponentExamples(sharedComponents);
        return renderer;
    }

    public void ValidateFixtures(TemplatePackage template)
    {
        var system = new Dictionary<string, string>
        {
            ["courseTitle"] = "Validation course",
            ["language"] = "en",
            ["courseIdentifier"] = "validation-course",
            ["pageId"] = "validation",
            ["quizPageCount"] = "1",
            ["quizPageIds"] = "validation",
            ["pagePosition"] = "Page 1 of 1",
            [TemplateRenderer.TrustedHtmlSystemKey] = NavigationBuilder.Build(["index.html"], 0)
        };
        var templatePackage = Resolve(_snapshot,
            new TemplatePackageIdentity("template", template.Identity.Id, template.Identity.Version));
        ValidateComponentExamples(ResolveComponentClosure(_snapshot, [templatePackage]));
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
                try { Render(page, system, template.Directory); }
                catch (CourseValidationException ex) when (ex.Errors.Any(error => error.Contains("Content does not match", StringComparison.Ordinal)))
                {
                    continue;
                }
                throw new CourseValidationException(new[] { $"Template '{template.Identity}' accepts its invalid fixture." });
            }
            var rendered = Render(page, system, template.Directory);
            ValidateOutput(rendered.Html, _assets.Keys.Append("index.html"), page.Id,
                rendered.RequiredResources ?? Array.Empty<string>());
        }
    }

    public RenderedPage Render(CoursePage page, IReadOnlyDictionary<string, string> system, string? projectFolder)
    {
        var template = Resolve(_snapshot, new TemplatePackageIdentity("template", page.TemplateId, page.TemplateVersion!));
        var templateComponents = ResolveComponentClosure(_snapshot, [template]);
        TrackPackage(template);
        foreach (var component in templateComponents)
            TrackPackage(component);
        var pageAssets = new Dictionary<string, byte[]>(_baseAssets, StringComparer.OrdinalIgnoreCase);
        foreach (var component in templateComponents)
            AddAssets(pageAssets, component);
        AddAssets(pageAssets, template);
        foreach (var (name, bytes) in pageAssets)
            AddAsset(_assets, name, bytes);
        var schemaText = Text(template, "schema");
        using var schemaDocument = JsonDocument.Parse(schemaText);
        CheckSchema(schemaDocument.RootElement);
        ValidateContent(schemaText, page.StructuredContent,
            $"Page '{page.Id}', template '{template.Identity}'");
        if (template.Identity.Id.Equals("QUIZ-01", StringComparison.OrdinalIgnoreCase))
            ValidateQuizChoiceIds(page);

        var content = new ScriptObject();
        if (schemaDocument.RootElement.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
            foreach (var property in properties.EnumerateObject()) content.SetValue(property.Name, null, false);
        foreach (var property in page.StructuredContent.EnumerateObject())
            content.SetValue(property.Name, ToScriptValue(property.Value), false);
        var systemObject = new ScriptObject();
        systemObject.SetValue("course_title", WebUtility.HtmlEncode(system["courseTitle"]), true);
        systemObject.SetValue("language", WebUtility.HtmlEncode(system["language"]), true);
        systemObject.SetValue("page_position", WebUtility.HtmlEncode(system["pagePosition"]), true);
        systemObject.SetValue("course_identifier", WebUtility.HtmlEncode(system["courseIdentifier"]), true);
        systemObject.SetValue("page_id", WebUtility.HtmlEncode(system["pageId"]), true);
        systemObject.SetValue("quiz_page_count", WebUtility.HtmlEncode(system["quizPageCount"]), true);
        systemObject.SetValue("quiz_page_ids", WebUtility.HtmlEncode(system["quizPageIds"]), true);
        var pageGlobals = new ScriptObject();
        pageGlobals.SetValue("content", content, true);
        pageGlobals.SetValue("system", systemObject, true);
        var renderCount = new[] { 0 };
        var componentStack = new List<string>();
        pageGlobals.SetValue("component", ComponentFunctions(page.StructuredContent, template.Dependencies,
            projectFolder, componentStack, renderCount), true);
        var pageHtml = RenderTemplate(Text(template, "html"), template, pageGlobals);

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
        layoutGlobals.SetValue("component", ComponentFunctions(page.StructuredContent,
            _sharedComponentRoots.SelectMany(root => root.Dependencies), projectFolder,
            componentStack, renderCount), true);
        var html = RenderTemplate(Text(_layout, "html"), _layout, layoutGlobals);
        var requiredResources = pageAssets.Keys.Where(name =>
                Path.GetExtension(name).Equals(".css", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(name).Equals(".js", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return new RenderedPage(html, page.Content.Keys.ToHashSet(StringComparer.Ordinal), requiredResources);
    }

    private void ValidateComponentExamples(IEnumerable<TemplatePackage> components)
    {
        foreach (var component in components)
        {
            var existingMedia = _assets.Keys.Where(name => name.StartsWith("media-", StringComparison.Ordinal))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            using var example = JsonDocument.Parse(Text(component, "example"));
            try
            {
                RenderComponentPackage(component, example.RootElement, component.Directory,
                    new List<string>(), [0]);
            }
            finally
            {
                foreach (var name in _assets.Keys.Where(name =>
                             name.StartsWith("media-", StringComparison.Ordinal) && !existingMedia.Contains(name)).ToArray())
                    _assets.Remove(name);
            }
        }
    }

    private ScriptObject ComponentFunctions(JsonElement dataRoot,
        IEnumerable<TemplatePackageIdentity> dependencies, string? projectFolder,
        List<string> stack, int[] renderCount)
    {
        var available = dependencies.ToArray();
        var component = new ScriptObject();
        component.Import("render", (Func<string, string, string>)((identity, inputProperty) =>
            RenderComponent(identity, inputProperty, dataRoot, available, projectFolder, stack, renderCount)));
        return component;
    }

    private string RenderComponent(string identity, string inputProperty, JsonElement dataRoot,
        IReadOnlyCollection<TemplatePackageIdentity> dependencies, string? projectFolder,
        List<string> stack, int[] renderCount)
    {
        if (++renderCount[0] > 10000)
            throw new CourseValidationException(new[] { "Component render limit exceeded." });
        var separator = identity.LastIndexOf('@');
        var identityId = separator > 0 ? identity[..separator] : "";
        var identityVersion = separator > 0 && separator < identity.Length - 1 ? identity[(separator + 1)..] : "";
        var dependency = dependencies.FirstOrDefault(item =>
            item.Id.Equals(identityId, StringComparison.OrdinalIgnoreCase) &&
            item.Version.Equals(identityVersion, StringComparison.Ordinal));
        if (dependency is null)
            throw new CourseValidationException(new[] { $"Component '{identity}' is not a declared dependency." });
        if (dataRoot.ValueKind != JsonValueKind.Object || !dataRoot.TryGetProperty(inputProperty, out var input))
            throw new CourseValidationException(new[] { $"Component '{identity}' requires content property '{inputProperty}'." });
        var package = Resolve(_snapshot, dependency);
        return RenderComponentPackage(package, input, projectFolder, stack, renderCount);
    }

    private string RenderComponentPackage(TemplatePackage package, JsonElement input, string? projectFolder,
        List<string> stack, int[] renderCount)
    {
        var key = IdentityKey(package.Identity);
        if (stack.Contains(key, StringComparer.OrdinalIgnoreCase))
            throw new CourseValidationException(new[]
            {
                $"Circular component render: {string.Join(" -> ", stack.Append(key))}."
            });
        stack.Add(key);
        try
        {
            ValidateContent(Text(package, "schema"), input, $"Component '{package.Identity}'");
            var prepared = ResolveMediaReferences(input, projectFolder);
            var globals = new ScriptObject();
            globals.SetValue("content", ToScriptContent(prepared, Text(package, "schema")), true);
            globals.SetValue("component_instance", renderCount[0], true);
            globals.SetValue("component", ComponentFunctions(prepared, package.Dependencies,
                projectFolder, stack, renderCount), true);
            return RenderTemplate(Text(package, "html"), package, globals);
        }
        finally
        {
            stack.RemoveAt(stack.Count - 1);
        }
    }

    private static object? ToScriptContent(JsonElement input, string schemaText)
    {
        var value = ToScriptValue(input);
        if (value is not ScriptObject content) return value;
        using var schema = JsonDocument.Parse(schemaText);
        if (schema.RootElement.TryGetProperty("properties", out var properties) &&
            properties.ValueKind == JsonValueKind.Object)
            foreach (var property in properties.EnumerateObject())
                if (!content.ContainsKey(property.Name))
                    content.SetValue(property.Name, null, false);
        return content;
    }

    private JsonElement ResolveMediaReferences(JsonElement input, string? projectFolder)
    {
        var node = JsonNode.Parse(input.GetRawText());
        RewriteMediaReferences(node, projectFolder);
        using var document = JsonDocument.Parse(node?.ToJsonString() ?? "null");
        return document.RootElement.Clone();
    }

    private void RewriteMediaReferences(JsonNode? node, string? projectFolder)
    {
        if (node is JsonObject obj)
        {
            foreach (var (name, value) in obj.ToArray())
            {
                if (name == "src" && value is JsonValue jsonValue &&
                    jsonValue.TryGetValue<string>(out var source))
                {
                    if (string.IsNullOrWhiteSpace(projectFolder))
                        throw new CourseValidationException(new[] { "Image media requires a project folder." });
                    obj[name] = CopyMedia(source, projectFolder);
                }
                else RewriteMediaReferences(value, projectFolder);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array) RewriteMediaReferences(item, projectFolder);
        }
    }

    private string CopyMedia(string source, string projectFolder)
    {
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp"))
            throw new CourseValidationException(new[] { $"Image media '{source}' has a disallowed or unsafe file type." });
        if (Path.IsPathRooted(source) || source.Contains('\\') || source.Contains(':') ||
            source.Contains('%') || source.Contains('?') || source.Contains('#') ||
            source.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new CourseValidationException(new[] { $"Image media path '{source}' is unsafe." });

        var root = Path.GetFullPath(projectFolder);
        var path = Path.GetFullPath(Path.Combine(root, source.Replace('/', Path.DirectorySeparatorChar)));
        if (!PathSafety.IsSameOrInside(path, root))
            throw new CourseValidationException(new[] { $"Image media path '{source}' escapes the project folder." });
        var current = root;
        foreach (var segment in Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current))
                throw new CourseValidationException(new[] { $"Image media file '{source}' was not found." });
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new CourseValidationException(new[] { $"Image media path '{source}' cannot contain symbolic links." });
        }
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.Directory) != 0)
            throw new CourseValidationException(new[] { $"Image media path '{source}' is not a regular file." });
        var bytes = File.ReadAllBytes(path);
        if (!HasImageSignature(extension, bytes))
            throw new CourseValidationException(new[] { $"Image media file '{source}' does not match its file type." });

        var name = $"media-{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))}{extension}";
        AddAsset(_assets, name, bytes);
        return name;
    }

    private static bool HasImageSignature(string extension, byte[] bytes) => extension switch
    {
        ".png" => bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
        ".jpg" or ".jpeg" => bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff,
        ".gif" => bytes.AsSpan().StartsWith("GIF87a"u8) || bytes.AsSpan().StartsWith("GIF89a"u8),
        ".webp" => bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) &&
                   bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8),
        _ => false
    };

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
            if (element.LocalName is "style" or "iframe" or "object" or "embed" or "base")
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
        if (matches.Length != 1)
            throw new CourseValidationException(new[] { $"Package '{identity}' is missing or ambiguous." });
        if (!matches[0].Enabled || !matches[0].MetadataValid)
            throw new CourseValidationException(new[]
            {
                $"Package '{identity}' is disabled or invalid. {string.Join(" ", matches[0].Errors)}"
            });
        return matches[0];
    }

    internal static IReadOnlyList<TemplatePackage> ResolveComponentClosure(
        TemplateLibrarySnapshot snapshot, IEnumerable<TemplatePackage> roots)
    {
        var result = new List<TemplatePackage>();
        var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
            Visit(root, []);
        return result;

        void Visit(TemplatePackage package, List<TemplatePackageIdentity> path)
        {
            foreach (var dependency in package.Dependencies)
            {
                var match = snapshot.Packages.Where(item =>
                    string.Equals(item.Identity.Kind, dependency.Kind, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(item.Identity.Id, dependency.Id, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(item.Identity.Version, dependency.Version, StringComparison.Ordinal)).Take(2).ToArray();
                var dependencyPath = path.Append(package.Identity).Append(dependency).ToArray();
                if (match.Length != 1)
                    throw new CourseValidationException(new[]
                    {
                        $"Missing or ambiguous component dependency: {string.Join(" -> ", dependencyPath)}."
                    });
                var component = match[0];
                var key = IdentityKey(component.Identity);
                var cycleAt = path.FindIndex(item => IdentityKey(item).Equals(key, StringComparison.OrdinalIgnoreCase));
                if (cycleAt >= 0)
                    throw new CourseValidationException(new[]
                    {
                        $"Circular component dependency: {string.Join(" -> ", path.Skip(cycleAt).Append(component.Identity))}."
                    });
                if (!component.Enabled || !component.MetadataValid)
                    throw new CourseValidationException(new[]
                    {
                        $"Disabled or invalid component dependency: {string.Join(" -> ", dependencyPath)}. {string.Join(" ", component.Errors)}"
                    });
                if (completed.Contains(key)) continue;
                Visit(component, path.Append(package.Identity).ToList());
                completed.Add(key);
                result.Add(component);
            }
        }
    }

    private static void ValidateContent(string schemaText, JsonElement content, string label)
    {
        try
        {
            using var schemaDocument = JsonDocument.Parse(schemaText);
            CheckSchema(schemaDocument.RootElement);
            var schema = JsonSchema.FromText(schemaText);
            var result = schema.Evaluate(content, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (result.IsValid) return;
            var diagnostics = result.Details?.Where(detail => !detail.IsValid && detail.Errors is not null)
                .SelectMany(detail => detail.Errors!.Select(error =>
                    $"{detail.InstanceLocation}: {error.Value}")).ToArray() ?? [];
            throw new CourseValidationException(new[]
            {
                $"{label} Content does not match its schema. {string.Join(" ", diagnostics)}"
            });
        }

        catch (CourseValidationException) { throw; }
        catch (Exception ex) when (ex is JsonSchemaException or RefResolutionException or JsonException)
        {
            throw new CourseValidationException(new[] { $"{label} has an invalid schema: {ex.Message}" });
        }
    }

    private static void ValidateQuizChoiceIds(CoursePage page)
    {
        var choices = page.StructuredContent.GetProperty("choices");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<string>();
        var index = 0;
        foreach (var choice in choices.EnumerateArray())
        {
            var id = choice.GetProperty("id").GetString()!;
            if (!seen.Add(id))
                errors.Add($"Page '{page.Id}' content.choices[{index}].id duplicates choice ID '{id}'.");
            index++;
        }
        if (errors.Count > 0) throw new CourseValidationException(errors);
    }

    private static string IdentityKey(TemplatePackageIdentity identity) =>
        $"{identity.Kind}/{identity.Id}/{identity.Version}";

    private void TrackPackage(TemplatePackage package) =>
        _usedPackages[IdentityKey(package.Identity)] = package;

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
                AddAsset(assets, name, bytes);
            }
        }
    }

    private static void AddAsset(Dictionary<string, byte[]> assets, string name, byte[] bytes)
    {
        var existingName = assets.Keys.FirstOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existingName is not null)
        {
            if (existingName != name || !assets[existingName].SequenceEqual(bytes))
                throw new CourseValidationException(new[] { $"Asset '{name}' has a conflicting name or contents." });
            return;
        }
        assets.Add(name, bytes);
    }

    private static CourseValidationException Error(CoursePage page, string message) =>
        new(new[] { $"Page '{page.Id}', template '{page.TemplateId}@{page.TemplateVersion}': {message}" });
}

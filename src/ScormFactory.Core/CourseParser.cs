using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScormFactory.Core;

/// <summary>Parses and validates the course JSON contract. Independent of any UI.</summary>
public static class CourseParser
{
    public const string SupportedSchemaVersion = "1.0";
    public const string StructuredSchemaVersion = "1.1";

    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]+$", RegexOptions.Compiled);
    private static readonly Regex LanguagePattern = new("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new("^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)$", RegexOptions.Compiled);

    public static CourseDefinition Parse(string json)
    {
        var errors = new List<string>();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
        }
        catch (JsonException ex)
        {
            throw new CourseValidationException(new[] { $"Invalid JSON: {ex.Message}" });
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new CourseValidationException(new[] { "The JSON root must be an object." });

            var schema = GetString(root, "schemaVersion", "schemaVersion", errors);
            if (schema is not null && schema is not (SupportedSchemaVersion or StructuredSchemaVersion))
                errors.Add($"Unsupported schemaVersion '{schema}'. Supported versions: {SupportedSchemaVersion}, {StructuredSchemaVersion}.");

            if (root.TryGetProperty("projectSettings", out var settings))
            {
                if (settings.ValueKind != JsonValueKind.Object)
                    errors.Add("'projectSettings' must be an object.");
                else if (settings.TryGetProperty("outputFolder", out var output) &&
                         (output.ValueKind != JsonValueKind.String ||
                          string.IsNullOrWhiteSpace(output.GetString())))
                    errors.Add("'projectSettings.outputFolder' must be a non-empty string.");
            }

            string? title = null, identifier = null, language = null;
            if (TryGetObject(root, "course", "course", errors, out var course))
            {
                title = GetString(course, "title", "course.title", errors);
                if (title is not null && title.Trim().Length == 0)
                {
                    errors.Add("course.title must not be empty.");
                }
                identifier = GetString(course, "identifier", "course.identifier", errors);
                if (identifier is not null && !IdPattern.IsMatch(identifier))
                    errors.Add("course.identifier may only contain ASCII letters, numbers, hyphens and underscores.");
                language = GetString(course, "language", "course.language", errors);
                if (language is not null && !LanguagePattern.IsMatch(language))
                    errors.Add($"course.language '{language}' is not a valid language tag (for example 'en' or 'en-GB').");
            }

            var pages = new List<CoursePage>();
            if (!root.TryGetProperty("pages", out var pagesEl))
            {
                errors.Add("Missing required field 'pages'.");
            }
            else if (pagesEl.ValueKind != JsonValueKind.Array)
            {
                errors.Add("'pages' must be an array.");
            }
            else if (pagesEl.GetArrayLength() == 0)
            {
                errors.Add("'pages' must contain at least one page.");
            }
            else
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var index = 0;
                foreach (var pageEl in pagesEl.EnumerateArray())
                {
                    var path = $"pages[{index++}]";
                    var page = ParsePageElement(pageEl, path, errors, schema == StructuredSchemaVersion);
                    if (page is null) continue;
                    if (!seen.Add(page.Id)) errors.Add($"Duplicate page id '{page.Id}'.");
                    pages.Add(page);
                }
            }

            if (errors.Count > 0)
                throw new CourseValidationException(errors);

            return new CourseDefinition(schema!, title!, identifier!, language!, pages);
        }
    }

    public static CoursePage ParsePage(string json, string schemaVersion = SupportedSchemaVersion)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
        }
        catch (JsonException ex)
        {
            throw new CourseValidationException(new[] { $"Invalid page JSON: {ex.Message}" });
        }

        using (document)
        {
            var errors = new List<string>();
            if (schemaVersion is not (SupportedSchemaVersion or StructuredSchemaVersion))
                throw new CourseValidationException(new[] { $"Unsupported schemaVersion '{schemaVersion}'." });
            var page = ParsePageElement(document.RootElement, "page", errors, schemaVersion == StructuredSchemaVersion);
            if (errors.Count > 0) throw new CourseValidationException(errors);
            return page!;
        }
    }

    private static CoursePage? ParsePageElement(JsonElement pageEl, string path, List<string> errors, bool structuredProject)
    {
        if (pageEl.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path} must be an object.");
            return null;
        }

        var id = GetString(pageEl, "id", $"{path}.id", errors);
        if (id is not null && !IdPattern.IsMatch(id))
            errors.Add($"{path}.id '{id}' may only contain ASCII letters, numbers, hyphens and underscores.");

        var templateId = GetString(pageEl, "templateId", $"{path}.templateId", errors);
        if (templateId is not null && !IdPattern.IsMatch(templateId))
            errors.Add($"{path}.templateId '{templateId}' may only contain ASCII letters, numbers, hyphens and underscores.");

        string? templateVersion = null;
        if (pageEl.TryGetProperty("templateVersion", out _))
        {
            if (!structuredProject)
                errors.Add($"{path}.templateVersion requires schemaVersion '{StructuredSchemaVersion}'.");
            else
            {
                templateVersion = GetString(pageEl, "templateVersion", $"{path}.templateVersion", errors);
                if (templateVersion is not null && !VersionPattern.IsMatch(templateVersion))
                    errors.Add($"{path}.templateVersion must be an exact stable major.minor.patch version.");
            }
        }

        var content = new Dictionary<string, string>(StringComparer.Ordinal);
        JsonElement structuredContent = default;
        if (TryGetObject(pageEl, "content", $"{path}.content", errors, out var contentEl))
        {
            structuredContent = contentEl.Clone();
            foreach (var prop in contentEl.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.String && (!structuredProject || templateVersion is null))
                    errors.Add($"{path}.content.{prop.Name} must be a string.");
                else if (prop.Value.ValueKind == JsonValueKind.String)
                    content[prop.Name] = prop.Value.GetString()!;
            }
        }

        if (id is null || templateId is null) return null;
        return new CoursePage(id, templateId, content) { TemplateVersion = templateVersion, StructuredContent = structuredContent };
    }

    private static string? GetString(JsonElement parent, string name, string path, List<string> errors)
    {
        if (!parent.TryGetProperty(name, out var el))
        {
            errors.Add($"Missing required field '{path}'.");
            return null;
        }
        if (el.ValueKind != JsonValueKind.String)
        {
            errors.Add($"'{path}' must be a string.");
            return null;
        }
        var value = el.GetString()!;
        if (value.Length == 0)
        {
            errors.Add($"'{path}' must not be empty.");
            return null;
        }
        return value;
    }

    private static bool TryGetObject(JsonElement parent, string name, string path, List<string> errors, out JsonElement result)
    {
        result = default;
        if (!parent.TryGetProperty(name, out var el))
        {
            errors.Add($"Missing required field '{path}'.");
            return false;
        }
        if (el.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"'{path}' must be an object.");
            return false;
        }
        result = el;
        return true;
    }
}

using System.Net;
using System.Text.RegularExpressions;

namespace ScormFactory.Core;

public sealed record RenderedPage(
    string Html,
    IReadOnlySet<string> UsedContentKeys,
    IReadOnlyList<string>? RequiredResources = null);

/// <summary>
/// Single-pass placeholder renderer. Placeholders are {{content.name}} (JSON supplied, always
/// HTML-encoded) and {{system.name}} (application supplied; only "navigation" is trusted HTML).
/// Content placeholders must be placed in HTML text nodes only.
/// </summary>
public static class TemplateRenderer
{
    public const string TrustedHtmlSystemKey = "navigation";

    private static readonly Regex Braces = new(@"\{\{([^{}]*)\}\}", RegexOptions.Compiled);
    private static readonly Regex Name = new(@"^(content|system)\.([A-Za-z0-9_]+)$", RegexOptions.Compiled);

    public static RenderedPage Render(
        string template,
        string templateId,
        string pageId,
        IReadOnlyDictionary<string, string> content,
        IReadOnlyDictionary<string, string> system)
    {
        var errors = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);

        var html = Braces.Replace(template, m =>
        {
            var nameMatch = Name.Match(m.Groups[1].Value);
            if (!nameMatch.Success)
            {
                errors.Add($"Template '{templateId}': unsupported placeholder '{m.Value}'.");
                return m.Value;
            }

            var key = nameMatch.Groups[2].Value;
            if (nameMatch.Groups[1].Value == "content")
            {
                if (!content.TryGetValue(key, out var value))
                {
                    errors.Add($"Page '{pageId}': template '{templateId}' requires content field '{key}', which is missing.");
                    return m.Value;
                }
                used.Add(key);
                return WebUtility.HtmlEncode(value);
            }

            if (!system.TryGetValue(key, out var sys))
            {
                errors.Add($"Template '{templateId}': unknown system placeholder '{m.Value}'.");
                return m.Value;
            }
            return key == TrustedHtmlSystemKey ? sys : WebUtility.HtmlEncode(sys);
        });

        if (errors.Count > 0)
            throw new CourseValidationException(errors);

        return new RenderedPage(html, used);
    }
}

using System.Net;

namespace ScormFactory.Core;

/// <summary>Builds trusted navigation HTML from page order only (never from JSON URLs).</summary>
public static class NavigationBuilder
{
    public static string Build(IReadOnlyList<string> fileNames, int index)
    {
        var isFirst = index == 0;
        var isLast = index == fileNames.Count - 1;
        var parts = new List<string>();

        if (!isFirst)
            parts.Add($"<a class=\"nav-link nav-previous\" href=\"{Attr(fileNames[index - 1])}\" rel=\"prev\" aria-label=\"Previous page\">Previous</a>");
        if (!isLast)
            parts.Add($"<a class=\"nav-link nav-next\" href=\"{Attr(fileNames[index + 1])}\" rel=\"next\" aria-label=\"Next page\">Next</a>");
        else
            parts.Add("<button type=\"button\" class=\"nav-finish\" data-action=\"finish-course\" aria-label=\"Finish course\">Finish course</button>");

        return "<nav class=\"course-nav\" aria-label=\"Course navigation\">" + string.Join(" ", parts) + "</nav>\n"
             + "<p class=\"completion-status\" role=\"status\" aria-live=\"polite\" hidden></p>";
    }

    private static string Attr(string value) => WebUtility.HtmlEncode(value);
}

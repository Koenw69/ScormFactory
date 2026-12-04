using ScormFactory.Core;

namespace ScormFactory.App;

public sealed record ProjectPage(
    int Number, string Id, string Title, string TemplateId, string ValidationStatus = "Not checked")
{
    public string MediaStatus => "Unavailable";
}

public sealed class ProjectStructure
{
    public string ProjectName { get; }
    public string CourseTitle { get; }
    public string? OutputFolder { get; }
    public IReadOnlyList<ProjectPage> Pages { get; private set; }

    public ProjectStructure(OpenProject project)
    {
        ProjectName = project.Name;
        CourseTitle = project.Course.Title;
        OutputFolder = project.OutputFolder;
        Pages = project.Course.Pages.Select((page, index) =>
            new ProjectPage(index + 1, page.Id,
                page.Content.TryGetValue("title", out var title) && !string.IsNullOrWhiteSpace(title)
                    ? title : page.Id,
                page.TemplateId)).ToArray();
    }

    public IReadOnlyList<ProjectPage> FilterPages(string? query)
    {
        var term = query?.Trim();
        if (string.IsNullOrEmpty(term)) return Pages;
        return Pages.Where(page =>
            page.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            page.Id.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            page.TemplateId.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            page.Number.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public void SetPageValidationStatuses(IReadOnlyDictionary<string, string> statuses)
    {
        Pages = Pages.Select(page => page with
        {
            ValidationStatus = statuses.TryGetValue(page.Id, out var status) ? status : "Not checked"
        }).ToArray();
    }

    public void ResetPageValidationStatuses() =>
        SetPageValidationStatuses(new Dictionary<string, string>(StringComparer.Ordinal));
}

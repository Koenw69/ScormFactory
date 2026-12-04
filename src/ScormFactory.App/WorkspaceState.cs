using ScormFactory.Core;

namespace ScormFactory.App;

public sealed class WorkspaceState
{
    public OpenProject? CurrentProject { get; private set; }
    public ProjectStructure? Structure { get; private set; }
    public string? SelectedPageId { get; private set; }
    public HashSet<string> OpenDocuments { get; } = new(StringComparer.Ordinal);
    public bool IsBusy { get; set; }
    public string? ErrorMessage { get; set; }
    public bool HasUnsavedChanges { get; set; }

    public void SetProject(OpenProject? project)
    {
        CurrentProject = project;
        Structure = project is null ? null : new ProjectStructure(project);
        SelectedPageId = null;
        OpenDocuments.Clear();
        HasUnsavedChanges = false;
        ErrorMessage = null;
    }

    public void UpdateProject(OpenProject project)
    {
        if (CurrentProject is null || !string.Equals(CurrentProject.FilePath, project.FilePath, StringComparison.Ordinal))
            throw new InvalidOperationException("Only the current project can be updated.");
        CurrentProject = project;
        Structure = new ProjectStructure(project);
        if (SelectedPageId is not null && !Structure.Pages.Any(page => page.Id == SelectedPageId))
            SelectedPageId = null;
    }

    public void SelectPage(string? pageId)
    {
        if (pageId is not null && (Structure is null || !Structure.Pages.Any(page => page.Id == pageId)))
            throw new ArgumentException("The selected page is not part of the current project.", nameof(pageId));
        SelectedPageId = pageId;
    }
}

using ScormFactory.Core;

namespace ScormFactory.App;

public sealed class WorkspaceState
{
    public OpenProject? CurrentProject { get; private set; }
    public string? SelectedPageId { get; set; }
    public HashSet<string> OpenDocuments { get; } = new(StringComparer.Ordinal);
    public bool IsBusy { get; set; }
    public string? ErrorMessage { get; set; }
    public bool HasUnsavedChanges { get; set; }

    public void SetProject(OpenProject? project)
    {
        CurrentProject = project;
        SelectedPageId = null;
        OpenDocuments.Clear();
        HasUnsavedChanges = false;
        ErrorMessage = null;
    }
}

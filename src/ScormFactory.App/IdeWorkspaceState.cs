using ScormFactory.Core;

namespace ScormFactory.App;

public enum IdeWorkspace
{
    Course,
    Template,
    Component
}

public sealed class IdeWorkspaceState
{
    public IdeWorkspace ActiveWorkspace { get; private set; } = IdeWorkspace.Course;
    public DocumentWorkspaceSession TemplateDocuments { get; } = new();
    public DocumentWorkspaceSession ComponentDocuments { get; } = new();

    public DocumentWorkspaceSession? ActiveDocumentWorkspace => ActiveWorkspace switch
    {
        IdeWorkspace.Template => TemplateDocuments,
        IdeWorkspace.Component => ComponentDocuments,
        _ => null
    };

    public void SwitchTo(IdeWorkspace workspace) => ActiveWorkspace = workspace;
}

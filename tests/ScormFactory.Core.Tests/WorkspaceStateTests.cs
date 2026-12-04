using ScormFactory.App;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class WorkspaceStateTests
{
    [Fact]
    public void SettingProjectResetsSelectionDocumentsAndDirtyState()
    {
        var state = new WorkspaceState
        {
            HasUnsavedChanges = true,
            ErrorMessage = "Previous error"
        };
        var json = """
            {"schemaVersion":"1.0","course":{"title":"Course","identifier":"course","language":"en"},
             "pages":[{"id":"page-one","templateId":"text-page","content":{"body":"Text"}}]}
            """;
        var project = new OpenProject("course.json", CourseParser.Parse(json), json, null);
        state.SetProject(project);
        state.SelectPage("page-one");
        state.OpenDocuments.Add("page-one");
        state.HasUnsavedChanges = true;
        state.ErrorMessage = "Previous error";

        state.SetProject(project);

        Assert.Same(project, state.CurrentProject);
        Assert.Null(state.SelectedPageId);
        Assert.Empty(state.OpenDocuments);
        Assert.False(state.HasUnsavedChanges);
        Assert.Null(state.ErrorMessage);
    }

    [Fact]
    public void ClosingProjectClearsProjectSpecificState()
    {
        var state = new WorkspaceState();
        var json = """
            {"schemaVersion":"1.0","course":{"title":"Course","identifier":"course","language":"en"},
             "pages":[{"id":"page-one","templateId":"text-page","content":{"body":"Text"}}]}
            """;
        state.SetProject(new OpenProject("course.json", CourseParser.Parse(json), json, null));
        state.SelectPage("page-one");
        state.OpenDocuments.Add("page-one");
        state.HasUnsavedChanges = true;

        state.SetProject(null);

        Assert.Null(state.CurrentProject);
        Assert.Null(state.SelectedPageId);
        Assert.Empty(state.OpenDocuments);
        Assert.False(state.HasUnsavedChanges);
    }
}

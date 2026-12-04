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

    [Fact]
    public void PageDocumentsKeepIndependentValidEditsAndInvalidBuffers()
    {
        var json = """
            {"schemaVersion":"1.0","course":{"title":"Course","identifier":"course","language":"en"},
             "pages":[
               {"id":"one","templateId":"text-page","content":{"body":"One"}},
               {"id":"two","templateId":"text-page","content":{"body":"Two"}}
             ]}
            """;
        var project = new OpenProject("course.json", CourseParser.Parse(json), json, null);
        var projects = new ProjectStore();
        var state = new WorkspaceState();
        state.SetProject(project);

        var first = state.OpenPage(projects, "one");
        var second = state.OpenPage(projects, "two");
        Assert.Same(first, state.OpenPage(projects, "one"));
        state.SelectDocument("two");
        Assert.Equal("two", state.SelectedPageId);
        Assert.Equal(2, state.OpenDocuments.Count);

        Assert.True(state.UpdateDocument(projects, first, """
            {"id":"one","templateId":"text-page","content":{"body":"One changed"}}
            """));
        Assert.False(state.UpdateDocument(projects, first, "{ invalid"));
        Assert.False(first.IsValid);
        Assert.Equal("One changed", state.CurrentProject!.Course.Pages[0].Content["body"]);

        Assert.True(state.UpdateDocument(projects, second, """
            {"id":"two","templateId":"text-page","content":{"body":"Two changed"}}
            """));
        Assert.Equal("Two changed", state.CurrentProject.Course.Pages[1].Content["body"]);
        Assert.True(state.HasUnsavedChanges);

        state.CloseDocument("one");
        Assert.Equal("One", state.CurrentProject.Course.Pages[0].Content["body"]);
        Assert.Equal("Two changed", state.CurrentProject.Course.Pages[1].Content["body"]);
        Assert.True(state.HasUnsavedChanges);
    }

    [Fact]
    public void SavingDocumentsResetsDirtyStateAndKeepsOpenTabs()
    {
        var json = """
            {"schemaVersion":"1.0","course":{"title":"Course","identifier":"course","language":"en"},
             "pages":[{"id":"one","templateId":"text-page","content":{"body":"Before"}}]}
            """;
        var state = new WorkspaceState();
        state.SetProject(new OpenProject("course.json", CourseParser.Parse(json), json, null));
        var document = state.OpenPage(new ProjectStore(), "one");
        Assert.True(state.UpdateDocument(new ProjectStore(), document, """
            {"id":"one","templateId":"text-page","content":{"body":"After"}}
            """));
        Assert.True(state.HasUnsavedChanges);

        state.MarkSaved(state.CurrentProject! with { OriginalJson = state.CurrentProject.Json });

        Assert.False(state.HasUnsavedChanges);
        Assert.Single(state.Documents);
        Assert.Equal(document.Text, document.SavedText);
    }

    [Fact]
    public void PageAndCourseSettingsShareDirtyStateWithOpenDocuments()
    {
        var json = """
            {"schemaVersion":"1.0","metadata":{"keep":true},
             "course":{"title":"Before","identifier":"course","language":"en"},
             "pages":[{"id":"one","templateId":"text-page","custom":"keep",
               "content":{"title":"Old title","body":"Body"}}]}
            """;
        var projects = new ProjectStore();
        var state = new WorkspaceState();
        state.SetProject(new OpenProject("course.json", CourseParser.Parse(json), json, null));
        var document = state.OpenPage(projects, "one");

        state.UpdateCourseSettings(projects, "After", "new-course", "nl");
        Assert.True(state.UpdatePageSettings(projects, "one", "new-template",
            new Dictionary<string, string> { ["title"] = "New page title" }));

        Assert.True(state.HasUnsavedChanges);
        Assert.Equal("After", state.CurrentProject!.Course.Title);
        Assert.Equal("New page title", state.CurrentProject.Course.Pages[0].Content["title"]);
        Assert.Equal("new-template", state.CurrentProject.Course.Pages[0].TemplateId);
        Assert.Contains("\"metadata\"", state.CurrentProject.Json);
        Assert.Contains("\"custom\"", state.CurrentProject.Json);

        state.MarkSaved(state.CurrentProject with { OriginalJson = state.CurrentProject.Json });
        Assert.False(state.HasUnsavedChanges);
        Assert.Equal(document.Text, document.SavedText);
    }

    [Fact]
    public void PageDocumentUndoRedoTracksEditsIndependently()
    {
        var first = new PageDocument("one", "original");
        var second = new PageDocument("two", "separate");

        first.RecordEdit("original", "changed");
        first.Text = "changed";
        Assert.True(first.CanUndo);
        Assert.False(second.CanUndo);
        Assert.Equal("original", first.Undo());
        Assert.Equal("changed", first.Redo());
        first.MarkSaved();
        Assert.False(first.CanUndo);
        Assert.False(first.CanRedo);
    }
}

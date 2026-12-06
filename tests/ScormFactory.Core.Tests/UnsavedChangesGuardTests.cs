using ScormFactory.App;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class UnsavedChangesGuardTests
{
    [Fact]
    public async Task CleanWorkspaceDoesNotPromptOrSave()
    {
        var prompted = false;
        var saved = false;

        var allowed = await UnsavedChangesGuard.CanContinueAsync(
            false,
            () =>
            {
                prompted = true;
                return Task.FromResult(UnsavedChangesChoice.Cancel);
            },
            () =>
            {
                saved = true;
                return Task.FromResult(false);
            });

        Assert.True(allowed);
        Assert.False(prompted);
        Assert.False(saved);
    }

    [Fact]
    public async Task DiscardAllowsContinuationAndCancelBlocksIt()
    {
        var saves = 0;
        Task<bool> Save()
        {
            saves++;
            return Task.FromResult(true);
        }

        var discardAllowed = await UnsavedChangesGuard.CanContinueAsync(
            true, () => Task.FromResult(UnsavedChangesChoice.Discard), Save);
        var cancelAllowed = await UnsavedChangesGuard.CanContinueAsync(
            true, () => Task.FromResult(UnsavedChangesChoice.Cancel), Save);

        Assert.True(discardAllowed);
        Assert.False(cancelAllowed);
        Assert.Equal(0, saves);
    }

    [Fact]
    public async Task SaveDecisionBlocksContinuationWhenSaveFails()
    {
        var allowed = await UnsavedChangesGuard.CanContinueAsync(
            true,
            () => Task.FromResult(UnsavedChangesChoice.Save),
            () => Task.FromResult(false));

        Assert.False(allowed);
    }

    [Theory]
    [InlineData(IdeWorkspace.Template, UnsavedChangesChoice.Save)]
    [InlineData(IdeWorkspace.Template, UnsavedChangesChoice.Discard)]
    [InlineData(IdeWorkspace.Template, UnsavedChangesChoice.Cancel)]
    [InlineData(IdeWorkspace.Component, UnsavedChangesChoice.Save)]
    [InlineData(IdeWorkspace.Component, UnsavedChangesChoice.Discard)]
    [InlineData(IdeWorkspace.Component, UnsavedChangesChoice.Cancel)]
    public async Task SwitchingPackageClosesOnlyAfterTheChosenActionSucceeds(
        IdeWorkspace kind, UnsavedChangesChoice choice)
    {
        var state = new IdeWorkspaceState();
        var workspace = kind == IdeWorkspace.Template ? state.TemplateDocuments : state.ComponentDocuments;
        var otherWorkspace = kind == IdeWorkspace.Template ? state.ComponentDocuments : state.TemplateDocuments;
        var first = workspace.Open(new TextDocumentSession("first", "original", TextDocumentLanguage.Html));
        first.Text = "changed";
        var second = workspace.Open(new TextDocumentSession("second", "original", TextDocumentLanguage.Json));
        second.Text = "changed";
        var otherDocument = otherWorkspace.Open(
            new TextDocumentSession("other", "original", TextDocumentLanguage.Html));
        otherDocument.Text = "other change";
        var saves = 0;

        var allowed = await UnsavedChangesGuard.CloseDocumentsAsync(
            workspace, () => Task.FromResult(choice), document =>
            {
                saves++;
                document.MarkSaved();
                return Task.FromResult(true);
            });

        Assert.Equal(choice != UnsavedChangesChoice.Cancel, allowed);
        Assert.Equal(choice == UnsavedChangesChoice.Cancel ? 2 : 0, workspace.Documents.Count);
        Assert.Equal(choice == UnsavedChangesChoice.Save ? 2 : 0, saves);
        Assert.Same(otherDocument, otherWorkspace.ActiveDocument);
        Assert.True(otherDocument.IsDirty);
        if (choice == UnsavedChangesChoice.Cancel)
        {
            Assert.Same(second, workspace.ActiveDocument);
            Assert.True(first.IsDirty);
        }
    }

    [Fact]
    public async Task FailedSaveKeepsAllTabsOpenAndSelectionUnchanged()
    {
        var workspace = new DocumentWorkspaceSession();
        var first = workspace.Open(new TextDocumentSession("first", "before", TextDocumentLanguage.Html));
        first.Text = "after";
        var second = workspace.Open(new TextDocumentSession("second", "before", TextDocumentLanguage.Html));
        second.Text = "after";

        var allowed = await UnsavedChangesGuard.CloseDocumentsAsync(
            workspace, () => Task.FromResult(UnsavedChangesChoice.Save), document =>
            {
                if (document == second) return Task.FromResult(false);
                document.MarkSaved();
                return Task.FromResult(true);
            });

        Assert.False(allowed);
        Assert.Equal(2, workspace.Documents.Count);
        Assert.Same(second, workspace.ActiveDocument);
        Assert.True(second.IsDirty);
    }

    [Fact]
    public async Task SwitchingCleanPackageClosesWithoutPrompt()
    {
        var workspace = new DocumentWorkspaceSession();
        workspace.Open(new TextDocumentSession("clean", "", TextDocumentLanguage.Html));

        var allowed = await UnsavedChangesGuard.CloseDocumentsAsync(workspace,
            () => throw new InvalidOperationException("Should not prompt."),
            _ => throw new InvalidOperationException("Should not save."));

        Assert.True(allowed);
        Assert.Empty(workspace.Documents);
        Assert.Null(workspace.ActiveDocument);
    }
}

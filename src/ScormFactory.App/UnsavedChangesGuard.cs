using ScormFactory.Core;

namespace ScormFactory.App;

public enum UnsavedChangesChoice
{
    Save,
    Discard,
    Cancel
}

public static class UnsavedChangesGuard
{
    public static async Task<bool> CloseDocumentsAsync(
        DocumentWorkspaceSession workspace,
        Func<Task<UnsavedChangesChoice>> choose,
        Func<TextDocumentSession, Task<bool>> save)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(choose);
        ArgumentNullException.ThrowIfNull(save);
        var documents = workspace.Documents.ToArray();
        if (!await CanContinueAsync(documents.Any(document => document.IsDirty), choose, async () =>
            {
                foreach (var document in documents.Where(document => document.IsDirty))
                    if (!await save(document) || document.IsDirty) return false;
                return true;
            }))
            return false;

        foreach (var document in documents)
            workspace.Close(document.Id);
        return true;
    }

    public static async Task<bool> CanContinueAsync(
        bool hasUnsavedChanges,
        Func<Task<UnsavedChangesChoice>> choose,
        Func<Task<bool>> save)
    {
        ArgumentNullException.ThrowIfNull(choose);
        ArgumentNullException.ThrowIfNull(save);
        if (!hasUnsavedChanges) return true;

        return (await choose()) switch
        {
            UnsavedChangesChoice.Save => await save(),
            UnsavedChangesChoice.Discard => true,
            _ => false
        };
    }
}

namespace ScormFactory.App;

public enum UnsavedChangesChoice
{
    Save,
    Discard,
    Cancel
}

public static class UnsavedChangesGuard
{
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

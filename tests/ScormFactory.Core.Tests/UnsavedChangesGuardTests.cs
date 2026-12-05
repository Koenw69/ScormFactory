using ScormFactory.App;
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
}

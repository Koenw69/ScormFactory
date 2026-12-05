using System.Text;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class DraftDocumentStoreTests
{
    [Fact]
    public async Task EditingDraftDoesNotModifySourceLibrary()
    {
        using var root = new TemporaryDirectory();
        var library = Path.Combine(root.Path, "library");
        var drafts = Path.Combine(root.Path, "drafts");
        Directory.CreateDirectory(library);
        var source = Path.Combine(library, "page.sbn");
        await File.WriteAllTextAsync(source, "{{ content.title }}");

        var document = await new DraftDocumentStore().CreateAsync(source, drafts, [library]);
        document.RecordEdit(document.Text, "{{ content.body }}");
        document.Text = "{{ content.body }}";
        DraftDocumentStore.ValidateDraftPath(document.FilePath, drafts, [library]);
        await document.SaveAsync();

        Assert.Equal("{{ content.title }}", await File.ReadAllTextAsync(source));
        Assert.Equal("{{ content.body }}", await File.ReadAllTextAsync(document.FilePath));
        Assert.StartsWith(drafts + Path.DirectorySeparatorChar, document.FilePath);
    }

    [Fact]
    public async Task RejectsDraftRootInsideProtectedLibraryAndInvalidSource()
    {
        using var root = new TemporaryDirectory();
        var library = Path.Combine(root.Path, "library");
        Directory.CreateDirectory(library);
        var source = Path.Combine(library, "page.sbn");
        await File.WriteAllTextAsync(source, "original");
        var store = new DraftDocumentStore();
        var unsafeRoot = Path.Combine(library, "drafts");

        await Assert.ThrowsAsync<IOException>(() => store.CreateAsync(source, unsafeRoot, [library]));
        Assert.False(Directory.Exists(unsafeRoot));
        Assert.Equal("original", await File.ReadAllTextAsync(source));

        var invalid = Path.Combine(library, "invalid.txt");
        await File.WriteAllBytesAsync(invalid, [0xC3, 0x28]);
        var safeRoot = Path.Combine(root.Path, "drafts");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.CreateAsync(invalid, safeRoot, [library]));
        Assert.False(Directory.Exists(safeRoot));
    }

    [Fact]
    public async Task RejectsDraftWhenLibraryIsLaterConfiguredAroundIt()
    {
        using var root = new TemporaryDirectory();
        var source = Path.Combine(root.Path, "page.html");
        await File.WriteAllTextAsync(source, "<p>before</p>", new UTF8Encoding(false));
        var drafts = Path.Combine(root.Path, "drafts");
        var document = await new DraftDocumentStore().CreateAsync(source, drafts, []);

        Assert.Throws<IOException>(() =>
            DraftDocumentStore.ValidateDraftPath(document.FilePath, drafts, [root.Path]));
        Assert.Throws<IOException>(() =>
            DraftDocumentStore.ValidateDraftPath(source, drafts, []));
        Assert.Equal("<p>before</p>", await File.ReadAllTextAsync(source));
    }

    [Fact]
    public async Task RejectsSymbolicLinkInDraftPath()
    {
        if (OperatingSystem.IsWindows()) return;
        using var root = new TemporaryDirectory();
        var source = Path.Combine(root.Path, "page.txt");
        await File.WriteAllTextAsync(source, "original");
        var drafts = Path.Combine(root.Path, "drafts");
        var document = await new DraftDocumentStore().CreateAsync(source, drafts, []);
        var link = Path.Combine(root.Path, "linked-drafts");
        Directory.CreateSymbolicLink(link, drafts);

        Assert.Throws<IOException>(() =>
            DraftDocumentStore.ValidateDraftPath(Path.Combine(link,
                Path.GetFileName(Path.GetDirectoryName(document.FilePath))!, "page.txt"), link, []));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

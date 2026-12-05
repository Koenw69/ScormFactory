using System.Text;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class TextDocumentSessionTests
{
    [Fact]
    public void WorkspaceSessionsKeepDocumentsIndependentAndPreserveSelection()
    {
        var templates = new DocumentWorkspaceSession();
        var components = new DocumentWorkspaceSession();
        var first = new TextDocumentSession("template.html", "<p>before</p>", TextDocumentLanguage.Html);
        var second = new TextDocumentSession("component.css", "p {}", TextDocumentLanguage.Css);

        Assert.Same(first, templates.Open(first));
        Assert.Same(first, templates.Open(new TextDocumentSession(
            "template.html", "duplicate", TextDocumentLanguage.PlainText)));
        templates.Open(new TextDocumentSession("template.css", "p { color: red; }", TextDocumentLanguage.Css));
        components.Open(second);
        templates.Select("template.html");

        Assert.Equal("template.html", templates.ActiveDocumentId);
        Assert.Equal("component.css", components.ActiveDocumentId);
        Assert.Equal(2, templates.Documents.Count);
        Assert.Single(components.Documents);
        Assert.False(templates.HasUnsavedChanges);
    }

    [Fact]
    public void ReplaceAllIsUndoableAndTracksDirtyState()
    {
        var document = new TextDocumentSession("file", "one ONE one", TextDocumentLanguage.PlainText);

        Assert.Equal(3, document.ReplaceAll("one", "two"));
        Assert.Equal("two two two", document.Text);
        Assert.True(document.IsDirty);
        var undone = document.Undo();
        Assert.Equal("one ONE one", undone);
        document.Text = undone!;
        Assert.False(document.IsDirty);
        Assert.Equal(0, document.ReplaceAll("", "ignored"));

        var redone = document.Redo();
        Assert.Equal("two two two", redone);
        document.Text = redone!;
        Assert.Equal("two two two", document.Text);
    }

    [Fact]
    public async Task FileDocumentDetectsExternalChangesAndDoesNotOverwriteThem()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "template.sbn");
        await File.WriteAllTextAsync(path, "{{ content.title }}", new UTF8Encoding(false));
        var store = new FileTextDocumentStore();
        var document = await store.OpenAsync(path);
        document.RecordEdit(document.Text, "{{ content.body }}");
        document.Text = "{{ content.body }}";

        await File.WriteAllTextAsync(path, "external edit", new UTF8Encoding(false));

        Assert.True(await document.CheckForExternalChangesAsync());
        await Assert.ThrowsAsync<IOException>(() => document.SaveAsync());
        Assert.True(document.IsDirty);
        Assert.Equal("external edit", await File.ReadAllTextAsync(path));

        await document.ReloadAsync();
        Assert.False(document.IsDirty);
        Assert.False(document.HasExternalChanges);
        Assert.Equal("external edit", document.Text);
    }

    [Fact]
    public async Task FileDocumentSavesAtomicallyAndPreservesUtf8Bom()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "schema.json");
        var original = Encoding.UTF8.Preamble.ToArray().Concat(Encoding.UTF8.GetBytes("{}")).ToArray();
        await File.WriteAllBytesAsync(path, original);
        var document = await new FileTextDocumentStore().OpenAsync(path);

        document.RecordEdit(document.Text, "{\"type\":\"object\"}");
        document.Text = "{\"type\":\"object\"}";
        await document.SaveAsync();

        var saved = await File.ReadAllBytesAsync(path);
        Assert.True(saved.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal("{\"type\":\"object\"}", new UTF8Encoding(true, true).GetString(saved, 3, saved.Length - 3));
        Assert.False(document.IsDirty);
        Assert.Equal(TextDocumentLanguage.JsonSchema, document.Language);
    }

    [Theory]
    [InlineData("before\r\nafter", "replacement\nnext", "replacement\r\nnext")]
    [InlineData("before\nafter", "replacement\r\nnext", "replacement\nnext")]
    public async Task FileDocumentPreservesExistingNewlineStyle(
        string original, string edited, string expected)
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "readme.txt");
        await File.WriteAllTextAsync(path, original, new UTF8Encoding(false));
        var document = await new FileTextDocumentStore().OpenAsync(path);
        document.RecordEdit(document.Text, edited);
        document.Text = edited;

        await document.SaveAsync();

        Assert.Equal(expected, await File.ReadAllTextAsync(path));
        Assert.False(document.IsDirty);
    }

    [Fact]
    public async Task FailedSaveKeepsDirtyBufferAndDoesNotRecreateDeletedFile()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "page.html");
        await File.WriteAllTextAsync(path, "before");
        var document = await new FileTextDocumentStore().OpenAsync(path);
        document.RecordEdit(document.Text, "after");
        document.Text = "after";
        File.Delete(path);

        await Assert.ThrowsAsync<FileNotFoundException>(() => document.SaveAsync());
        Assert.True(document.IsDirty);
        Assert.Equal("after", document.Text);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task FileDocumentRejectsInvalidUtf8AndClassifiesSupportedLanguages()
    {
        using var directory = new TemporaryDirectory();
        var invalidPath = Path.Combine(directory.Path, "invalid.txt");
        await File.WriteAllBytesAsync(invalidPath, [0xC3, 0x28]);
        var store = new FileTextDocumentStore();

        await Assert.ThrowsAsync<InvalidDataException>(() => store.OpenAsync(invalidPath));
        Assert.Equal(TextDocumentLanguage.Html,
            (await OpenFileAsync(store, directory.Path, "page.html")).Language);
        Assert.Equal(TextDocumentLanguage.Css,
            (await OpenFileAsync(store, directory.Path, "theme.css")).Language);
        Assert.Equal(TextDocumentLanguage.JavaScript,
            (await OpenFileAsync(store, directory.Path, "runtime.js")).Language);
        Assert.Equal(TextDocumentLanguage.Json,
            (await OpenFileAsync(store, directory.Path, "metadata.json")).Language);
        Assert.Equal(TextDocumentLanguage.JsonSchema,
            (await OpenFileAsync(store, directory.Path, "content.schema.json")).Language);
        Assert.Equal(TextDocumentLanguage.Scriban,
            (await OpenFileAsync(store, directory.Path, "layout.sbn")).Language);
        Assert.Equal(TextDocumentLanguage.PlainText,
            (await OpenFileAsync(store, directory.Path, "readme.txt")).Language);
    }

    [Fact]
    public void JsonDiagnosticsReportLocationAndClearAfterCorrection()
    {
        var document = new TextDocumentSession("metadata.json", "{\n  \"name\": }", TextDocumentLanguage.Json);
        var diagnostic = Assert.Single(TextDocumentValidation.Validate(document));
        Assert.Equal(2, diagnostic.Line);
        Assert.NotNull(diagnostic.Column);

        document.Text = "{\"name\":\"valid\"}";
        Assert.Empty(TextDocumentValidation.Validate(document));
        document.Text = "{\"name\":1,\"name\":2}";
        Assert.Single(TextDocumentValidation.Validate(document));
    }

    [Fact]
    public void DiagnosticNavigationConvertsUtf8ColumnsToTextPositions()
    {
        const string text = "{\n  \"é\": }";
        var document = new TextDocumentSession("metadata.json", text, TextDocumentLanguage.Json);
        var diagnostic = Assert.Single(TextDocumentValidation.Validate(document));
        var offset = TextDocumentValidation.GetTextOffset(text, diagnostic);

        Assert.NotNull(offset);
        Assert.Equal('}', text[offset.Value]);
        Assert.Null(TextDocumentValidation.GetTextOffset(text, new TextDocumentDiagnostic("error")));
    }

    private static async Task<FileTextDocumentSession> OpenFileAsync(
        FileTextDocumentStore store, string directory, string name)
    {
        var path = Path.Combine(directory, name);
        await File.WriteAllTextAsync(path, "");
        return await store.OpenAsync(path);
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

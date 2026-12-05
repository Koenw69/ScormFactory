namespace ScormFactory.Core;

public enum TextDocumentLanguage
{
    PlainText,
    Html,
    Css,
    JavaScript,
    Json,
    JsonSchema,
    Scriban
}

public sealed record TextDocumentDiagnostic(
    string Message,
    int? Line = null,
    int? Column = null,
    bool IsError = true);

public class TextDocumentSession(string id, string text, TextDocumentLanguage language)
{
    private const int HistoryLimit = 100;
    private readonly List<string> _undo = new();
    private readonly List<string> _redo = new();
    private readonly List<TextDocumentDiagnostic> _diagnostics = new();

    public string Id { get; } = string.IsNullOrWhiteSpace(id)
        ? throw new ArgumentException("A document ID is required.", nameof(id))
        : id;
    public string Text { get; set; } = text ?? throw new ArgumentNullException(nameof(text));
    public string SavedText { get; private set; } = text;
    public TextDocumentLanguage Language { get; } = language;
    public bool IsDirty => !string.Equals(Text, SavedText, StringComparison.Ordinal);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public IReadOnlyList<TextDocumentDiagnostic> Diagnostics => _diagnostics;

    public void RecordEdit(string previousText, string newText)
    {
        if (previousText == newText) return;
        PushHistory(_undo, previousText);
        _redo.Clear();
    }

    public string? Undo()
    {
        if (_undo.Count == 0) return null;
        PushHistory(_redo, Text);
        var index = _undo.Count - 1;
        var text = _undo[index];
        _undo.RemoveAt(index);
        return text;
    }

    public string? Redo()
    {
        if (_redo.Count == 0) return null;
        PushHistory(_undo, Text);
        var index = _redo.Count - 1;
        var text = _redo[index];
        _redo.RemoveAt(index);
        return text;
    }

    public int ReplaceAll(string search, string replacement, bool matchCase = false)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(replacement);
        if (search.Length == 0) return 0;

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var matches = 0;
        var offset = 0;
        while (true)
        {
            var index = Text.IndexOf(search, offset, comparison);
            if (index < 0) break;
            matches++;
            offset = index + search.Length;
        }

        if (matches == 0) return 0;
        var updated = Text.Replace(search, replacement, comparison);
        RecordEdit(Text, updated);
        Text = updated;
        return matches;
    }

    public void SetDiagnostics(IEnumerable<TextDocumentDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        _diagnostics.Clear();
        _diagnostics.AddRange(diagnostics);
    }

    public virtual void MarkSaved()
    {
        MarkSavedText(Text);
    }

    protected void MarkSavedText(string savedText)
    {
        SavedText = savedText;
        if (Text == savedText)
        {
            _undo.Clear();
            _redo.Clear();
        }
    }

    protected void ResetText(string text)
    {
        Text = text;
        _diagnostics.Clear();
        MarkSaved();
    }

    private static void PushHistory(List<string> history, string text)
    {
        if (history.Count == HistoryLimit) history.RemoveAt(0);
        history.Add(text);
    }
}

public sealed class DocumentWorkspaceSession
{
    private readonly Dictionary<string, TextDocumentSession> _documents = new(StringComparer.Ordinal);

    public IReadOnlyCollection<TextDocumentSession> Documents => _documents.Values;
    public string? ActiveDocumentId { get; private set; }
    public TextDocumentSession? ActiveDocument =>
        ActiveDocumentId is not null && _documents.TryGetValue(ActiveDocumentId, out var document)
            ? document
            : null;
    public bool HasUnsavedChanges => _documents.Values.Any(document => document.IsDirty);

    public TextDocumentSession Open(TextDocumentSession document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!_documents.TryGetValue(document.Id, out var existing))
        {
            _documents.Add(document.Id, document);
            existing = document;
        }
        ActiveDocumentId = existing.Id;
        return existing;
    }

    public void Select(string id)
    {
        if (!_documents.ContainsKey(id))
            throw new ArgumentException($"Document '{id}' is not open in this workspace.", nameof(id));
        ActiveDocumentId = id;
    }

    public void Close(string id)
    {
        _documents.Remove(id);
        if (ActiveDocumentId == id)
            ActiveDocumentId = _documents.Keys.LastOrDefault();
    }
}

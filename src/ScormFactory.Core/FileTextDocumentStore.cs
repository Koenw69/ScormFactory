using System.Security.Cryptography;
using System.Text;

namespace ScormFactory.Core;

public sealed class FileTextDocumentSession : TextDocumentSession
{
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private bool _hasUtf8Bom;
    private string _newline;

    internal FileTextDocumentSession(
        string path,
        string text,
        TextDocumentLanguage language,
        bool hasUtf8Bom,
        string newline,
        string savedFingerprint)
        : base(path, text, language)
    {
        FilePath = path;
        _hasUtf8Bom = hasUtf8Bom;
        _newline = newline;
        SavedFingerprint = savedFingerprint;
    }

    public string FilePath { get; }
    public string SavedFingerprint { get; private set; }
    public bool HasExternalChanges { get; private set; }

    public async Task<bool> CheckForExternalChangesAsync(CancellationToken cancellationToken = default)
    {
        var current = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
        HasExternalChanges = !string.Equals(Utf8TextFile.Fingerprint(current), SavedFingerprint, StringComparison.Ordinal);
        return HasExternalChanges;
    }

    public async Task<string> ReadExternalTextAsync(CancellationToken cancellationToken = default)
    {
        var current = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
        return Utf8TextFile.Decode(current, FilePath).Text;
    }

    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        var bytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
        var (text, hasBom) = Utf8TextFile.Decode(bytes, FilePath);
        _hasUtf8Bom = hasBom;
        _newline = Utf8TextFile.DetectNewline(text);
        ResetText(text);
        SavedFingerprint = Utf8TextFile.Fingerprint(bytes);
        HasExternalChanges = false;
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var savedText = Text;
            var current = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
            HasExternalChanges = !string.Equals(Utf8TextFile.Fingerprint(current), SavedFingerprint, StringComparison.Ordinal);
            if (HasExternalChanges)
                throw new IOException($"'{FilePath}' changed outside the editor. Reload or compare it before saving.");

            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            var content = encoding.GetBytes(Utf8TextFile.NormalizeNewlines(savedText, _newline));
            if (_hasUtf8Bom)
                content = Encoding.UTF8.Preamble.ToArray().Concat(content).ToArray();
            await AtomicFile.WriteAsync(FilePath, content, cancellationToken).ConfigureAwait(false);
            SavedFingerprint = Utf8TextFile.Fingerprint(content);
            HasExternalChanges = false;
            MarkSavedText(savedText);
        }
        finally
        {
            _saveGate.Release();
        }
    }
}

public sealed class FileTextDocumentStore
{
    public async Task<FileTextDocumentSession> OpenAsync(
        string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
        var (text, hasBom) = Utf8TextFile.Decode(bytes, fullPath);
        return new FileTextDocumentSession(
            fullPath, text, GetLanguage(fullPath), hasBom,
            Utf8TextFile.DetectNewline(text), Utf8TextFile.Fingerprint(bytes));
    }

    private static TextDocumentLanguage GetLanguage(string path)
    {
        var fileName = Path.GetFileName(path);
        var extension = Path.GetExtension(path);
        if (fileName.Equals("schema.json", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".schema.json", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".schema", StringComparison.OrdinalIgnoreCase))
            return TextDocumentLanguage.JsonSchema;

        return extension.ToLowerInvariant() switch
        {
            ".html" or ".htm" => TextDocumentLanguage.Html,
            ".css" => TextDocumentLanguage.Css,
            ".js" or ".mjs" or ".cjs" => TextDocumentLanguage.JavaScript,
            ".json" => TextDocumentLanguage.Json,
            ".sbn" or ".scriban" => TextDocumentLanguage.Scriban,
            _ => TextDocumentLanguage.PlainText
        };
    }
}

internal static class Utf8TextFile
{
    public static string DetectNewline(string text)
    {
        var index = text.IndexOf('\n');
        if (index >= 1 && text[index - 1] == '\r') return "\r\n";
        if (index >= 0) return "\n";
        return text.Contains('\r') ? "\r" : Environment.NewLine;
    }

    public static string NormalizeNewlines(string text, string newline) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Replace("\n", newline, StringComparison.Ordinal);

    public static string Fingerprint(byte[] contents) =>
        Convert.ToHexString(SHA256.HashData(contents));

    public static (string Text, bool HasBom) Decode(byte[] contents, string path)
    {
        var hasBom = contents.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        try
        {
            var offset = hasBom ? Encoding.UTF8.Preamble.Length : 0;
            var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(contents, offset, contents.Length - offset);
            return (text, hasBom);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"'{path}' is not valid UTF-8 text.", ex);
        }
    }
}

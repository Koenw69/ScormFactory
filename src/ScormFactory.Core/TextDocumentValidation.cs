using System.Text;
using System.Text.Json;

namespace ScormFactory.Core;

public static class TextDocumentValidation
{
    public static IReadOnlyList<TextDocumentDiagnostic> Validate(TextDocumentSession document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Language is not (TextDocumentLanguage.Json or TextDocumentLanguage.JsonSchema))
            return Array.Empty<TextDocumentDiagnostic>();

        try
        {
            using var json = JsonDocument.Parse(
                document.Text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return Array.Empty<TextDocumentDiagnostic>();
        }
        catch (JsonException ex)
        {
            return
            [
                new TextDocumentDiagnostic(
                    ex.Message,
                    ex.LineNumber is { } line ? checked((int)line + 1) : null,
                    ex.BytePositionInLine is { } column ? checked((int)column + 1) : null)
            ];
        }
    }

    public static int? GetTextOffset(string text, TextDocumentDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(diagnostic);
        if (diagnostic.Line is not { } line || diagnostic.Column is not { } column ||
            line < 1 || column < 1)
            return null;

        var start = 0;
        for (var currentLine = 1; currentLine < line; currentLine++)
        {
            var newline = text.IndexOf('\n', start);
            if (newline < 0) return null;
            start = newline + 1;
        }

        var end = text.IndexOf('\n', start);
        if (end < 0) end = text.Length;
        var remainingBytes = column - 1;
        var offset = start;
        foreach (var rune in text.AsSpan(start, end - start).EnumerateRunes())
        {
            if (rune.Utf8SequenceLength > remainingBytes) break;
            remainingBytes -= rune.Utf8SequenceLength;
            offset += rune.Utf16SequenceLength;
        }
        return offset;
    }
}

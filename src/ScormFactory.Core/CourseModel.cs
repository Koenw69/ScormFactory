using System.Text.Json;

namespace ScormFactory.Core;

public sealed record CoursePage(string Id, string TemplateId, IReadOnlyDictionary<string, string> Content)
{
    public string? TemplateVersion { get; init; }
    public JsonElement StructuredContent { get; init; }
}

public sealed record CourseDefinition(
    string SchemaVersion,
    string Title,
    string Identifier,
    string Language,
    IReadOnlyList<CoursePage> Pages);

public sealed class CourseValidationException : Exception
{
    public IReadOnlyList<string> Errors { get; }

    public CourseValidationException(IReadOnlyList<string> errors)
        : base(string.Join(Environment.NewLine, errors))
    {
        Errors = errors;
    }
}

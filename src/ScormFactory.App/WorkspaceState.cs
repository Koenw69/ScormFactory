using ScormFactory.Core;

namespace ScormFactory.App;

public sealed class WorkspaceState
{
    private OpenProject? _savedProject;
    private (string Title, string Identifier, string Language)? _courseSettings;
    private bool _courseSettingsDirty;
    private readonly Dictionary<string, PageDocument> _documents = new(StringComparer.Ordinal);

    public OpenProject? CurrentProject { get; private set; }
    public ProjectStructure? Structure { get; private set; }
    public string? SelectedPageId { get; private set; }
    public IReadOnlyCollection<PageDocument> Documents => _documents.Values;
    public HashSet<string> OpenDocuments { get; } = new(StringComparer.Ordinal);
    public PageDocument? ActiveDocument => SelectedPageId is not null && _documents.TryGetValue(SelectedPageId, out var document)
        ? document : null;
    public bool IsBusy { get; set; }
    public string? ErrorMessage { get; set; }
    public bool HasUnsavedChanges { get; set; }

    public void SetProject(OpenProject? project)
    {
        CurrentProject = project;
        _savedProject = project;
        _courseSettings = project is null
            ? null
            : (project.Course.Title, project.Course.Identifier, project.Course.Language);
        _courseSettingsDirty = false;
        Structure = project is null ? null : new ProjectStructure(project);
        SelectedPageId = null;
        _documents.Clear();
        OpenDocuments.Clear();
        HasUnsavedChanges = false;
        ErrorMessage = null;
    }

    public void UpdateProject(OpenProject project)
    {
        if (CurrentProject is null || !string.Equals(CurrentProject.FilePath, project.FilePath, StringComparison.Ordinal))
            throw new InvalidOperationException("Only the current project can be updated.");
        CurrentProject = project;
        _savedProject = project;
        _courseSettings = (project.Course.Title, project.Course.Identifier, project.Course.Language);
        _courseSettingsDirty = false;
        Structure = new ProjectStructure(project);
        if (SelectedPageId is not null && !Structure.Pages.Any(page => page.Id == SelectedPageId))
            CloseDocument(SelectedPageId);
        foreach (var document in _documents.Values) document.MarkSaved();
        UpdateDirtyState();
    }

    public PageDocument OpenPage(ProjectStore projects, string pageId)
    {
        if (_savedProject is null) throw new InvalidOperationException("Open a project before opening a page.");
        if (!_documents.TryGetValue(pageId, out var document))
        {
            document = new PageDocument(pageId, projects.GetPageJson(_savedProject, pageId));
            _documents.Add(pageId, document);
            OpenDocuments.Add(pageId);
        }
        SelectPage(pageId);
        return document;
    }

    public bool UpdateDocument(ProjectStore projects, PageDocument document, string text)
    {
        if (!_documents.TryGetValue(document.PageId, out var current) || !ReferenceEquals(current, document))
            throw new InvalidOperationException("The page document is not open in this workspace.");

        document.Text = text;
        document.ValidationError = null;
        var previousValidText = document.LastValidText;
        try
        {
            _ = projects.UpdatePage(_savedProject!, document.PageId, text);
            document.LastValidText = text;
            RebuildCurrentProject(projects);
            document.IsValid = true;
        }
        catch (CourseValidationException ex)
        {
            document.LastValidText = previousValidText;
            document.ValidationError = string.Join(Environment.NewLine, ex.Errors);
            document.IsValid = false;
        }
        UpdateDirtyState();
        return document.IsValid;
    }

    public void CloseDocument(string pageId)
    {
        _documents.Remove(pageId);
        OpenDocuments.Remove(pageId);
        if (SelectedPageId == pageId) SelectedPageId = _documents.Keys.LastOrDefault();
        RebuildCurrentProject(new ProjectStore());
        UpdateDirtyState();
    }

    public void SelectDocument(string pageId)
    {
        if (!_documents.ContainsKey(pageId))
            throw new ArgumentException($"Page '{pageId}' is not open in the workspace.", nameof(pageId));
        SelectPage(pageId);
    }

    public bool UpdatePageSettings(
        ProjectStore projects, string pageId, string templateId, IReadOnlyDictionary<string, string> contentValues)
    {
        if (CurrentProject is null)
            throw new InvalidOperationException("Open a project before changing page settings.");
        var document = _documents.TryGetValue(pageId, out var openDocument)
            ? openDocument
            : OpenPage(projects, pageId);
        if (document.ValidationError is not null)
            throw new InvalidOperationException($"Page '{pageId}' has invalid JSON. Correct it before applying page settings.");

        var updatedProject = projects.UpdatePageSettings(CurrentProject, pageId, templateId, contentValues);
        var updatedText = projects.GetPageJson(updatedProject, pageId);
        document.RecordEdit(document.Text, updatedText);
        return UpdateDocument(projects, document, updatedText);
    }

    public void UpdateCourseSettings(ProjectStore projects, string title, string identifier, string language)
    {
        if (CurrentProject is null || _savedProject is null)
            throw new InvalidOperationException("Open a project before changing project settings.");
        _ = projects.UpdateCourseSettings(CurrentProject, title, identifier, language);
        _courseSettings = (title, identifier, language);
        _courseSettingsDirty =
            title != _savedProject.Course.Title ||
            identifier != _savedProject.Course.Identifier ||
            language != _savedProject.Course.Language;
        RebuildCurrentProject(projects);
        UpdateDirtyState();
    }

    public void MarkSaved(OpenProject project)
    {
        if (CurrentProject is null || !string.Equals(CurrentProject.FilePath, project.FilePath, StringComparison.Ordinal))
            throw new InvalidOperationException("Only the current project can be marked saved.");
        CurrentProject = _savedProject = project;
        _courseSettings = (project.Course.Title, project.Course.Identifier, project.Course.Language);
        _courseSettingsDirty = false;
        Structure = new ProjectStructure(project);
        foreach (var document in _documents.Values) document.MarkSaved();
        UpdateDirtyState();
    }

    public void RebindSavedProject(OpenProject project)
    {
        CurrentProject = _savedProject = project;
        _courseSettings = (project.Course.Title, project.Course.Identifier, project.Course.Language);
        _courseSettingsDirty = false;
        Structure = new ProjectStructure(project);
        foreach (var document in _documents.Values) document.MarkSaved();
        UpdateDirtyState();
    }

    private void RebuildCurrentProject(ProjectStore projects)
    {
        if (_savedProject is null) return;
        var project = _savedProject;
        if (_courseSettingsDirty && _courseSettings is { } settings)
            project = projects.UpdateCourseSettings(project, settings.Title, settings.Identifier, settings.Language);
        foreach (var document in _documents.Values.Where(item => item.LastValidText != item.SavedText))
            project = projects.UpdatePage(project, document.PageId, document.LastValidText);
        CurrentProject = project;
        Structure = new ProjectStructure(project);
    }

    private void UpdateDirtyState() =>
        HasUnsavedChanges = _courseSettingsDirty ||
                            _documents.Values.Any(document => document.IsDirty || document.ValidationError is not null);

    public void SelectPage(string? pageId)
    {
        if (pageId is not null && (Structure is null || !Structure.Pages.Any(page => page.Id == pageId)))
            throw new ArgumentException("The selected page is not part of the current project.", nameof(pageId));
        SelectedPageId = pageId;
    }
}

public sealed class PageDocument(string pageId, string text)
{
    private const int HistoryLimit = 100;
    private readonly List<string> _undo = new();
    private readonly List<string> _redo = new();

    public string PageId { get; } = pageId;
    public string Text { get; set; } = text;
    public string SavedText { get; private set; } = text;
    public string LastValidText { get; set; } = text;
    public bool IsDirty => !string.Equals(Text, SavedText, StringComparison.Ordinal);
    public bool IsValid { get; set; } = true;
    public string? ValidationError { get; set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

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

    public void MarkSaved()
    {
        SavedText = Text;
        LastValidText = Text;
        ValidationError = null;
        IsValid = true;
        _undo.Clear();
        _redo.Clear();
    }

    private static void PushHistory(List<string> history, string text)
    {
        if (history.Count == HistoryLimit) history.RemoveAt(0);
        history.Add(text);
    }
}

using ScormFactory.App.Services;
using ScormFactory.Core;
using CommunityToolkit.Maui.Storage;

namespace ScormFactory.App;

public partial class MainPage : ContentPage
{
    private readonly CourseGenerator _generator;
    private readonly IFolderAccess _folders;
    private readonly IFileOpener _opener;
    private readonly TemplateFolderProvider _templates;
    private readonly ProjectStore _projects;
    private readonly ProjectAccess _projectAccess;
    private readonly WorkspaceState _workspace = new();
    private string? _templateFolder;
    private string? _latestIndex;
    private string? _latestFolder;
    private double _sidebarWidth = 260;
    private double _leftPaneHeight = 280;
    private double _workspaceColumnWidth;
    private bool _projectExpanded = true;
    private bool _courseExpanded = true;
    private bool _updatingPageList;
    private bool _navigationReady;
    private bool _loadingEditor;

    public MainPage(
        CourseGenerator generator, IFolderAccess folders, IFileOpener opener,
        TemplateFolderProvider templates, ProjectStore projects, ProjectAccess projectAccess)
    {
        InitializeComponent();
        _generator = generator;
        _folders = folders;
        _opener = opener;
        _templates = templates;
        _projects = projects;
        _projectAccess = projectAccess;
        _navigationReady = true;
        RefreshNavigation(resetSearch: true);
        Loaded += async (_, _) => await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        var template = await _templates.GetAsync();
        _templateFolder = template.Folder;
        TemplateFolderLabel.Text = template.Folder is null ? "Template folder: not configured" : $"Template folder: {template.Folder}";
        try
        {
            await _projectAccess.InitializeAsync();
            await RefreshRecentProjectsAsync();
        }
        catch (Exception ex)
        {
            SetStatus($"Could not load application settings: {ex.Message}", isError: true);
        }
        if (template.Error is not null) SetStatus(template.Error, isError: true);
        UpdateCommandState();
    }

    private async void OnOpenProject(object? sender, EventArgs e)
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Open SCORM Factory project",
                FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                {
                    [DevicePlatform.WinUI] = new[] { ".json" },
                    [DevicePlatform.MacCatalyst] = new[] { "public.json" }
                })
            });
            if (result is null) return;
            await LoadProjectAsync(result.FullPath, remember: true);
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open project: {ex.Message}", isError: true);
        }
    }

    private async Task LoadProjectAsync(string path, bool remember)
    {
        if (_workspace.CurrentProject is not null)
        {
            if (string.Equals(Path.GetFullPath(path), _workspace.CurrentProject.FilePath, StringComparison.OrdinalIgnoreCase))
                return;
            if (!await ConfirmUnsavedChangesAsync()) return;
        }
        if (remember) await _projectAccess.RememberAccessAsync(path);
        else await _projectAccess.RestoreAccessAsync(path);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Project file is missing or has moved: {path}", path);
        var project = await _projects.OpenAsync(path);
        string? outputWarning = null;
        if (!string.IsNullOrWhiteSpace(project.OutputFolder))
        {
            try
            {
                await _projectAccess.RestoreAccessAsync(project.OutputFolder);
                ProjectStore.ValidateOutputFolder(project.OutputFolder);
            }
            catch (Exception ex) { outputWarning = $"Project opened, but its output folder is unavailable: {ex.Message}"; }
        }
        _workspace.SetProject(project);
        _latestFolder = _latestIndex = null;
        _projectExpanded = _courseExpanded = true;
        RefreshNavigation(resetSearch: true);
        WorkspaceTitleLabel.Text = $"Workspace — {project.Name}";
        ProjectSummaryLabel.Text = $"{project.Name}{Environment.NewLine}{project.FilePath}";
        OutputFolderLabel.Text = $"Output folder: {project.OutputFolder ?? "(not selected)"}";
        ProjectStatusLabel.Text = project.Name;
        UpdateCommandState();
        if (_projectAccess.Available)
        {
            ApplicationSettingsStore.RecordOpen(_projectAccess.Settings, project);
            await _projectAccess.SaveAsync();
            await RefreshRecentProjectsAsync();
        }
        SetStatus(outputWarning ?? $"Opened project: {project.Name}", isError: outputWarning is not null);
        UpdateCommandState();
    }

    private async void OnCloseProject(object? sender, EventArgs e)
    {
        if (!await ConfirmUnsavedChangesAsync()) return;
        _workspace.SetProject(null);
        _latestFolder = _latestIndex = null;
        RefreshNavigation(resetSearch: true);
        WorkspaceTitleLabel.Text = "Workspace";
        ProjectSummaryLabel.Text = "No project open";
        OutputFolderLabel.Text = "Output folder: (not selected)";
        ProjectStatusLabel.Text = "No project open";
        SetStatus("Project closed.");
        UpdateCommandState();
    }

    private async Task RefreshRecentProjectsAsync()
    {
        RecentProjects.Children.Clear();
        if (_projectAccess.Settings.RecentProjects.Count == 0)
        {
            RecentProjects.Children.Add(new Label { Text = "No recent projects yet.", FontSize = 12, TextColor = Colors.Gray });
            return;
        }
        foreach (var recent in _projectAccess.Settings.RecentProjects)
        {
            var missing = false;
            string? unavailableReason = null;
            try
            {
                await _projectAccess.RestoreAccessAsync(recent.FilePath);
                if (!File.Exists(recent.FilePath))
                {
                    missing = true;
                    unavailableReason = "missing or moved";
                }
            }
            catch (Exception ex)
            {
                missing = true;
                unavailableReason = ex.Message;
            }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitionCollection
                { new ColumnDefinition { Width = GridLength.Star }, new ColumnDefinition { Width = GridLength.Auto } },
                ColumnSpacing = 6 };
            var open = new Button
            {
                Text = $"{recent.Name} — {recent.LastOpened.ToLocalTime():g}" +
                       (missing ? $" (unavailable: {unavailableReason})" : ""),
                IsEnabled = !missing,
                Command = new Command(async () =>
                {
                    try { await LoadProjectAsync(recent.FilePath, remember: false); }
                    catch (Exception ex) { SetStatus($"Could not reopen project: {ex.Message}", isError: true); }
                })
            };
            var remove = new Button
            {
                Text = "Remove",
                Command = new Command(async () =>
                {
                    ApplicationSettingsStore.Remove(_projectAccess.Settings, recent.FilePath);
                    try { await _projectAccess.SaveAsync(); await RefreshRecentProjectsAsync(); }
                    catch (Exception ex) { SetStatus($"Could not save recent project list: {ex.Message}", isError: true); }
                })
            };
            row.Children.Add(open);
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            RecentProjects.Children.Add(row);
        }
    }

    private async void OnChooseFolder(object? sender, EventArgs e)
    {
        var project = _workspace.CurrentProject;
        if (project is null) return;
        if (_workspace.HasUnsavedChanges && !await SaveProjectAsync()) return;
        project = _workspace.CurrentProject!;
        try
        {
            var picked = await _folders.PickOutputRootAsync();
            if (picked is null) return;
            ProjectStore.ValidateOutputFolder(picked);
            await _projectAccess.RememberAccessAsync(picked);
            _workspace.UpdateProject(await _projects.SetOutputFolderAsync(project, picked));
            OutputFolderLabel.Text = $"Output folder: {_workspace.CurrentProject!.OutputFolder}";
            RefreshNavigation();
            SetStatus($"Project output folder saved: {picked}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not set or save the output folder: {ex.Message}", isError: true);
        }
        UpdateCommandState();
    }

    private async void OnSaveProject(object? sender, EventArgs e) => await SaveProjectAsync();

    private async Task<bool> SaveProjectAsync()
    {
        var project = _workspace.CurrentProject;
        if (project is null) return false;
        var invalidDocument = _workspace.Documents.FirstOrDefault(document => document.ValidationError is not null);
        if (invalidDocument is not null)
        {
            SetStatus($"Cannot save while page '{invalidDocument.PageId}' has invalid JSON or page data.", isError: true);
            return false;
        }

        if (_workspace.IsBusy) return false;
        SetBusy(true);
        try
        {
            _workspace.MarkSaved(await _projects.SaveAsync(project));
            RefreshNavigation();
            SetStatus($"Project saved: {_workspace.CurrentProject!.FilePath}");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"Could not save project: {ex.Message}", isError: true);
            return false;
        }
        finally { SetBusy(false); }
    }

    private async void OnSaveAsProject(object? sender, EventArgs e)
    {
        var project = _workspace.CurrentProject;
        if (project is null) return;
        if (_workspace.Documents.Any(document => document.ValidationError is not null))
        {
            SetStatus("Cannot save while a page has invalid JSON or page data.", isError: true);
            return;
        }

        if (_workspace.IsBusy) return;
        SetBusy(true);
        try
        {
            var fileName = Path.GetFileName(project.FilePath);
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(project.Json));
            var result = await FileSaver.Default.SaveAsync(project.Folder, fileName, stream);
            if (!result.IsSuccessful)
            {
                if (result.Exception is not null) throw result.Exception;
                SetStatus("Save As was cancelled.");
                return;
            }
            if (string.IsNullOrWhiteSpace(result.FilePath))
                throw new IOException("The save dialog did not return a project file path.");

            var path = Path.GetFullPath(result.FilePath);
            await _projectAccess.RememberAccessAsync(path);
            var savedProject = await _projects.OpenAsync(path);
            _workspace.RebindSavedProject(savedProject);
            WorkspaceTitleLabel.Text = $"Workspace — {savedProject.Name}";
            ProjectSummaryLabel.Text = $"{savedProject.Name}{Environment.NewLine}{savedProject.FilePath}";
            OutputFolderLabel.Text = $"Output folder: {savedProject.OutputFolder ?? "(not selected)"}";
            ProjectStatusLabel.Text = savedProject.Name;
            if (_projectAccess.Available)
            {
                ApplicationSettingsStore.RecordOpen(_projectAccess.Settings, savedProject);
                await _projectAccess.SaveAsync();
                await RefreshRecentProjectsAsync();
            }
            RefreshNavigation();
            SetStatus($"Project saved as: {savedProject.FilePath}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not save project as a new file: {ex.Message}", isError: true);
        }
        finally { SetBusy(false); }
    }

    private async Task<bool> ConfirmUnsavedChangesAsync()
    {
        if (!_workspace.HasUnsavedChanges) return true;
        var choice = await DisplayActionSheet(
            "This project has unsaved page changes. Save before continuing?",
            "Cancel", null, "Save", "Discard");
        if (choice == "Save") return await SaveProjectAsync();
        return choice == "Discard";
    }

    private void RefreshNavigation(bool resetSearch = false)
    {
        if (resetSearch)
        {
            _updatingPageList = true;
            PageSearch.Text = string.Empty;
            _updatingPageList = false;
        }
        PageSearch.IsEnabled = _workspace.Structure is not null;
        RenderProjectTree();
        RenderPageList();
        RenderDocumentTabs();
        RenderActiveDocument();
    }

    private void RenderProjectTree()
    {
        ProjectTree.Children.Clear();
        var structure = _workspace.Structure;
        if (structure is null)
        {
            ProjectTree.Children.Add(new Label { Text = "Open a project to see its structure.", FontSize = 12, TextColor = Colors.Gray });
            return;
        }

        ProjectTree.Children.Add(TreeButton($"{(_projectExpanded ? "−" : "+")}  {structure.ProjectName}", 0,
            () => { _projectExpanded = !_projectExpanded; RenderProjectTree(); }));
        if (!_projectExpanded) return;

        ProjectTree.Children.Add(new Label
        {
            Text = $"Project settings — Output: {structure.OutputFolder ?? "(not selected)"}",
            Margin = new Thickness(18, 4, 0, 4), FontSize = 12, LineBreakMode = LineBreakMode.WordWrap
        });
        ProjectTree.Children.Add(TreeButton($"{(_courseExpanded ? "−" : "+")}  Course — {structure.CourseTitle}", 18,
            () => { _courseExpanded = !_courseExpanded; RenderProjectTree(); }));
        if (!_courseExpanded) return;

        foreach (var page in structure.Pages)
        {
            var pageButton = TreeButton($"{page.Number}. {page.Title}", 36, () => SelectPage(page, fromTree: true));
            if (page.Id == _workspace.SelectedPageId)
                pageButton.BackgroundColor = Color.FromArgb("#D7E5FF");
            ProjectTree.Children.Add(pageButton);
        }
    }

    private static Button TreeButton(string text, double indent, Action clicked)
    {
        var button = new Button
        {
            Text = text, Margin = new Thickness(indent, 0, 0, 0),
            Padding = new Thickness(6, 2), FontSize = 12,
            BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#182D50"),
            HorizontalOptions = LayoutOptions.Fill, MinimumHeightRequest = 32
        };
        button.Clicked += (_, _) => clicked();
        return button;
    }

    private void RenderPageList()
    {
        var structure = _workspace.Structure;
        var pages = structure?.FilterPages(PageSearch.Text) ?? Array.Empty<ProjectPage>();
        _updatingPageList = true;
        try
        {
            PageList.ItemsSource = pages;
            PageList.SelectedItem = pages.FirstOrDefault(page => page.Id == _workspace.SelectedPageId);
        }
        finally { _updatingPageList = false; }
        PageListHeading.Text = structure is null ? "Page List" : $"Page List ({structure.Pages.Count})";
        PageListEmpty.Text = structure is null ? "Open a project to see its pages."
            : pages.Count == 0 ? "No pages match the search." : "";
        PageListEmpty.IsVisible = structure is null || pages.Count == 0;
    }

    private void RenderDocumentTabs()
    {
        DocumentTabs.Children.Clear();
        foreach (var document in _workspace.Documents)
        {
            var page = _workspace.Structure!.Pages.First(item => item.Id == document.PageId);
            var tab = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new ColumnDefinition { Width = GridLength.Star },
                    new ColumnDefinition { Width = GridLength.Auto }
                },
                ColumnSpacing = 2,
                BackgroundColor = document.PageId == _workspace.SelectedPageId
                    ? Color.FromArgb("#D7E5FF") : Color.FromArgb("#F3F5FA")
            };
            var select = new Button
            {
                Text = $"{page.Number}. {page.Title}{(document.IsDirty ? " *" : "")}",
                FontSize = 11, Padding = new Thickness(8, 3), BackgroundColor = Colors.Transparent,
                Command = new Command(() =>
                {
                    _workspace.SelectDocument(document.PageId);
                    RefreshNavigation();
                })
            };
            var close = new Button
            {
                Text = "×", FontSize = 11, Padding = new Thickness(6, 3),
                BackgroundColor = Colors.Transparent,
                Command = new Command(async () => await CloseDocumentAsync(document))
            };
            tab.Children.Add(select);
            Grid.SetColumn(close, 1);
            tab.Children.Add(close);
            DocumentTabs.Children.Add(tab);
        }
    }

    private void RenderActiveDocument(bool reloadText = true)
    {
        var document = _workspace.ActiveDocument;
        if (reloadText)
        {
            _loadingEditor = true;
            try { PageJsonEditor.Text = document?.Text ?? string.Empty; }
            finally { _loadingEditor = false; }
        }
        PageJsonEditor.IsEnabled = document is not null && !_workspace.IsBusy;
        EditorSearchEntry.IsEnabled = document is not null && !_workspace.IsBusy;
        FindNextButton.IsEnabled = document is not null && !_workspace.IsBusy;

        if (document is null)
        {
            EditorDocumentStatus.Text = "No page open";
            EditorValidationLabel.Text = "";
            LineNumbersLabel.Text = "1";
            SearchResultLabel.Text = "";
            UpdateCommandState();
            return;
        }

        var page = _workspace.Structure!.Pages.First(item => item.Id == document.PageId);
        EditorDocumentStatus.Text = $"{page.Number}. {page.Title} ({page.Id}) — {(document.IsDirty ? "Unsaved" : "Saved")}";
        EditorValidationLabel.Text = document.ValidationError ?? "";
        var lineCount = Math.Max(1, document.Text.Count(character => character == '\n') + 1);
        LineNumbersLabel.Text = string.Join(Environment.NewLine, Enumerable.Range(1, lineCount));
        UpdateSearchResult();
        UpdateCommandState();
    }

    private void SelectPage(ProjectPage page, bool fromTree)
    {
        _workspace.OpenPage(_projects, page.Id);
        if (fromTree && !_workspace.Structure!.FilterPages(PageSearch.Text).Any(item => item.Id == page.Id))
        {
            _updatingPageList = true;
            PageSearch.Text = string.Empty;
            _updatingPageList = false;
        }
        _projectExpanded = _courseExpanded = true;
        RefreshNavigation();
    }

    private async Task CloseDocumentAsync(PageDocument document)
    {
        if (document.IsDirty || document.ValidationError is not null)
        {
            var choice = await DisplayActionSheet(
                $"Save changes to {document.PageId} before closing?",
                "Cancel", null, "Save", "Discard");
            if (choice == "Cancel" || choice is null) return;
            if (choice == "Save" && !await SaveProjectAsync()) return;
        }
        _workspace.CloseDocument(document.PageId);
        RefreshNavigation();
    }

    private void OnPageJsonTextChanged(object? sender, TextChangedEventArgs e)
    {
        var document = _workspace.ActiveDocument;
        if (_loadingEditor || document is null) return;
        document.RecordEdit(e.OldTextValue ?? string.Empty, e.NewTextValue ?? string.Empty);
        _workspace.UpdateDocument(_projects, document, e.NewTextValue ?? string.Empty);
        RenderProjectTree();
        RenderPageList();
        RenderDocumentTabs();
        RenderActiveDocument(reloadText: false);
        UpdateCommandState();
    }

    private void OnEditorSearchChanged(object? sender, TextChangedEventArgs e) => UpdateSearchResult();

    private void UpdateSearchResult()
    {
        var text = _workspace.ActiveDocument?.Text ?? string.Empty;
        var term = EditorSearchEntry.Text;
        if (string.IsNullOrEmpty(term))
        {
            SearchResultLabel.Text = "";
            return;
        }
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(term, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += term.Length;
        }
        SearchResultLabel.Text = count == 0 ? "No matches" : $"{count} match{(count == 1 ? "" : "es")}";
    }

    private void OnFind(object? sender, EventArgs e)
    {
        EditorSearchEntry.Focus();
    }

    private void OnFindNext(object? sender, EventArgs e)
    {
        var text = _workspace.ActiveDocument?.Text;
        var term = EditorSearchEntry.Text;
        if (text is null || string.IsNullOrEmpty(term)) return;
        var start = Math.Clamp(PageJsonEditor.CursorPosition + PageJsonEditor.SelectionLength, 0, text.Length);
        var index = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
        if (index < 0) index = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return;
        PageJsonEditor.CursorPosition = index;
        PageJsonEditor.SelectionLength = term.Length;
        PageJsonEditor.Focus();
    }

    private void ApplyEditorHistory(string? text)
    {
        var document = _workspace.ActiveDocument;
        if (document is null || text is null) return;
        _loadingEditor = true;
        try { PageJsonEditor.Text = text; }
        finally { _loadingEditor = false; }
        _workspace.UpdateDocument(_projects, document, text);
        RenderProjectTree();
        RenderPageList();
        RenderDocumentTabs();
        RenderActiveDocument(reloadText: false);
    }

    private void OnUndo(object? sender, EventArgs e) => ApplyEditorHistory(_workspace.ActiveDocument?.Undo());
    private void OnRedo(object? sender, EventArgs e) => ApplyEditorHistory(_workspace.ActiveDocument?.Redo());

    private async void OnCopy(object? sender, EventArgs e)
    {
        var selected = GetSelectedEditorText();
        if (selected.Length > 0) await Clipboard.Default.SetTextAsync(selected);
    }

    private async void OnCut(object? sender, EventArgs e)
    {
        var document = _workspace.ActiveDocument;
        var start = PageJsonEditor.CursorPosition;
        var length = PageJsonEditor.SelectionLength;
        var selected = GetSelectedEditorText();
        if (document is null || selected.Length == 0) return;
        await Clipboard.Default.SetTextAsync(selected);
        ReplaceEditorSelection(start, length, string.Empty);
    }

    private async void OnPaste(object? sender, EventArgs e)
    {
        var text = await Clipboard.Default.GetTextAsync();
        if (text is null) return;
        ReplaceEditorSelection(PageJsonEditor.CursorPosition, PageJsonEditor.SelectionLength, text);
    }

    private string GetSelectedEditorText()
    {
        var document = _workspace.ActiveDocument;
        var start = PageJsonEditor.CursorPosition;
        var length = PageJsonEditor.SelectionLength;
        if (document is null || length <= 0 || start < 0 || start + length > document.Text.Length) return string.Empty;
        return document.Text.Substring(start, length);
    }

    private void ReplaceEditorSelection(int start, int length, string replacement)
    {
        var document = _workspace.ActiveDocument;
        if (document is null || start < 0 || start + length > document.Text.Length) return;
        var updated = document.Text.Remove(start, length).Insert(start, replacement);
        document.RecordEdit(document.Text, updated);
        _loadingEditor = true;
        try
        {
            PageJsonEditor.Text = updated;
            PageJsonEditor.CursorPosition = start + replacement.Length;
            PageJsonEditor.SelectionLength = 0;
        }
        finally { _loadingEditor = false; }
        _workspace.UpdateDocument(_projects, document, updated);
        RenderProjectTree();
        RenderPageList();
        RenderDocumentTabs();
        RenderActiveDocument(reloadText: false);
    }

    private void OnPageSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (_navigationReady && !_updatingPageList) RenderPageList();
    }

    private void OnPageListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_updatingPageList && e.CurrentSelection.FirstOrDefault() is ProjectPage page)
            SelectPage(page, fromTree: false);
    }

    private async void OnGenerate(object? sender, EventArgs e)
    {
        var project = _workspace.CurrentProject;
        if (project is null) { SetStatus("Open a project first."); return; }
        SetBusy(true);
        try
        {
            var templateFolder = _templateFolder;
            if (templateFolder is null)
            {
                var template = await _templates.GetAsync();
                templateFolder = _templateFolder = template.Folder;
                if (templateFolder is null)
                {
                    SetStatus(template.Error ?? "Template folder is not configured.", isError: true);
                    return;
                }
            }
            var result = await Task.Run(() => _generator.GenerateAsync(project.Json, templateFolder, project.OutputFolder));
            if (result.Success)
            {
                _latestIndex = result.IndexPath;
                _latestFolder = result.VersionFolder;
                var lines = new List<string> { $"Success: course generated in {result.VersionFolder}" };
                lines.AddRange(result.Warnings.Select(w => "Warning: " + w));
                SetStatus(string.Join(Environment.NewLine, lines));
            }
            else
            {
                SetStatus("Generation failed:" + Environment.NewLine + string.Join(Environment.NewLine, result.Errors.Select(x => "- " + x)), isError: true);
            }
        }
        catch (Exception ex) { SetStatus($"Generation failed: {ex.Message}", isError: true); }
        finally { SetBusy(false); }
    }

    private async void OnCreateScormPackage(object? sender, EventArgs e)
    {
        var latestFolder = _latestFolder;
        if (latestFolder is null) return;
        SetBusy(true);
        try
        {
            var packagePath = Path.Combine(Path.GetDirectoryName(latestFolder)!, Path.GetFileName(latestFolder) + "-scorm12.zip");
            var createdPath = await Task.Run(() => Scorm12Packager.CreatePackage(latestFolder, packagePath));
            SetStatus($"SCORM 1.2 package created: {createdPath}");
        }
        catch (Exception ex) { SetStatus($"SCORM packaging failed: {ex.Message}", isError: true); }
        finally { SetBusy(false); }
    }

    private async void OnOpenCourse(object? sender, EventArgs e)
    {
        if (_latestIndex is null) return;
        var error = await _opener.OpenFileAsync(_latestIndex);
        if (error is not null) SetStatus(error, isError: true);
    }

    private async void OnOpenFolder(object? sender, EventArgs e)
    {
        if (_latestFolder is null) return;
        var error = await _opener.OpenFolderAsync(_latestFolder);
        if (error is not null) SetStatus(error, isError: true);
    }

    private void SetBusy(bool busy)
    {
        _workspace.IsBusy = busy;
        Busy.IsRunning = busy;
        UpdateCommandState();
    }

    private void UpdateCommandState()
    {
        var hasProject = _workspace.CurrentProject is not null;
        var hasDocument = _workspace.ActiveDocument is not null;
        var canEdit = hasDocument && !_workspace.IsBusy;
        PageJsonEditor.IsEnabled = hasDocument && !_workspace.IsBusy;
        EditorSearchEntry.IsEnabled = hasDocument && !_workspace.IsBusy;
        FindNextButton.IsEnabled = hasDocument && !_workspace.IsBusy;
        ProjectTree.IsEnabled = PageSearch.IsEnabled = PageList.IsEnabled = DocumentTabs.IsEnabled = !_workspace.IsBusy;
        var canGenerate = hasProject && _templateFolder is not null && !_workspace.IsBusy;
        OpenProjectButton.IsEnabled = OpenProjectMenuItem.IsEnabled = !_workspace.IsBusy;
        CloseProjectButton.IsEnabled = CloseProjectMenuItem.IsEnabled = hasProject && !_workspace.IsBusy;
        ChooseButton.IsEnabled = ChooseFolderMenuItem.IsEnabled = hasProject && !_workspace.IsBusy;
        SaveButton.IsEnabled = SaveMenuItem.IsEnabled = hasProject && _workspace.HasUnsavedChanges && !_workspace.IsBusy;
        SaveAsButton.IsEnabled = SaveAsMenuItem.IsEnabled = hasProject && !_workspace.IsBusy;
        UndoButton.IsEnabled = UndoMenuItem.IsEnabled = canEdit && _workspace.ActiveDocument!.CanUndo;
        RedoButton.IsEnabled = RedoMenuItem.IsEnabled = canEdit && _workspace.ActiveDocument!.CanRedo;
        CutMenuItem.IsEnabled = CopyMenuItem.IsEnabled = canEdit;
        PasteMenuItem.IsEnabled = FindMenuItem.IsEnabled = canEdit;
        ProjectStatusLabel.Text = !hasProject ? "No project open"
            : _workspace.Documents.Any(document => document.ValidationError is not null)
                ? $"{_workspace.CurrentProject!.Name} — Invalid page JSON"
                : _workspace.HasUnsavedChanges
                    ? $"{_workspace.CurrentProject!.Name} — Unsaved changes"
                    : _workspace.CurrentProject!.Name;
        ExportButton.IsEnabled = GenerateMenuItem.IsEnabled = canGenerate;
        PackageMenuItem.IsEnabled = !_workspace.IsBusy && _latestFolder is not null;
        OpenCourseMenuItem.IsEnabled = !_workspace.IsBusy && _latestIndex is not null;
        OpenFolderMenuItem.IsEnabled = !_workspace.IsBusy && _latestFolder is not null;
    }

    private void OnSidebarSplitterPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (e.StatusType == GestureStatus.Running)
        {
            var newWidth = Math.Clamp(_sidebarWidth + e.TotalX, 190, 440);
            WorkspaceGrid.ColumnDefinitions[1].Width = new GridLength(newWidth);
        }
        else if (e.StatusType == GestureStatus.Completed)
        {
            _sidebarWidth = WorkspaceGrid.ColumnDefinitions[1].Width.Value;
        }
    }

    private void OnLeftPanelSplitterPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (e.StatusType == GestureStatus.Running)
        {
            var available = LeftPanelGrid.Height - 80;
            var newHeight = Math.Clamp(_leftPaneHeight + e.TotalY, 140, Math.Max(140, available - 140));
            LeftPanelGrid.RowDefinitions[0].Height = new GridLength(newHeight);
        }
        else if (e.StatusType == GestureStatus.Completed)
        {
            _leftPaneHeight = LeftPanelGrid.RowDefinitions[0].Height.Value;
        }
    }

    private void OnWorkspaceSplitterPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (e.StatusType == GestureStatus.Started)
        {
            _workspaceColumnWidth = Math.Max(240, (MainContentGrid.Width - 26) / 2);
        }
        else if (e.StatusType == GestureStatus.Running)
        {
            var available = MainContentGrid.Width - 46;
            var newWidth = Math.Clamp(_workspaceColumnWidth + e.TotalX, 220, Math.Max(220, available - 220));
            EditorPreviewGrid.ColumnDefinitions[0].Width = new GridLength(newWidth);
        }
        else if (e.StatusType == GestureStatus.Completed)
        {
            _workspaceColumnWidth = EditorPreviewGrid.ColumnDefinitions[0].Width.Value;
        }
    }

    private async void OnAbout(object? sender, EventArgs e) =>
        await DisplayAlert("About SCORM Factory", "SCORM Factory project workspace", "OK");

    private async void OnExit(object? sender, EventArgs e)
    {
        if (await ConfirmUnsavedChangesAsync()) Application.Current?.Quit();
    }

    private void SetStatus(string message, bool isError = false)
    {
        _workspace.ErrorMessage = isError ? message : null;
        StatusEditor.Text = message;
        StatusLabel.Text = isError ? "Error" : message.Split(Environment.NewLine)[0];
    }
}

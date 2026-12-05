using ScormFactory.App.Services;
using ScormFactory.Core;
using CommunityToolkit.Maui.Storage;
using System.Text;
using System.Text.Json;

namespace ScormFactory.App;

public partial class MainPage : ContentPage
{
    private readonly CourseGenerator _generator;
    private readonly IFolderAccess _folders;
    private readonly IFileOpener _opener;
    private readonly TemplateFolderProvider _templates;
    private readonly ProjectStore _projects;
    private readonly ProjectAccess _projectAccess;
    private readonly CourseRenderService _courseRenderer = new();
    private readonly ProjectValidator _projectValidator = new();
    private readonly TemplateCatalog _templateCatalog = new();
    private readonly SemaphoreSlim _previewWriteGate = new(1, 1);
    private readonly List<string> _retiredPreviewDirectories = new();
    private readonly WorkspaceState _workspace = new();
    private readonly TemplateLibrarySession _templateLibrarySession = new();
    private readonly Dictionary<string, Editor> _pageContentEditors = new(StringComparer.Ordinal);
    private CancellationTokenSource? _previewRefreshCancellation;
    private string? _templateFolder;
    private string? _packagedLegacyTemplateFolder;
    private string? _templateLibraryFolder;
    private string? _latestIndex;
    private string? _latestFolder;
    private string? _previewRoot;
    private string? _previewDirectory;
    private string? _previewPagePath;
    private string? _previewRenderedPageId;
    private Dictionary<string, string> _previewPageIdsByPath = new(StringComparer.Ordinal);
    private double _sidebarWidth = 260;
    private double _leftPaneHeight = 280;
    private double _workspaceColumnWidth;
    private string _workspaceMode = "Split";
    private string _validationStatus = "Not checked";
    private bool _projectExpanded = true;
    private bool _courseExpanded = true;
    private bool _updatingPageList;
    private bool _navigationReady;
    private bool _loadingEditor;
    private bool _preferencesReady;
    private bool _windowCloseAuthorized;
    private bool _windowClosePromptInProgress;
    private TemplateLibrary? _templateLibrary => _templateLibrarySession.Library;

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
        PreviewPane.SizeChanged += (_, _) =>
        {
            if (ViewportPicker.SelectedItem?.ToString() == "Desktop")
                OnViewportChanged(this, EventArgs.Empty);
        };
        SetWorkspaceMode("Split");
        RefreshNavigation(resetSearch: true);
        RefreshCurrentInspectorView();
        Loaded += async (_, _) => await InitializeAsync();
        Unloaded += (_, _) =>
        {
            _templateLibrarySession.Dispose();
        };
    }

    private async Task InitializeAsync()
    {
        try
        {
            await _projectAccess.InitializeAsync();
        }
        catch (Exception ex)
        {
            SetStatus($"Could not load application settings: {ex.Message}", isError: true);
        }

        try
        {
            var configuredFolder = _projectAccess.Available
                ? _projectAccess.Settings.TemplateLibraryFolder
                : null;
            string? accessError = null;
            if (configuredFolder is not null)
            {
                try { await _projectAccess.RestoreAccessAsync(configuredFolder); }
                catch (Exception ex) { accessError = $"Could not restore access to the configured Template Library: {ex.Message}"; }
            }
            if (accessError is not null)
            {
                _templateLibraryFolder = configuredFolder;
                _packagedLegacyTemplateFolder = (await _templates.GetAsync()).Folder;
                _templateFolder = ResolveLegacyTemplateFolder(configuredFolder, _packagedLegacyTemplateFolder);
                UpdateTemplateFolderLabel();
                SetStatus(accessError, isError: true);
            }
            else
            {
                var legacyTemplate = await _templates.GetAsync();
                _packagedLegacyTemplateFolder = legacyTemplate.Folder;
                var template = configuredFolder is null
                    ? legacyTemplate
                    : await _templates.GetAsync(configuredFolder);
                _templateFolder = ResolveLegacyTemplateFolder(configuredFolder, _packagedLegacyTemplateFolder);
                _templateLibraryFolder = template.Folder;
                UpdateTemplateFolderLabel();
                if (template.Error is not null)
                    SetStatus(template.Error, isError: true);
                else if (configuredFolder is null && legacyTemplate.Error is not null)
                    SetStatus(legacyTemplate.Error, isError: true);
                _templateLibrarySession.Dispose();
                if (template.Error is null && _templateLibraryFolder is not null)
                {
                    var snapshot = await _templateLibrarySession.LoadAsync(_templateLibraryFolder);
                    if ((configuredFolder is not null ||
                         File.Exists(Path.Combine(_templateLibraryFolder, "library.json")) ||
                         Directory.Exists(Path.Combine(_templateLibraryFolder, "TemplateLibrary"))) && !snapshot.ScanSucceeded)
                        SetStatus(string.Join(Environment.NewLine, snapshot.Errors), isError: true);
                }
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Could not load Template Library settings: {ex.Message}", isError: true);
        }

        try
        {
            _previewRoot = Path.Combine(FileSystem.CacheDirectory, "scormfactory-preview");
            Directory.CreateDirectory(_previewRoot);
        }
        catch (Exception ex)
        {
            SetStatus($"Could not initialize the preview cache: {ex.Message}", isError: true);
        }
        try
        {
            ApplyWorkspacePreferences(_projectAccess.Settings.Workspace);
            await RefreshRecentProjectsAsync();
        }
        catch (Exception ex)
        {
            SetStatus($"Could not load application settings: {ex.Message}", isError: true);
        }
        _preferencesReady = true;
        RefreshCurrentInspectorView();
        UpdateCommandState();
    }

    private void UpdateTemplateFolderLabel() =>
        TemplateFolderLabel.Text = _templateLibraryFolder is null
            ? "Template Library: not configured"
            : $"Template Library: {_templateLibraryFolder}";

    private static string? ResolveLegacyTemplateFolder(string? libraryFolder, string? fallback)
    {
        if (libraryFolder is null) return fallback;
        var candidates = new[]
        {
            libraryFolder,
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryFolder)))
        };
        foreach (var candidate in candidates.Where(path => path is not null).Distinct(StringComparer.Ordinal))
        {
            try
            {
                if (Directory.Exists(candidate) && Directory.EnumerateFiles(candidate!, "*.html").Any())
                    return candidate;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       ArgumentException or NotSupportedException)
            {
                return fallback;
            }
        }
        return fallback;
    }

    private async void OnApplicationSettings(object? sender, EventArgs e)
    {
        var choice = await DisplayActionSheet(
            $"Template Library location:{Environment.NewLine}{_templateLibraryFolder ?? "(not configured)"}",
            "Close", null, "Choose Template Library Folder...", "Reload Template Library");
        if (choice == "Choose Template Library Folder...")
            await ChooseTemplateLibraryFolderAsync();
        else if (choice == "Reload Template Library")
            await ReloadTemplateLibraryAsync();
    }

    private async Task ChooseTemplateLibraryFolderAsync()
    {
        try
        {
            var selected = await _folders.PickTemplateRootAsync();
            if (selected is null) return;
            var path = Path.GetFullPath(selected);
            var folderInfo = await _templates.GetAsync(path);
            if (folderInfo.Error is not null)
                throw new IOException(folderInfo.Error);

            await _templateLibrarySession.SwitchAsync(
                path,
                _projectAccess.Settings,
                _projectAccess.SaveAsync,
                () => _projectAccess.RememberAccessAsync(path));
            _templateLibraryFolder = path;
            _templateFolder = ResolveLegacyTemplateFolder(path, _packagedLegacyTemplateFolder);
            UpdateTemplateFolderLabel();
            RefreshCurrentInspectorView();
            QueuePreviewRefresh();
            SetStatus($"Template Library changed to: {path}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not change the Template Library folder: {ex.Message}", isError: true);
        }
        finally
        {
            UpdateCommandState();
        }
    }

    private async Task ReloadTemplateLibraryAsync()
    {
        var configuredFolder = _templateLibraryFolder;
        if (configuredFolder is null)
        {
            SetStatus("No Template Library folder is configured.", isError: true);
            return;
        }
        if (_templateLibrary is null)
        {
            try
            {
                if (_projectAccess.Available)
                    await _projectAccess.RestoreAccessAsync(configuredFolder);
                var folderInfo = await _templates.GetAsync(configuredFolder);
                if (folderInfo.Error is not null)
                    throw new IOException(folderInfo.Error);
                await _templateLibrarySession.LoadValidatedAsync(folderInfo.Folder ?? configuredFolder);
                RefreshCurrentInspectorView();
                QueuePreviewRefresh();
                SetStatus($"Template Library reloaded from: {configuredFolder}");
            }
            catch (Exception ex)
            {
                SetStatus($"Could not reload the Template Library: {ex.Message}", isError: true);
            }
            return;
        }
        try
        {
            await _templateLibrarySession.ReloadAsync();
            RefreshCurrentInspectorView();
            QueuePreviewRefresh();
            SetStatus($"Template Library reloaded from: {_templateLibraryFolder}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not reload the Template Library: {ex.Message}", isError: true);
        }
    }

    private async void OnExportTemplateCatalogue(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy) return;
        var library = _templateLibrary;
        if (library is null)
        {
            SetStatus("No Template Library is loaded. Select or reload one in Application Settings.", isError: true);
            return;
        }

        SetBusy(true);
        try
        {
            var json = await library.GetCatalogueJsonAsync();
            using var catalogue = JsonDocument.Parse(json);
            var count = catalogue.RootElement.GetProperty("templates").GetArrayLength();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            var result = await FileSaver.Default.SaveAsync("template-catalogue.json", stream, CancellationToken.None);
            if (!result.IsSuccessful)
            {
                if (result.Exception is OperationCanceledException)
                    SetStatus("Template catalogue export cancelled.");
                else
                    SetStatus($"Could not export the template catalogue: {result.Exception?.Message ?? "No file was saved."}", isError: true);
                return;
            }
            SetStatus($"Exported {count} templates to: {result.FilePath}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not export the template catalogue: {ex.Message}", isError: true);
        }
        finally { SetBusy(false); }
    }

    private async void OnNewProject(object? sender, EventArgs e)
    {
        if (_workspace.IsBusy || !await ConfirmUnsavedChangesAsync()) return;
        SetBusy(true);
        string? createdPath = null;
        try
        {
            var customer = await DisplayPromptAsync("New project", "Customer name:");
            if (customer is null) return;
            var name = await DisplayPromptAsync("New project", "Project name (without .json):");
            if (name is null) return;
            var projectTemplateFolder = _templateFolder ?? _templateLibraryFolder;
            if (projectTemplateFolder is null)
                throw new IOException("The template folder must be configured before creating projects.");
            var projectTemplateRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectTemplateFolder));
            if (string.Equals(Path.GetFileName(projectTemplateRoot), "TemplateLibrary", StringComparison.OrdinalIgnoreCase))
                projectTemplateRoot = Path.GetDirectoryName(projectTemplateRoot) ?? projectTemplateRoot;
            var factoryFolder = Path.GetDirectoryName(projectTemplateRoot)
                ?? throw new IOException("The configured template folder has no parent folder.");
            var initial = Path.Combine(factoryFolder, "Projects");
            if (!Directory.Exists(initial))
                throw new DirectoryNotFoundException($"The Projects folder is missing: {initial}. Copy the supplied SCORM Factory folder first.");
            var root = await _folders.PickProjectsRootAsync(initial);
            if (root is null) return;
            await _projectAccess.RememberAccessAsync(root);
            var project = await _projects.CreateAsync(root, customer, name);
            createdPath = project.FilePath;
            await LoadProjectAsync(project.FilePath, remember: true, confirmSwitch: false);
        }
        catch (Exception ex)
        {
            SetStatus(createdPath is null
                ? $"Could not create project: {ex.Message}"
                : $"Project created at {createdPath}, but could not be opened: {ex.Message}", isError: true);
        }
        finally { SetBusy(false); }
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

    private async Task LoadProjectAsync(string path, bool remember, bool confirmSwitch = true)
    {
        if (_workspace.CurrentProject is not null)
        {
            if (string.Equals(Path.GetFullPath(path), _workspace.CurrentProject.FilePath, StringComparison.OrdinalIgnoreCase))
                return;
            if (confirmSwitch && !await ConfirmUnsavedChangesAsync()) return;
        }
        if (remember) await _projectAccess.RememberAccessAsync(path);
        else await _projectAccess.RestoreAccessAsync(path);
        ProjectStore.ValidateLocation(path);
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
        InvalidateValidation();
        _latestFolder = _latestIndex = null;
        ClearPreview();
        _projectExpanded = _courseExpanded = true;
        RefreshNavigation(resetSearch: true);
        RefreshCurrentInspectorView();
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
        InvalidateValidation();
        _latestFolder = _latestIndex = null;
        ClearPreview();
        RefreshNavigation(resetSearch: true);
        RefreshCurrentInspectorView();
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
            InvalidateValidation();
            OutputFolderLabel.Text = $"Output folder: {_workspace.CurrentProject!.OutputFolder}";
            RefreshNavigation();
            RefreshCurrentInspectorView();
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
            var savedProject = await _projects.SaveAsync(project);
            _workspace.MarkSaved(savedProject);
            InvalidateValidation();
            RefreshNavigation();
            if (_projectAccess.Available &&
                ApplicationSettingsStore.UpdateRecentProjectName(_projectAccess.Settings, savedProject))
            {
                try
                {
                    await _projectAccess.SaveAsync();
                    await RefreshRecentProjectsAsync();
                }
                catch (Exception ex)
                {
                    SetStatus($"Project saved, but its recent-project name could not be updated: {ex.Message}", isError: true);
                    return true;
                }
            }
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

    private async void OnValidateProject(object? sender, EventArgs e)
    {
        var project = _workspace.CurrentProject;
        if (project is null)
        {
            SetStatus("Open a project before validating.", isError: true);
            return;
        }
        if (_workspace.IsBusy) return;

        SetBusy(true);
        try
        {
            var result = await _projectValidator.ValidateAsync(project, _templateFolder,
                templateLibraryFolder: _templateLibraryFolder);
            var errors = result.Errors.ToList();
            var warnings = result.Warnings.ToList();
            var pageStatuses = result.PageStatuses.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            foreach (var document in _workspace.Documents.Where(item => item.ValidationError is not null))
            {
                errors.Add($"Page '{document.PageId}' has invalid editor JSON: {document.ValidationError}");
                pageStatuses[document.PageId] = "Invalid JSON";
            }
            _workspace.Structure?.SetPageValidationStatuses(pageStatuses);
            RenderPageList();

            if (!File.Exists(project.FilePath))
            {
                errors.Add($"Project file is missing: {project.FilePath}");
            }
            else
            {
                try
                {
                    var diskContents = await File.ReadAllTextAsync(project.FilePath);
                    if (!string.Equals(diskContents, project.OriginalJson, StringComparison.Ordinal))
                        warnings.Add("The project file changed outside the editor; reopen it before saving.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"Project file cannot be checked: {ex.Message}");
                }
            }

            _validationStatus = errors.Count > 0
                ? "Invalid"
                : warnings.Count > 0 ? "Valid with warnings" : "Valid";
            var lines = new List<string> { $"Project validation: {_validationStatus}" };
            lines.AddRange(errors.Select(error => "Error: " + error));
            lines.AddRange(warnings.Select(warning => "Warning: " + warning));
            lines.Add("Media: not checked; the project schema does not define media paths.");
            SetStatus(string.Join(Environment.NewLine, lines), isError: errors.Count > 0);
        }
        catch (Exception ex)
        {
            _validationStatus = "Failed";
            SetStatus($"Project validation failed: {ex.Message}", isError: true);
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
            var name = await DisplayPromptAsync("Save As", "New project file name (without .json):");
            if (name is null) return;
            if (OperatingSystem.IsMacCatalyst())
            {
                var folder = await _folders.PickProjectsRootAsync(project.Folder);
                if (folder is null) return;
                if (!string.Equals(Path.GetFullPath(folder), Path.GetFullPath(project.Folder), StringComparison.Ordinal))
                    throw new IOException("Select the current customer folder so that project media remains available.");
                await _projectAccess.RememberAccessAsync(folder);
            }
            var savedProject = await _projects.SaveCopyAsync(project, name);
            await _projectAccess.RememberAccessAsync(savedProject.FilePath);
            _workspace.RebindSavedProject(savedProject);
            InvalidateValidation();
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
            RefreshCurrentInspectorView();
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
        return await ConfirmUnsavedChangesAsync(
            _workspace.HasUnsavedChanges,
            "This project has unsaved page or project settings changes. Save before continuing? " +
            "Choose Cancel to return to editing.");
    }

    private Task<bool> ConfirmUnsavedChangesAsync(bool hasUnsavedChanges, string message) =>
        UnsavedChangesGuard.CanContinueAsync(
            hasUnsavedChanges,
            async () =>
            {
                var choice = await DisplayActionSheet(message, "Cancel", null, "Save", "Discard");
                return choice switch
                {
                    "Save" => UnsavedChangesChoice.Save,
                    "Discard" => UnsavedChangesChoice.Discard,
                    _ => UnsavedChangesChoice.Cancel
                };
            },
            SaveProjectAsync);

    public async Task<bool> PrepareWindowCloseAsync()
    {
        if (_workspace.IsBusy)
        {
            SetStatus("Wait for the current operation to finish before closing.", isError: true);
            return false;
        }
        if (_windowClosePromptInProgress)
            return false;

        _windowClosePromptInProgress = true;
        try
        {
            _windowCloseAuthorized = await ConfirmUnsavedChangesAsync();
            return _windowCloseAuthorized;
        }
        catch (Exception ex)
        {
            _windowCloseAuthorized = false;
            SetStatus($"Could not confirm unsaved changes before closing: {ex.Message}", isError: true);
            return false;
        }
        finally
        {
            _windowClosePromptInProgress = false;
        }
    }

    public bool ConsumeWindowCloseAuthorization()
    {
        var authorized = _windowCloseAuthorized;
        _windowCloseAuthorized = false;
        return authorized;
    }

    public void ReportWindowCloseProtectionUnavailable() =>
        SetStatus("Native window-close protection could not be initialized.", isError: true);

    public void ReportWindowCloseFailure(Exception exception) =>
        SetStatus($"Could not close the application safely: {exception.Message}", isError: true);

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
        RefreshProjectHeader();
    }

    private void RefreshProjectHeader()
    {
        var project = _workspace.CurrentProject;
        WorkspaceTitleLabel.Text = project is null ? "Workspace" : $"Workspace — {project.Name}";
        ProjectSummaryLabel.Text = project is null
            ? "No project open"
            : $"{project.Name}{Environment.NewLine}{project.FilePath}";
        OutputFolderLabel.Text = $"Output folder: {project?.OutputFolder ?? "(not selected)"}";
    }

    private void InvalidateValidation()
    {
        _validationStatus = "Not checked";
        _workspace.Structure?.ResetPageValidationStatuses();
    }

    private void ApplyWorkspacePreferences(WorkspacePreferences preferences)
    {
        _workspaceMode = preferences.LayoutMode;
        _sidebarWidth = preferences.SidebarWidth;
        _leftPaneHeight = preferences.ExplorerHeight;
        _workspaceColumnWidth = preferences.EditorColumnWidth ?? 0;
        WorkspaceGrid.ColumnDefinitions[1].Width = new GridLength(_sidebarWidth);
        LeftPanelGrid.RowDefinitions[0].Height = new GridLength(_leftPaneHeight);
        if (_workspaceColumnWidth > 0 && MainContentGrid.Width > 0)
            _workspaceColumnWidth = Math.Clamp(_workspaceColumnWidth, 220, Math.Max(220, MainContentGrid.Width - 266));
        SetWorkspaceMode(_workspaceMode);
    }

    private async Task SaveWorkspacePreferencesAsync()
    {
        if (!_preferencesReady || !_projectAccess.Available) return;
        var preferences = _projectAccess.Settings.Workspace;
        preferences.LayoutMode = _workspaceMode;
        preferences.SidebarWidth = _sidebarWidth;
        preferences.ExplorerHeight = _leftPaneHeight;
        preferences.EditorColumnWidth = _workspaceColumnWidth > 0 ? _workspaceColumnWidth : null;
        try { await _projectAccess.SaveAsync(); }
        catch (Exception ex) { SetStatus($"Workspace changed, but preferences could not be saved: {ex.Message}", isError: true); }
    }

    private void OnInspectorViewChanged(object? sender, EventArgs e)
    {
        var index = InspectorViewPicker.SelectedIndex;
        PreviewContent.IsVisible = index == 0;
        PageSettingsContent.IsVisible = index == 1;
        TemplateInfoContent.IsVisible = index == 2;
        ProjectSettingsContent.IsVisible = index == 3;
        InspectorHeadingLabel.Text = index switch
        {
            1 => "Page Settings",
            2 => "Template Info",
            3 => "Project Settings",
            _ => "Learner Preview"
        };
        if (_navigationReady) RefreshCurrentInspectorView();
    }

    private void RefreshCurrentInspectorView()
    {
        switch (InspectorViewPicker.SelectedIndex)
        {
            case 1:
                RefreshPageSettings();
                break;
            case 2:
                _ = RefreshTemplateInfoAsync();
                break;
            case 3:
                RefreshProjectSettings();
                break;
        }
    }

    private void RefreshPageSettings()
    {
        _pageContentEditors.Clear();
        PageContentSettings.Children.Clear();
        var page = _workspace.CurrentProject?.Course.Pages
            .FirstOrDefault(item => item.Id == _workspace.SelectedPageId);
        PageIdSettingEntry.Text = page?.Id ?? "";
        PageTemplateIdEntry.Text = page?.TemplateId ?? "";
        if (page is null)
        {
            PageSettingsMessageLabel.Text = "Open a project and select a page to edit its settings.";
        }
        else
        {
            foreach (var (key, value) in page.Content.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                var editor = new Editor
                {
                    Text = value,
                    FontFamily = "monospace",
                    FontSize = 12,
                    AutoSize = EditorAutoSizeOption.Disabled,
                    HeightRequest = 88
                };
                _pageContentEditors.Add(key, editor);
                PageContentSettings.Children.Add(new Label { Text = key, FontSize = 11 });
                PageContentSettings.Children.Add(editor);
            }
            if (page.Content.Count == 0)
                PageContentSettings.Children.Add(new Label { Text = "This page has no string content fields.", FontSize = 11 });
            PageSettingsMessageLabel.Text = "Page ID is kept stable for open document tabs. Apply changes, then use Save.";
        }
        UpdateCommandState();
    }

    private async Task RefreshTemplateInfoAsync()
    {
        var page = _workspace.CurrentProject?.Course.Pages
            .FirstOrDefault(item => item.Id == _workspace.SelectedPageId);
        if (page is null)
        {
            TemplateInfoStatusLabel.Text = "Open a project and select a page to inspect its template.";
            TemplateInfoIdLabel.Text = "";
            TemplateInfoAvailabilityLabel.Text = "";
            TemplateInfoPathLabel.Text = "";
            TemplateRequiredFieldsLabel.Text = "";
            TemplateCatalogListLabel.Text = "";
            return;
        }

        var pageId = page.Id;
        TemplateInfoStatusLabel.Text = "Reading template information...";
        TemplateInfoIdLabel.Text = $"Template ID: {page.TemplateId}";
        var info = await _templateCatalog.GetInfoAsync(_templateFolder, page.TemplateId);
        TemplateLibrarySnapshot? librarySnapshot = null;
        string? libraryError = null;
        if (_templateLibrary is not null && _templateLibraryFolder is not null &&
            (File.Exists(Path.Combine(_templateLibraryFolder, "library.json")) ||
             Directory.Exists(Path.Combine(_templateLibraryFolder, "TemplateLibrary"))))
        {
            try { librarySnapshot = await _templateLibrary.GetSnapshotAsync(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or NotSupportedException)
            {
                libraryError = $"Template library cannot be read: {ex.Message}";
            }
        }
        var currentTemplateId = _workspace.CurrentProject?.Course.Pages
            .FirstOrDefault(item => item.Id == pageId)?.TemplateId;
        var currentVersion = _workspace.CurrentProject?.Course.Pages
            .FirstOrDefault(item => item.Id == pageId)?.TemplateVersion;
        if (_workspace.SelectedPageId != pageId || currentTemplateId != page.TemplateId ||
            currentVersion != page.TemplateVersion) return;
        TemplateInfoAvailabilityLabel.Text = info.IsAvailable ? "HTML template file: Available" : "HTML template file: Unavailable";
        TemplateInfoPathLabel.Text = info.FilePath ?? info.Error ?? "Template path unavailable.";
        TemplateRequiredFieldsLabel.Text = info.IsAvailable && info.RequiredContentFields.Count > 0
            ? string.Join(", ", info.RequiredContentFields)
            : info.IsAvailable ? "No content placeholders found." : "Unavailable until the template can be read.";
        TemplateCatalogListLabel.Text = info.AvailableTemplateIds.Count > 0
            ? string.Join(", ", info.AvailableTemplateIds)
            : "No template HTML files found.";
        if (librarySnapshot is not null)
        {
            var registered = librarySnapshot.Packages
                .Where(package => package.Identity.Kind == "template" && package.Enabled && package.MetadataValid)
                .Select(package => $"{package.Identity.Id}@{package.Identity.Version}")
                .ToArray();
            var diagnostics = librarySnapshot.Errors
                .Concat(librarySnapshot.Packages.SelectMany(package => package.Errors)).ToArray();
            TemplateCatalogListLabel.Text += Environment.NewLine +
                $"Discovered library templates (eligibility checked separately): {(registered.Length == 0 ? "none" : string.Join(", ", registered))}";
            if (diagnostics.Length > 0)
                TemplateCatalogListLabel.Text += Environment.NewLine + string.Join(Environment.NewLine, diagnostics);
        }
        if (libraryError is not null)
            TemplateCatalogListLabel.Text += Environment.NewLine + libraryError;
        TemplateInfoStatusLabel.Text = info.Error ?? "Template information is based on the configured HTML file.";
        if (page.TemplateVersion is not null)
        {
            var package = librarySnapshot?.Packages.FirstOrDefault(item =>
                item.Identity.Kind == "template" &&
                item.Identity.Id.Equals(page.TemplateId, StringComparison.OrdinalIgnoreCase) &&
                item.Identity.Version == page.TemplateVersion);
            TemplateInfoIdLabel.Text = $"Template ID: {page.TemplateId}@{page.TemplateVersion}";
            var available = librarySnapshot?.ScanSucceeded == true && package is { Enabled: true, MetadataValid: true };
            TemplateInfoAvailabilityLabel.Text = available ? "Library package: Available" : "Library package: Unavailable";
            TemplateInfoPathLabel.Text = package?.Directory ?? libraryError ?? "Versioned template was not found.";
            TemplateRequiredFieldsLabel.Text = "Unavailable until the package schema is read.";
            TemplateInfoStatusLabel.Text = available ? package!.Description :
                package is null ? "Versioned template was not found or the library is unavailable." :
                package.Enabled ? string.Join(" ", package.Errors) : "The template is disabled.";
            if (available)
            {
                try
                {
                    using var schema = System.Text.Json.JsonDocument.Parse(package!.FileContents[package.Files["schema"][0]].ToArray());
                    if (schema.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                        schema.RootElement.TryGetProperty("required", out var required) &&
                        required.ValueKind == System.Text.Json.JsonValueKind.Array)
                        TemplateRequiredFieldsLabel.Text = string.Join(", ", required.EnumerateArray()
                            .Where(value => value.ValueKind == System.Text.Json.JsonValueKind.String)
                            .Select(value => value.GetString()));
                    else
                        TemplateRequiredFieldsLabel.Text = "No required fields declared.";
                }
                catch (System.Text.Json.JsonException ex)
                {
                    TemplateInfoAvailabilityLabel.Text = "Library package: Invalid schema";
                    TemplateInfoStatusLabel.Text = $"Cannot read template schema: {ex.Message}";
                }
            }
        }
    }

    private void RefreshProjectSettings()
    {
        var project = _workspace.CurrentProject;
        CourseTitleSettingEntry.Text = project?.Course.Title ?? "";
        CourseIdentifierSettingEntry.Text = project?.Course.Identifier ?? "";
        CourseLanguageSettingEntry.Text = project?.Course.Language ?? "";
        ProjectSettingsOutputFolderLabel.Text = project?.OutputFolder ?? "(not selected)";
        ProjectSettingsMessageLabel.Text = project is null
            ? "Open a project to edit its supported course settings."
            : "Apply changes to update the in-memory project, then use Save.";
        UpdateCommandState();
    }

    private void OnApplyPageSettings(object? sender, EventArgs e)
    {
        var pageId = _workspace.SelectedPageId;
        if (pageId is null) return;
        try
        {
            var content = _pageContentEditors.ToDictionary(
                item => item.Key, item => item.Value.Text ?? "", StringComparer.Ordinal);
            var valid = _workspace.UpdatePageSettings(
                _projects, pageId, PageTemplateIdEntry.Text ?? "", content);
            if (!valid)
                throw new CourseValidationException(new[] { $"Page '{pageId}' settings are not valid." });
            InvalidateValidation();
            RefreshNavigation();
            RefreshCurrentInspectorView();
            HandlePreviewEdit(true);
            SetStatus($"Page settings applied in memory for '{pageId}'. Save the project to persist them.");
        }
        catch (Exception ex)
        {
            PageSettingsMessageLabel.Text = $"Could not apply page settings: {ex.Message}";
            SetStatus($"Could not apply page settings: {ex.Message}", isError: true);
        }
    }

    private void OnApplyProjectSettings(object? sender, EventArgs e)
    {
        if (_workspace.CurrentProject is null) return;
        try
        {
            _workspace.UpdateCourseSettings(
                _projects,
                CourseTitleSettingEntry.Text ?? "",
                CourseIdentifierSettingEntry.Text ?? "",
                CourseLanguageSettingEntry.Text ?? "");
            InvalidateValidation();
            RefreshNavigation();
            RefreshCurrentInspectorView();
            QueuePreviewRefresh();
            SetStatus("Project settings applied in memory. Save the project to persist them.");
        }
        catch (Exception ex)
        {
            ProjectSettingsMessageLabel.Text = $"Could not apply project settings: {ex.Message}";
            SetStatus($"Could not apply project settings: {ex.Message}", isError: true);
        }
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
                    RefreshCurrentInspectorView();
                    QueuePreviewRefresh();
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
        RefreshCurrentInspectorView();
        QueuePreviewRefresh();
    }

    private async Task CloseDocumentAsync(PageDocument document)
    {
        if (!await ConfirmUnsavedChangesAsync(
                document.IsDirty || document.ValidationError is not null,
                $"Save changes to {document.PageId} before closing? Choose Cancel to return to editing."))
            return;
        _workspace.CloseDocument(document.PageId);
        InvalidateValidation();
        RefreshNavigation();
        RefreshCurrentInspectorView();
        QueuePreviewRefresh();
    }

    private void OnPageJsonTextChanged(object? sender, TextChangedEventArgs e)
    {
        var document = _workspace.ActiveDocument;
        if (_loadingEditor || document is null) return;
        document.RecordEdit(e.OldTextValue ?? string.Empty, e.NewTextValue ?? string.Empty);
        var isValid = _workspace.UpdateDocument(_projects, document, e.NewTextValue ?? string.Empty);
        InvalidateValidation();
        RenderProjectTree();
        RenderPageList();
        RenderDocumentTabs();
        RenderActiveDocument(reloadText: false);
        UpdateCommandState();
        HandlePreviewEdit(isValid);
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
        var isValid = _workspace.UpdateDocument(_projects, document, text);
        InvalidateValidation();
        RenderProjectTree();
        RenderPageList();
        RenderDocumentTabs();
        RenderActiveDocument(reloadText: false);
        HandlePreviewEdit(isValid);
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
        var isValid = _workspace.UpdateDocument(_projects, document, updated);
        InvalidateValidation();
        RenderProjectTree();
        RenderPageList();
        RenderDocumentTabs();
        RenderActiveDocument(reloadText: false);
        HandlePreviewEdit(isValid);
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
            if (templateFolder is null && _templateLibraryFolder is null)
            {
                var template = await _templates.GetAsync();
                templateFolder = _templateFolder = template.Folder;
                if (templateFolder is null && _templateLibraryFolder is null)
                {
                    SetStatus(template.Error ?? "Template folder is not configured.", isError: true);
                    return;
                }
            }
            var result = await Task.Run(() => _generator.GenerateAsync(project.Json, templateFolder,
                project.OutputFolder, projectFolder: project.Folder, templateLibraryFolder: _templateLibraryFolder));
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

    private void OnJsonOnly(object? sender, EventArgs e) => SetWorkspaceMode("JSON");
    private void OnSplitView(object? sender, EventArgs e) => SetWorkspaceMode("Split");
    private void OnPreviewOnly(object? sender, EventArgs e) => SetWorkspaceMode("Preview");

    private void SetWorkspaceMode(string mode)
    {
        _workspaceMode = mode;
        var showEditor = mode != "Preview";
        var showPreview = mode != "JSON";
        var split = showEditor && showPreview;
        EditorPane.IsVisible = showEditor;
        PreviewPane.IsVisible = showPreview;
        WorkspaceSplitter.IsVisible = split;
        EditorPreviewGrid.ColumnDefinitions[0].Width = !showEditor
            ? new GridLength(0)
            : split && _workspaceColumnWidth > 0 ? new GridLength(_workspaceColumnWidth) : GridLength.Star;
        EditorPreviewGrid.ColumnDefinitions[1].Width = split
            ? new GridLength(6) : new GridLength(0);
        EditorPreviewGrid.ColumnDefinitions[2].Width = showPreview
            ? GridLength.Star : new GridLength(0);
        JsonOnlyButton.BackgroundColor = mode == "JSON" ? Color.FromArgb("#D7E5FF") : Colors.White;
        SplitViewButton.BackgroundColor = mode == "Split" ? Color.FromArgb("#D7E5FF") : Colors.White;
        PreviewOnlyButton.BackgroundColor = mode == "Preview" ? Color.FromArgb("#D7E5FF") : Colors.White;
        if (_preferencesReady) _ = SaveWorkspacePreferencesAsync();
    }

    private void OnViewportChanged(object? sender, EventArgs e)
    {
        CoursePreview.WidthRequest = ViewportPicker.SelectedItem?.ToString() switch
        {
            "Tablet" => 768,
            "Mobile" => 390,
            _ => PreviewPane.Width > 0 ? Math.Max(200, PreviewPane.Width - 20) : -1
        };
    }

    private async void OnZoomChanged(object? sender, EventArgs e)
    {
        await OnZoomChangedAsync();
    }

    private async void OnRefreshPreview(object? sender, EventArgs e)
    {
        CancelQueuedPreviewRefresh();
        var cancellation = new CancellationTokenSource();
        _previewRefreshCancellation = cancellation;
        try
        {
            await RefreshPreviewAsync(cancellation.Token);
        }
        finally
        {
            if (ReferenceEquals(_previewRefreshCancellation, cancellation))
                _previewRefreshCancellation = null;
            cancellation.Dispose();
        }
    }

    private async void OnOpenPreviewExternally(object? sender, EventArgs e)
    {
        if (_previewPagePath is null) return;
        var error = await _opener.OpenFileAsync(_previewPagePath);
        if (error is not null)
        {
            PreviewStatusLabel.Text = error;
            SetStatus(error, isError: true);
        }
    }

    private void OnPreviewNavigating(object? sender, WebNavigatingEventArgs e)
    {
        if (!Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) ||
            !uri.IsFile ||
            !_previewPageIdsByPath.TryGetValue(Path.GetFullPath(uri.LocalPath), out var pageId))
        {
            e.Cancel = true;
            PreviewStatusLabel.Text = "Navigation outside the generated course preview is blocked.";
            return;
        }

        if (_workspace.Structure?.Pages.Any(page => page.Id == pageId) != true)
        {
            e.Cancel = true;
            return;
        }

        if (_workspace.SelectedPageId != pageId)
        {
            _workspace.OpenPage(_projects, pageId);
            RefreshNavigation();
            RefreshCurrentInspectorView();
        }
    }

    private void OnPreviewNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success)
        {
            var message = $"Preview page could not be loaded: {e.Result}.";
            PreviewStatusLabel.Text = message;
            SetStatus(message, isError: true);
            return;
        }

        if (Uri.TryCreate(e.Url, UriKind.Absolute, out var navigatedUri) &&
            navigatedUri.IsFile &&
            _previewPageIdsByPath.TryGetValue(Path.GetFullPath(navigatedUri.LocalPath), out var pageId))
        {
            _previewRenderedPageId = pageId;
            _previewPagePath = Path.GetFullPath(navigatedUri.LocalPath);
            UpdateCommandState();
        }

        foreach (var directory in _retiredPreviewDirectories.ToArray())
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                _retiredPreviewDirectories.Remove(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var message = $"Could not clean a previous preview cache: {ex.Message}";
                PreviewStatusLabel.Text = message;
                SetStatus(message, isError: true);
            }
        }
        _ = OnZoomChangedAsync();
    }

    private Task OnZoomChangedAsync()
    {
        if (CoursePreview.Source is null) return Task.CompletedTask;
        var zoom = ZoomPicker.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(zoom)) return Task.CompletedTask;
        return ApplyPreviewZoomAsync(zoom);
    }

    private async Task ApplyPreviewZoomAsync(string zoom)
    {
        try
        {
            await CoursePreview.EvaluateJavaScriptAsync(
                $"document.documentElement.style.zoom='{zoom.Replace("%", "", StringComparison.Ordinal)}%';");
        }
        catch (Exception ex)
        {
            PreviewStatusLabel.Text = $"Could not apply preview zoom: {ex.Message}";
        }
    }

    private void HandlePreviewEdit(bool isValid)
    {
        if (isValid)
        {
            QueuePreviewRefresh();
            return;
        }
        CancelQueuedPreviewRefresh();
        PreviewStatusLabel.Text = "Preview unchanged; the active page has invalid JSON or page data.";
    }

    private void QueuePreviewRefresh()
    {
        CancelQueuedPreviewRefresh();
        var document = _workspace.ActiveDocument;
        if (document?.ValidationError is not null) return;
        var cancellation = new CancellationTokenSource();
        _previewRefreshCancellation = cancellation;
        _ = RefreshPreviewAfterDelayAsync(cancellation);
    }

    private void CancelQueuedPreviewRefresh()
    {
        var cancellation = _previewRefreshCancellation;
        _previewRefreshCancellation = null;
        cancellation?.Cancel();
    }

    private async Task RefreshPreviewAfterDelayAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(350, cancellation.Token);
            await RefreshPreviewAsync(cancellation.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_previewRefreshCancellation, cancellation))
                _previewRefreshCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task RefreshPreviewAsync(CancellationToken cancellationToken)
    {
        var project = _workspace.CurrentProject;
        var pageId = _workspace.SelectedPageId;
        if (project is null || pageId is null)
        {
            PreviewStatusLabel.Text = "Open a project and select a page to preview.";
            return;
        }
        if (_workspace.ActiveDocument?.ValidationError is not null)
        {
            PreviewStatusLabel.Text = "Preview unchanged; the active page has invalid JSON or page data.";
            return;
        }
        try
        {
            PreviewStatusLabel.Text = "Rendering course preview…";
            var result = await _courseRenderer.RenderAsync(project.Json, _templateFolder,
                cancellationToken, project.Folder, _templateLibraryFolder);
            if (cancellationToken.IsCancellationRequested) return;
            if (!result.Success)
            {
                var message = "Preview unchanged. " + string.Join(" ", result.Errors);
                PreviewStatusLabel.Text = message;
                SetStatus(message, isError: true);
                return;
            }

            var page = result.Pages.FirstOrDefault(item => item.PageId == pageId);
            if (page is null)
            {
                PreviewStatusLabel.Text = $"Preview unavailable: page '{pageId}' is not in the rendered project.";
                return;
            }

            await _previewWriteGate.WaitAsync(cancellationToken);
            string previewDirectory;
            try
            {
                if (project.Json != _workspace.CurrentProject?.Json ||
                    pageId != _workspace.SelectedPageId ||
                    cancellationToken.IsCancellationRequested)
                    return;
                var previewRoot = _previewRoot ?? throw new InvalidOperationException("Preview cache is not initialized.");
                previewDirectory = Path.Combine(previewRoot, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(previewDirectory);
                try
                {
                    foreach (var renderedPage in result.Pages)
                    {
                        await File.WriteAllTextAsync(
                            Path.Combine(previewDirectory, renderedPage.FileName), renderedPage.Html,
                            new System.Text.UTF8Encoding(false), cancellationToken);
                    }
                    foreach (var (name, bytes) in result.Assets)
                        await File.WriteAllBytesAsync(Path.Combine(previewDirectory, name), bytes, cancellationToken);
                }
                catch
                {
                    if (Directory.Exists(previewDirectory)) Directory.Delete(previewDirectory, recursive: true);
                    throw;
                }
            }
            finally { _previewWriteGate.Release(); }

            if (cancellationToken.IsCancellationRequested ||
                project.Json != _workspace.CurrentProject?.Json ||
                pageId != _workspace.SelectedPageId)
            {
                if (Directory.Exists(previewDirectory)) Directory.Delete(previewDirectory, recursive: true);
                return;
            }

            if (_previewDirectory is not null)
                _retiredPreviewDirectories.Add(_previewDirectory);
            _previewDirectory = previewDirectory;
            _previewPageIdsByPath = result.Pages.ToDictionary(
                item => Path.GetFullPath(Path.Combine(previewDirectory, item.FileName)),
                item => item.PageId, StringComparer.Ordinal);
            _previewPagePath = Path.GetFullPath(Path.Combine(previewDirectory, page.FileName));
            _previewRenderedPageId = page.PageId;
            OnViewportChanged(this, EventArgs.Empty);
            var previewUri = new UriBuilder(new Uri(_previewPagePath))
            {
                Query = "refresh=" + Guid.NewGuid().ToString("N")
            };
            CoursePreview.Source = new UrlWebViewSource { Url = previewUri.Uri.AbsoluteUri };
            var warningText = result.Warnings.Count == 0 ? "" : " Warnings: " + string.Join(" ", result.Warnings);
            PreviewStatusLabel.Text = $"Preview ready — {page.PageId}.{warningText}";
            UpdateCommandState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var message = $"Could not render the course preview: {ex.Message}";
            PreviewStatusLabel.Text = "Preview unchanged. " + message;
            SetStatus(message, isError: true);
        }
    }

    private void ClearPreview()
    {
        CancelQueuedPreviewRefresh();
        if (_previewDirectory is not null)
            _retiredPreviewDirectories.Add(_previewDirectory);
        _previewDirectory = null;
        _previewPageIdsByPath.Clear();
        _previewRenderedPageId = null;
        _previewPagePath = null;
        CoursePreview.Source = null;
        PreviewStatusLabel.Text = "Open a project and select a page to preview.";
        UpdateCommandState();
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
        var hasSelectedPage = _workspace.SelectedPageId is not null;
        var project = _workspace.CurrentProject;
        var canOpenPreview = _previewPagePath is not null &&
                             _previewRenderedPageId == _workspace.SelectedPageId;
        var canEdit = hasDocument && !_workspace.IsBusy;
        PageJsonEditor.IsEnabled = hasDocument && !_workspace.IsBusy;
        EditorSearchEntry.IsEnabled = hasDocument && !_workspace.IsBusy;
        FindNextButton.IsEnabled = hasDocument && !_workspace.IsBusy;
        ProjectTree.IsEnabled = PageSearch.IsEnabled = PageList.IsEnabled = DocumentTabs.IsEnabled = !_workspace.IsBusy;
        var canGenerate = hasProject &&
                          (_templateFolder is not null || _templateLibraryFolder is not null) &&
                          !_workspace.IsBusy;
        NewProjectButton.IsEnabled = NewProjectMenuItem.IsEnabled = !_workspace.IsBusy;
        OpenProjectButton.IsEnabled = OpenProjectMenuItem.IsEnabled = !_workspace.IsBusy;
        CloseProjectButton.IsEnabled = CloseProjectMenuItem.IsEnabled = hasProject && !_workspace.IsBusy;
        SaveButton.IsEnabled = SaveMenuItem.IsEnabled = hasProject && _workspace.HasUnsavedChanges && !_workspace.IsBusy;
        SaveAsButton.IsEnabled = SaveAsMenuItem.IsEnabled = hasProject && !_workspace.IsBusy;
        ValidateButton.IsEnabled = ValidateProjectMenuItem.IsEnabled = hasProject && !_workspace.IsBusy;
        ApplyPageSettingsButton.IsEnabled = hasProject && hasSelectedPage &&
                                            _workspace.ActiveDocument?.ValidationError is null && !_workspace.IsBusy;
        ApplyProjectSettingsButton.IsEnabled = hasProject && !_workspace.IsBusy;
        ProjectSettingsChooseFolderButton.IsEnabled = ChooseFolderMenuItem.IsEnabled = ChooseButton.IsEnabled =
            hasProject && !_workspace.IsBusy;
        UndoButton.IsEnabled = UndoMenuItem.IsEnabled = canEdit && _workspace.ActiveDocument!.CanUndo;
        RedoButton.IsEnabled = RedoMenuItem.IsEnabled = canEdit && _workspace.ActiveDocument!.CanRedo;
        CutMenuItem.IsEnabled = CopyMenuItem.IsEnabled = canEdit;
        PasteMenuItem.IsEnabled = FindMenuItem.IsEnabled = canEdit;
        var invalidDocument = _workspace.Documents.FirstOrDefault(document => document.ValidationError is not null);
        ProjectStatusLabel.Text = project is null
            ? "Project: none"
            : $"Project: {Path.GetFileName(project.FilePath)}";
        OutputFolderStatusLabel.Text = $"Output: {project?.OutputFolder ?? "not selected"}";
        SchemaVersionStatusLabel.Text = $"Schema: {project?.Course.SchemaVersion ?? "unavailable"}";
        ValidationStatusLabel.Text = invalidDocument is null
            ? $"Validation: {_validationStatus}"
            : $"Validation: invalid edit ({invalidDocument.PageId})";
        ValidationStatusLabel.TextColor = invalidDocument is not null || _validationStatus is "Invalid" or "Failed"
            ? Color.FromArgb("#B42318")
            : _validationStatus switch
            {
                "Valid" => Color.FromArgb("#18794E"),
                "Valid with warnings" => Color.FromArgb("#A15C00"),
                _ => Color.FromArgb("#667085")
            };
        MediaStatusLabel.Text = hasProject ? "Media: unavailable (not in schema)" : "Media: unavailable";
        UnsavedStatusLabel.Text = _workspace.HasUnsavedChanges ? "Unsaved" : "Saved";
        UnsavedStatusLabel.TextColor = _workspace.HasUnsavedChanges
            ? Color.FromArgb("#A15C00")
            : Color.FromArgb("#667085");
        ExportButton.IsEnabled = GenerateMenuItem.IsEnabled = canGenerate;
        PreviewButton.IsEnabled = OpenPreviewButton.IsEnabled = canOpenPreview && !_workspace.IsBusy;
        PackageButton.IsEnabled = PackageMenuItem.IsEnabled = !_workspace.IsBusy && _latestFolder is not null;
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
            _ = SaveWorkspacePreferencesAsync();
        }
    }

    private void OnLeftPanelSplitterPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (e.StatusType == GestureStatus.Running)
        {
            var available = LeftPanelGrid.Height - 80;
            var maxHeight = Math.Min(1000, Math.Max(140, available - 140));
            var newHeight = Math.Clamp(_leftPaneHeight + e.TotalY, 140, maxHeight);
            LeftPanelGrid.RowDefinitions[0].Height = new GridLength(newHeight);
        }
        else if (e.StatusType == GestureStatus.Completed)
        {
            var height = LeftPanelGrid.RowDefinitions[0].Height;
            if (height.IsAbsolute)
            {
                _leftPaneHeight = height.Value;
                _ = SaveWorkspacePreferencesAsync();
            }
        }
    }

    private void OnWorkspaceSplitterPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (e.StatusType == GestureStatus.Started)
        {
            var width = EditorPreviewGrid.ColumnDefinitions[0].Width;
            _workspaceColumnWidth = width.IsAbsolute
                ? width.Value
                : Math.Max(240, (MainContentGrid.Width - 26) / 2);
        }
        else if (e.StatusType == GestureStatus.Running)
        {
            var available = MainContentGrid.Width - 46;
            var maxWidth = Math.Min(5000, Math.Max(220, available - 220));
            var newWidth = Math.Clamp(_workspaceColumnWidth + e.TotalX, 220, maxWidth);
            EditorPreviewGrid.ColumnDefinitions[0].Width = new GridLength(newWidth);
        }
        else if (e.StatusType == GestureStatus.Completed)
        {
            var width = EditorPreviewGrid.ColumnDefinitions[0].Width;
            if (width.IsAbsolute)
            {
                _workspaceColumnWidth = width.Value;
                _ = SaveWorkspacePreferencesAsync();
            }
            else
            {
                _workspaceColumnWidth = 0;
            }
        }
    }

    private async void OnAbout(object? sender, EventArgs e) =>
        await DisplayAlert("About SCORM Factory", "SCORM Factory project workspace", "OK");

    private async void OnExit(object? sender, EventArgs e)
    {
        if (await PrepareWindowCloseAsync()) Application.Current?.Quit();
    }

    private void SetStatus(string message, bool isError = false)
    {
        _workspace.ErrorMessage = isError ? message : null;
        StatusEditor.Text = message;
        StatusLabel.Text = isError ? "Error" : message.Split(Environment.NewLine)[0];
    }
}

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
    private readonly TemplateAuthoringPreviewService _templatePreviewService = new();
    private readonly PackagePublicationService _packagePublicationService = new();
    private readonly ProjectValidator _projectValidator = new();
    private readonly TemplateCatalog _templateCatalog = new();
    private readonly SemaphoreSlim _previewWriteGate = new(1, 1);
    private readonly List<string> _retiredPreviewDirectories = new();
    private readonly List<string> _retiredTemplatePreviewDirectories = new();
    private readonly WorkspaceState _workspace = new();
    private readonly IdeWorkspaceState _ideWorkspace = new();
    private readonly DraftDocumentStore _draftDocuments = new();
    private readonly TemplatePackageDraftStore _templatePackageDrafts =
        new(Path.Combine(FileSystem.AppDataDirectory, "template-package-drafts"));
    private readonly List<TemplateExplorerEntry> _templateExplorerEntries = [];
    private readonly TemplateLibrarySession _templateLibrarySession = new();
    private readonly Dictionary<string, Editor> _pageContentEditors = new(StringComparer.Ordinal);
    private CancellationTokenSource? _previewRefreshCancellation;
    private CancellationTokenSource? _templatePreviewRefreshCancellation;
    private long _templatePreviewRevision;
    private string? _templateFolder;
    private string? _packagedLegacyTemplateFolder;
    private string? _templateLibraryFolder;
    private string? _latestIndex;
    private string? _latestFolder;
    private string? _previewRoot;
    private string? _previewDirectory;
    private string? _previewPagePath;
    private string? _templatePreviewDirectory;
    private string? _templatePreviewPagePath;
    private string? _previewRenderedPageId;
    private Dictionary<string, string> _previewPageIdsByPath = new(StringComparer.Ordinal);
    private Dictionary<string, string> _templatePreviewPageIdsByPath = new(StringComparer.Ordinal);
    private double _sidebarWidth = 260;
    private double _leftPaneHeight = 280;
    private double _workspaceColumnWidth;
    private string _workspaceMode = "Split";
    private string _templateWorkspaceMode = "Split";
    private string _validationStatus = "Not checked";
    private bool _projectExpanded = true;
    private bool _courseExpanded = true;
    private bool _updatingPageList;
    private bool _navigationReady;
    private bool _loadingEditor;
    private bool _loadingAuthoringEditor;
    private bool _preferencesReady;
    private bool _windowCloseAuthorized;
    private bool _windowClosePromptInProgress;
    private bool _closingPackageDocuments;
    private TemplateExplorerEntry? _selectedTemplateEntry;
    private string? _templateExplorerError;
    private TemplateLibrary? _templateLibrary => _templateLibrarySession.Library;
    private string AuthoringDraftRoot => Path.Combine(FileSystem.AppDataDirectory, "authoring-drafts");
    private string TemplatePackageDraftRoot => Path.Combine(FileSystem.AppDataDirectory, "template-package-drafts");

    private IEnumerable<string> ProtectedAuthoringRoots =>
        new[] { _templateLibraryFolder, _templateFolder, _workspace.CurrentProject?.Folder }
            .OfType<string>();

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
        UpdateWorkspacePresentation();
        PreviewPane.SizeChanged += (_, _) =>
        {
            if (ViewportPicker.SelectedItem?.ToString() == "Desktop")
                OnViewportChanged(this, EventArgs.Empty);
        };
        TemplatePreviewPane.SizeChanged += (_, _) =>
        {
            if (TemplatePreviewViewportPicker.SelectedItem?.ToString() == "Desktop")
                OnTemplatePreviewViewportChanged(this, EventArgs.Empty);
        };
        ComponentPreviewPane.SizeChanged += (_, _) =>
        {
            if (ComponentPreviewViewport.SelectedItem?.ToString() == "Desktop")
                OnComponentViewportChanged(this, EventArgs.Empty);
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

    private async void OnPublishTemplatePackage(object? sender, EventArgs e)
    {
        var selected = _selectedTemplateEntry;
        if (selected is not { IsDraft: true, IsValid: true } || _templateLibrary is null || _workspace.IsBusy)
            return;
        if (!await DisplayAlertAsync("Publish disabled template",
                $"Validate and copy {selected.Identity} as a new exact package identity? Existing versions and course pins will not be replaced.\n\n" +
                OpenCourseTemplateImpact(selected.Identity) +
                "\nThe package will remain disabled until you enable it.",
                "Publish disabled package", "Cancel"))
            return;

        SetBusy(true);
        try
        {
            await _packagePublicationService.PublishAsync(_templateLibrarySession, selected.Directory,
                selected.Identity, GetTemplateWorkingContents(selected));
            await RefreshTemplateExplorerAsync();
            await RefreshComponentExplorerAsync();
            SetStatus($"Published {selected.Identity} disabled. Select its library entry to enable it.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not publish template {selected.Identity}: {ex.Message}", isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnToggleTemplateEnabled(object? sender, EventArgs e)
    {
        if (_selectedTemplateEntry is not { IsDraft: false } selected || _templateLibrary is null ||
            _workspace.IsBusy)
            return;
        var enabling = !selected.Enabled;
        if (!await DisplayAlertAsync(enabling ? "Enable template" : "Disable template",
                $"{(enabling ? "Run local fixture validation and enable" : "Disable")} {selected.Identity}?\n\n" +
                OpenCourseTemplateImpact(selected.Identity) +
                "\nThis does not certify browser, accessibility, LMS, or hosting behavior.",
                enabling ? "Validate and enable" : "Disable", "Cancel"))
            return;
        SetBusy(true);
        try
        {
            await _packagePublicationService.SetEnabledAsync(_templateLibrarySession, selected.Identity, enabling);
            await RefreshTemplateExplorerAsync();
            await RefreshComponentExplorerAsync();
            SelectTemplateEntry(selected.Identity, isDraft: false);
            SetStatus($"{(enabling ? "Enabled" : "Disabled")} {selected.Identity}.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not change template state for {selected.Identity}: {ex.Message}", isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private string OpenCourseTemplateImpact(TemplatePackageIdentity identity)
    {
        var course = _workspace.CurrentProject?.Course;
        if (course is null) return "No course is open; other projects are not indexed.";
        var pages = course.Pages.Where(page =>
                string.Equals(page.TemplateId, identity.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(page.TemplateVersion, identity.Version, StringComparison.Ordinal))
            .Select(page => page.Id).ToArray();
        return pages.Length == 0
            ? "No matching exact-version pages in the open course; other projects are not indexed."
            : $"Open course pages pinned to this exact version: {string.Join(", ", pages)}.";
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

    private void OnCourseWorkspace(object? sender, EventArgs e) => SetIdeWorkspace(IdeWorkspace.Course);
    private async void OnTemplateWorkspace(object? sender, EventArgs e)
    {
        SetIdeWorkspace(IdeWorkspace.Template);
        await RefreshTemplateExplorerAsync();
        await CheckActiveAuthoringDocumentAsync();
        UpdateTemplatePreviewDataOptions();
        QueueTemplatePreviewRefresh();
    }

    private async void OnComponentWorkspace(object? sender, EventArgs e)
    {
        SetIdeWorkspace(IdeWorkspace.Component);
        await RefreshComponentExplorerAsync();
        await CheckActiveAuthoringDocumentAsync();
        QueueComponentPreview();
    }

    private void SetIdeWorkspace(IdeWorkspace workspace)
    {
        if (_ideWorkspace.ActiveWorkspace == workspace) return;
        if (workspace != IdeWorkspace.Template)
            CancelQueuedTemplatePreviewRefresh();
        if (workspace != IdeWorkspace.Component)
            _componentRefreshCancellation?.Cancel();
        _ideWorkspace.SwitchTo(workspace);
        UpdateWorkspacePresentation();
        if (workspace == IdeWorkspace.Course)
        {
            RefreshNavigation();
            RefreshProjectHeader();
            RefreshCurrentInspectorView();
            QueuePreviewRefresh();
        }
        else
        {
            RenderAuthoringWorkspace();
            if (workspace == IdeWorkspace.Template)
                UpdateTemplatePreviewDataOptions();
        }
        UpdateCommandState();
    }

    private void UpdateWorkspacePresentation()
    {
        var isCourse = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Course;
        LeftPanelGrid.IsVisible = MainContentGrid.IsVisible = isCourse;
        AuthoringExplorer.IsVisible = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template;
        ComponentExplorer.IsVisible = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Component;
        AuthoringMainContent.IsVisible = !isCourse;
        CourseWorkspaceButton.BackgroundColor = isCourse ? Color.FromArgb("#D7E5FF") : Colors.White;
        TemplateWorkspaceButton.BackgroundColor = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template
            ? Color.FromArgb("#D7E5FF") : Colors.White;
        ComponentWorkspaceButton.BackgroundColor = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Component
            ? Color.FromArgb("#D7E5FF") : Colors.White;
        OpenDocumentButton.IsVisible = OpenDocumentMenuItem.IsEnabled = !isCourse;
        NewProjectButton.IsVisible = OpenProjectButton.IsVisible = CloseProjectButton.IsVisible =
            SaveAsButton.IsVisible = !OpenDocumentButton.IsVisible;
        PreviewButton.IsVisible = ValidateButton.IsVisible = ExportButton.IsVisible =
            PackageButton.IsVisible = ReportsButton.IsVisible = isCourse;
        var isTemplate = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template;
        JsonOnlyButton.IsVisible = SplitViewButton.IsVisible = PreviewOnlyButton.IsVisible = isCourse;
        AuthoringJsonOnlyButton.IsVisible = AuthoringSplitViewButton.IsVisible =
            AuthoringPreviewOnlyButton.IsVisible = !isCourse;
        TemplatePreviewDataPicker.IsVisible = TemplateAutoRefreshControls.IsVisible = isTemplate;
        TemplatePreviewCoursePagePicker.IsVisible = isTemplate &&
            TemplatePreviewDataPicker.SelectedItem?.ToString() == "Course page";
        if (isTemplate)
        {
            ComponentPreviewPane.IsVisible = false;
            SetTemplateWorkspaceMode(_templateWorkspaceMode);
        }
        else if (!isCourse)
            SetComponentWorkspaceMode(_componentWorkspaceMode);
        else
        {
            TemplatePreviewPane.IsVisible = false;
            ComponentPreviewPane.IsVisible = false;
            AuthoringEditorPane.IsVisible = true;
            AuthoringEditorPreviewGrid.ColumnDefinitions[0].Width = GridLength.Star;
            AuthoringEditorPreviewGrid.ColumnDefinitions[1].Width = new GridLength(0);
            AuthoringEditorPreviewGrid.ColumnDefinitions[2].Width = new GridLength(0);
        }
        UpdateCommandState();
    }

    private async void OnOpenAuthoringDocument(object? sender, EventArgs e)
    {
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Template)
        {
            await CreateTemplatePackageAsync();
            return;
        }
        if (_ideWorkspace.ActiveDocumentWorkspace is not { } documents || _workspace.IsBusy) return;
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Create a draft from a text document"
            });
            if (file is null) return;
            if (string.IsNullOrWhiteSpace(file.FullPath))
                throw new IOException("The selected file does not have a local path.");
            if (!await ClosePackageDocumentsAsync(documents)) return;

            var path = Path.GetFullPath(file.FullPath);
            await _projectAccess.RememberAccessAsync(path);
            var document = await _draftDocuments.CreateAsync(path, AuthoringDraftRoot, ProtectedAuthoringRoots);
            _selectedComponent = null;
            RenderComponentExplorer();
            UpdateComponentHosts();
            QueueComponentPreview();
            documents.Open(document);
            RenderAuthoringWorkspace();
            SetStatus($"Created draft from {path}. Saves affect only {document.FilePath}.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open document: {ex.Message}", isError: true);
        }
        UpdateCommandState();
    }

    private async Task CreateTemplatePackageAsync()
    {
        var id = await DisplayPromptAsync("Create template", "Template ID:", "Create", "Cancel",
            "ASCII letters, digits, hyphens, and underscores");
        if (id is null) return;
        var name = await DisplayPromptAsync("Create template", "Template name:", "Next", "Cancel", "Name");
        if (name is null) return;
        var description = await DisplayPromptAsync("Create template", "Description:", "Create", "Cancel",
            "Description");
        if (description is null) return;
        if (!await ClosePackageDocumentsAsync(_ideWorkspace.TemplateDocuments)) return;

        SetBusy(true);
        try
        {
            var draft = await _templatePackageDrafts.CreateAsync(id, name, description, GetKnownTemplateIdentities());
            await RefreshTemplateExplorerAsync();
            SelectTemplateEntry(draft.Identity, isDraft: true);
            SetStatus($"Created disabled template draft {draft.Identity}. It requires validation before activation.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not create template draft: {ex.Message}", isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnDuplicateTemplate(object? sender, EventArgs e)
    {
        var selected = _selectedTemplateEntry;
        if (selected is null || !selected.IsValid) return;
        var id = await DisplayPromptAsync("Duplicate template", "New template ID:", "Duplicate", "Cancel",
            selected.Identity.Id + "-copy");
        if (id is null) return;
        if (!await ClosePackageDocumentsAsync(_ideWorkspace.TemplateDocuments)) return;

        SetBusy(true);
        try
        {
            var draft = await _templatePackageDrafts.DuplicateAsync(selected.Directory, selected.Identity,
                id, "1.0.0", GetKnownTemplateIdentities());
            await RefreshTemplateExplorerAsync();
            SelectTemplateEntry(draft.Identity, isDraft: true);
            SetStatus($"Created disabled template draft {draft.Identity}.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not duplicate template: {ex.Message}", isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnEditTemplatePackage(object? sender, EventArgs e)
    {
        var selected = _selectedTemplateEntry;
        if (selected is null || !selected.IsValid || _workspace.IsBusy) return;

        SetBusy(true);
        try
        {
            var draft = selected.IsDraft
                ? _templatePackageDrafts.GetDrafts().FirstOrDefault(item =>
                    string.Equals(item.Identity.ToString(), selected.Identity.ToString(),
                        StringComparison.OrdinalIgnoreCase))
                : await _templatePackageDrafts.CreateWorkingCopyAsync(selected.Directory, selected.Identity);
            if (draft is null)
                throw new IOException($"Working copy for '{selected.Identity}' is unavailable.");

            await OpenTemplateDraftDocumentsAsync(draft);
            await RefreshTemplateExplorerAsync();
            SelectTemplateEntry(draft.Identity, isDraft: true);
            SetStatus($"Opened {draft.Files.Length} package document(s) in the isolated working copy {draft.Identity}.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open template files: {ex.Message}", isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task OpenTemplateDraftDocumentsAsync(TemplatePackageDraft draft)
    {
        var documents = draft.Identity.Kind == "component"
            ? _ideWorkspace.ComponentDocuments : _ideWorkspace.TemplateDocuments;
        foreach (var relativePath in draft.Files)
        {
            var fullPath = Path.GetFullPath(Path.Combine(
                draft.Directory, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            var relative = Path.GetRelativePath(Path.GetFullPath(draft.Directory), fullPath);
            if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(relative))
                throw new IOException($"Declared package file escapes its working copy: '{relativePath}'.");
            ValidateAuthoringDocumentPath(fullPath);
            var existing = documents.Documents.FirstOrDefault(document =>
                string.Equals(Path.GetFullPath(document.Id), fullPath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            if (existing is not null)
            {
                documents.Select(existing.Id);
                continue;
            }
            var document = await new FileTextDocumentStore().OpenAsync(fullPath);
            document.SetDiagnostics(TextDocumentValidation.Validate(document));
            documents.Open(document);
        }
        RenderAuthoringWorkspace();
    }

    private async void OnValidateTemplatePackage(object? sender, EventArgs e)
    {
        var selected = _selectedTemplateEntry;
        if (selected is null || !selected.IsValid || _templateLibrary is null || _workspace.IsBusy) return;

        SetBusy(true);
        try
        {
            var snapshot = await _templateLibrary.GetSnapshotAsync();
            var workingContents = GetTemplateWorkingContents(selected);
            var diagnostics = await Task.Run(() => _templatePreviewService.ValidateFixtures(
                snapshot, selected.Directory, selected.Identity, workingContents));
            TemplatePreviewDiagnosticsLabel.Text = diagnostics.IsEmpty
                ? "All standard, minimal, extensive, and invalid fixtures behave as expected."
                : string.Join(Environment.NewLine, diagnostics);
            SetStatus(diagnostics.IsEmpty
                ? $"Template fixtures passed for {selected.Identity}."
                : $"Template validation failed for {selected.Identity}.", isError: !diagnostics.IsEmpty);
        }
        catch (Exception ex)
        {
            TemplatePreviewDiagnosticsLabel.Text = ex.Message;
            SetStatus($"Could not validate template {selected.Identity}: {ex.Message}", isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnNewTemplateVersion(object? sender, EventArgs e)
    {
        var selected = _selectedTemplateEntry;
        if (selected is null || !selected.IsValid) return;
        var version = await DisplayPromptAsync("Create template version", "New exact version:", "Create", "Cancel",
            GetNextPatchVersion(selected.Identity.Version));
        if (version is null) return;
        if (!await ClosePackageDocumentsAsync(_ideWorkspace.TemplateDocuments)) return;

        SetBusy(true);
        try
        {
            var draft = await _templatePackageDrafts.CreateVersionAsync(selected.Directory, selected.Identity,
                version, GetKnownTemplateIdentities());
            await RefreshTemplateExplorerAsync();
            SelectTemplateEntry(draft.Identity, isDraft: true);
            SetStatus($"Created disabled template draft {draft.Identity}.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not create template version: {ex.Message}", isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnImportTemplate(object? sender, EventArgs e)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Import template package ZIP" });
            if (file is null) return;
            if (!string.Equals(Path.GetExtension(file.FileName), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a .zip template package.");
            if (string.IsNullOrWhiteSpace(file.FullPath))
                throw new IOException("The selected archive does not have a local path.");
            var confirmed = await DisplayAlertAsync("Import executable package?",
                "The archive may contain executable HTML and JavaScript. It will be imported as a disabled draft and will not change the active library.",
                "Import as disabled draft", "Cancel");
            if (!confirmed) return;
            if (!await ClosePackageDocumentsAsync(_ideWorkspace.TemplateDocuments)) return;

            SetBusy(true);
            await _projectAccess.RememberAccessAsync(file.FullPath);
            var draft = await _templatePackageDrafts.ImportAsync(file.FullPath, GetKnownTemplateIdentities());
            await RefreshTemplateExplorerAsync();
            SelectTemplateEntry(draft.Identity, isDraft: true);
            SetStatus($"Imported {draft.Identity} as a disabled draft. Imported validation evidence was discarded.");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not import template package: {ex.Message}", isError: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnExportTemplate(object? sender, EventArgs e)
    {
        var selected = _selectedTemplateEntry;
        if (selected is null || !selected.IsValid) return;
        string? temporaryPath = null;
        SetBusy(true);
        try
        {
            var folder = await _folders.PickOutputRootAsync();
            if (folder is null) return;
            await _projectAccess.RememberAccessAsync(folder);
            var target = Path.Combine(folder, $"{selected.Identity.Id}-{selected.Identity.Version}.zip");
            var overwrite = File.Exists(target);
            if (overwrite && !await DisplayAlertAsync("Replace existing archive?",
                    $"The file already exists:{Environment.NewLine}{target}", "Replace", "Cancel"))
                return;

            temporaryPath = Path.Combine(folder, $".scormfactory-{Guid.NewGuid():N}.tmp");
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await _templatePackageDrafts.ExportAsync(selected.Directory, stream);
            File.Move(temporaryPath, target, overwrite);
            temporaryPath = null;
            SetStatus($"Exported template package: {target}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not export template package: {ex.Message}", isError: true);
        }
        finally
        {
            if (temporaryPath is not null && File.Exists(temporaryPath))
            {
                try { File.Delete(temporaryPath); }
                catch (Exception ex) { SetStatus($"Could not remove temporary export file: {ex.Message}", isError: true); }
            }
            SetBusy(false);
        }
    }

    private async void OnOpenTemplateFolder(object? sender, EventArgs e)
    {
        if (_selectedTemplateEntry is not { } selected) return;
        var error = await _opener.OpenFolderAsync(selected.Directory);
        if (error is not null) SetStatus(error, isError: true);
    }

    private void OnTemplateExplorerSearchChanged(object? sender, TextChangedEventArgs e) =>
        RenderTemplateExplorer();

    private void OnTemplateExplorerFilterChanged(object? sender, EventArgs e) =>
        RenderTemplateExplorer();

    private async Task RefreshTemplateExplorerAsync()
    {
        var previousSelection = _selectedTemplateEntry;
        _templateExplorerError = null;
        _templateExplorerEntries.Clear();
        try
        {
            if (_templateLibrary is null)
            {
                _templateExplorerError = _templateLibraryFolder is null
                    ? "No Template Library is configured."
                    : "The configured Template Library is not available.";
            }
            else
            {
                var snapshot = await _templateLibrary.GetSnapshotAsync();
                if (!snapshot.ScanSucceeded)
                    _templateExplorerError = string.Join(Environment.NewLine, snapshot.Errors);
                else
                {
                    var validation = (await _templateLibrary.GetValidationResultsAsync())
                        .ToDictionary(result => result.Identity.ToString(), StringComparer.OrdinalIgnoreCase);
                    foreach (var package in snapshot.Packages.Where(package =>
                                 package.Identity.Kind == "template"))
                    {
                        validation.TryGetValue(package.Identity.ToString(), out var result);
                        var status = result?.Eligible == true
                            ? "Validation passed"
                            : !package.MetadataValid
                                ? "Validation failed"
                                : !package.Enabled || result?.Errors.Any(error =>
                                    error.Contains("evidence", StringComparison.OrdinalIgnoreCase) ||
                                    error.Contains("stale", StringComparison.OrdinalIgnoreCase)) == true
                                    ? "Validation required"
                                    : "Validation failed";
                        _templateExplorerEntries.Add(new TemplateExplorerEntry(
                            package.Identity, package.Directory, package.Name, package.Description,
                            package.Enabled, GetTemplateCategory(package.Identity.Id), status,
                            IsDraft: false, IsValid: package.MetadataValid));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _templateExplorerError = $"Template discovery failed: {ex.Message}";
        }

        try
        {
            foreach (var draft in _templatePackageDrafts.GetDrafts())
                _templateExplorerEntries.Add(new TemplateExplorerEntry(
                    draft.Identity, draft.Directory, draft.Name, draft.Description,
                    false, GetTemplateCategory(draft.Identity.Id),
                    draft.IsValid ? "Validation required" : "Validation failed",
                    true, draft.IsValid));
        }
        catch (Exception ex)
        {
            _templateExplorerError = string.IsNullOrEmpty(_templateExplorerError)
                ? $"Could not read template drafts: {ex.Message}"
                : $"{_templateExplorerError}{Environment.NewLine}Could not read template drafts: {ex.Message}";
        }

        _selectedTemplateEntry = previousSelection is null
            ? null
            : _templateExplorerEntries.FirstOrDefault(entry =>
                entry.IsDraft == previousSelection.IsDraft &&
                string.Equals(entry.Identity.ToString(), previousSelection.Identity.ToString(),
                    StringComparison.OrdinalIgnoreCase));
        RenderTemplateExplorer();
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Template)
            UpdateTemplatePreviewDataOptions();
    }

    private void RenderTemplateExplorer()
    {
        if (_ideWorkspace.ActiveWorkspace != IdeWorkspace.Template) return;
        AuthoringDocumentList.Children.Clear();
        var query = TemplateExplorerSearch.Text?.Trim();
        var filter = TemplateExplorerFilter.SelectedItem?.ToString() ?? "All";
        var entries = _templateExplorerEntries
            .Where(entry => string.IsNullOrWhiteSpace(query) ||
                            $"{entry.Identity.Id} {entry.Identity.Version} {entry.Name} {entry.Description} {entry.Category}"
                                .Contains(query, StringComparison.OrdinalIgnoreCase))
            .Where(entry => filter switch
            {
                "Enabled" => entry.Enabled,
                "Disabled" => !entry.Enabled,
                "Validation passed" => entry.ValidationStatus == "Validation passed",
                "Validation required" => entry.ValidationStatus == "Validation required",
                "Validation failed" => entry.ValidationStatus == "Validation failed",
                _ => true
            })
            .OrderBy(entry => entry.Identity.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Identity.Version, StringComparer.Ordinal)
            .ThenBy(entry => entry.IsDraft)
            .ToArray();

        foreach (var entry in entries)
        {
            var selected = _selectedTemplateEntry is not null &&
                           string.Equals(_selectedTemplateEntry.Identity.ToString(), entry.Identity.ToString(),
                               StringComparison.OrdinalIgnoreCase) &&
                           _selectedTemplateEntry.IsDraft == entry.IsDraft;
            var button = new Button
            {
                Text = $"{entry.Name}  [{entry.Identity.Id} / {entry.Identity.Version}]{Environment.NewLine}" +
                       $"{entry.Category} • {(entry.Enabled ? "Enabled" : "Disabled")} • {entry.ValidationStatus}" +
                       (entry.IsDraft ? " • Draft" : "") + Environment.NewLine + entry.Description,
                FontSize = 10,
                Padding = new Thickness(7, 5),
                HorizontalOptions = LayoutOptions.Fill,
                BackgroundColor = selected ? Color.FromArgb("#D7E5FF") : Colors.Transparent,
                Command = new Command(async () => await SelectTemplateFromExplorerAsync(entry))
            };
            AuthoringDocumentList.Children.Add(button);
        }

        TemplateExplorerStatus.Text = _templateExplorerError is not null
            ? _templateExplorerError
            : $"{entries.Length} package(s) shown. Select one to preview; Edit Files opens an isolated working copy. " +
              "Category is inferred from the ID prefix because format 1.0 has no category field.";
        var selection = _selectedTemplateEntry;
        var selectedAvailable = selection is not null && Directory.Exists(selection.Directory);
        TemplateDuplicateButton.IsEnabled = selectedAvailable && selection!.IsValid && !_workspace.IsBusy;
        TemplateNewVersionButton.IsEnabled = selectedAvailable && selection!.IsValid && !_workspace.IsBusy;
        TemplateExportButton.IsEnabled = selectedAvailable && selection!.IsValid && !_workspace.IsBusy;
        TemplateOpenFolderButton.IsEnabled = selectedAvailable && !_workspace.IsBusy;
        TemplateEditButton.IsEnabled = selectedAvailable && selection!.IsValid && !_workspace.IsBusy;
        TemplateValidateButton.IsEnabled = selectedAvailable && selection!.IsValid && !_workspace.IsBusy;
        TemplatePublishButton.IsEnabled = selectedAvailable && selection!.IsDraft && selection.IsValid &&
                                          _templateLibrary is not null && !_workspace.IsBusy;
        TemplateToggleEnabledButton.Text = selection is { IsDraft: false, Enabled: true } ? "Disable" : "Enable";
        TemplateToggleEnabledButton.IsEnabled = selectedAvailable && selection is { IsDraft: false, IsValid: true } &&
                                                _templateLibrary is not null && !_workspace.IsBusy;
        TemplateImportButton.IsEnabled = !_workspace.IsBusy;
        AuthoringOpenDocumentButton.IsEnabled = !_workspace.IsBusy;
    }

    private void SelectTemplateEntry(TemplateExplorerEntry entry)
    {
        _selectedTemplateEntry = entry;
        Interlocked.Increment(ref _templatePreviewRevision);
        RenderTemplateExplorer();
        UpdateTemplatePreviewDataOptions();
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Template)
            QueueTemplatePreviewRefresh();
    }

    private async Task SelectTemplateFromExplorerAsync(TemplateExplorerEntry entry)
    {
        if (_workspace.IsBusy || _closingPackageDocuments) return;
        if (_selectedTemplateEntry is { } selected && selected.IsDraft == entry.IsDraft &&
            string.Equals(selected.Directory, entry.Directory,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return;
        if (!await ClosePackageDocumentsAsync(_ideWorkspace.TemplateDocuments)) return;
        var current = _templateExplorerEntries.FirstOrDefault(item =>
            item.IsDraft == entry.IsDraft && string.Equals(item.Directory, entry.Directory,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (current is null)
        {
            SetStatus("The selected template is no longer available.", isError: true);
            return;
        }
        SelectTemplateEntry(current);
        RenderAuthoringWorkspace();
    }

    private void SelectTemplateEntry(TemplatePackageIdentity identity, bool? isDraft = null)
    {
        _selectedTemplateEntry = _templateExplorerEntries.FirstOrDefault(entry =>
            string.Equals(entry.Identity.ToString(), identity.ToString(), StringComparison.OrdinalIgnoreCase) &&
            (isDraft is null || entry.IsDraft == isDraft));
        if (_selectedTemplateEntry is not null)
            SelectTemplateEntry(_selectedTemplateEntry);
    }

    private IEnumerable<TemplatePackageIdentity> GetKnownTemplateIdentities() =>
        _templateExplorerEntries.Select(entry => entry.Identity).ToArray();

    private Dictionary<string, string> GetTemplateWorkingContents(TemplateExplorerEntry entry)
    {
        var contents = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!entry.IsDraft) return contents;

        var packageRoot = Path.GetFullPath(entry.Directory);
        foreach (var document in _ideWorkspace.TemplateDocuments.Documents.OfType<FileTextDocumentSession>())
        {
            var path = Path.GetFullPath(document.FilePath);
            var relative = Path.GetRelativePath(packageRoot, path);
            if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(relative))
                continue;
            ValidateAuthoringDocumentPath(path);
            contents[relative.Replace(Path.DirectorySeparatorChar, '/')] = document.Text;
        }
        return contents;
    }

    private void UpdateTemplatePreviewDataOptions()
    {
        if (TemplatePreviewDataPicker.SelectedIndex < 0)
            TemplatePreviewDataPicker.SelectedIndex = 0;

        var previousPage = TemplatePreviewCoursePagePicker.SelectedItem?.ToString();
        TemplatePreviewCoursePagePicker.Items.Clear();
        var selected = _selectedTemplateEntry;
        CoursePage[] compatiblePages = selected is null
            ? Array.Empty<CoursePage>()
            : _workspace.CurrentProject?.Course.Pages.Where(page =>
                    string.Equals(page.TemplateId, selected.Identity.Id, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(page.TemplateVersion, selected.Identity.Version, StringComparison.Ordinal))
                .ToArray() ?? Array.Empty<CoursePage>();
        foreach (var page in compatiblePages)
            TemplatePreviewCoursePagePicker.Items.Add(page.Id);
        TemplatePreviewCoursePagePicker.SelectedIndex = compatiblePages
            .Select((page, index) => (page, index))
            .FirstOrDefault(item => item.page.Id == previousPage).index;
        if (compatiblePages.Length == 0)
            TemplatePreviewCoursePagePicker.SelectedIndex = -1;

        var useCoursePage = TemplatePreviewDataPicker.SelectedItem?.ToString() == "Course page";
        TemplatePreviewCoursePagePicker.IsVisible =
            _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template && useCoursePage;
        TemplatePreviewCoursePagePicker.IsEnabled = compatiblePages.Length > 0;
        TemplateCustomJsonEditor.IsVisible =
            TemplatePreviewDataPicker.SelectedItem?.ToString() == "Custom JSON";
    }

    private void OnTemplatePreviewDataChanged(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _templatePreviewRevision);
        UpdateTemplatePreviewDataOptions();
        if (TemplatePreviewAutoRefreshSwitch.IsToggled)
            QueueTemplatePreviewRefresh();
    }

    private void OnTemplatePreviewCoursePageChanged(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _templatePreviewRevision);
        if (TemplatePreviewAutoRefreshSwitch.IsToggled)
            QueueTemplatePreviewRefresh();
    }

    private void OnTemplateCustomJsonChanged(object? sender, TextChangedEventArgs e)
    {
        Interlocked.Increment(ref _templatePreviewRevision);
        if (TemplatePreviewDataPicker.SelectedItem?.ToString() == "Custom JSON" &&
            TemplatePreviewAutoRefreshSwitch.IsToggled)
            QueueTemplatePreviewRefresh();
    }

    private void OnAuthoringJsonOnly(object? sender, EventArgs e) => SetActiveWorkspaceMode("JSON");
    private void OnAuthoringSplitView(object? sender, EventArgs e) => SetActiveWorkspaceMode("Split");
    private void OnAuthoringPreviewOnly(object? sender, EventArgs e) => SetActiveWorkspaceMode("Preview");

    private void SetTemplateWorkspaceMode(string mode)
    {
        _templateWorkspaceMode = mode;
        var showEditor = mode != "Preview";
        var showPreview = mode != "JSON";
        AuthoringEditorPane.IsVisible = showEditor;
        TemplatePreviewPane.IsVisible = showPreview &&
                                       _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template;
        AuthoringEditorPreviewGrid.ColumnDefinitions[0].Width =
            showEditor ? GridLength.Star : new GridLength(0);
        AuthoringEditorPreviewGrid.ColumnDefinitions[1].Width =
            showEditor && showPreview ? new GridLength(6) : new GridLength(0);
        AuthoringEditorPreviewGrid.ColumnDefinitions[2].Width =
            showPreview ? GridLength.Star : new GridLength(0);
        AuthoringJsonOnlyButton.BackgroundColor = mode == "JSON" ? Color.FromArgb("#D7E5FF") : Colors.White;
        AuthoringSplitViewButton.BackgroundColor = mode == "Split" ? Color.FromArgb("#D7E5FF") : Colors.White;
        AuthoringPreviewOnlyButton.BackgroundColor = mode == "Preview" ? Color.FromArgb("#D7E5FF") : Colors.White;
    }

    private void OnTemplatePreviewViewportChanged(object? sender, EventArgs e)
    {
        TemplatePreviewWebView.WidthRequest = TemplatePreviewViewportPicker.SelectedItem?.ToString() switch
        {
            "Tablet" => 768,
            "Mobile" => 390,
            _ => TemplatePreviewPane.Width > 0 ? Math.Max(200, TemplatePreviewPane.Width - 20) : -1
        };
    }

    private static string GetTemplateCategory(string id) =>
        id.Split('-', 2)[0].ToUpperInvariant() switch
        {
            "INF" => "Informational",
            "INT" => "Interactive",
            "QUIZ" => "Assessment",
            _ => "Uncategorized"
        };

    private static string GetNextPatchVersion(string version)
    {
        var parts = version.Split('.');
        return parts.Length == 3 && int.TryParse(parts[2], out var patch)
            ? $"{parts[0]}.{parts[1]}.{patch + 1}"
            : "1.0.1";
    }

    private sealed record TemplateExplorerEntry(
        TemplatePackageIdentity Identity,
        string Directory,
        string Name,
        string Description,
        bool Enabled,
        string Category,
        string ValidationStatus,
        bool IsDraft,
        bool IsValid);

    private void RenderAuthoringWorkspace(bool reloadEditor = true)
    {
        var isTemplate = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template;
        var documents = _ideWorkspace.ActiveDocumentWorkspace;
        AuthoringExplorerHeading.Text = isTemplate ? "Template Explorer" : "Component Explorer";
        AuthoringWorkspaceTitle.Text = isTemplate ? "Template Designer" : "Component Designer";
        AuthoringOpenDocumentButton.Text = isTemplate ? "Create Template..." : "Create Draft...";
        AuthoringWorkspaceSummary.Text = isTemplate
            ? "Edit Files opens an isolated working copy. Publish creates a disabled library package; enable it only after validation."
            : "Edit Files opens an isolated working copy. Publish creates a disabled library package; dependencies are checked before disabling.";

        if (!isTemplate) AuthoringDocumentList.Children.Clear();
        AuthoringDocumentTabs.Children.Clear();
        if (documents is not null)
        {
            foreach (var document in documents.Documents)
            {
                if (!isTemplate)
                {
                    var select = new Button
                    {
                        Text = $"{(document.IsDirty ? "* " : "")}{Path.GetFileName(document.Id)}",
                        FontSize = 11,
                        Padding = new Thickness(8, 4),
                        HorizontalOptions = LayoutOptions.Fill,
                        BackgroundColor = document.Id == documents.ActiveDocumentId
                            ? Color.FromArgb("#D7E5FF") : Colors.Transparent,
                        Command = new Command(async () =>
                        {
                            documents.Select(document.Id);
                            RenderAuthoringWorkspace();
                            await CheckActiveAuthoringDocumentAsync();
                        })
                    };
                    AuthoringDocumentList.Children.Add(select);
                }

                var tab = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitionCollection
                    {
                        new ColumnDefinition { Width = GridLength.Star },
                        new ColumnDefinition { Width = GridLength.Auto }
                    },
                    ColumnSpacing = 2,
                    BackgroundColor = document.Id == documents.ActiveDocumentId
                        ? Color.FromArgb("#D7E5FF") : Color.FromArgb("#F3F5FA")
                };
                var tabSelect = new Button
                {
                    Text = $"{Path.GetFileName(document.Id)}{(document.IsDirty ? " *" : "")}",
                    FontSize = 11,
                    Padding = new Thickness(8, 3),
                    BackgroundColor = Colors.Transparent,
                    Command = new Command(async () =>
                    {
                        documents.Select(document.Id);
                        RenderAuthoringWorkspace();
                        await CheckActiveAuthoringDocumentAsync();
                    })
                };
                var close = new Button
                {
                    Text = "×",
                    FontSize = 11,
                    Padding = new Thickness(6, 3),
                    BackgroundColor = Colors.Transparent,
                    Command = new Command(async () => await CloseAuthoringDocumentAsync(documents, document))
                };
                tab.Children.Add(tabSelect);
                Grid.SetColumn(close, 1);
                tab.Children.Add(close);
                AuthoringDocumentTabs.Children.Add(tab);
            }
        }
        if (isTemplate) RenderTemplateExplorer();

        var active = documents?.ActiveDocument;
        if (active is not null)
            active.SetDiagnostics(TextDocumentValidation.Validate(active));
        if (reloadEditor)
        {
            _loadingAuthoringEditor = true;
            try { AuthoringDocumentEditor.Text = active?.Text ?? string.Empty; }
            finally { _loadingAuthoringEditor = false; }
        }

        var fileDocument = active as FileTextDocumentSession;
        AuthoringWorkspaceStatus.Text = active is null
            ? "No document open"
            : $"{(active.IsDirty ? "Unsaved" : "Saved")} — {active.Language}";
        AuthoringWorkspaceSummary.Text = active is not null ? $"Draft: {active.Id}" :
            (isTemplate
                ? "Templates are discovered from the active library; package operations create disabled drafts."
                : "Components are discovered from the active library; package operations create disabled drafts.");
        AuthoringDocumentEditor.IsEnabled = active is not null && !_workspace.IsBusy;
        AuthoringSearchEntry.IsEnabled = active is not null && !_workspace.IsBusy;
        AuthoringReplaceEntry.IsEnabled = active is not null && !_workspace.IsBusy;
        AuthoringFindNextButton.IsEnabled = active is not null && !_workspace.IsBusy;
        AuthoringReplaceButton.IsEnabled = active is not null && !_workspace.IsBusy;
        AuthoringUndoButton.IsEnabled = AuthoringRedoButton.IsEnabled = false;
        AuthoringLineNumbers.Text = active is null
            ? "1"
            : string.Join(Environment.NewLine,
                Enumerable.Range(1, Math.Max(1, active.Text.Count(character => character == '\n') + 1)));
        AuthoringDiagnosticsLabel.Text = active is null
            ? ""
            : string.Join(Environment.NewLine, active.Diagnostics.Select(item =>
                item.Line is null
                    ? item.Message
                    : $"{item.Line}{(item.Column is null ? "" : $":{item.Column}")}: {item.Message}"));
        AuthoringLanguageLabel.Text = fileDocument?.HasExternalChanges == true
            ? $"{active?.Language} — file changed outside the editor; saving is blocked until resolved."
            : $"{active?.Language.ToString() ?? "PlainText"} — plain-text control; syntax coloring is not active.";
        UpdateAuthoringSearchResult();
        UpdateCommandState();
    }

    private async Task CheckActiveAuthoringDocumentAsync()
    {
        var documents = _ideWorkspace.ActiveDocumentWorkspace;
        if (documents?.ActiveDocument is not FileTextDocumentSession document) return;
        try
        {
            ValidateAuthoringDocumentPath(document.FilePath);
            var changed = await document.CheckForExternalChangesAsync();
            if (!ReferenceEquals(_ideWorkspace.ActiveDocumentWorkspace, documents) ||
                !ReferenceEquals(documents.ActiveDocument, document))
                return;
            RenderAuthoringWorkspace(reloadEditor: false);
            if (changed)
                SetStatus($"Draft changed outside the editor: {document.FilePath}", isError: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Could not check the draft for external changes: {ex.Message}", isError: true);
        }
    }

    private void ValidateAuthoringDocumentPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        foreach (var root in new[] { AuthoringDraftRoot, TemplatePackageDraftRoot })
        {
            var fullRoot = Path.GetFullPath(root);
            var relative = Path.GetRelativePath(fullRoot, fullPath);
            if (relative == "." || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(relative))
                continue;
            DraftDocumentStore.ValidateDraftPath(fullPath, fullRoot, ProtectedAuthoringRoots);
            return;
        }
        throw new IOException("The document is outside the authoring draft folders.");
    }

    private void OnAuthoringDocumentTextChanged(object? sender, TextChangedEventArgs e)
    {
        var document = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument;
        if (_loadingAuthoringEditor || document is null) return;
        document.RecordEdit(e.OldTextValue ?? string.Empty, e.NewTextValue ?? string.Empty);
        document.Text = e.NewTextValue ?? string.Empty;
        document.SetDiagnostics(TextDocumentValidation.Validate(document));
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Component)
            InvalidateSelectedComponentValidation();
        RenderAuthoringWorkspace(reloadEditor: false);
        RefreshAuthoringPreviewAfterEdit();
    }

    private void RefreshAuthoringPreviewAfterEdit()
    {
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Template)
        {
            Interlocked.Increment(ref _templatePreviewRevision);
            if (TemplatePreviewAutoRefreshSwitch.IsToggled)
                QueueTemplatePreviewRefresh();
        }
        else if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Component)
            QueueComponentPreview();
    }

    private void OnAuthoringDiagnosticTapped(object? sender, TappedEventArgs e)
    {
        var document = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument;
        var diagnostic = document?.Diagnostics.FirstOrDefault();
        if (document is null || diagnostic is null) return;
        var offset = TextDocumentValidation.GetTextOffset(document.Text, diagnostic);
        if (offset is null) return;
        AuthoringDocumentEditor.CursorPosition = offset.Value;
        AuthoringDocumentEditor.SelectionLength = 0;
        AuthoringDocumentEditor.Focus();
    }

    private void OnAuthoringSearchChanged(object? sender, TextChangedEventArgs e) =>
        UpdateAuthoringSearchResult();

    private void UpdateAuthoringSearchResult()
    {
        var text = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument?.Text ?? string.Empty;
        var term = AuthoringSearchEntry.Text;
        if (string.IsNullOrEmpty(term))
        {
            AuthoringWorkspaceStatus.Text = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument is { } document
                ? $"{(document.IsDirty ? "Unsaved" : "Saved")} — {document.Language}"
                : "No document open";
            return;
        }
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(term, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += term.Length;
        }
        var status = count == 0 ? "No matches" : $"{count} match{(count == 1 ? "" : "es")}";
        AuthoringWorkspaceStatus.Text = status;
    }

    private void OnAuthoringFindNext(object? sender, EventArgs e)
    {
        var document = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument;
        var term = AuthoringSearchEntry.Text;
        if (document is null || string.IsNullOrEmpty(term)) return;
        var start = Math.Clamp(
            AuthoringDocumentEditor.CursorPosition + AuthoringDocumentEditor.SelectionLength, 0, document.Text.Length);
        var index = document.Text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
        if (index < 0) index = document.Text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return;
        AuthoringDocumentEditor.CursorPosition = index;
        AuthoringDocumentEditor.SelectionLength = term.Length;
        AuthoringDocumentEditor.Focus();
    }

    private void OnAuthoringReplaceAll(object? sender, EventArgs e)
    {
        var document = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument;
        if (document is null) return;
        var count = document.ReplaceAll(AuthoringSearchEntry.Text ?? "", AuthoringReplaceEntry.Text ?? "");
        if (count > 0)
        {
            _loadingAuthoringEditor = true;
            try { AuthoringDocumentEditor.Text = document.Text; }
            finally { _loadingAuthoringEditor = false; }
            RenderAuthoringWorkspace(reloadEditor: false);
            RefreshAuthoringPreviewAfterEdit();
        }
        SetStatus(count == 0 ? "No matching text was found." : $"Replaced {count} occurrence(s).");
    }

    private void ApplyAuthoringEditorHistory(string? text)
    {
        var document = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument;
        if (document is null || text is null) return;
        document.Text = text;
        _loadingAuthoringEditor = true;
        try { AuthoringDocumentEditor.Text = text; }
        finally { _loadingAuthoringEditor = false; }
        RenderAuthoringWorkspace(reloadEditor: false);
        RefreshAuthoringPreviewAfterEdit();
    }

    private async Task<bool> SaveAuthoringDocumentAsync(
        FileTextDocumentSession? fileDocument = null)
    {
        fileDocument ??= _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument as FileTextDocumentSession;
        if (fileDocument is null) return false;
        if (!fileDocument.IsDirty) return true;
        if (_workspace.IsBusy) return false;

        SetBusy(true);
        try
        {
            ValidateAuthoringDocumentPath(fileDocument.FilePath);
            if (await fileDocument.CheckForExternalChangesAsync())
            {
                var choice = await DisplayActionSheetAsync(
                    $"'{Path.GetFileName(fileDocument.FilePath)}' changed outside the editor.",
                    "Cancel", null, "Reload", "Compare", "Keep Editing");
                if (choice == "Reload")
                {
                    if (!await DisplayAlertAsync(
                            "Discard editor changes?",
                            $"Reloading {Path.GetFileName(fileDocument.FilePath)} discards its unsaved editor changes.",
                            "Discard and Reload", "Cancel"))
                        return false;
                    ValidateAuthoringDocumentPath(fileDocument.FilePath);
                    await fileDocument.ReloadAsync();
                    RenderAuthoringWorkspace();
                    RefreshAuthoringPreviewAfterEdit();
                    SetStatus($"Reloaded external changes from: {fileDocument.FilePath}");
                    return true;
                }
                if (choice == "Compare")
                {
                    var diskText = await fileDocument.ReadExternalTextAsync();
                    await DisplayAlertAsync(
                        "Compare external changes",
                        $"EDITOR BUFFER{Environment.NewLine}{fileDocument.Text}" +
                        $"{Environment.NewLine}{Environment.NewLine}CURRENT FILE{Environment.NewLine}{diskText}",
                        "Close");
                    SetStatus("Saving remains blocked while the draft differs from the external file.");
                }
                else
                {
                    SetStatus("Save cancelled; the external file was not overwritten.");
                }
                return false;
            }

            ValidateAuthoringDocumentPath(fileDocument.FilePath);
            await fileDocument.SaveAsync();
            RenderAuthoringWorkspace();
            if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Template)
                await RefreshTemplateExplorerAsync();
            else if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Component)
            {
                await RefreshComponentExplorerAsync();
                QueueComponentPreview();
            }
            SetStatus($"Saved document: {fileDocument.FilePath}");
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"Could not save document: {ex.Message}", isError: true);
            return false;
        }
        finally { SetBusy(false); }
    }

    private async Task CloseAuthoringDocumentAsync(
        DocumentWorkspaceSession documents, TextDocumentSession document)
    {
        var canContinue = await UnsavedChangesGuard.CanContinueAsync(
            document.IsDirty,
            async () =>
            {
                var choice = await DisplayActionSheetAsync(
                    $"Save changes to {Path.GetFileName(document.Id)} before closing?",
                    "Cancel", null, "Save", "Discard");
                return choice switch
                {
                    "Save" => UnsavedChangesChoice.Save,
                    "Discard" => UnsavedChangesChoice.Discard,
                    _ => UnsavedChangesChoice.Cancel
                };
            },
            () => SaveAuthoringDocumentAsync(document as FileTextDocumentSession));
        if (!canContinue) return;
        documents.Close(document.Id);
        RenderAuthoringWorkspace();
        RefreshAuthoringPreviewAfterEdit();
    }

    private async Task<bool> ClosePackageDocumentsAsync(DocumentWorkspaceSession documents)
    {
        if (_workspace.IsBusy || _closingPackageDocuments) return false;
        _closingPackageDocuments = true;
        try
        {
            var closed = await UnsavedChangesGuard.CloseDocumentsAsync(
                documents,
                () => ChooseUnsavedChangesAsync(
                    "The open files have unsaved changes. Save them before switching packages?"),
                document => document is FileTextDocumentSession file
                    ? SaveAuthoringDocumentAsync(file)
                    : Task.FromResult(false));
            if (closed) RenderAuthoringWorkspace();
            return closed;
        }
        finally
        {
            _closingPackageDocuments = false;
        }
    }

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
        var choice = await DisplayActionSheetAsync(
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

    private async void OnSaveProject(object? sender, EventArgs e)
    {
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Course)
            await SaveProjectAsync();
        else
            await SaveAuthoringDocumentAsync();
    }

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
            () => ChooseUnsavedChangesAsync(message),
            SaveProjectAsync);

    private async Task<UnsavedChangesChoice> ChooseUnsavedChangesAsync(string message)
    {
        var choice = await DisplayActionSheetAsync(message, "Cancel", null, "Save", "Discard");
        return choice switch
        {
            "Save" => UnsavedChangesChoice.Save,
            "Discard" => UnsavedChangesChoice.Discard,
            _ => UnsavedChangesChoice.Cancel
        };
    }

    private Task<bool> ConfirmApplicationUnsavedChangesAsync()
    {
        var hasUnsavedChanges = _workspace.HasUnsavedChanges ||
                                _ideWorkspace.TemplateDocuments.HasUnsavedChanges ||
                                _ideWorkspace.ComponentDocuments.HasUnsavedChanges;
        return UnsavedChangesGuard.CanContinueAsync(
            hasUnsavedChanges,
            () => ChooseUnsavedChangesAsync(
                "The application has unsaved course or document changes. Save before closing? " +
                "Choose Cancel to return to editing."),
            SaveAllUnsavedChangesAsync);
    }

    private async Task<bool> SaveAllUnsavedChangesAsync()
    {
        if (_workspace.HasUnsavedChanges && !await SaveProjectAsync()) return false;
        foreach (var document in _ideWorkspace.TemplateDocuments.Documents
                     .Concat(_ideWorkspace.ComponentDocuments.Documents)
                     .OfType<FileTextDocumentSession>()
                     .Where(document => document.IsDirty))
        {
            if (!await SaveAuthoringDocumentAsync(document)) return false;
        }
        return true;
    }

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
            _windowCloseAuthorized = await ConfirmApplicationUnsavedChangesAsync();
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
        if (_ideWorkspace.ActiveWorkspace != IdeWorkspace.Course)
        {
            AuthoringWorkspaceTitle.Text = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template
                ? "Template Designer" : "Component Designer";
            return;
        }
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
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Course)
            EditorSearchEntry.Focus();
        else
            AuthoringSearchEntry.Focus();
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

    private void OnPageReplaceAll(object? sender, EventArgs e)
    {
        var document = _workspace.ActiveDocument;
        if (document is null) return;
        var count = document.ReplaceAll(EditorSearchEntry.Text ?? "", EditorReplaceEntry.Text ?? "");
        if (count == 0)
        {
            SetStatus("No matching text was found.");
            return;
        }

        _loadingEditor = true;
        try { PageJsonEditor.Text = document.Text; }
        finally { _loadingEditor = false; }
        var isValid = _workspace.UpdateDocument(_projects, document, document.Text);
        InvalidateValidation();
        RenderProjectTree();
        RenderPageList();
        RenderDocumentTabs();
        RenderActiveDocument(reloadText: false);
        HandlePreviewEdit(isValid);
        SetStatus($"Replaced {count} occurrence(s).");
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

    private void OnUndo(object? sender, EventArgs e)
    {
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Course)
            ApplyEditorHistory(_workspace.ActiveDocument?.Undo());
        else
            ApplyAuthoringEditorHistory(_ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument?.Undo());
    }

    private void OnRedo(object? sender, EventArgs e)
    {
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Course)
            ApplyEditorHistory(_workspace.ActiveDocument?.Redo());
        else
            ApplyAuthoringEditorHistory(_ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument?.Redo());
    }

    private async void OnCopy(object? sender, EventArgs e)
    {
        var selected = GetSelectedEditorText();
        if (selected.Length > 0) await Clipboard.Default.SetTextAsync(selected);
    }

    private async void OnCut(object? sender, EventArgs e)
    {
        var selected = GetSelectedEditorText();
        if (selected.Length == 0) return;
        await Clipboard.Default.SetTextAsync(selected);
        var (start, length) = GetEditorSelection();
        ReplaceEditorSelection(start, length, string.Empty);
    }

    private async void OnPaste(object? sender, EventArgs e)
    {
        var text = await Clipboard.Default.GetTextAsync();
        if (text is null) return;
        var (start, length) = GetEditorSelection();
        ReplaceEditorSelection(start, length, text);
    }

    private string GetSelectedEditorText()
    {
        if (_ideWorkspace.ActiveWorkspace != IdeWorkspace.Course)
        {
            var authoringDocument = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument;
            var authoringStart = AuthoringDocumentEditor.CursorPosition;
            var authoringLength = AuthoringDocumentEditor.SelectionLength;
            if (authoringDocument is null || authoringLength <= 0 ||
                authoringStart < 0 || authoringStart + authoringLength > authoringDocument.Text.Length)
                return string.Empty;
            return authoringDocument.Text.Substring(authoringStart, authoringLength);
        }

        var document = _workspace.ActiveDocument;
        var start = PageJsonEditor.CursorPosition;
        var length = PageJsonEditor.SelectionLength;
        if (document is null || length <= 0 || start < 0 || start + length > document.Text.Length) return string.Empty;
        return document.Text.Substring(start, length);
    }

    private (int Start, int Length) GetEditorSelection() =>
        _ideWorkspace.ActiveWorkspace == IdeWorkspace.Course
            ? (PageJsonEditor.CursorPosition, PageJsonEditor.SelectionLength)
            : (AuthoringDocumentEditor.CursorPosition, AuthoringDocumentEditor.SelectionLength);

    private void ReplaceEditorSelection(int start, int length, string replacement)
    {
        if (_ideWorkspace.ActiveWorkspace != IdeWorkspace.Course)
        {
            var authoringDocument = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument;
            if (authoringDocument is null || start < 0 || start + length > authoringDocument.Text.Length) return;
            var authoringText = authoringDocument.Text.Remove(start, length).Insert(start, replacement);
            authoringDocument.RecordEdit(authoringDocument.Text, authoringText);
            authoringDocument.Text = authoringText;
            _loadingAuthoringEditor = true;
            try
            {
                AuthoringDocumentEditor.Text = authoringText;
                AuthoringDocumentEditor.CursorPosition = start + replacement.Length;
                AuthoringDocumentEditor.SelectionLength = 0;
            }
            finally { _loadingAuthoringEditor = false; }
            RenderAuthoringWorkspace(reloadEditor: false);
            RefreshAuthoringPreviewAfterEdit();
            return;
        }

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

    private void OnJsonOnly(object? sender, EventArgs e) => SetActiveWorkspaceMode("JSON");
    private void OnSplitView(object? sender, EventArgs e) => SetActiveWorkspaceMode("Split");
    private void OnPreviewOnly(object? sender, EventArgs e) => SetActiveWorkspaceMode("Preview");

    private void SetActiveWorkspaceMode(string mode)
    {
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Course)
            SetWorkspaceMode(mode);
        else if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Template)
            SetTemplateWorkspaceMode(mode);
        else if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Component)
            SetComponentWorkspaceMode(mode);
    }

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

    private void QueueTemplatePreviewRefresh()
    {
        CancelQueuedTemplatePreviewRefresh();
        if (_ideWorkspace.ActiveWorkspace != IdeWorkspace.Template ||
            !TemplatePreviewAutoRefreshSwitch.IsToggled)
            return;
        var cancellation = new CancellationTokenSource();
        _templatePreviewRefreshCancellation = cancellation;
        _ = RefreshTemplatePreviewAfterDelayAsync(cancellation);
    }

    private void CancelQueuedTemplatePreviewRefresh()
    {
        var cancellation = _templatePreviewRefreshCancellation;
        _templatePreviewRefreshCancellation = null;
        cancellation?.Cancel();
    }

    private async Task RefreshTemplatePreviewAfterDelayAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(350, cancellation.Token);
            await RefreshTemplatePreviewAsync(cancellation.Token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_templatePreviewRefreshCancellation, cancellation))
                _templatePreviewRefreshCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task RefreshTemplatePreviewAsync(CancellationToken cancellationToken)
    {
        var selected = _selectedTemplateEntry;
        if (selected is null)
        {
            TemplatePreviewStatusLabel.Text = "Select a template to preview.";
            return;
        }
        if (_templateLibrary is null)
        {
            TemplatePreviewStatusLabel.Text = "Configure a Template Library before previewing templates.";
            return;
        }

        var selectedIdentity = selected.Identity.ToString();
        var selectedDirectory = selected.Directory;
        var revision = Interlocked.Read(ref _templatePreviewRevision);
        try
        {
            TemplatePreviewStatusLabel.Text = "Rendering template preview…";
            var snapshot = await _templateLibrary.GetSnapshotAsync(cancellationToken);
            var workingContents = GetTemplateWorkingContents(selected);
            var package = TemplatePackageDraftStore.CreatePreviewPackage(
                selected.Directory, selected.Identity, workingContents);
            var input = GetTemplatePreviewInput(package);
            TemplatePreviewDataLabel.Text = input.Label;
            var result = await Task.Run(() => _templatePreviewService.Render(
                snapshot, selected.Directory, selected.Identity, workingContents,
                input.ContentJson, input.ProjectFolder, input.Context, cancellationToken), cancellationToken);
            if (cancellationToken.IsCancellationRequested ||
                revision != Interlocked.Read(ref _templatePreviewRevision) ||
                _ideWorkspace.ActiveWorkspace != IdeWorkspace.Template ||
                _selectedTemplateEntry?.Identity.ToString() != selectedIdentity ||
                _selectedTemplateEntry.Directory != selectedDirectory)
                return;
            if (!result.Success)
            {
                TemplatePreviewDiagnosticsLabel.Text = string.Join(Environment.NewLine, result.Diagnostics);
                TemplatePreviewStatusLabel.Text = "Preview unchanged. " + string.Join(" ", result.Diagnostics);
                return;
            }

            var previewRoot = _previewRoot ??
                throw new InvalidOperationException("Preview cache is not initialized.");
            await _previewWriteGate.WaitAsync(cancellationToken);
            string previewDirectory;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (revision != Interlocked.Read(ref _templatePreviewRevision) ||
                    _ideWorkspace.ActiveWorkspace != IdeWorkspace.Template ||
                    _selectedTemplateEntry?.Identity.ToString() != selectedIdentity)
                    return;
                previewDirectory = Path.Combine(previewRoot, "template-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(previewDirectory);
                try
                {
                    await File.WriteAllTextAsync(Path.Combine(previewDirectory, "index.html"),
                        result.Html!, new UTF8Encoding(false), cancellationToken);
                    foreach (var (name, bytes) in result.Assets)
                    {
                        if (!string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
                            throw new InvalidDataException($"Preview resource name is unsafe: '{name}'.");
                        await File.WriteAllBytesAsync(Path.Combine(previewDirectory, name), bytes, cancellationToken);
                    }
                }
                catch
                {
                    if (Directory.Exists(previewDirectory))
                        Directory.Delete(previewDirectory, recursive: true);
                    throw;
                }
            }
            finally
            {
                _previewWriteGate.Release();
            }

            if (cancellationToken.IsCancellationRequested ||
                revision != Interlocked.Read(ref _templatePreviewRevision) ||
                _ideWorkspace.ActiveWorkspace != IdeWorkspace.Template ||
                _selectedTemplateEntry?.Identity.ToString() != selectedIdentity)
            {
                if (Directory.Exists(previewDirectory))
                    Directory.Delete(previewDirectory, recursive: true);
                return;
            }

            if (_templatePreviewDirectory is not null)
                _retiredTemplatePreviewDirectories.Add(_templatePreviewDirectory);
            _templatePreviewDirectory = previewDirectory;
            _templatePreviewPageIdsByPath = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Path.GetFullPath(Path.Combine(previewDirectory, "index.html"))] = "template-preview"
            };
            _templatePreviewPagePath = Path.GetFullPath(Path.Combine(previewDirectory, "index.html"));
            OnTemplatePreviewViewportChanged(this, EventArgs.Empty);
            var previewUri = new UriBuilder(new Uri(_templatePreviewPagePath))
            {
                Query = "refresh=" + Guid.NewGuid().ToString("N")
            };
            TemplatePreviewWebView.Source = new UrlWebViewSource { Url = previewUri.Uri.AbsoluteUri };
            TemplatePreviewDiagnosticsLabel.Text = "";
            TemplatePreviewStatusLabel.Text = $"Preview ready — {selected.Identity} ({input.Label}).";
            UpdateCommandState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            TemplatePreviewDiagnosticsLabel.Text = ex.Message;
            TemplatePreviewStatusLabel.Text = "Preview unchanged. " + ex.Message;
            SetStatus($"Could not render template preview: {ex.Message}", isError: true);
        }
    }

    private TemplatePreviewInput GetTemplatePreviewInput(TemplatePackage package)
    {
        var selection = TemplatePreviewDataPicker.SelectedItem?.ToString() ?? "Standard";
        if (selection is "Standard" or "Minimal" or "Extensive" or "Invalid fixture")
        {
            var fixtureName = selection switch
            {
                "Minimal" => "minimal",
                "Extensive" => "extensive",
                "Invalid fixture" => "invalid",
                _ => "standard"
            };
            var path = package.Files["examples." + fixtureName][0];
            var content = new UTF8Encoding(false, true).GetString(package.FileContents[path].AsSpan());
            return new TemplatePreviewInput(content, null, package.Directory, selection);
        }

        if (selection == "Custom JSON")
            return new TemplatePreviewInput(TemplateCustomJsonEditor.Text ?? "", null,
                _workspace.CurrentProject?.Folder ?? package.Directory, "Custom JSON");

        var project = _workspace.CurrentProject;
        var pageId = TemplatePreviewCoursePagePicker.SelectedItem?.ToString();
        var pageIndex = project is null || pageId is null
            ? -1
            : Array.FindIndex(project.Course.Pages.ToArray(), page => page.Id == pageId);
        if (project is null || pageIndex < 0)
            throw new InvalidDataException("Select a compatible course page for preview data.");

        var page = project.Course.Pages[pageIndex];
        if (page.StructuredContent.ValueKind != System.Text.Json.JsonValueKind.Object)
            throw new InvalidDataException($"Course page '{page.Id}' does not contain structured JSON.");
        var quizPages = project.Course.Pages.Where(item =>
                item.TemplateId.Equals("QUIZ-01", StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Id).ToArray();
        var context = new TemplateAuthoringPreviewContext(
            project.Course.Title,
            project.Course.Identifier,
            project.Course.Language,
            page.Id,
            $"Page {pageIndex + 1} of {project.Course.Pages.Count}",
            quizPages.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string.Join(",", quizPages));
        return new TemplatePreviewInput(page.StructuredContent.GetRawText(), context, project.Folder,
            $"Course page: {page.Id}");
    }

    private sealed record TemplatePreviewInput(
        string ContentJson,
        TemplateAuthoringPreviewContext? Context,
        string? ProjectFolder,
        string Label);

    private async void OnRefreshPreview(object? sender, EventArgs e)
    {
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Template)
        {
            CancelQueuedTemplatePreviewRefresh();
            var templateCancellation = new CancellationTokenSource();
            _templatePreviewRefreshCancellation = templateCancellation;
            try
            {
                await RefreshTemplatePreviewAsync(templateCancellation.Token);
            }
            finally
            {
                if (ReferenceEquals(_templatePreviewRefreshCancellation, templateCancellation))
                    _templatePreviewRefreshCancellation = null;
                templateCancellation.Dispose();
            }
            return;
        }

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
        var path = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template
            ? _templatePreviewPagePath
            : _previewPagePath;
        if (path is null) return;
        var error = await _opener.OpenFileAsync(path);
        if (error is not null)
        {
            if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Template)
                TemplatePreviewStatusLabel.Text = error;
            else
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

    private void OnTemplatePreviewNavigating(object? sender, WebNavigatingEventArgs e)
    {
        if (!Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) || !uri.IsFile ||
            !_templatePreviewPageIdsByPath.ContainsKey(Path.GetFullPath(uri.LocalPath)))
        {
            e.Cancel = true;
            TemplatePreviewStatusLabel.Text = "Navigation outside the local template preview is blocked.";
        }
    }

    private void OnTemplatePreviewNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success)
        {
            TemplatePreviewStatusLabel.Text = $"Template preview could not be loaded: {e.Result}.";
            return;
        }

        if (Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) && uri.IsFile &&
            _templatePreviewPageIdsByPath.TryGetValue(Path.GetFullPath(uri.LocalPath), out _))
            _templatePreviewPagePath = Path.GetFullPath(uri.LocalPath);

        foreach (var directory in _retiredTemplatePreviewDirectories.ToArray())
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                _retiredTemplatePreviewDirectories.Remove(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TemplatePreviewStatusLabel.Text = $"Could not clean a previous template preview: {ex.Message}";
            }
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
        if (_ideWorkspace.ActiveWorkspace == IdeWorkspace.Component)
            RenderComponentExplorer();
    }

    private void UpdateCommandState()
    {
        var isCourseWorkspace = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Course;
        PreviewOnlyMenuItem.IsEnabled = SplitViewMenuItem.IsEnabled = !_workspace.IsBusy;
        ComponentExplorer.IsEnabled = !_workspace.IsBusy;
        var hasProject = _workspace.CurrentProject is not null;
        var hasDocument = _workspace.ActiveDocument is not null;
        var authoringDocument = _ideWorkspace.ActiveDocumentWorkspace?.ActiveDocument;
        var hasAuthoringDocument = authoringDocument is not null;
        var hasActiveDirtyDocument = isCourseWorkspace
            ? _workspace.HasUnsavedChanges
            : authoringDocument?.IsDirty == true;
        var hasSelectedPage = _workspace.SelectedPageId is not null;
        var project = _workspace.CurrentProject;
        var canOpenPreview = _previewPagePath is not null &&
                             _previewRenderedPageId == _workspace.SelectedPageId;
        var canOpenTemplatePreview = _templatePreviewPagePath is not null;
        var canEdit = isCourseWorkspace && hasDocument && !_workspace.IsBusy;
        var canEditAuthoring = !isCourseWorkspace && hasAuthoringDocument && !_workspace.IsBusy;
        PageJsonEditor.IsEnabled = canEdit;
        EditorSearchEntry.IsEnabled = canEdit;
        EditorReplaceEntry.IsEnabled = canEdit;
        ReplaceAllButton.IsEnabled = canEdit;
        FindNextButton.IsEnabled = canEdit;
        ProjectTree.IsEnabled = PageSearch.IsEnabled = PageList.IsEnabled = DocumentTabs.IsEnabled =
            isCourseWorkspace && !_workspace.IsBusy;
        AuthoringDocumentList.IsEnabled = AuthoringDocumentTabs.IsEnabled =
            !isCourseWorkspace && !_workspace.IsBusy;
        AuthoringDocumentEditor.IsEnabled = AuthoringSearchEntry.IsEnabled =
            AuthoringReplaceEntry.IsEnabled = AuthoringFindNextButton.IsEnabled =
                AuthoringReplaceButton.IsEnabled = canEditAuthoring;
        TemplatePreviewDataPicker.IsEnabled = TemplatePreviewAutoRefreshSwitch.IsEnabled =
                _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template && !_workspace.IsBusy;
        TemplatePreviewCoursePagePicker.IsEnabled =
                _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template &&
                TemplatePreviewCoursePagePicker.Items.Count > 0 && !_workspace.IsBusy;
        TemplateCustomJsonEditor.IsEnabled =
                _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template && !_workspace.IsBusy;
        TemplateEditButton.IsEnabled = TemplateValidateButton.IsEnabled =
                _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template &&
                _selectedTemplateEntry is { IsValid: true } && !_workspace.IsBusy;
        TemplatePublishButton.IsEnabled = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template &&
                _selectedTemplateEntry is { IsDraft: true, IsValid: true } && _templateLibrary is not null &&
                !_workspace.IsBusy;
        TemplateToggleEnabledButton.Text = _selectedTemplateEntry is { IsDraft: false, Enabled: true }
            ? "Disable" : "Enable";
        TemplateToggleEnabledButton.IsEnabled = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template &&
                _selectedTemplateEntry is { IsDraft: false, IsValid: true } && _templateLibrary is not null &&
                !_workspace.IsBusy;
        TemplateOpenPreviewButton.IsEnabled =
                _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template && canOpenTemplatePreview && !_workspace.IsBusy;
        AuthoringUndoButton.IsEnabled = canEditAuthoring && authoringDocument!.CanUndo;
        AuthoringRedoButton.IsEnabled = canEditAuthoring && authoringDocument!.CanRedo;
        OpenDocumentMenuItem.IsEnabled = OpenDocumentButton.IsEnabled =
            AuthoringOpenDocumentButton.IsEnabled = !isCourseWorkspace && !_workspace.IsBusy;
        var selectedTemplate = _selectedTemplateEntry;
        var templateSelection = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template &&
                                selectedTemplate is not null && Directory.Exists(selectedTemplate.Directory);
        TemplateDuplicateButton.IsEnabled = TemplateNewVersionButton.IsEnabled =
            TemplateExportButton.IsEnabled = templateSelection && selectedTemplate!.IsValid && !_workspace.IsBusy;
        TemplateOpenFolderButton.IsEnabled = templateSelection && !_workspace.IsBusy;
        TemplateImportButton.IsEnabled = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Template && !_workspace.IsBusy;
        var componentSelection = _ideWorkspace.ActiveWorkspace == IdeWorkspace.Component &&
                                 _selectedComponent is { IsValid: true };
        ComponentPublishButton.IsEnabled = componentSelection && _selectedComponent!.IsDraft &&
                                           _templateLibrary is not null && !_workspace.IsBusy;
        ComponentToggleEnabledButton.Text = _selectedComponent is { IsDraft: false, Enabled: true }
            ? "Disable" : "Enable";
        ComponentToggleEnabledButton.IsEnabled = componentSelection && !_selectedComponent!.IsDraft &&
                                                 _templateLibrary is not null && !_workspace.IsBusy;
        CourseWorkspaceButton.IsEnabled = TemplateWorkspaceButton.IsEnabled =
            ComponentWorkspaceButton.IsEnabled = !_workspace.IsBusy;
        var canGenerate = isCourseWorkspace && hasProject &&
                          (_templateFolder is not null || _templateLibraryFolder is not null) &&
                          !_workspace.IsBusy;
        NewProjectButton.IsEnabled = NewProjectMenuItem.IsEnabled = isCourseWorkspace && !_workspace.IsBusy;
        OpenProjectButton.IsEnabled = OpenProjectMenuItem.IsEnabled = isCourseWorkspace && !_workspace.IsBusy;
        CloseProjectButton.IsEnabled = CloseProjectMenuItem.IsEnabled = isCourseWorkspace && hasProject && !_workspace.IsBusy;
        SaveButton.IsEnabled = SaveMenuItem.IsEnabled =
            (isCourseWorkspace ? hasProject && _workspace.HasUnsavedChanges : authoringDocument?.IsDirty == true) &&
            !_workspace.IsBusy;
        SaveAsButton.IsEnabled = SaveAsMenuItem.IsEnabled = isCourseWorkspace && hasProject && !_workspace.IsBusy;
        ValidateButton.IsEnabled = ValidateProjectMenuItem.IsEnabled =
            isCourseWorkspace && hasProject && !_workspace.IsBusy;
        ApplyPageSettingsButton.IsEnabled = isCourseWorkspace && hasProject && hasSelectedPage &&
                                            _workspace.ActiveDocument?.ValidationError is null && !_workspace.IsBusy;
        ApplyProjectSettingsButton.IsEnabled = isCourseWorkspace && hasProject && !_workspace.IsBusy;
        ProjectSettingsChooseFolderButton.IsEnabled = ChooseFolderMenuItem.IsEnabled = ChooseButton.IsEnabled =
            isCourseWorkspace && hasProject && !_workspace.IsBusy;
        UndoButton.IsEnabled = canEdit && _workspace.ActiveDocument!.CanUndo;
        RedoButton.IsEnabled = canEdit && _workspace.ActiveDocument!.CanRedo;
        UndoMenuItem.IsEnabled = (canEdit && _workspace.ActiveDocument!.CanUndo) ||
                                 (canEditAuthoring && authoringDocument!.CanUndo);
        RedoMenuItem.IsEnabled = (canEdit && _workspace.ActiveDocument!.CanRedo) ||
                                 (canEditAuthoring && authoringDocument!.CanRedo);
        CutMenuItem.IsEnabled = CopyMenuItem.IsEnabled = PasteMenuItem.IsEnabled = FindMenuItem.IsEnabled =
            canEdit || canEditAuthoring;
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
        var anyUnsavedChanges = _workspace.HasUnsavedChanges ||
                                _ideWorkspace.TemplateDocuments.HasUnsavedChanges ||
                                _ideWorkspace.ComponentDocuments.HasUnsavedChanges;
        UnsavedStatusLabel.Text = !anyUnsavedChanges
            ? "Saved"
            : hasActiveDirtyDocument ? "Unsaved" : "Unsaved in another workspace";
        UnsavedStatusLabel.TextColor = anyUnsavedChanges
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
        await DisplayAlertAsync("About SCORM Factory", $"SCORM Factory v{App.DisplayVersion}", "OK");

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

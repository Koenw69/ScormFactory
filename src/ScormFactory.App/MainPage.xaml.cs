using ScormFactory.App.Services;
using ScormFactory.Core;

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
        WorkspaceTitleLabel.Text = $"Workspace — {project.Name}";
        ProjectSummaryLabel.Text = $"{project.Name}{Environment.NewLine}{project.FilePath}";
        OutputFolderLabel.Text = $"Output folder: {project.OutputFolder ?? "(not selected)"}";
        ProjectStatusLabel.Text = project.Name;
        if (_projectAccess.Available)
        {
            ApplicationSettingsStore.RecordOpen(_projectAccess.Settings, project);
            await _projectAccess.SaveAsync();
            await RefreshRecentProjectsAsync();
        }
        SetStatus(outputWarning ?? $"Opened project: {project.Name}", isError: outputWarning is not null);
        UpdateCommandState();
    }

    private void OnCloseProject(object? sender, EventArgs e)
    {
        _workspace.SetProject(null);
        _latestFolder = _latestIndex = null;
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
            var row = new HorizontalStackLayout { Spacing = 6 };
            var open = new Button
            {
                Text = $"{recent.Name} — {recent.LastOpened.ToLocalTime():g}" +
                       (missing ? $" (unavailable: {unavailableReason})" : ""),
                IsEnabled = !missing,
                HorizontalOptions = LayoutOptions.FillAndExpand,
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
            row.Children.Add(remove);
            RecentProjects.Children.Add(row);
        }
    }

    private async void OnChooseFolder(object? sender, EventArgs e)
    {
        var project = _workspace.CurrentProject;
        if (project is null) return;
        try
        {
            var picked = await _folders.PickOutputRootAsync();
            if (picked is null) return;
            ProjectStore.ValidateOutputFolder(picked);
            await _projectAccess.RememberAccessAsync(picked);
            _workspace.SetProject(await _projects.SetOutputFolderAsync(project, picked));
            OutputFolderLabel.Text = $"Output folder: {_workspace.CurrentProject!.OutputFolder}";
            SetStatus($"Project output folder saved: {picked}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not set or save the output folder: {ex.Message}", isError: true);
        }
        UpdateCommandState();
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
        var canGenerate = hasProject && _templateFolder is not null && !_workspace.IsBusy;
        OpenProjectButton.IsEnabled = OpenProjectMenuItem.IsEnabled = !_workspace.IsBusy;
        CloseProjectButton.IsEnabled = CloseProjectMenuItem.IsEnabled = hasProject && !_workspace.IsBusy;
        ChooseButton.IsEnabled = ChooseFolderMenuItem.IsEnabled = hasProject && !_workspace.IsBusy;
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

    private void OnExit(object? sender, EventArgs e) => Application.Current?.Quit();

    private void SetStatus(string message, bool isError = false)
    {
        _workspace.ErrorMessage = isError ? message : null;
        StatusEditor.Text = message;
        StatusLabel.Text = isError ? "Error" : message.Split(Environment.NewLine)[0];
    }
}

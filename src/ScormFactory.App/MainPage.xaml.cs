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
    private OpenProject? _project;
    private string? _latestIndex;
    private string? _latestFolder;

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
        TemplateFolderLabel.Text = template.Folder is null ? "Template folder: not configured" : $"Template folder: {template.Folder}";
        try
        {
            await _projectAccess.InitializeAsync();
            await RefreshRecentProjectsAsync();
        }
        catch (Exception ex)
        {
            SetStatus($"Could not load application settings: {ex.Message}");
        }
        if (template.Error is not null) SetStatus(template.Error);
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
            SetStatus($"Could not open project: {ex.Message}");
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
        _project = project;
        _latestFolder = _latestIndex = null;
        ProjectLabel.Text = $"{project.Name} — {project.FilePath}";
        OutputFolderLabel.Text = $"Output folder: {project.OutputFolder ?? "(not selected)"}";
        OpenProjectButton.IsEnabled = CloseProjectButton.IsEnabled = true;
        ChooseButton.IsEnabled = GenerateButton.IsEnabled = true;
        PackageButton.IsEnabled = OpenCourseButton.IsEnabled = OpenFolderButton.IsEnabled = false;
        if (_projectAccess.Available)
        {
            ApplicationSettingsStore.RecordOpen(_projectAccess.Settings, project);
            await _projectAccess.SaveAsync();
            await RefreshRecentProjectsAsync();
        }
        SetStatus(outputWarning ?? $"Opened project: {project.Name}");
    }

    private void OnCloseProject(object? sender, EventArgs e)
    {
        _project = null;
        _latestFolder = _latestIndex = null;
        ProjectLabel.Text = "No project open";
        OutputFolderLabel.Text = "Output folder: (not selected)";
        CloseProjectButton.IsEnabled = ChooseButton.IsEnabled = GenerateButton.IsEnabled = false;
        PackageButton.IsEnabled = OpenCourseButton.IsEnabled = OpenFolderButton.IsEnabled = false;
        SetStatus("Project closed.");
    }

    private async Task RefreshRecentProjectsAsync()
    {
        RecentProjects.Children.Clear();
        RecentProjects.Children.Add(new Label { Text = "Recent projects", FontAttributes = FontAttributes.Bold });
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
                    catch (Exception ex) { SetStatus($"Could not reopen project: {ex.Message}"); }
                })
            };
            var remove = new Button
            {
                Text = "Remove",
                Command = new Command(async () =>
                {
                    ApplicationSettingsStore.Remove(_projectAccess.Settings, recent.FilePath);
                    try { await _projectAccess.SaveAsync(); await RefreshRecentProjectsAsync(); }
                    catch (Exception ex) { SetStatus($"Could not save recent project list: {ex.Message}"); }
                })
            };
            row.Children.Add(open);
            row.Children.Add(remove);
            RecentProjects.Children.Add(row);
        }
    }

    private async void OnChooseFolder(object? sender, EventArgs e)
    {
        var project = _project;
        if (project is null) return;
        try
        {
            var picked = await _folders.PickOutputRootAsync();
            if (picked is null) return;
            ProjectStore.ValidateOutputFolder(picked);
            await _projectAccess.RememberAccessAsync(picked);
            _project = await _projects.SetOutputFolderAsync(project, picked);
            OutputFolderLabel.Text = $"Output folder: {_project.OutputFolder}";
            SetStatus($"Project output folder saved: {picked}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not set or save the output folder: {ex.Message}");
        }
    }

    private async void OnGenerate(object? sender, EventArgs e)
    {
        var project = _project;
        if (project is null) { SetStatus("Open a project first."); return; }
        SetBusy(true);
        try
        {
            var template = await _templates.GetAsync();
            if (template.Folder is null)
            {
                SetStatus(template.Error ?? "Template folder is not configured.");
                return;
            }
            var result = await Task.Run(() => _generator.GenerateAsync(project.Json, template.Folder, project.OutputFolder));
            if (result.Success)
            {
                _latestIndex = result.IndexPath;
                _latestFolder = result.VersionFolder;
                PackageButton.IsEnabled = OpenCourseButton.IsEnabled = OpenFolderButton.IsEnabled = true;
                var lines = new List<string> { $"Success: course generated in {result.VersionFolder}" };
                lines.AddRange(result.Warnings.Select(w => "Warning: " + w));
                SetStatus(string.Join(Environment.NewLine, lines));
            }
            else SetStatus("Generation failed:" + Environment.NewLine + string.Join(Environment.NewLine, result.Errors.Select(x => "- " + x)));
        }
        catch (Exception ex) { SetStatus($"Generation failed: {ex.Message}"); }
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
        catch (Exception ex) { SetStatus($"SCORM packaging failed: {ex.Message}"); }
        finally { SetBusy(false); }
    }

    private async void OnOpenCourse(object? sender, EventArgs e)
    {
        if (_latestIndex is null) return;
        var error = await _opener.OpenFileAsync(_latestIndex);
        if (error is not null) SetStatus(error);
    }

    private async void OnOpenFolder(object? sender, EventArgs e)
    {
        if (_latestFolder is null) return;
        var error = await _opener.OpenFolderAsync(_latestFolder);
        if (error is not null) SetStatus(error);
    }

    private void SetBusy(bool busy)
    {
        Busy.IsRunning = busy;
        GenerateButton.IsEnabled = !busy && _project is not null;
        ChooseButton.IsEnabled = !busy && _project is not null;
        OpenProjectButton.IsEnabled = !busy;
        PackageButton.IsEnabled = !busy && _latestFolder is not null;
    }

    private void SetStatus(string message) => StatusEditor.Text = message;
}

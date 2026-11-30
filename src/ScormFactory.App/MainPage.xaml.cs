using ScormFactory.App.Services;
using ScormFactory.Core;

namespace ScormFactory.App;

public partial class MainPage : ContentPage
{
    private readonly CourseGenerator _generator;
    private readonly IFolderAccess _folders;
    private readonly IFileOpener _opener;
    private readonly TemplateFolderProvider _templates;
    private string? _outputRoot;
    private string? _latestIndex;
    private string? _latestFolder;

    public MainPage(CourseGenerator generator, IFolderAccess folders, IFileOpener opener, TemplateFolderProvider templates)
    {
        InitializeComponent();
        _generator = generator;
        _folders = folders;
        _opener = opener;
        _templates = templates;
        JsonEditor.Text = "{\n  \"schemaVersion\": \"1.0\",\n  \"course\": {\n    \"title\": \"My First Course\",\n    \"identifier\": \"my-first-course\",\n    \"language\": \"en\"\n  },\n  \"pages\": [\n    {\n      \"id\": \"introduction\",\n      \"templateId\": \"text-page\",\n      \"content\": {\n        \"title\": \"Welcome\",\n        \"introduction\": \"This is the first page.\",\n        \"body\": \"Click Next to continue to the second page.\"\n      }\n    },\n    {\n      \"id\": \"summary\",\n      \"templateId\": \"text-page\",\n      \"content\": {\n        \"title\": \"Summary\",\n        \"introduction\": \"You have reached the second page.\",\n        \"body\": \"You can return to the first page or finish the course.\"\n      }\n    }\n  ]\n}";
        Loaded += async (_, _) => await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        var template = await _templates.GetAsync();
        TemplateFolderLabel.Text = template.Folder is null ? "Template folder: not configured" : $"Template folder: {template.Folder}";
        if (template.Error is not null) SetStatus(template.Error);

        _outputRoot = _folders.RestoreOutputRoot(out var restoreError);
        if (_outputRoot is not null) OutputFolderLabel.Text = $"Output folder: {_outputRoot}";
        if (restoreError is not null) SetStatus(restoreError);
    }

    private async void OnChooseFolder(object? sender, EventArgs e)
    {
        try
        {
            var picked = await _folders.PickOutputRootAsync();
            if (picked is null) return;
            _outputRoot = picked;
            OutputFolderLabel.Text = $"Output folder: {picked}";
            SetStatus($"Output folder set to {picked}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not select the output folder: {ex.Message}");
        }
    }

    private async void OnGenerate(object? sender, EventArgs e)
    {
        SetBusy(true);
        try
        {
            var template = await _templates.GetAsync();
            if (template.Folder is null)
            {
                SetStatus(template.Error ?? "Template folder is not configured.");
                return;
            }

            var json = JsonEditor.Text ?? string.Empty;
            var output = _outputRoot;
            var result = await Task.Run(() => _generator.GenerateAsync(json, template.Folder, output));

            if (result.Success)
            {
                _latestIndex = result.IndexPath;
                _latestFolder = result.VersionFolder;
                PackageButton.IsEnabled = true;
                OpenCourseButton.IsEnabled = OpenFolderButton.IsEnabled = true;
                var lines = new List<string> { $"Success: course generated in {result.VersionFolder}" };
                lines.AddRange(result.Warnings.Select(w => "Warning: " + w));
                SetStatus(string.Join(Environment.NewLine, lines));
            }
            else
            {
                SetStatus("Generation failed:" + Environment.NewLine + string.Join(Environment.NewLine, result.Errors.Select(x => "- " + x)));
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Generation failed: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnCreateScormPackage(object? sender, EventArgs e)
    {
        var latestFolder = _latestFolder;
        if (latestFolder is null) return;

        SetBusy(true);
        try
        {
            var packagePath = Path.Combine(
                Path.GetDirectoryName(latestFolder)!,
                Path.GetFileName(latestFolder) + "-scorm12.zip");
            var createdPath = await Task.Run(() => Scorm12Packager.CreatePackage(latestFolder, packagePath));
            SetStatus($"SCORM 1.2 package created: {createdPath}");
        }
        catch (Exception ex)
        {
            SetStatus($"SCORM packaging failed: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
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
        GenerateButton.IsEnabled = !busy;
        ChooseButton.IsEnabled = !busy;
        PackageButton.IsEnabled = !busy && _latestFolder is not null;
    }

    private void SetStatus(string message) => StatusEditor.Text = message;
}

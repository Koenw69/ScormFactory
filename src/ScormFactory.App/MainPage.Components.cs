using System.Text;
using ScormFactory.Core;

namespace ScormFactory.App;

public partial class MainPage
{
    private readonly TemplatePackageDraftStore _componentDrafts =
        new(Path.Combine(FileSystem.AppDataDirectory, "template-package-drafts"), "component");
    private readonly ComponentAuthoringPreviewService _componentPreviewService = new();
    private readonly List<ComponentEntry> _componentEntries = [];
    private ComponentEntry? _selectedComponent;
    private TemplateLibrarySnapshot? _componentSnapshot;
    private CancellationTokenSource? _componentRefreshCancellation;
    private readonly Dictionary<string, string> _componentValidationStatuses =
        new(StringComparer.OrdinalIgnoreCase);
    private string? _componentPreviewPath;
    private string? _componentPreviewDirectory;
    private readonly List<string> _retiredComponentPreviews = [];
    private bool _updatingComponentHosts;
    private string _componentWorkspaceMode = "Split";

    private sealed record ComponentEntry(TemplatePackageIdentity Identity, string Directory, string Name,
        string Description, bool IsDraft, bool IsValid, bool Enabled, string Details);

    private async Task RefreshComponentExplorerAsync()
    {
        var old = _selectedComponent;
        _componentEntries.Clear();
        try
        {
            _componentSnapshot = _templateLibrary is null ? null : await _templateLibrary.GetSnapshotAsync();
            if (_componentSnapshot is { ScanSucceeded: false })
                throw new InvalidDataException(string.Join(Environment.NewLine, _componentSnapshot.Errors));
            if (_componentSnapshot is not null)
            {
                foreach (var package in _componentSnapshot.Packages.Where(item => item.Identity.Kind == "component"))
                {
                    var details = $"{(package.Enabled ? "Enabled" : "Disabled")}\n" +
                                  ComponentDetails(_componentSnapshot, package) + "\n" +
                                  (package.MetadataValid
                                      ? _componentValidationStatuses.GetValueOrDefault(package.Identity.ToString(),
                                          "Validation required")
                                      : string.Join(" ", package.Errors));
                    _componentEntries.Add(new ComponentEntry(package.Identity, package.Directory, package.Name,
                        package.Description, false, package.MetadataValid, package.Enabled, details));
                }
            }
            foreach (var draft in _componentDrafts.GetDrafts())
            {
                var details = draft.IsValid ? "Disabled draft; validation required." : string.Join(" ", draft.Errors);
                if (draft.IsValid)
                {
                    var package = TemplatePackageDraftStore.CreatePreviewPackage(draft.Directory, draft.Identity,
                        new Dictionary<string, string>());
                    details += "\n" + (_componentSnapshot is null
                        ? "Dependencies: " + (package.Dependencies.IsEmpty
                            ? "none" : string.Join(", ", package.Dependencies))
                        : ComponentDetails(_componentSnapshot, package));
                }
                _componentEntries.Add(new ComponentEntry(draft.Identity, draft.Directory, draft.Name,
                    draft.Description, true, draft.IsValid, false, details));
            }
            ComponentExplorerStatus.Text = _componentSnapshot is null
                ? "Configure a Template Library to preview components. Drafts remain available."
                : "References are limited to the configured library; external projects are not searched.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
                                   InvalidOperationException or ArgumentException)
        {
            ComponentExplorerStatus.Text = $"Could not load components: {ex.Message}";
        }
        _selectedComponent = old is null ? null : _componentEntries.FirstOrDefault(entry =>
            entry.IsDraft == old.IsDraft && SameComponentIdentity(entry.Identity, old.Identity));
        RenderComponentExplorer();
        UpdateComponentHosts();
    }

    private static bool SameComponentIdentity(TemplatePackageIdentity left, TemplatePackageIdentity right) =>
        string.Equals(left.ToString(), right.ToString(), StringComparison.OrdinalIgnoreCase);

    private static string ComponentDetails(TemplateLibrarySnapshot snapshot, TemplatePackage package)
    {
        var report = ComponentDependencyAnalysis.Analyze(snapshot, package);
        return "Dependencies: " + (report.Dependencies.IsEmpty ? "none" : string.Join("\n", report.Dependencies)) +
               "\nReferenced by: " + (report.References.IsEmpty
                   ? "none known in the library" : string.Join(", ", report.References));
    }

    private void RenderComponentExplorer()
    {
        ComponentList.Children.Clear();
        var query = ComponentSearch.Text?.Trim();
        foreach (var entry in _componentEntries.Where(entry => string.IsNullOrWhiteSpace(query) ||
                     $"{entry.Identity} {entry.Name} {entry.Description} {entry.Details}"
                         .Contains(query, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(entry => entry.Identity.Id, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(entry => entry.Identity.Version, StringComparer.Ordinal))
        {
            var isSelected = ReferenceEquals(entry, _selectedComponent);
            ComponentList.Children.Add(new Button
            {
                Text = $"{entry.Name} [{entry.Identity.Id} / {entry.Identity.Version}]" +
                       (entry.IsDraft ? " • Draft" : "") + $"\n{entry.Description}\n{entry.Details}",
                FontSize = 10,
                Padding = new Thickness(7, 5),
                HorizontalOptions = LayoutOptions.Fill,
                BackgroundColor = isSelected ? Color.FromArgb("#D7E5FF") : Colors.Transparent,
                Command = new Command(async () => await SelectComponentFromExplorerAsync(entry))
            });
        }
        var canUse = _selectedComponent is { IsValid: true } && !_workspace.IsBusy;
        ComponentDuplicateButton.IsEnabled = ComponentVersionButton.IsEnabled =
            ComponentExportButton.IsEnabled = ComponentValidateButton.IsEnabled = canUse;
        ComponentEditButton.IsEnabled = !_workspace.IsBusy &&
            _selectedComponent is { } selected && File.Exists(Path.Combine(selected.Directory, "metadata.json"));
        ComponentFolderButton.IsEnabled = _selectedComponent is not null && !_workspace.IsBusy;
        ComponentPublishButton.IsEnabled = _selectedComponent is { IsDraft: true, IsValid: true } &&
                                           _templateLibrary is not null && !_workspace.IsBusy;
        ComponentToggleEnabledButton.Text = _selectedComponent is { IsDraft: false, Enabled: true }
            ? "Disable" : "Enable";
        ComponentToggleEnabledButton.IsEnabled = _selectedComponent is { IsDraft: false, IsValid: true } &&
                                                 _templateLibrary is not null && !_workspace.IsBusy;
    }

    private void OnComponentSearchChanged(object? sender, TextChangedEventArgs e)
    {
        if (_navigationReady) RenderComponentExplorer();
    }

    private IEnumerable<TemplatePackageIdentity> KnownComponents() =>
        _componentEntries.Select(entry => entry.Identity).ToArray();

    private async Task<bool> ConfirmSavedComponentFilesAsync(ComponentEntry entry)
    {
        if (!entry.IsDraft) return true;
        var root = Path.GetFullPath(entry.Directory);
        var hasUnsaved = _ideWorkspace.ComponentDocuments.Documents.OfType<FileTextDocumentSession>().Any(document =>
        {
            var relative = Path.GetRelativePath(root, Path.GetFullPath(document.FilePath));
            return document.IsDirty && relative != ".." &&
                   !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                   !Path.IsPathRooted(relative);
        });
        return !hasUnsaved || await DisplayAlertAsync("Unsaved component files",
            "This operation uses saved files, not unsaved editor changes.", "Continue", "Cancel");
    }

    private void SelectComponent(TemplatePackageDraft draft)
    {
        _selectedComponent = _componentEntries.FirstOrDefault(entry =>
            entry.IsDraft && SameComponentIdentity(entry.Identity, draft.Identity));
        RenderComponentExplorer();
        UpdateComponentHosts();
        QueueComponentPreview();
    }

    private async Task SelectComponentFromExplorerAsync(ComponentEntry entry)
    {
        if (_workspace.IsBusy || _closingPackageDocuments) return;
        if (_selectedComponent is { } selected && selected.IsDraft == entry.IsDraft &&
            string.Equals(selected.Directory, entry.Directory,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return;
        if (!await ClosePackageDocumentsAsync(_ideWorkspace.ComponentDocuments)) return;
        var current = _componentEntries.FirstOrDefault(item =>
            item.IsDraft == entry.IsDraft && string.Equals(item.Directory, entry.Directory,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (current is null)
        {
            SetStatus("The selected component is no longer available.", isError: true);
            return;
        }
        _selectedComponent = current;
        RenderAuthoringWorkspace();
        RenderComponentExplorer();
        UpdateComponentHosts();
        QueueComponentPreview();
    }

    private void UpdateComponentHosts()
    {
        _updatingComponentHosts = true;
        try
        {
            ComponentPreviewHost.Items.Clear();
            ComponentPreviewHost.Items.Add("Isolated");
            if (_selectedComponent is { } selected && _componentSnapshot is { } snapshot)
            {
                foreach (var template in snapshot.Packages.Where(item => item.Identity.Kind == "template"))
                {
                    if (UsesComponent(template, selected.Identity, snapshot, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
                        ComponentPreviewHost.Items.Add(template.Identity.ToString());
                }
            }
            ComponentPreviewHost.SelectedIndex = 0;
        }
        finally { _updatingComponentHosts = false; }
    }

    private static bool UsesComponent(TemplatePackage package, TemplatePackageIdentity identity,
        TemplateLibrarySnapshot snapshot, HashSet<string> visited)
    {
        if (!visited.Add(package.Identity.ToString())) return false;
        foreach (var dependency in package.Dependencies)
        {
            if (SameComponentIdentity(dependency, identity)) return true;
            var child = snapshot.Packages.FirstOrDefault(item => SameComponentIdentity(item.Identity, dependency));
            if (child is not null && UsesComponent(child, identity, snapshot, visited)) return true;
        }
        return false;
    }

    private async void OnCreateComponent(object? sender, EventArgs e)
    {
        var id = await DisplayPromptAsync("Create component", "Component ID:", "Next", "Cancel");
        if (id is null) return;
        var name = await DisplayPromptAsync("Create component", "Name:", "Next", "Cancel");
        if (name is null) return;
        var description = await DisplayPromptAsync("Create component", "Description:", "Create", "Cancel");
        if (description is null) return;
        if (!await ClosePackageDocumentsAsync(_ideWorkspace.ComponentDocuments)) return;
        await RunComponentOperationAsync(async () =>
        {
            var draft = await _componentDrafts.CreateAsync(id, name, description, KnownComponents());
            await RefreshComponentExplorerAsync();
            SelectComponent(draft);
            SetStatus($"Created disabled component draft {draft.Identity}.");
        });
    }

    private async void OnDuplicateComponent(object? sender, EventArgs e)
    {
        if (_selectedComponent is not { IsValid: true } selected) return;
        var id = await DisplayPromptAsync("Duplicate component", "New component ID:", "Duplicate", "Cancel",
            selected.Identity.Id + "-copy");
        if (id is null) return;
        if (!await ClosePackageDocumentsAsync(_ideWorkspace.ComponentDocuments)) return;
        await RunComponentOperationAsync(async () =>
        {
            var draft = await _componentDrafts.DuplicateAsync(selected.Directory, selected.Identity, id, "1.0.0",
                KnownComponents());
            await RefreshComponentExplorerAsync();
            SelectComponent(draft);
            SetStatus($"Created disabled component draft {draft.Identity}.");
        });
    }

    private async void OnComponentVersion(object? sender, EventArgs e)
    {
        if (_selectedComponent is not { IsValid: true } selected) return;
        var version = await DisplayPromptAsync("Create component version", "New exact version:", "Create", "Cancel",
            GetNextPatchVersion(selected.Identity.Version));
        if (version is null) return;
        if (!await ClosePackageDocumentsAsync(_ideWorkspace.ComponentDocuments)) return;
        await RunComponentOperationAsync(async () =>
        {
            var draft = await _componentDrafts.CreateVersionAsync(selected.Directory, selected.Identity, version,
                KnownComponents());
            await RefreshComponentExplorerAsync();
            SelectComponent(draft);
            SetStatus($"Created disabled component draft {draft.Identity}.");
        });
    }

    private async void OnEditComponent(object? sender, EventArgs e)
    {
        if (_selectedComponent is not { } selected) return;
        await RunComponentOperationAsync(async () =>
        {
            var draft = selected.IsDraft
                ? _componentDrafts.GetDrafts().First(item => SameComponentIdentity(item.Identity, selected.Identity))
                : await _componentDrafts.CreateWorkingCopyAsync(selected.Directory, selected.Identity);
            await OpenTemplateDraftDocumentsAsync(draft);
            await RefreshComponentExplorerAsync();
            SelectComponent(draft);
            SetStatus($"Opened {draft.Files.Length} component documents in an isolated working copy.");
        });
    }

    private async void OnImportComponent(object? sender, EventArgs e)
    {
        try
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Import component package ZIP" });
            if (file is null) return;
            if (!string.Equals(Path.GetExtension(file.FileName), ".zip", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(file.FullPath))
                throw new InvalidDataException("Choose a local .zip component package.");
            if (!await DisplayAlertAsync("Import executable package?",
                    "The package may contain executable HTML and JavaScript. It will be imported as a disabled draft.",
                    "Import as disabled draft", "Cancel")) return;
            if (!await ClosePackageDocumentsAsync(_ideWorkspace.ComponentDocuments)) return;
            await RunComponentOperationAsync(async () =>
            {
                await _projectAccess.RememberAccessAsync(file.FullPath);
                var draft = await _componentDrafts.ImportAsync(file.FullPath, KnownComponents());
                await RefreshComponentExplorerAsync();
                SelectComponent(draft);
                SetStatus($"Imported {draft.Identity} as a disabled draft.");
            });
        }
        catch (Exception ex)
        {
            SetStatus($"Component operation failed: {ex.Message}", isError: true);
        }
    }

    private async void OnExportComponent(object? sender, EventArgs e)
    {
        if (_selectedComponent is not { IsValid: true } selected) return;
        if (!await ConfirmSavedComponentFilesAsync(selected)) return;
        await RunComponentOperationAsync(async () =>
        {
            var folder = await _folders.PickOutputRootAsync();
            if (folder is null) return;
            await _projectAccess.RememberAccessAsync(folder);
            var target = Path.Combine(folder, $"{selected.Identity.Id}-{selected.Identity.Version}.zip");
            var overwrite = File.Exists(target);
            if (overwrite && !await DisplayAlertAsync("Replace existing archive?", target, "Replace", "Cancel"))
                return;
            var temporary = Path.Combine(folder, $".scormfactory-{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await _componentDrafts.ExportAsync(selected.Directory, stream);
                File.Move(temporary, target, overwrite);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            SetStatus($"Exported component package: {target}");
        });
    }

    private async void OnOpenComponentFolder(object? sender, EventArgs e)
    {
        if (_selectedComponent is not { } selected) return;
        var error = await _opener.OpenFolderAsync(selected.Directory);
        if (error is not null) SetStatus(error, isError: true);
    }

    private async Task RunComponentOperationAsync(Func<Task> action)
    {
        if (_workspace.IsBusy) return;
        SetBusy(true);
        try { await action(); }
        catch (Exception ex) { SetStatus($"Component operation failed: {ex.Message}", isError: true); }
        finally { SetBusy(false); RenderComponentExplorer(); }
    }

    private Dictionary<string, string> ComponentWorkingContents(ComponentEntry entry)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!entry.IsDraft) return result;
        foreach (var document in _ideWorkspace.ComponentDocuments.Documents.OfType<FileTextDocumentSession>())
        {
            var relative = Path.GetRelativePath(entry.Directory, document.FilePath);
            if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                Path.IsPathRooted(relative)) continue;
            ValidateAuthoringDocumentPath(document.FilePath);
            result[relative.Replace(Path.DirectorySeparatorChar, '/')] = document.Text;
        }
        return result;
    }

    private void SetComponentWorkspaceMode(string mode)
    {
        _componentWorkspaceMode = mode;
        var editor = mode != "Preview";
        var preview = mode != "JSON";
        AuthoringEditorPane.IsVisible = editor;
        TemplatePreviewPane.IsVisible = false;
        ComponentPreviewPane.IsVisible = preview;
        AuthoringEditorPreviewGrid.ColumnDefinitions[0].Width = editor ? GridLength.Star : new GridLength(0);
        AuthoringEditorPreviewGrid.ColumnDefinitions[1].Width = editor && preview ? new GridLength(6) : new GridLength(0);
        AuthoringEditorPreviewGrid.ColumnDefinitions[2].Width = preview ? GridLength.Star : new GridLength(0);
        AuthoringJsonOnlyButton.BackgroundColor = mode == "JSON" ? Color.FromArgb("#D7E5FF") : Colors.White;
        AuthoringSplitViewButton.BackgroundColor = mode == "Split" ? Color.FromArgb("#D7E5FF") : Colors.White;
        AuthoringPreviewOnlyButton.BackgroundColor = mode == "Preview" ? Color.FromArgb("#D7E5FF") : Colors.White;
    }

    private void OnComponentPreviewChanged(object? sender, EventArgs e)
    {
        if (!_navigationReady || _updatingComponentHosts) return;
        var isolated = ComponentPreviewHost.SelectedIndex <= 0;
        ComponentPreviewData.IsEnabled = isolated;
        ComponentCustomParameters.IsVisible = isolated &&
            ComponentPreviewData.SelectedItem?.ToString() == "Custom JSON";
        QueueComponentPreview();
    }

    private void OnComponentPreviewTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_navigationReady) QueueComponentPreview();
    }

    private void OnComponentViewportChanged(object? sender, EventArgs e)
    {
        if (!_navigationReady) return;
        ComponentPreviewWebView.WidthRequest = ComponentPreviewViewport.SelectedItem?.ToString() switch
        {
            "Tablet" => 768,
            "Mobile" => 390,
            _ => ComponentPreviewPane.Width > 0 ? Math.Max(200, ComponentPreviewPane.Width - 20) : -1
        };
    }

    private void QueueComponentPreview()
    {
        _componentRefreshCancellation?.Cancel();
        if (_ideWorkspace.ActiveWorkspace != IdeWorkspace.Component) return;
        var cancellation = new CancellationTokenSource();
        _componentRefreshCancellation = cancellation;
        _ = RefreshComponentAfterDelayAsync(cancellation);
    }

    private async Task RefreshComponentAfterDelayAsync(CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(350, cancellation.Token);
            await RefreshComponentPreviewAsync(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_componentRefreshCancellation, cancellation)) _componentRefreshCancellation = null;
            cancellation.Dispose();
        }
    }

    private async void OnRefreshComponentPreview(object? sender, EventArgs e)
    {
        _componentRefreshCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _componentRefreshCancellation = cancellation;
        try { await RefreshComponentPreviewAsync(cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_componentRefreshCancellation, cancellation)) _componentRefreshCancellation = null;
            cancellation.Dispose();
        }
    }

    private async void OnValidateComponent(object? sender, EventArgs e)
    {
        if (_selectedComponent is null) return;
        await RefreshComponentPreviewAsync(CancellationToken.None, useExample: true, writePreview: false);
    }

    private async void OnPublishComponent(object? sender, EventArgs e)
    {
        if (_selectedComponent is not { IsDraft: true, IsValid: true } selected ||
            _templateLibrary is null || _workspace.IsBusy)
            return;
        if (!await DisplayAlertAsync("Publish disabled component",
                $"Validate and copy {selected.Identity} as a new exact package identity? Existing versions will not be replaced.\n\n" +
                selected.Details + "\nOnly this library's references are known; projects outside the app are not indexed." +
                "\nThe package will remain disabled until you enable it.",
                "Publish disabled package", "Cancel"))
            return;
        await RunComponentOperationAsync(async () =>
        {
            await _packagePublicationService.PublishAsync(_templateLibrarySession, selected.Directory,
                selected.Identity, ComponentWorkingContents(selected));
            await RefreshComponentExplorerAsync();
            await RefreshTemplateExplorerAsync();
            SetStatus($"Published {selected.Identity} disabled. Select its library entry to enable it.");
        });
    }

    private async void OnToggleComponentEnabled(object? sender, EventArgs e)
    {
        if (_selectedComponent is not { IsDraft: false } selected || _templateLibrary is null ||
            _workspace.IsBusy)
            return;
        var enabling = !selected.Enabled;
        var prompt = enabling
            ? $"Run local component rendering validation and enable {selected.Identity}?"
            : $"Disable {selected.Identity}? Packages that depend on this component will prevent the change.";
        IReadOnlyList<TemplatePackageIdentity> impact =
            _componentSnapshot?.Packages.FirstOrDefault(package =>
                SameComponentIdentity(package.Identity, selected.Identity)) is { } packageToAnalyze &&
            _componentSnapshot is { } snapshot
            ? ComponentDependencyAnalysis.Analyze(snapshot, packageToAnalyze).References
            : Array.Empty<TemplatePackageIdentity>();
        prompt += "\n\n" + (impact.Count == 0
            ? "No references are known in this library."
            : "Known library references: " + string.Join(", ", impact)) +
                  "\nProjects outside the app are not indexed." +
                  "\nThis does not certify browser, accessibility, LMS, or hosting behavior.";
        if (!await DisplayAlertAsync(enabling ? "Enable component" : "Disable component", prompt,
                enabling ? "Validate and enable" : "Disable", "Cancel"))
            return;
        await RunComponentOperationAsync(async () =>
        {
            await _packagePublicationService.SetEnabledAsync(_templateLibrarySession, selected.Identity, enabling);
            await RefreshComponentExplorerAsync();
            await RefreshTemplateExplorerAsync();
            _selectedComponent = _componentEntries.FirstOrDefault(entry =>
                !entry.IsDraft && SameComponentIdentity(entry.Identity, selected.Identity));
            RenderComponentExplorer();
            SetStatus($"{(enabling ? "Enabled" : "Disabled")} {selected.Identity}.");
        });
    }

    private async Task RefreshComponentPreviewAsync(CancellationToken cancellation, bool useExample = false,
        bool writePreview = true)
    {
        var selected = _selectedComponent;
        if (selected is null)
        {
            ComponentPreviewStatus.Text = "Select a component to preview.";
            return;
        }
        if (_templateLibrary is null)
        {
            ComponentPreviewStatus.Text = "Configure a Template Library before previewing components.";
            return;
        }
        try
        {
            var snapshot = await _templateLibrary.GetSnapshotAsync(cancellation);
            var contents = ComponentWorkingContents(selected);
            var package = TemplatePackageDraftStore.CreatePreviewPackage(selected.Directory, selected.Identity, contents);
            var parameters = !useExample && ComponentPreviewData.SelectedItem?.ToString() == "Custom JSON"
                ? ComponentCustomParameters.Text ?? ""
                : new UTF8Encoding(false, true).GetString(package.FileContents[package.Files["example"][0]].AsSpan());
            var host = !useExample && ComponentPreviewHost.SelectedIndex > 0
                ? ComponentPreviewHost.SelectedItem?.ToString() : null;
            var template = host is null ? null : snapshot.Packages.FirstOrDefault(item =>
                item.Identity.Kind == "template" && item.Identity.ToString() == host);
            if (host is not null && template is null)
                throw new InvalidDataException($"Template '{host}' is no longer available.");
            var result = await Task.Run(() => template is null
                ? _componentPreviewService.Render(snapshot, selected.Directory, selected.Identity, contents,
                    parameters, cancellation)
                : _componentPreviewService.RenderInTemplate(snapshot, selected.Directory, selected.Identity,
                    contents, template.Identity, cancellation), cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (_ideWorkspace.ActiveWorkspace != IdeWorkspace.Component || !ReferenceEquals(selected, _selectedComponent))
                return;
            if (!result.Success)
            {
                ComponentPreviewStatus.Text = string.Join(Environment.NewLine, result.Diagnostics);
                if (!writePreview)
                    SetComponentValidationStatus(selected, "Validation failed (local renderer)");
                return;
            }
            if (!writePreview)
            {
                ComponentPreviewStatus.Text = "Component example and dependency rendering passed; browser checks not performed.";
                SetComponentValidationStatus(selected, "Local validation passed; browser checks not performed");
                return;
            }
            var root = _previewRoot ?? throw new InvalidOperationException("Preview cache is not initialized.");
            var directory = Path.Combine(root, "component-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                await File.WriteAllTextAsync(Path.Combine(directory, "index.html"), result.Html!, new UTF8Encoding(false), cancellation);
                foreach (var (name, bytes) in result.Assets)
                {
                    if (Path.GetFileName(name) != name) throw new InvalidDataException($"Unsafe resource name: {name}");
                    await File.WriteAllBytesAsync(Path.Combine(directory, name), bytes, cancellation);
                }
                cancellation.ThrowIfCancellationRequested();
                if (_ideWorkspace.ActiveWorkspace != IdeWorkspace.Component || !ReferenceEquals(selected, _selectedComponent))
                {
                    Directory.Delete(directory, recursive: true);
                    return;
                }
            }
            catch
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                throw;
            }
            if (_componentPreviewDirectory is not null)
                _retiredComponentPreviews.Add(_componentPreviewDirectory);
            _componentPreviewDirectory = directory;
            _componentPreviewPath = Path.GetFullPath(Path.Combine(directory, "index.html"));
            ComponentPreviewWebView.Source = new UrlWebViewSource { Url = new Uri(_componentPreviewPath).AbsoluteUri };
            OnComponentViewportChanged(this, EventArgs.Empty);
            ComponentPreviewStatus.Text = $"Preview ready: {selected.Identity}.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ComponentPreviewStatus.Text = $"Component preview failed: {ex.Message}";
            if (!writePreview)
                SetComponentValidationStatus(selected, "Validation failed (local renderer)");
        }
    }

    private void SetComponentValidationStatus(ComponentEntry selected, string status)
    {
        _componentValidationStatuses[selected.Identity.ToString()] = status;
        UpdateComponentEntryDetails(selected, status);
    }

    private void InvalidateSelectedComponentValidation()
    {
        if (_selectedComponent is not { IsDraft: true } selected) return;
        _componentValidationStatuses.Remove(selected.Identity.ToString());
        UpdateComponentEntryDetails(selected, "Validation required");
    }

    private void UpdateComponentEntryDetails(ComponentEntry selected, string validationStatus)
    {
        var updated = selected with
        {
            Details = $"{(selected.Enabled ? "Enabled" : selected.IsDraft ? "Disabled draft" : "Disabled")}\n" +
                      (_componentSnapshot is null
                          ? selected.Details
                          : ComponentDetails(_componentSnapshot,
                              _componentSnapshot.Packages.FirstOrDefault(package =>
                                  SameComponentIdentity(package.Identity, selected.Identity)) ??
                              TemplatePackageDraftStore.CreatePreviewPackage(selected.Directory, selected.Identity,
                                  new Dictionary<string, string>()))) +
                      "\n" + validationStatus
        };
        var index = _componentEntries.FindIndex(entry =>
            entry.IsDraft == selected.IsDraft && SameComponentIdentity(entry.Identity, selected.Identity));
        if (index >= 0) _componentEntries[index] = updated;
        if (ReferenceEquals(_selectedComponent, selected)) _selectedComponent = updated;
        RenderComponentExplorer();
    }

    private void OnComponentPreviewNavigating(object? sender, WebNavigatingEventArgs e)
    {
        if (_componentPreviewPath is null || !Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) || !uri.IsFile ||
            !string.Equals(Path.GetFullPath(uri.LocalPath), _componentPreviewPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            e.Cancel = true;
            ComponentPreviewStatus.Text = "Navigation outside the local component preview is blocked.";
        }
    }

    private void OnComponentPreviewNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (e.Result != WebNavigationResult.Success)
        {
            ComponentPreviewStatus.Text = $"Preview could not be loaded: {e.Result}.";
            return;
        }
        foreach (var directory in _retiredComponentPreviews.ToArray())
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                _retiredComponentPreviews.Remove(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ComponentPreviewStatus.Text = $"Could not clean a previous preview: {ex.Message}";
            }
        }
    }

    private async void OnOpenComponentPreview(object? sender, EventArgs e)
    {
        if (_componentPreviewPath is null) return;
        var error = await _opener.OpenFileAsync(_componentPreviewPath);
        if (error is not null) SetStatus(error, isError: true);
    }
}

namespace ScormFactory.Core;

public sealed class TemplateLibrarySession : IDisposable
{
    public TemplateLibrary? Library { get; private set; }
    public string? Root { get; private set; }

    public Task<TemplateLibrarySnapshot> LoadAsync(
        string root, CancellationToken cancellationToken = default) =>
        LoadCandidateAsync(root, requireUsable: false, cancellationToken);

    public Task<TemplateLibrarySnapshot> LoadValidatedAsync(
        string root, CancellationToken cancellationToken = default) =>
        LoadCandidateAsync(root, requireUsable: true, cancellationToken);

    private async Task<TemplateLibrarySnapshot> LoadCandidateAsync(
        string root, bool requireUsable, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var fullPath = Path.GetFullPath(root);
        TemplateLibrary? candidate = new TemplateLibrary(fullPath);
        try
        {
            var snapshot = await candidate.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            if (requireUsable)
                EnsureUsable(snapshot);
            Replace(candidate, fullPath);
            candidate = null;
            return snapshot;
        }
        finally
        {
            candidate?.Dispose();
        }
    }

    public async Task<TemplateLibrarySnapshot> SwitchAsync(
        string root,
        ApplicationSettings settings,
        Func<Task> saveSettings,
        Func<Task>? authorizeAccess = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(saveSettings);
        var fullPath = Path.GetFullPath(root);
        TemplateLibrary? candidate = new TemplateLibrary(fullPath);
        try
        {
            var snapshot = await candidate.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            EnsureUsable(snapshot);
            if (authorizeAccess is not null)
                await authorizeAccess().ConfigureAwait(false);

            var previousRoot = settings.TemplateLibraryFolder;
            settings.TemplateLibraryFolder = fullPath;
            try
            {
                await saveSettings().ConfigureAwait(false);
            }
            catch
            {
                settings.TemplateLibraryFolder = previousRoot;
                throw;
            }

            Replace(candidate, fullPath);
            candidate = null;
            return snapshot;
        }
        finally
        {
            candidate?.Dispose();
        }
    }

    public async Task<TemplateLibrarySnapshot> ReloadAsync(CancellationToken cancellationToken = default)
    {
        var library = Library;
        if (library is null)
            throw new InvalidOperationException("No Template Library is loaded.");
        var snapshot = await library.ReloadAsync(cancellationToken).ConfigureAwait(false);
        EnsureUsable(snapshot);
        return snapshot;
    }

    public async Task<TemplateLibrarySnapshot> ReloadValidatedAsync(CancellationToken cancellationToken = default)
    {
        var root = Root ?? throw new InvalidOperationException("No Template Library is loaded.");
        TemplateLibrary? candidate = new TemplateLibrary(root);
        try
        {
            var snapshot = await candidate.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
            EnsureUsable(snapshot);
            Replace(candidate, root);
            candidate = null;
            return snapshot;
        }
        finally
        {
            candidate?.Dispose();
        }
    }

    private static void EnsureUsable(TemplateLibrarySnapshot snapshot)
    {
        if (!snapshot.ScanSucceeded)
            throw new InvalidDataException(string.Join(Environment.NewLine, snapshot.Errors));
        if (!snapshot.Packages.Any(package =>
                package.Identity.Kind == "template" && package.Enabled && package.MetadataValid))
            throw new InvalidDataException(
                "The folder does not contain an enabled, structurally valid template package.");
    }

    private void Replace(TemplateLibrary library, string root)
    {
        var previous = Library;
        Library = library;
        Root = root;
        previous?.Dispose();
    }

    public void Dispose()
    {
        Library?.Dispose();
        Library = null;
        Root = null;
    }
}

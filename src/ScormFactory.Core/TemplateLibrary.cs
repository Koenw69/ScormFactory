using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScormFactory.Core;

public sealed record TemplatePackageIdentity(string Kind, string Id, string Version)
{
    public override string ToString() => $"{Kind}/{Id}/{Version}";
}

public sealed record TemplatePackage(
    TemplatePackageIdentity Identity,
    string Directory,
    string Name,
    string Description,
    bool Enabled,
    ImmutableDictionary<string, ImmutableArray<string>> Files,
    ImmutableArray<TemplatePackageIdentity> Dependencies,
    ImmutableArray<string> Errors)
{
    public ImmutableDictionary<string, ImmutableArray<byte>> FileContents { get; init; } =
        ImmutableDictionary<string, ImmutableArray<byte>>.Empty;
    public string Fingerprint { get; init; } = "";
    // Metadata validity is not the full validation required for catalogue publication.
    public bool MetadataValid => Errors.IsEmpty;
}

public sealed record TemplateLibrarySnapshot(
    string Fingerprint,
    ImmutableArray<TemplatePackage> Packages,
    ImmutableArray<string> Errors)
{
    public bool ScanSucceeded => Errors.IsEmpty;
    public ImmutableDictionary<string, TemplatePackageIdentity> Selections { get; init; } =
        ImmutableDictionary<string, TemplatePackageIdentity>.Empty;
}

/// <summary>Discovers external packages independently of the legacy HTML renderer.</summary>
public sealed class TemplateLibrary : IDisposable
{
    private readonly string _root;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly object _stateGate = new();
    private readonly Timer _timer;
    private FileSystemWatcher? _watcher;
    private TemplateLibrarySnapshot? _current;
    private long _generation;
    private bool _disposed;

    public TemplateLibrary(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        _timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
        StartWatcher();
        ScheduleReload();
    }

    public TemplateLibrarySnapshot? CurrentSnapshot
    {
        get { lock (_stateGate) return _current; }
    }

    // Rescan on reads as well as watcher events: a delayed or lost event must not
    // turn changed files into a stale successful catalogue result.
    public Task<TemplateLibrarySnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        ReloadAsync(cancellationToken);

    public async Task<TemplateLibrarySnapshot> ReloadAsync(CancellationToken cancellationToken = default)
    {
        await _reloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                long generation;
                lock (_stateGate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    StartWatcher();
                    generation = _generation;
                }
                var snapshot = await Task.Run(() => TemplateLibraryScanner.Scan(_root, cancellationToken), cancellationToken)
                    .ConfigureAwait(false);
                lock (_stateGate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    if (generation != _generation) continue;
                    _current = snapshot;
                    return snapshot;
                }
            }
            var failure = new TemplateLibrarySnapshot("", [], ["Template library changed during scanning; reload again."]);
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _current = failure;
            }
            return failure;
        }
        finally { _reloadGate.Release(); }
    }

    public async Task<string> GetCatalogueJsonAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (!snapshot.ScanSucceeded)
            throw new InvalidOperationException(string.Join(Environment.NewLine, snapshot.Errors));
        return TemplateValidation.Catalogue(snapshot, TemplateValidation.Evaluate(snapshot));
    }

    public async Task<ImmutableArray<TemplateValidationResult>> GetValidationResultsAsync(
        CancellationToken cancellationToken = default)
    {
        var snapshot = await GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (!snapshot.ScanSucceeded)
            throw new InvalidOperationException(string.Join(Environment.NewLine, snapshot.Errors));
        return TemplateValidation.Evaluate(snapshot);
    }

    private void OnChange(object sender, FileSystemEventArgs e) => ScheduleReload();
    private void OnError(object sender, ErrorEventArgs e)
    {
        lock (_stateGate)
        {
            _watcher?.Dispose();
            _watcher = null;
        }
        ScheduleReload();
    }

    private void StartWatcher()
    {
        if (_watcher is not null || !Directory.Exists(_root)) return;
        _watcher = new FileSystemWatcher(_root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                           NotifyFilters.LastWrite | NotifyFilters.Size
        };
        _watcher.Changed += OnChange;
        _watcher.Created += OnChange;
        _watcher.Deleted += OnChange;
        _watcher.Renamed += OnChange;
        _watcher.Error += OnError;
        _watcher.EnableRaisingEvents = true;
    }

    private void ScheduleReload()
    {
        lock (_stateGate)
        {
            if (!_disposed)
            {
                _generation++;
                _current = null;
                _timer.Change(200, Timeout.Infinite);
            }
        }
    }

    private async void OnTimer(object? state)
    {
        try { await ReloadAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            lock (_stateGate)
            {
                if (!_disposed)
                    _current = new TemplateLibrarySnapshot("", [], [$"Background library reload failed: {ex.Message}"]);
            }
        }
    }

    public void Dispose()
    {
        lock (_stateGate)
        {
            if (_disposed) return;
            _disposed = true;
            _watcher?.Dispose();
            _timer.Dispose();
        }
    }
}

internal static class TemplateLibraryScanner
{
    private static readonly string[] Kinds = ["template", "component", "layout", "theme", "runtime"];
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]+$", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new("^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)$", RegexOptions.Compiled);
    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false };

    public static TemplateLibrarySnapshot Scan(string root, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var packages = new List<Draft>();
        var entries = new List<(string Path, byte[] Hash)>();
        var selections = new List<TemplatePackageIdentity>();
        try
        {
            if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Library folder is unavailable: {root}");
            var nestedRoot = Path.Combine(root, "TemplateLibrary");
            if (Directory.Exists(nestedRoot))
            {
                CheckPath(root, nestedRoot);
                root = nestedRoot;
            }
            selections = ReadConfig(root, entries);
            foreach (var kind in Kinds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var kindPath = Path.Combine(root, kind + "s");
                if (!Directory.Exists(kindPath)) continue;
                CheckPath(root, kindPath);
                foreach (var idPath in Directory.EnumerateDirectories(kindPath).Order(StringComparer.Ordinal))
                {
                    CheckPath(root, idPath);
                    foreach (var directory in Directory.EnumerateDirectories(idPath).Order(StringComparer.Ordinal))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        CheckPath(root, directory);
                        var identity = new TemplatePackageIdentity(kind, Path.GetFileName(idPath), Path.GetFileName(directory));
                        packages.Add(ReadPackage(root, directory, identity, entries));
                    }
                }
            }
            foreach (var group in packages.GroupBy(p => Key(p.Identity), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                var locations = string.Join(", ", group.Select(p => p.Directory).Order(StringComparer.Ordinal));
                foreach (var package in group)
                    package.Errors.Add($"Duplicate package '{package.Identity}': {locations}");
            }

            var initialErrors = packages.ToDictionary(p => p, p => p.Errors.Count > 0);
            foreach (var package in packages) CheckDependencies(package, packages, initialErrors);
            foreach (var selection in selections)
            {
                var match = Find(packages, selection);
                if (match is null || !match.Enabled || match.Errors.Count > 0)
                    errors.Add($"Selected library package '{selection}' is missing, disabled, or invalid.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            errors.Add($"Cannot scan template library: {ex.Message}");
        }

        var result = packages.OrderBy(p => p.Identity.Kind, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Identity.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Identity.Version, StringComparer.Ordinal)
            .ThenBy(p => p.Directory, StringComparer.Ordinal)
            .Select(p => new TemplatePackage(p.Identity, p.Directory, p.Name, p.Description, p.Enabled,
                p.Files.ToImmutableDictionary(pair => pair.Key, pair => pair.Value.ToImmutableArray(), StringComparer.Ordinal),
                p.Dependencies.ToImmutableArray(), p.Errors.ToImmutableArray())
            {
                FileContents = p.Contents.ToImmutableDictionary(pair => pair.Key, pair => pair.Value.ToImmutableArray(), StringComparer.Ordinal),
                Fingerprint = p.Fingerprint
            })
            .ToImmutableArray();
        return new TemplateLibrarySnapshot(Fingerprint(entries), result, errors.ToImmutableArray())
        {
            Selections = selections.ToImmutableDictionary(selection => selection.Kind, StringComparer.Ordinal)
        };
    }

    private static List<TemplatePackageIdentity> ReadConfig(string root, List<(string Path, byte[] Hash)> entries)
    {
        using var document = JsonDocument.Parse(ReadFile(root, root, "library.json", entries), Options);
        var element = document.RootElement;
        Properties(element, ["formatVersion", "layout", "theme", "runtime"], []);
        if (String(element, "formatVersion") != "1.0") throw new InvalidDataException("Unsupported library formatVersion.");
        var result = new List<TemplatePackageIdentity>();
        foreach (var kind in new[] { "layout", "theme", "runtime" })
        {
            var selection = element.GetProperty(kind);
            Properties(selection, ["id", "version"], []);
            var identity = new TemplatePackageIdentity(kind, String(selection, "id"), String(selection, "version"));
            ValidateIdentity(identity);
            result.Add(identity);
        }
        return result;
    }

    private static Draft ReadPackage(string root, string directory, TemplatePackageIdentity identity,
        List<(string Path, byte[] Hash)> entries)
    {
        var draft = new Draft(identity, directory);
        var firstEntry = entries.Count;
        try
        {
            ValidateIdentity(identity);
            using var document = JsonDocument.Parse(ReadFile(root, directory, "metadata.json", entries), Options);
            var element = document.RootElement;
            Properties(element, ["formatVersion", "kind", "id", "version", "name", "description", "enabled", "files", "dependencies"], []);
            if (String(element, "formatVersion") != "1.0") throw new InvalidDataException("Unsupported metadata formatVersion.");
            var declared = new TemplatePackageIdentity(String(element, "kind"), String(element, "id"), String(element, "version"));
            ValidateIdentity(declared);
            if (!Same(identity, declared)) throw new InvalidDataException($"Metadata identity '{declared}' does not match '{identity}'.");
            draft.Name = String(element, "name");
            draft.Description = String(element, "description");
            var enabled = element.GetProperty("enabled");
            if (enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("'enabled' must be a Boolean.");
            draft.Enabled = enabled.GetBoolean();
            ReadDependencies(element.GetProperty("dependencies"), draft);
            ReadFiles(root, directory, identity.Kind, element.GetProperty("files"), entries, draft);
            AddUndeclaredFilesToFingerprint(root, directory, entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            draft.Errors.Add($"Package '{identity}' at '{directory}': {ex.Message}");
        }
        draft.Fingerprint = Fingerprint(entries.Skip(firstEntry).ToList());
        return draft;
    }

    private static void AddUndeclaredFilesToFingerprint(string root, string packageDirectory,
        List<(string Path, byte[] Hash)> entries)
    {
        var known = entries.Select(entry => entry.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var path in EnumerateFiles(packageDirectory))
        {
            CheckPath(root, path);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var packageRelative = Path.GetRelativePath(packageDirectory, path).Replace('\\', '/');
            if (packageRelative.Equals("validation.json", StringComparison.OrdinalIgnoreCase) ||
                !known.Add(relative))
                continue;
            entries.Add((relative, SHA256.HashData(File.ReadAllBytes(path))));
        }

        static IEnumerable<string> EnumerateFiles(string directory)
        {
            foreach (var file in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
                yield return file;
            foreach (var child in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
            {
                CheckPath(directory, child);
                foreach (var file in EnumerateFiles(child))
                    yield return file;
            }
        }
    }

    private static void ReadDependencies(JsonElement element, Draft draft)
    {
        if (element.ValueKind != JsonValueKind.Array) throw new InvalidDataException("'dependencies' must be an array.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in element.EnumerateArray())
        {
            Properties(item, ["kind", "id", "version"], []);
            var dependency = new TemplatePackageIdentity(String(item, "kind"), String(item, "id"), String(item, "version"));
            ValidateIdentity(dependency);
            if (dependency.Kind != "component") throw new InvalidDataException($"Dependency '{dependency}' must be a component.");
            if (!seen.Add(Key(dependency))) throw new InvalidDataException($"Duplicate dependency '{dependency}'.");
            draft.Dependencies.Add(dependency);
        }
    }

    private static void ReadFiles(string root, string directory, string kind, JsonElement files,
        List<(string Path, byte[] Hash)> entries, Draft draft)
    {
        string[] required = kind switch
        {
            "template" => ["html", "schema", "thumbnail", "examples"],
            "component" => ["html", "schema", "example"],
            "layout" => ["html"],
            "theme" => ["css"],
            "runtime" => ["js"],
            _ => throw new InvalidDataException($"Unknown package kind '{kind}'.")
        };
        string[] optional = kind is "template" or "component" or "layout" ? ["css", "js"] : [];
        Properties(files, required, optional);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "metadata.json" };
        foreach (var property in files.EnumerateObject())
        {
            if (property.Name == "examples")
            {
                Properties(property.Value, ["standard", "minimal", "extensive", "invalid"], []);
                foreach (var example in property.Value.EnumerateObject())
                    draft.Files["examples." + example.Name] = [AddFile(root, directory, example.Value, paths, entries, true, draft)];
            }
            else if (property.Name is "css" or "js")
            {
                if (property.Value.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException($"'{property.Name}' must be an array.");
                if ((kind == "theme" || kind == "runtime") && property.Value.GetArrayLength() == 0)
                    throw new InvalidDataException($"'{property.Name}' must not be empty.");
                var resources = new List<string>();
                foreach (var item in property.Value.EnumerateArray())
                    resources.Add(AddFile(root, directory, item, paths, entries, false, draft));
                draft.Files[property.Name] = resources;
            }
            else draft.Files[property.Name] =
                [AddFile(root, directory, property.Value, paths, entries, property.Name is "schema" or "example", draft)];
        }
    }

    private static string AddFile(string root, string directory, JsonElement element, HashSet<string> paths,
        List<(string Path, byte[] Hash)> entries, bool json, Draft draft)
    {
        if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
            throw new InvalidDataException("File paths must be nonblank strings.");
        var path = element.GetString()!;
        if (!paths.Add(path)) throw new InvalidDataException($"Duplicate or case-colliding file path '{path}'.");
        var bytes = ReadFile(root, directory, path, entries);
        if (json) using (JsonDocument.Parse(bytes, Options)) { }
        draft.Contents[path] = bytes;
        return path;
    }

    private static byte[] ReadFile(string root, string directory, string relative,
        List<(string Path, byte[] Hash)> entries)
    {
        if (Path.IsPathRooted(relative) || relative.Contains('\\') || relative.Contains(':') ||
            relative.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || relative.Split('/').Any(s => s is "" or "." or ".."))
            throw new InvalidDataException($"Unsafe package file path '{relative}'.");
        var path = Path.Combine(directory, relative);
        CheckPath(directory, path);
        var bytes = File.ReadAllBytes(path);
        entries.Add((Path.GetRelativePath(root, path).Replace('\\', '/'), SHA256.HashData(bytes)));
        return bytes;
    }

    private static void CheckPath(string parent, string path)
    {
        if (!PathSafety.IsSameOrInside(path, parent)) throw new InvalidDataException($"Path escapes root: '{path}'.");
        var current = parent;
        foreach (var segment in Path.GetRelativePath(parent, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Symbolic links are not allowed in library paths: '{current}'.");
        }
    }

    private static void CheckDependencies(Draft start, List<Draft> packages, Dictionary<Draft, bool> invalid)
    {
        var stack = new List<Draft>();
        var visited = new HashSet<Draft>();
        void Visit(Draft current)
        {
            if (stack.Contains(current))
            {
                start.Errors.Add($"Circular dependency: {string.Join(" -> ", stack.Select(p => p.Identity).Append(current.Identity))}.");
                return;
            }
            if (!visited.Add(current)) return;
            stack.Add(current);
            foreach (var identity in current.Dependencies)
            {
                var match = Find(packages, identity);
                if (match is null || !match.Enabled || invalid[match])
                    start.Errors.Add($"Missing, disabled, or invalid dependency: {string.Join(" -> ", stack.Select(p => p.Identity).Append(identity))}.");
                else Visit(match);
            }
            stack.RemoveAt(stack.Count - 1);
        }
        Visit(start);
    }

    private static Draft? Find(List<Draft> packages, TemplatePackageIdentity identity)
    {
        var matches = packages.Where(p => Same(p.Identity, identity)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static void ValidateIdentity(TemplatePackageIdentity identity)
    {
        if (!Kinds.Contains(identity.Kind, StringComparer.Ordinal) || !IdPattern.IsMatch(identity.Id) || !VersionPattern.IsMatch(identity.Version))
            throw new InvalidDataException($"Invalid package identity '{identity}': expected supported kind, ASCII ID, and stable major.minor.patch version.");
    }

    private static bool Same(TemplatePackageIdentity a, TemplatePackageIdentity b) =>
        string.Equals(Key(a), Key(b), StringComparison.OrdinalIgnoreCase);
    private static string Key(TemplatePackageIdentity identity) => $"{identity.Kind}/{identity.Id}/{identity.Version}";

    private static void Properties(JsonElement element, string[] required, string[] optional)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected a JSON object.");
        var allowed = required.Concat(optional).ToHashSet(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!allowed.Contains(property.Name)) throw new InvalidDataException($"Unexpected property '{property.Name}'.");
        foreach (var property in required)
            if (!element.TryGetProperty(property, out _)) throw new InvalidDataException($"Missing required property '{property}'.");
    }

    private static string String(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidDataException($"'{property}' must be a nonblank string.");
        return value.GetString()!;
    }

    private static string Fingerprint(List<(string Path, byte[] Hash)> entries)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in entries.OrderBy(e => e.Path, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(entry.Path));
            hash.AppendData([0]);
            hash.AppendData(entry.Hash);
        }
        return "sha256:" + Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private sealed class Draft(TemplatePackageIdentity identity, string directory)
    {
        public TemplatePackageIdentity Identity { get; } = identity;
        public string Directory { get; } = directory;
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Fingerprint { get; set; } = "";
        public bool Enabled { get; set; }
        public Dictionary<string, List<string>> Files { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, byte[]> Contents { get; } = new(StringComparer.Ordinal);
        public List<TemplatePackageIdentity> Dependencies { get; } = [];
        public List<string> Errors { get; } = [];
    }
}

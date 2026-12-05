using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ScormFactory.Core;

public sealed record TemplatePackageDraft(
    TemplatePackageIdentity Identity,
    string Directory,
    string Name,
    string Description,
    ImmutableArray<string> Errors)
{
    public bool IsValid => Errors.IsEmpty;
}

public sealed class TemplatePackageDraftStore
{
    private const int MaxArchiveEntries = 256;
    private const int MaxEntryBytes = 20 * 1024 * 1024;
    private const long MaxPackageBytes = 100 * 1024 * 1024;
    private const long MaxArchiveBytes = 120 * 1024 * 1024;
    private const int MaxPathLength = 512;
    private const string PackageRoot = "package";
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]+$", RegexOptions.Compiled);
    private static readonly Regex VersionPattern =
        new("^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)$", RegexOptions.Compiled);
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowDuplicateProperties = false };

    private readonly string _draftRoot;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public TemplatePackageDraftStore(string draftRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draftRoot);
        _draftRoot = Path.GetFullPath(draftRoot);
    }

    public ImmutableArray<TemplatePackageDraft> GetDrafts()
    {
        var root = Path.Combine(_draftRoot, "templates");
        if (!Directory.Exists(root)) return [];
        EnsureNoReparsePoint(root);

        var drafts = ImmutableArray.CreateBuilder<TemplatePackageDraft>();
        foreach (var idDirectory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            EnsureNoReparsePoint(idDirectory);
            foreach (var packageDirectory in Directory.EnumerateDirectories(idDirectory).Order(StringComparer.Ordinal))
            {
                EnsureNoReparsePoint(packageDirectory);
                var metadataPath = Path.Combine(packageDirectory, "metadata.json");
                try
                {
                    var metadata = ReadPackageMetadata(packageDirectory);
                    if (!string.Equals(metadata.Identity.Id, Path.GetFileName(idDirectory),
                            StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(metadata.Identity.Version, Path.GetFileName(packageDirectory),
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Draft metadata identity does not match its folder path.");
                    drafts.Add(new TemplatePackageDraft(metadata.Identity, packageDirectory,
                        metadata.Name, metadata.Description, []));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                           InvalidDataException or ArgumentException or NotSupportedException)
                {
                    var identity = new TemplatePackageIdentity("template", Path.GetFileName(idDirectory),
                        Path.GetFileName(packageDirectory));
                    drafts.Add(new TemplatePackageDraft(identity, packageDirectory,
                        Path.GetFileName(idDirectory), "", [$"Draft package is invalid: {ex.Message}"]));
                }
            }
        }
        return drafts.ToImmutable();
    }

    public async Task<TemplatePackageDraft> CreateAsync(
        string id,
        string name,
        string description,
        IEnumerable<TemplatePackageIdentity>? existingIdentities = null,
        CancellationToken cancellationToken = default)
    {
        ValidateIdentity("template", id, "1.0.0");
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        var metadata = CreateStarterMetadata(id, name.Trim(), description.Trim());
        return await WriteDraftAsync(metadata, existingIdentities, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TemplatePackageDraft> DuplicateAsync(
        string sourceDirectory,
        TemplatePackageIdentity sourceIdentity,
        string newId,
        string newVersion,
        IEnumerable<TemplatePackageIdentity>? existingIdentities = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ValidateIdentity(sourceIdentity.Kind, newId, newVersion);
        if (!string.Equals(sourceIdentity.Kind, "template", StringComparison.Ordinal))
            throw new InvalidDataException("Only template packages can be duplicated in the Template Designer.");

        return await CopyDraftAsync(sourceDirectory, sourceIdentity,
            new TemplatePackageIdentity("template", newId, newVersion), existingIdentities, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<TemplatePackageDraft> CreateVersionAsync(
        string sourceDirectory,
        TemplatePackageIdentity sourceIdentity,
        string newVersion,
        IEnumerable<TemplatePackageIdentity>? existingIdentities = null,
        CancellationToken cancellationToken = default) =>
        await DuplicateAsync(sourceDirectory, sourceIdentity, sourceIdentity.Id, newVersion,
            existingIdentities, cancellationToken).ConfigureAwait(false);

    public async Task<TemplatePackageDraft> ImportAsync(
        string archivePath,
        IEnumerable<TemplatePackageIdentity>? existingIdentities = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? staging = null;
        try
        {
            staging = CreateStagingDirectory();
            var packageDirectory = Path.Combine(staging, PackageRoot);
            Directory.CreateDirectory(packageDirectory);
            await ExtractArchiveAsync(archivePath, packageDirectory, cancellationToken).ConfigureAwait(false);
            var metadata = ReadPackageMetadata(packageDirectory);
            if (!string.Equals(metadata.Identity.Kind, "template", StringComparison.Ordinal))
                throw new InvalidDataException("The selected archive does not contain a template package.");

            var validationEvidence = Path.Combine(packageDirectory, "validation.json");
            if (File.Exists(validationEvidence))
            {
                EnsureNoReparsePoint(validationEvidence);
                File.Delete(validationEvidence);
            }
            WriteMetadata(packageDirectory, metadata with { Enabled = false });
            return CommitDraft(staging, packageDirectory, metadata with { Enabled = false }, existingIdentities);
        }
        catch
        {
            if (staging is not null) DeleteStagingDirectory(staging);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ExportAsync(
        string packageDirectory,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("The destination stream must be writable.", nameof(destination));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var packageRoot = Path.GetFullPath(packageDirectory);
            _ = ReadPackageMetadata(packageRoot);
            using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
            long totalBytes = 0;
            var entryCount = 0;
            foreach (var file in EnumeratePackageFiles(packageRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(packageRoot, file).Replace('\\', '/');
                if (relative.Equals("validation.json", StringComparison.OrdinalIgnoreCase)) continue;
                var fileInfo = new FileInfo(file);
                if (fileInfo.Length > MaxEntryBytes || (totalBytes += fileInfo.Length) > MaxPackageBytes)
                    throw new InvalidDataException("The package exceeds the export size limit.");
                if (++entryCount > MaxArchiveEntries)
                    throw new InvalidDataException("The package contains too many files to export.");
                var entry = archive.CreateEntry($"{PackageRoot}/{relative}", CompressionLevel.Optimal);
                await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                    81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var output = entry.Open();
                await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TemplatePackageDraft> CopyDraftAsync(
        string sourceDirectory,
        TemplatePackageIdentity expectedIdentity,
        TemplatePackageIdentity targetIdentity,
        IEnumerable<TemplatePackageIdentity>? existingIdentities,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? staging = null;
        try
        {
            staging = CreateStagingDirectory();
            var source = Path.GetFullPath(sourceDirectory);
            var metadata = ReadPackageMetadata(source);
            if (!SameIdentity(expectedIdentity, metadata.Identity))
                throw new InvalidDataException("The source package identity changed before it could be copied.");
            var packageDirectory = Path.Combine(staging, PackageRoot);
            Directory.CreateDirectory(packageDirectory);
            await CopyPackageFilesAsync(source, packageDirectory, cancellationToken).ConfigureAwait(false);
            var copied = ReadPackageMetadata(packageDirectory) with
            {
                Identity = targetIdentity,
                Enabled = false
            };
            WriteMetadata(packageDirectory, copied);
            return CommitDraft(staging, packageDirectory, copied, existingIdentities);
        }
        catch
        {
            if (staging is not null) DeleteStagingDirectory(staging);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TemplatePackageDraft> WriteDraftAsync(
        PackageMetadata metadata,
        IEnumerable<TemplatePackageIdentity>? existingIdentities,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? staging = null;
        try
        {
            staging = CreateStagingDirectory();
            var packageDirectory = Path.Combine(staging, PackageRoot);
            Directory.CreateDirectory(packageDirectory);
            await WriteStarterFilesAsync(packageDirectory, cancellationToken).ConfigureAwait(false);
            WriteMetadata(packageDirectory, metadata with { Enabled = false });
            return CommitDraft(staging, packageDirectory, metadata with { Enabled = false }, existingIdentities);
        }
        catch
        {
            if (staging is not null) DeleteStagingDirectory(staging);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private TemplatePackageDraft CommitDraft(
        string staging,
        string packageDirectory,
        PackageMetadata metadata,
        IEnumerable<TemplatePackageIdentity>? existingIdentities)
    {
        var identity = metadata.Identity;
        var collisions = existingIdentities ?? [];
        if (collisions.Any(existing => SameIdentity(existing, identity)) ||
            GetDrafts().Any(draft => SameIdentity(draft.Identity, identity)))
            throw new IOException($"Template package '{identity}' already exists.");

        var templatesRoot = Path.Combine(_draftRoot, "templates");
        Directory.CreateDirectory(templatesRoot);
        EnsureNoReparsePoint(templatesRoot);
        var idDirectory = Path.Combine(templatesRoot, identity.Id);
        Directory.CreateDirectory(idDirectory);
        EnsureNoReparsePoint(idDirectory);
        var target = Path.Combine(idDirectory, identity.Version);
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException($"Template draft destination already exists: {target}");

        Directory.Move(packageDirectory, target);
        DeleteStagingDirectory(staging);
        return new TemplatePackageDraft(identity, target, metadata.Name, metadata.Description, []);
    }

    private string CreateStagingDirectory()
    {
        Directory.CreateDirectory(_draftRoot);
        EnsureNoReparsePoint(_draftRoot);
        var staging = Path.Combine(_draftRoot, ".package-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        return staging;
    }

    private static void DeleteStagingDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    private static PackageMetadata ReadPackageMetadata(string packageDirectory)
    {
        var root = Path.GetFullPath(packageDirectory);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Package folder does not exist: {root}");
        EnsureNoReparsePoint(root);
        EnsureTreeHasNoLinks(root);
        var path = Path.Combine(root, "metadata.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path), JsonOptions);
        var element = document.RootElement;
        EnsureProperties(element,
            ["formatVersion", "kind", "id", "version", "name", "description", "enabled", "files", "dependencies"]);
        if (GetString(element, "formatVersion") != "1.0")
            throw new InvalidDataException("Unsupported template metadata formatVersion.");

        var identity = new TemplatePackageIdentity(GetString(element, "kind"), GetString(element, "id"),
            GetString(element, "version"));
        ValidateIdentity(identity.Kind, identity.Id, identity.Version);
        if (identity.Kind != "template")
            throw new InvalidDataException("Only template packages are supported by this operation.");
        var name = GetString(element, "name");
        var description = GetString(element, "description");
        var enabledElement = element.GetProperty("enabled");
        if (enabledElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("'enabled' must be a Boolean.");
        ValidateFiles(root, element.GetProperty("files"));
        ValidateDependencies(element.GetProperty("dependencies"));
        return new PackageMetadata(identity, name, description, enabledElement.GetBoolean(),
            JsonNode.Parse(File.ReadAllBytes(path))!.AsObject());
    }

    private static void ValidateFiles(string root, JsonElement files)
    {
        EnsureProperties(files, ["html", "schema", "thumbnail", "examples"], ["css", "js"]);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "metadata.json" };
        AddFile(files.GetProperty("html"), root, paths, parseJson: false);
        AddFile(files.GetProperty("schema"), root, paths, parseJson: true);
        AddFile(files.GetProperty("thumbnail"), root, paths, parseJson: false);

        var examples = files.GetProperty("examples");
        EnsureProperties(examples, ["standard", "minimal", "extensive", "invalid"]);
        foreach (var example in examples.EnumerateObject())
            AddFile(example.Value, root, paths, parseJson: true);
        foreach (var resourceType in new[] { "css", "js" })
        {
            if (!files.TryGetProperty(resourceType, out var resources)) continue;
            if (resources.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"'{resourceType}' must be an array.");
            foreach (var resource in resources.EnumerateArray())
                AddFile(resource, root, paths, parseJson: false);
        }
    }

    private static void AddFile(JsonElement element, string root, HashSet<string> paths, bool parseJson)
    {
        if (element.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(element.GetString()))
            throw new InvalidDataException("Package file paths must be nonblank strings.");
        var relative = element.GetString()!;
        ValidateRelativePath(relative);
        if (!paths.Add(relative)) throw new InvalidDataException($"Duplicate package file path '{relative}'.");
        var file = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!PathSafety.IsSameOrInside(file, root) || !File.Exists(file))
            throw new InvalidDataException($"Declared package file is missing or unsafe: '{relative}'.");
        EnsureNoReparsePoint(file);
        if (parseJson) using (JsonDocument.Parse(File.ReadAllBytes(file), JsonOptions)) { }
    }

    private static void ValidateDependencies(JsonElement dependencies)
    {
        if (dependencies.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("'dependencies' must be an array.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dependency in dependencies.EnumerateArray())
        {
            EnsureProperties(dependency, ["kind", "id", "version"]);
            var identity = new TemplatePackageIdentity(GetString(dependency, "kind"), GetString(dependency, "id"),
                GetString(dependency, "version"));
            ValidateIdentity(identity.Kind, identity.Id, identity.Version);
            if (identity.Kind != "component")
                throw new InvalidDataException($"Dependency '{identity}' must be a component.");
            if (!seen.Add(identity.ToString()))
                throw new InvalidDataException($"Duplicate dependency '{identity}'.");
        }
    }

    private static void ValidateRelativePath(string path)
    {
        if (path.Length > MaxPathLength || Path.IsPathRooted(path) || path.Contains('\\') ||
            path.Contains(':') || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
            path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException($"Unsafe package file path '{path}'.");
    }

    private static void EnsureProperties(JsonElement element, string[] required, string[]? optional = null)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Expected a JSON object.");
        var allowed = required.Concat(optional ?? []).ToHashSet(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!allowed.Contains(property.Name))
                throw new InvalidDataException($"Unexpected property '{property.Name}'.");
        foreach (var property in required)
            if (!element.TryGetProperty(property, out _))
                throw new InvalidDataException($"Missing required property '{property}'.");
    }

    private static string GetString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidDataException($"'{property}' must be a nonblank string.");
        return value.GetString()!;
    }

    private static void ValidateIdentity(string kind, string id, string version)
    {
        if (kind != "template" || !IdPattern.IsMatch(id) || !VersionPattern.IsMatch(version))
            throw new InvalidDataException(
                $"Invalid template identity '{kind}/{id}/{version}': expected template kind, ASCII ID, and stable major.minor.patch version.");
    }

    private static bool SameIdentity(TemplatePackageIdentity left, TemplatePackageIdentity right) =>
        string.Equals(left.ToString(), right.ToString(), StringComparison.OrdinalIgnoreCase);

    private static void EnsureTreeHasNoLinks(string root)
    {
        EnsureNoReparsePoint(root);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            EnsureNoReparsePoint(entry);
            if ((File.GetAttributes(entry) & FileAttributes.Directory) != 0)
                EnsureTreeHasNoLinks(entry);
        }
    }

    private static void EnsureNoReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Symbolic links and reparse points are not allowed: '{path}'.");
    }

    private static IEnumerable<string> EnumeratePackageFiles(string root)
    {
        EnsureTreeHasNoLinks(root);
        long totalBytes = 0;
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var info = new FileInfo(file);
            if (info.Length > MaxEntryBytes || (totalBytes += info.Length) > MaxPackageBytes)
                throw new InvalidDataException("The package exceeds the file or total size limit.");
            if (++count > MaxArchiveEntries)
                throw new InvalidDataException("The package contains too many files.");
            yield return file;
        }
    }

    private static async Task CopyPackageFilesAsync(
        string source,
        string destination,
        CancellationToken cancellationToken)
    {
        var sourceRoot = Path.GetFullPath(source);
        EnsureTreeHasNoLinks(sourceRoot);
        foreach (var file in EnumeratePackageFiles(sourceRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(sourceRoot, file);
            if (relative.Equals("validation.json", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.GetFullPath(Path.Combine(destination, relative));
            if (!PathSafety.IsSameOrInside(target, destination))
                throw new InvalidDataException($"Package file escapes its destination: '{relative}'.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ExtractArchiveAsync(
        string archivePath,
        string packageDirectory,
        CancellationToken cancellationToken)
    {
        var archiveInfo = new FileInfo(archivePath);
        if (!archiveInfo.Exists) throw new FileNotFoundException("Template package archive not found.", archivePath);
        EnsureNoReparsePoint(archivePath);
        if (archiveInfo.Length > MaxArchiveBytes)
            throw new InvalidDataException("Archive exceeds the compressed file size limit.");
        await using var file = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
        if (archive.Entries.Count is 0 or > MaxArchiveEntries)
            throw new InvalidDataException($"Archive must contain between 1 and {MaxArchiveEntries} entries.");

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.FullName;
            var isDirectory = name.EndsWith("/", StringComparison.Ordinal);
            var relative = isDirectory ? name[..^1] : name;
            if (isDirectory && relative.Equals(PackageRoot, StringComparison.Ordinal))
                continue;
            ValidateArchiveEntryName(relative);
            if (!relative.StartsWith(PackageRoot + "/", StringComparison.Ordinal) ||
                !paths.Add(relative))
                throw new InvalidDataException($"Archive entry is outside the single-package wrapper or duplicated: '{name}'.");
            if (IsLinkEntry(entry))
                throw new InvalidDataException($"Archive contains a symbolic link or reparse point: '{name}'.");
            var packageRelative = relative[(PackageRoot.Length + 1)..];
            ValidateRelativePath(packageRelative);
            var target = Path.GetFullPath(Path.Combine(packageDirectory,
                packageRelative.Replace('/', Path.DirectorySeparatorChar)));
            if (!PathSafety.IsSameOrInside(target, packageDirectory))
                throw new InvalidDataException($"Archive entry escapes the package folder: '{name}'.");

            if (isDirectory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            if (entry.Length > MaxEntryBytes || (totalBytes += entry.Length) > MaxPackageBytes)
                throw new InvalidDataException("Archive exceeds the per-file or total uncompressed size limit.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[81920];
            long written = 0;
            while (true)
            {
                var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                written += read;
                if (written > MaxEntryBytes || written > entry.Length)
                    throw new InvalidDataException($"Archive entry exceeds its declared or allowed size: '{name}'.");
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
            if (written != entry.Length)
                throw new InvalidDataException($"Archive entry length does not match its header: '{name}'.");
        }
        if (!File.Exists(Path.Combine(packageDirectory, "metadata.json")))
            throw new InvalidDataException("The archive does not contain package/metadata.json.");
    }

    private static void ValidateArchiveEntryName(string path)
    {
        if (path.Length > MaxPathLength || Path.IsPathRooted(path) || path.Contains('\\') ||
            path.Contains(':') || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
            path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException($"Unsafe archive entry path '{path}'.");
    }

    private static bool IsLinkEntry(ZipArchiveEntry entry)
    {
        var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
        return unixType == 0xA000 ||
               (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0;
    }

    private static PackageMetadata CreateStarterMetadata(string id, string name, string description)
    {
        var files = new JsonObject
        {
            ["html"] = "page.sbn",
            ["schema"] = "schema.json",
            ["thumbnail"] = "thumbnail.svg",
            ["examples"] = new JsonObject
            {
                ["standard"] = "examples/standard.json",
                ["minimal"] = "examples/minimal.json",
                ["extensive"] = "examples/extensive.json",
                ["invalid"] = "examples/invalid.json"
            }
        };
        var document = new JsonObject
        {
            ["formatVersion"] = "1.0",
            ["kind"] = "template",
            ["id"] = id,
            ["version"] = "1.0.0",
            ["name"] = name,
            ["description"] = description,
            ["enabled"] = false,
            ["files"] = files,
            ["dependencies"] = new JsonArray()
        };
        return new PackageMetadata(new TemplatePackageIdentity("template", id, "1.0.0"),
            name, description, false, document);
    }

    private static async Task WriteStarterFilesAsync(
        string packageDirectory,
        CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["page.sbn"] = "<article><h1>{{ content.title }}</h1></article>",
            ["schema.json"] = """
                {
                  "$schema": "https://json-schema.org/draft/2020-12/schema",
                  "type": "object",
                  "required": ["title"],
                  "properties": {
                    "title": { "type": "string", "minLength": 1 }
                  }
                }
                """,
            ["thumbnail.svg"] = """
                <svg xmlns="http://www.w3.org/2000/svg" width="160" height="90" viewBox="0 0 160 90">
                  <rect width="160" height="90" fill="#eef2f8"/>
                  <text x="12" y="48" font-family="sans-serif" font-size="12" fill="#344054">Template draft</text>
                </svg>
                """,
            ["examples/standard.json"] = """{"title":"Example title"}""",
            ["examples/minimal.json"] = """{"title":"Title"}""",
            ["examples/extensive.json"] = """{"title":"A detailed example title"}""",
            ["examples/invalid.json"] = """{}"""
        };
        foreach (var (relative, text) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Path.Combine(packageDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllTextAsync(target, text, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void WriteMetadata(string packageDirectory, PackageMetadata metadata)
    {
        var document = metadata.Document.DeepClone().AsObject();
        document["kind"] = metadata.Identity.Kind;
        document["id"] = metadata.Identity.Id;
        document["version"] = metadata.Identity.Version;
        document["enabled"] = metadata.Enabled;
        document["name"] = metadata.Name;
        document["description"] = metadata.Description;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllBytes(Path.Combine(packageDirectory, "metadata.json"), bytes);
    }

    private sealed record PackageMetadata(
        TemplatePackageIdentity Identity,
        string Name,
        string Description,
        bool Enabled,
        JsonObject Document);
}

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScormFactory.Core;

public sealed class PackagePublicationService
{
    private readonly ComponentAuthoringPreviewService _componentPreview = new();
    private readonly TemplateAuthoringPreviewService _templatePreview = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<TemplatePackageIdentity> PublishAsync(
        TemplateLibrarySession session,
        string packageDirectory,
        TemplatePackageIdentity identity,
        IReadOnlyDictionary<string, string>? workingContents = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await PublishUnderGateAsync(session, packageDirectory, identity, workingContents, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TemplatePackageIdentity> PublishUnderGateAsync(
        TemplateLibrarySession session,
        string packageDirectory,
        TemplatePackageIdentity identity,
        IReadOnlyDictionary<string, string>? workingContents,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(identity);
        if (identity.Kind is not ("template" or "component"))
            throw new InvalidDataException("Only template and component packages can be published.");
        var library = session.Library ?? throw new InvalidOperationException("No Template Library is loaded.");
        var current = await library.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (!current.ScanSucceeded) throw new InvalidDataException(string.Join(Environment.NewLine, current.Errors));
        if (current.Packages.Any(item => Same(item.Identity, identity)))
            throw new IOException($"Package '{identity}' already exists in the active library; publish a new version instead.");

        var contents = workingContents ?? new Dictionary<string, string>();
        var authoredPackage = TemplatePackageDraftStore.CreatePreviewPackage(packageDirectory, identity, contents);
        var metadataBytes = contents.TryGetValue("metadata.json", out var metadataText)
            ? new UTF8Encoding(false, true).GetBytes(metadataText)
            : File.ReadAllBytes(Path.Combine(authoredPackage.Directory, "metadata.json"));

        var root = ResolveLibraryRoot(session.Root ??
            throw new InvalidOperationException("The active Template Library location is unavailable."));
        var targetParent = Path.Combine(root, identity.Kind + "s", identity.Id);
        Directory.CreateDirectory(targetParent);
        EnsureNoLinks(targetParent);
        var target = Path.Combine(targetParent, identity.Version);
        if (Directory.Exists(target) || File.Exists(target))
            throw new IOException($"Package destination already exists: {target}");
        var staging = Path.Combine(root, ".scormfactory-publish-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        string? stagedFingerprint = null;
        try
        {
            CopyPackage(authoredPackage, metadataBytes, staging, cancellationToken);
            var package = TemplatePackageDraftStore.CreatePreviewPackage(staging, identity,
                new Dictionary<string, string>());
            ValidateCandidate(current with
            {
                Packages = current.Packages.Append(package).ToImmutableArray()
            }, package, cancellationToken);
            SetEnabled(Path.Combine(staging, "metadata.json"), false);
            stagedFingerprint = GetDirectoryFingerprint(staging);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, target);
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            throw;
        }

        try
        {
            var reloaded = await session.ReloadValidatedAsync(cancellationToken).ConfigureAwait(false);
            EnsurePackageState(reloaded, identity, enabled: false);
            return identity;
        }
        catch (Exception publicationError)
        {
            try
            {
                if (Directory.Exists(target))
                {
                    EnsureNoLinks(target);
                    if (!string.Equals(GetDirectoryFingerprint(target), stagedFingerprint, StringComparison.Ordinal))
                        throw new IOException($"Published package '{identity}' changed during rollback; it was left in place.");
                    Directory.Delete(target, recursive: true);
                }
                await session.ReloadValidatedAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception rollbackError)
            {
                throw new AggregateException(
                    $"Publishing '{identity}' failed and automatic rollback was incomplete.", publicationError, rollbackError);
            }
            throw new InvalidOperationException($"Publishing '{identity}' failed; the package was rolled back.",
                publicationError);
        }
    }

    public async Task SetEnabledAsync(
        TemplateLibrarySession session,
        TemplatePackageIdentity identity,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SetEnabledUnderGateAsync(session, identity, enabled, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SetEnabledUnderGateAsync(
        TemplateLibrarySession session,
        TemplatePackageIdentity identity,
        bool enabled,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(identity);
        if (identity.Kind is not ("template" or "component"))
            throw new InvalidDataException("Only template and component packages can be enabled or disabled.");
        var library = session.Library ?? throw new InvalidOperationException("No Template Library is loaded.");
        var snapshot = await library.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (!snapshot.ScanSucceeded) throw new InvalidDataException(string.Join(Environment.NewLine, snapshot.Errors));
        var matches = snapshot.Packages.Where(item => Same(item.Identity, identity)).ToArray();
        if (matches.Length != 1 || !matches[0].MetadataValid)
            throw new InvalidDataException($"Package '{identity}' is missing, ambiguous, or invalid.");
        var package = matches[0];
        if (package.Enabled == enabled) return;
        if (!enabled && identity.Kind == "component")
        {
            var dependents = snapshot.Packages.Where(item => item.Enabled && !Same(item.Identity, identity) &&
                DependsOn(snapshot, item, identity, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
                .Select(item => item.Identity.ToString()).ToArray();
            if (dependents.Length != 0)
                throw new InvalidOperationException(
                    $"Cannot disable '{identity}'; enabled packages depend on it: {string.Join(", ", dependents)}.");
        }

        var candidatePackage = package with { Enabled = enabled };
        var candidate = snapshot with
        {
            Packages = snapshot.Packages.Select(item => Same(item.Identity, identity) ? candidatePackage : item)
                .ToImmutableArray()
        };
        if (enabled) ValidateCandidate(candidate, candidatePackage, cancellationToken);

        var metadataPath = Path.Combine(package.Directory, "metadata.json");
        EnsureNoLinks(package.Directory);
        var original = await File.ReadAllBytesAsync(metadataPath, cancellationToken).ConfigureAwait(false);
        var updated = GetEnabledMetadataBytes(original, enabled);
        WriteAtomically(metadataPath, updated);
        try
        {
            var reloaded = await session.ReloadValidatedAsync(cancellationToken).ConfigureAwait(false);
            EnsurePackageState(reloaded, identity, enabled);
        }
        catch (Exception reloadError)
        {
            try
            {
                var currentMetadata = await File.ReadAllBytesAsync(metadataPath, CancellationToken.None)
                    .ConfigureAwait(false);
                if (!currentMetadata.AsSpan().SequenceEqual(updated))
                    throw new IOException($"Metadata for '{identity}' changed during rollback; it was left in place.");
                WriteAtomically(metadataPath, original);
                var restored = await session.ReloadValidatedAsync(CancellationToken.None).ConfigureAwait(false);
                EnsurePackageState(restored, identity, package.Enabled);
            }
            catch (Exception rollbackError)
            {
                throw new AggregateException(
                    $"Changing enablement for '{identity}' failed and rollback was incomplete.", reloadError, rollbackError);
            }
            throw new InvalidOperationException(
                $"Changing enablement for '{identity}' failed; the operational library was restored.", reloadError);
        }
    }

    private void ValidateCandidate(
        TemplateLibrarySnapshot snapshot,
        TemplatePackage package,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (package.Identity.Kind == "template")
        {
            var diagnostics = _templatePreview.ValidateFixtures(snapshot, package.Directory, package.Identity,
                new Dictionary<string, string>());
            if (!diagnostics.IsEmpty)
                throw new CourseValidationException(diagnostics);
            return;
        }

        var examplePath = package.Files["example"][0];
        var example = new UTF8Encoding(false, true).GetString(package.FileContents[examplePath].AsSpan());
        var result = _componentPreview.Render(snapshot, package.Directory, package.Identity,
            new Dictionary<string, string>(), example, cancellationToken);
        if (!result.Success) throw new CourseValidationException(result.Diagnostics);
    }

    private static bool DependsOn(TemplateLibrarySnapshot snapshot, TemplatePackage package,
        TemplatePackageIdentity sought, HashSet<string> visited)
    {
        foreach (var dependency in package.Dependencies)
        {
            if (Same(dependency, sought)) return true;
            if (!visited.Add(dependency.ToString())) continue;
            var child = snapshot.Packages.FirstOrDefault(item => Same(item.Identity, dependency));
            if (child is not null && DependsOn(snapshot, child, sought, visited)) return true;
        }
        return false;
    }

    private static void EnsurePackageState(
        TemplateLibrarySnapshot snapshot,
        TemplatePackageIdentity identity,
        bool enabled)
    {
        var matches = snapshot.Packages.Where(package => Same(package.Identity, identity)).ToArray();
        if (matches.Length != 1 || !matches[0].MetadataValid || matches[0].Enabled != enabled)
            throw new InvalidDataException(
                $"The reloaded library did not contain exactly one valid {(enabled ? "enabled" : "disabled")} package '{identity}'.");
    }

    private static string ResolveLibraryRoot(string root)
    {
        var full = Path.GetFullPath(root);
        var nested = Path.Combine(full, "TemplateLibrary");
        var resolved = Directory.Exists(nested) ? nested : full;
        if (!Directory.Exists(resolved)) throw new DirectoryNotFoundException($"Library folder does not exist: {resolved}");
        EnsureNoLinks(resolved);
        return resolved;
    }

    private static void CopyPackage(
        TemplatePackage package,
        byte[] metadataBytes,
        string destination,
        CancellationToken cancellationToken)
    {
        EnsureNoLinks(package.Directory);
        File.WriteAllBytes(Path.Combine(destination, "metadata.json"), metadataBytes);
        foreach (var (relativePath, contents) in package.FileContents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Path.GetFullPath(Path.Combine(destination,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!PathSafety.IsSameOrInside(target, destination))
                throw new InvalidDataException($"Package file escapes its destination: '{relativePath}'.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, contents.ToArray());
        }
    }

    private static void EnsureNoLinks(string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path)) return;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Symbolic links and reparse points are not allowed: '{path}'.");
        if (!Directory.Exists(path)) return;
        foreach (var child in Directory.EnumerateFileSystemEntries(path))
            EnsureNoLinks(child);
    }

    private static void SetEnabled(string metadataPath, bool enabled)
    {
        var document = JsonNode.Parse(File.ReadAllBytes(metadataPath))?.AsObject()
            ?? throw new InvalidDataException("Package metadata must be a JSON object.");
        document["enabled"] = enabled;
        WriteAtomically(metadataPath, JsonSerializer.SerializeToUtf8Bytes(document,
            new JsonSerializerOptions { WriteIndented = true }));
    }

    private static byte[] GetEnabledMetadataBytes(byte[] original, bool enabled)
    {
        var document = JsonNode.Parse(original)?.AsObject()
            ?? throw new InvalidDataException("Package metadata must be a JSON object.");
        document["enabled"] = enabled;
        return JsonSerializer.SerializeToUtf8Bytes(document, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string GetDirectoryFingerprint(string directory)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                     .OrderBy(file => Path.GetRelativePath(directory, file), StringComparer.Ordinal))
        {
            var relativePath = Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/');
            hash.AppendData(Encoding.UTF8.GetBytes(relativePath + "\0"));
            hash.AppendData(SHA256.HashData(File.ReadAllBytes(file)));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!,
            ".scormfactory-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static bool Same(TemplatePackageIdentity left, TemplatePackageIdentity right) =>
        string.Equals(left.Kind, right.Kind, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Id, right.Id, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Version, right.Version, StringComparison.Ordinal);
}

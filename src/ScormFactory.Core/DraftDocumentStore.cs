namespace ScormFactory.Core;

public sealed class DraftDocumentStore
{
    private readonly FileTextDocumentStore _documents = new();

    public async Task<FileTextDocumentSession> CreateAsync(
        string sourcePath,
        string draftRoot,
        IEnumerable<string> protectedRoots,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(draftRoot);
        ArgumentNullException.ThrowIfNull(protectedRoots);
        var source = Path.GetFullPath(sourcePath);
        var root = Path.GetFullPath(draftRoot);
        var bytes = await File.ReadAllBytesAsync(source, cancellationToken).ConfigureAwait(false);
        _ = Utf8TextFile.Decode(bytes, source);

        ValidateRoot(root, protectedRoots);
        Directory.CreateDirectory(root);
        RejectLinks(root);
        var directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new IOException("The new draft directory already exists.");
        Directory.CreateDirectory(directory);
        RejectLinks(directory);
        var target = Path.Combine(directory, Path.GetFileName(source));
        var createdFile = false;
        try
        {
            await using (var stream = new FileStream(
                target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                createdFile = true;
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            return await _documents.OpenAsync(target, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (createdFile)
            {
                if (File.Exists(target)) File.Delete(target);
                if (Directory.Exists(directory)) Directory.Delete(directory);
            }
            throw;
        }
    }

    public static void ValidateDraftPath(
        string path, string draftRoot, IEnumerable<string> protectedRoots)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(draftRoot);
        ArgumentNullException.ThrowIfNull(protectedRoots);
        var root = Path.GetFullPath(draftRoot);
        var fullPath = Path.GetFullPath(path);
        ValidateRoot(root, protectedRoots);
        if (!PathSafety.IsSameOrInside(fullPath, root) || fullPath == root)
            throw new IOException("The document is outside the authoring draft folder.");
        RejectLinks(fullPath);
    }

    private static void ValidateRoot(string root, IEnumerable<string> protectedRoots)
    {
        foreach (var protectedRoot in protectedRoots)
        {
            if (string.IsNullOrWhiteSpace(protectedRoot)) continue;
            var fullProtectedRoot = Path.GetFullPath(protectedRoot);
            if (Directory.Exists(fullProtectedRoot)) RejectLinks(fullProtectedRoot);
            if (PathSafety.IsSameOrInside(root, fullProtectedRoot))
                throw new IOException("The authoring draft folder is inside a protected library or project folder.");
        }

        var existing = root;
        while (!Directory.Exists(existing))
        {
            existing = Path.GetDirectoryName(existing)
                ?? throw new IOException("The authoring draft folder has no existing parent.");
        }
        RejectLinks(existing);
    }

    private static void RejectLinks(string path)
    {
        var current = Path.GetFullPath(path);
        while (true)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Symbolic links are not allowed in draft paths: {current}");
            var parent = Path.GetDirectoryName(current);
            if (parent is null || parent == current) break;
            current = parent;
        }
    }
}

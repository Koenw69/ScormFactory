namespace ScormFactory.Core;

internal static class PathSafety
{
    public static bool IsSameOrInside(string candidate, string parent)
    {
        static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var fullCandidate = Normalize(candidate);
        var fullParent = Normalize(parent);
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return fullCandidate.Equals(fullParent, comparison) ||
               fullCandidate.StartsWith(fullParent + Path.DirectorySeparatorChar, comparison);
    }
}

using System.Collections.Immutable;

namespace ScormFactory.Core;

public sealed record ComponentDependencyReport(
    ImmutableArray<string> Dependencies,
    ImmutableArray<TemplatePackageIdentity> References);

public static class ComponentDependencyAnalysis
{
    public static ComponentDependencyReport Analyze(TemplateLibrarySnapshot snapshot, TemplatePackage component)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(component);
        if (component.Identity.Kind != "component")
            throw new ArgumentException("Expected a component package.", nameof(component));
        if (!snapshot.ScanSucceeded)
            throw new CourseValidationException(snapshot.Errors);

        var packages = snapshot.Packages.Where(item => !Same(item.Identity, component.Identity))
            .Append(component).ToArray();
        var references = packages.Where(item =>
                !Same(item.Identity, component.Identity) &&
                DependsOn(item, component.Identity, packages, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
            .Select(item => item.Identity).ToImmutableArray();
        var lines = ImmutableArray.CreateBuilder<string>();
        Visit(component, [component.Identity]);
        return new ComponentDependencyReport(lines.ToImmutable(), references);

        void Visit(TemplatePackage parent, List<TemplatePackageIdentity> path)
        {
            foreach (var dependency in parent.Dependencies)
            {
                if (lines.Count >= 10000)
                    throw new InvalidDataException("Component dependency analysis exceeds 10000 paths.");
                var next = path.Append(dependency).ToArray();
                var label = string.Join(" -> ", next);
                if (path.Any(identity => Same(identity, dependency)))
                {
                    lines.Add($"{label}: circular dependency.");
                    continue;
                }
                var matches = packages.Where(item => Same(item.Identity, dependency)).Take(2).ToArray();
                if (matches.Length != 1)
                {
                    var versions = packages.Where(item =>
                            item.Identity.Kind.Equals(dependency.Kind, StringComparison.OrdinalIgnoreCase) &&
                            item.Identity.Id.Equals(dependency.Id, StringComparison.OrdinalIgnoreCase))
                        .Select(item => item.Identity.Version).Distinct().ToArray();
                    var available = versions.Length == 0 ? "" : $" Available versions: {string.Join(", ", versions)}.";
                    lines.Add($"{label}: missing or ambiguous exact version.{available}");
                    continue;
                }
                var found = matches[0];
                var state = !found.Enabled ? "disabled" : !found.MetadataValid ? "invalid" : "available";
                lines.Add($"{label}: {state}." +
                          (found.MetadataValid ? "" : " " + string.Join(" ", found.Errors)));
                Visit(found, next.ToList());
            }
        }
    }

    private static bool DependsOn(TemplatePackage package, TemplatePackageIdentity sought,
        IReadOnlyCollection<TemplatePackage> packages, HashSet<string> visited)
    {
        if (!visited.Add(package.Identity.ToString())) return false;
        foreach (var dependency in package.Dependencies)
        {
            if (Same(dependency, sought)) return true;
            var matches = packages.Where(item => Same(item.Identity, dependency)).Take(2).ToArray();
            if (matches.Length == 1 && DependsOn(matches[0], sought, packages, visited)) return true;
        }
        return false;
    }

    private static bool Same(TemplatePackageIdentity left, TemplatePackageIdentity right) =>
        string.Equals(left.Kind, right.Kind, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Id, right.Id, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.Version, right.Version, StringComparison.Ordinal);
}

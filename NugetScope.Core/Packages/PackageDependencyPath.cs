namespace NugetScope.Core.Packages;

/// <summary>A route from a direct package reference to one of its transitive dependencies.</summary>
public sealed record PackageDependencyPath(IReadOnlyList<string> PackageIds)
{
    public string Display => string.Join(" → ", PackageIds);
}

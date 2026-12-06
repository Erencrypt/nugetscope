using NuGet.Versioning;
using NugetScope.Core.Analysis;
using NugetScope.Core.Solutions;
using NugetScope.Core.Updates;

namespace NugetScope.Tui.Updates;

/// <summary>One package in the bulk update target screen: what it uses now, what it will move to, and why.</summary>
internal sealed class BulkTarget(
    PackageSummary package,
    IReadOnlyList<ProjectInfo> projects,
    PackageVersionList versions)
{
    public PackageSummary Package { get; } = package;

    public IReadOnlyList<ProjectInfo> Projects { get; } = projects;

    public PackageVersionList Versions { get; } = versions;

    /// <summary>The highest version in use; the baseline the policy moves away from.</summary>
    public string? Current { get; } = package.ResolvedVersions.LastOrDefault();

    /// <summary>Null means nothing to update.</summary>
    public string? Target { get; set; }

    /// <summary>Picked by hand, so a policy change leaves it alone.</summary>
    public bool IsCustom { get; set; }

    public string TargetText => Target is null ? "-" : IsCustom ? $"{Target} (custom)" : Target;

    public string Bump
    {
        get
        {
            if (Target is null)
            {
                return "up to date";
            }

            if (!NuGetVersion.TryParse(Current, out NuGetVersion? from) || !NuGetVersion.TryParse(Target, out NuGetVersion? to))
            {
                return "?";
            }

            return to < from ? "downgrade"
                : to.Major != from.Major ? "major"
                : to.Minor != from.Minor ? "minor"
                : to.Patch != from.Patch ? "patch"
                : "other";
        }
    }
}

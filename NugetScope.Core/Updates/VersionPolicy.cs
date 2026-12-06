using NuGet.Versioning;

namespace NugetScope.Core.Updates;

/// <summary>How far a bulk update may move a package from the version it uses today.</summary>
public enum UpdatePolicy
{
    /// <summary>Same major and minor, newer patch.</summary>
    Patch,

    /// <summary>Same major, newer minor or patch.</summary>
    Minor,

    /// <summary>Newest version, major bumps included.</summary>
    Latest,
}

/// <summary>Picks the target version of a package for an <see cref="UpdatePolicy"/>.</summary>
public static class VersionPolicy
{
    /// <summary>
    /// The highest version above <paramref name="current"/> that the policy allows, or null when there is none
    /// (already up to date under that policy, or <paramref name="current"/> is unparseable).
    /// Returns the version string exactly as listed in <paramref name="available"/>.
    /// </summary>
    public static string? Pick(
        IReadOnlyList<string> available,
        string? current,
        UpdatePolicy policy,
        bool includePrerelease = false)
    {
        if (!NuGetVersion.TryParse(current, out NuGetVersion? baseline))
        {
            return null;
        }

        return available
            .Select(text => (Text: text, Version: NuGetVersion.TryParse(text, out NuGetVersion? parsed) ? parsed : null))
            .Where(item => item.Version is not null)
            .Where(item => includePrerelease || !item.Version!.IsPrerelease)
            .Where(item => item.Version! > baseline)
            .Where(item => policy switch
            {
                UpdatePolicy.Patch => item.Version!.Major == baseline.Major && item.Version.Minor == baseline.Minor,
                UpdatePolicy.Minor => item.Version!.Major == baseline.Major,
                _ => true,
            })
            .OrderByDescending(item => item.Version!, VersionComparer.Default)
            .Select(item => item.Text)
            .FirstOrDefault();
    }
}

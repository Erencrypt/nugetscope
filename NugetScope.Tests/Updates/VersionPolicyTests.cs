using NugetScope.Core.Updates;

namespace NugetScope.Tests.Updates;

public sealed class VersionPolicyTests
{
    private static readonly string[] Available =
    [
        "11.0.0-preview.1", "10.1.0", "10.0.5", "10.0.0", "9.2.1", "9.2.0", "9.1.4", "9.1.0", "9.0.0",
    ];

    [Theory]
    [InlineData(UpdatePolicy.Patch, "9.1.0", "9.1.4")]
    [InlineData(UpdatePolicy.Minor, "9.1.0", "9.2.1")]
    [InlineData(UpdatePolicy.Latest, "9.1.0", "10.1.0")]
    [InlineData(UpdatePolicy.Minor, "10.0.0", "10.1.0")]
    [InlineData(UpdatePolicy.Patch, "10.0.0", "10.0.5")]
    public void Picks_the_highest_stable_version_the_policy_allows(UpdatePolicy policy, string current, string expected) =>
        Assert.Equal(expected, VersionPolicy.Pick(Available, current, policy));

    [Fact]
    public void Prerelease_versions_are_ignored_by_default()
    {
        Assert.Equal("10.1.0", VersionPolicy.Pick(Available, "10.0.0", UpdatePolicy.Latest));
    }

    [Fact]
    public void Prerelease_versions_are_included_when_asked()
    {
        Assert.Equal("11.0.0-preview.1", VersionPolicy.Pick(Available, "10.0.0", UpdatePolicy.Latest, includePrerelease: true));
    }

    [Fact]
    public void Returns_null_when_nothing_newer_is_allowed()
    {
        Assert.Null(VersionPolicy.Pick(Available, "10.1.0", UpdatePolicy.Minor));
        Assert.Null(VersionPolicy.Pick(Available, "10.0.5", UpdatePolicy.Patch));
    }

    [Fact]
    public void Never_picks_a_version_below_the_current_one()
    {
        Assert.Null(VersionPolicy.Pick(["1.0.0", "1.1.0"], "2.0.0", UpdatePolicy.Latest));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-version")]
    public void Returns_null_when_the_current_version_cannot_be_parsed(string? current) =>
        Assert.Null(VersionPolicy.Pick(Available, current, UpdatePolicy.Latest));

    [Fact]
    public void Skips_listed_entries_that_cannot_be_parsed()
    {
        Assert.Equal("1.2.0", VersionPolicy.Pick(["garbage", "1.2.0", "1.1.0"], "1.0.0", UpdatePolicy.Minor));
    }

    [Fact]
    public void Compares_versions_semantically_not_as_text()
    {
        Assert.Equal("10.0.0", VersionPolicy.Pick(["9.0.0", "10.0.0", "2.0.0"], "1.0.0", UpdatePolicy.Latest));
    }

    [Fact]
    public void Returns_the_version_text_exactly_as_listed()
    {
        Assert.Equal("1.2.0.0", VersionPolicy.Pick(["1.2.0.0", "1.1.0"], "1.0.0", UpdatePolicy.Minor));
    }
}

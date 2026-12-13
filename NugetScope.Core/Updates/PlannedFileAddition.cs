using NugetScope.Core.Solutions;

namespace NugetScope.Core.Updates;

/// <summary>A package item to insert into an MSBuild file after the user confirms the plan.</summary>
public sealed record PlannedFileAddition(
    string FilePath,
    string ExpectedText,
    string NewText,
    string ItemText,
    IReadOnlyList<ProjectInfo> AffectedProjects);

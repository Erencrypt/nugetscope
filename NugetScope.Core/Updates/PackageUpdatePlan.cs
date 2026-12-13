namespace NugetScope.Core.Updates;

/// <summary>Exactly what an update will change, for confirmation before anything is written.</summary>
/// <param name="Edits">The file edits to apply.</param>
/// <param name="Notes">Projects or declarations that will not change, and why.</param>
public sealed record PackageUpdatePlan(
    string PackageId,
    string TargetVersion,
    IReadOnlyList<PlannedEdit> Edits,
    IReadOnlyList<string> Notes)
{
    /// <summary>Package reference items that will be added to project files.</summary>
    public IReadOnlyList<PlannedFileAddition> Additions { get; init; } = [];

    public bool HasChanges => Edits.Count > 0 || Additions.Count > 0;
}

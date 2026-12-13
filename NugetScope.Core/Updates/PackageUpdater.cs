using NugetScope.Core.IO;

namespace NugetScope.Core.Updates;

/// <summary>Applies a confirmed <see cref="PackageUpdatePlan"/> by rewriting only the planned version values.</summary>
public static class PackageUpdater
{
    /// <summary>All edits are prepared first; if any file changed since the plan was made, nothing is written.</summary>
    /// <exception cref="PackageUpdateException">A file changed since planning, or could not be read or written.</exception>
    public static void Apply(PackageUpdatePlan plan) => Apply([plan]);

    /// <summary>Applies several confirmed package plans together, validating every edit before writing any file.</summary>
    public static void Apply(IReadOnlyCollection<PackageUpdatePlan> plans)
    {
        var files = new List<TextFile>();
        var edits = plans.SelectMany(plan => plan.Edits.Select(edit => (plan.PackageId, Edit: edit)));

        foreach (var fileEdits in edits.GroupBy(e => e.Edit.Declaration.FilePath, PathNormalizer.Comparer))
        {
            TextFile file = ReadFile(fileEdits.Key);

            // Locate every package against the evolving file text so edits to shared props files compose safely.
            foreach ((string packageId, PlannedEdit edit) in fileEdits)
            {
                VersionLocation location = ProjectFileVersionFinder.Find(file.Text, edit.Declaration.Kind, packageId);

                if (location.Value != edit.OldValue)
                {
                    throw new PackageUpdateException(
                        $"{Path.GetFileName(file.Path)} changed since the preview for {packageId} ({edit.OldValue} is now {location.Value}). Nothing was written; reload and try again.");
                }

                file = file with { Text = location.ReplaceIn(file.Text, edit.NewValue) };
            }

            files.Add(file);
        }

        foreach (PlannedFileAddition addition in plans.SelectMany(plan => plan.Additions))
        {
            TextFile file = ReadFile(addition.FilePath);
            if (!string.Equals(file.Text, addition.ExpectedText, StringComparison.Ordinal))
            {
                throw new PackageUpdateException(
                    $"{Path.GetFileName(file.Path)} changed since the preview. Nothing was written; reload and try again.");
            }

            files.Add(file with { Text = addition.NewText });
        }

        if (files.GroupBy(file => file.Path, PathNormalizer.Comparer).Any(group => group.Count() > 1))
        {
            throw new PackageUpdateException("The plan changes the same file in more than one way. Nothing was written; reload and try again.");
        }

        var written = new List<string>();
        foreach (TextFile file in files)
        {
            try
            {
                file.Write();
                written.Add(Path.GetFileName(file.Path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                string already = written.Count > 0 ? $"Already written: {string.Join(", ", written)}." : "Nothing was written.";
                throw new PackageUpdateException($"Could not write {file.Path}: {ex.Message} {already}", ex);
            }
        }
    }

    private static TextFile ReadFile(string path)
    {
        try
        {
            return TextFile.Read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PackageUpdateException($"Could not read {path}: {ex.Message}", ex);
        }
    }
}

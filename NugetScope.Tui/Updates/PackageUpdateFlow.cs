using NugetScope.Core.Analysis;
using NugetScope.Core.Packages;
using NugetScope.Core.Solutions;
using NugetScope.Core.Updates;
using NugetScope.Tui.Dialogs;
using NugetScope.Tui.Formatting;
using NugetScope.Tui.Threading;
using Terminal.Gui.App;
using Terminal.Gui.Views;

namespace NugetScope.Tui.Updates;

/// <summary>
/// Update steps: pick a version, plan the file edits, confirm, apply. Nothing is written before the user
/// confirms the exact list of changes.
/// </summary>
internal sealed class PackageUpdateFlow(IApplication app, IPackageVersionSource versionSource, PackageUpdatePlanner planner)
{
    /// <summary>Call off the UI thread. Returns true when files were written (the caller rescans).</summary>
    /// <param name="setBusy">Shows a busy message in the UI, or clears it with null. Called on the UI thread.</param>
    public async Task<bool> RunAsync(
        PackageSummary package,
        IReadOnlyCollection<ProjectInfo> projects,
        string solutionDirectory,
        Action<string?> setBusy)
    {
        try
        {
            await app.InvokeAsync(() => setBusy($"Fetching versions of {package.Id}...")).ConfigureAwait(false);
            PackageVersionList versions = await versionSource.GetVersionsAsync(package.Id, solutionDirectory).ConfigureAwait(false);

            string? target = await app.InvokeAsync(() =>
            {
                setBusy(null);
                return PickVersion(package, projects, versions);
            }).ConfigureAwait(false);

            if (target is null)
            {
                return false;
            }

            await app.InvokeAsync(() => setBusy($"Finding where {package.Id} versions are set...")).ConfigureAwait(false);
            PackageUpdatePlan plan = await planner.PlanAsync(package, projects, target).ConfigureAwait(false);

            bool confirmed = await app.InvokeAsync(() =>
            {
                setBusy(null);
                return Confirm(plan, solutionDirectory);
            }).ConfigureAwait(false);

            if (!confirmed)
            {
                return false;
            }

            PackageUpdater.Apply(plan);
            return true;
        }
        catch (Exception ex)
        {
            // Includes PackageSourceException/PackageUpdateException; never let a background flow fail silently.
            await app.InvokeAsync(() =>
            {
                setBusy(null);
                MessageBox.ErrorQuery(app, "Update failed", ex.Message, "_OK");
            }).ConfigureAwait(false);
            return false;
        }
    }

    /// <summary>Adds a direct reference to pin a vulnerable transitive package after version and file previews.</summary>
    public async Task<bool> RunTransitivePinAsync(
        PackageSummary package,
        IReadOnlyCollection<ProjectInfo> projects,
        IReadOnlyDictionary<ProjectInfo, IReadOnlyList<string>> targetFrameworks,
        string solutionDirectory,
        Action<string?> setBusy)
    {
        try
        {
            await app.InvokeAsync(() => setBusy($"Fetching versions of {package.Id}...")).ConfigureAwait(false);
            PackageVersionList versions = await versionSource.GetVersionsAsync(package.Id, solutionDirectory).ConfigureAwait(false);

            string? target = await app.InvokeAsync(() =>
            {
                setBusy(null);
                return PickVersion(
                    package,
                    projects,
                    versions,
                    $"Adds a direct reference to {package.Id} in {projects.Count} project(s). Choose a version that fixes the advisory; the list does not identify fixed versions. Review the file preview before applying.");
            }).ConfigureAwait(false);

            if (target is null)
            {
                return false;
            }

            await app.InvokeAsync(() => setBusy($"Planning a direct reference for {package.Id}...")).ConfigureAwait(false);
            PackageUpdatePlan plan = await planner.PlanTransitivePinAsync(
                package.Id, projects, targetFrameworks, target).ConfigureAwait(false);

            bool confirmed = await app.InvokeAsync(() =>
            {
                setBusy(null);
                return Confirm(plan, solutionDirectory);
            }).ConfigureAwait(false);

            if (!confirmed)
            {
                return false;
            }

            PackageUpdater.Apply(plan);
            return true;
        }
        catch (Exception ex)
        {
            await app.InvokeAsync(() =>
            {
                setBusy(null);
                MessageBox.ErrorQuery(app, "Pin transitive package failed", ex.Message, "_OK");
            }).ConfigureAwait(false);
            return false;
        }
    }

    /// <summary>Plans several package updates and applies them only after one combined confirmation.</summary>
    public async Task<bool> RunBulkAsync(
        IReadOnlyList<PackageSummary> candidates,
        PackageChecks completedChecks,
        string solutionDirectory,
        Action<string?> setBusy)
    {
        try
        {
            IReadOnlyList<PackageSummary>? selected = await app.InvokeAsync(() =>
            {
                setBusy(null);
                return PickPackages(candidates, completedChecks);
            }).ConfigureAwait(false);

            if (selected is not { Count: > 0 })
            {
                return false;
            }

            var targets = new List<BulkTarget>();
            foreach (PackageSummary package in selected)
            {
                IReadOnlyList<ProjectInfo> projects = package.Usages
                    .Where(usage => !usage.IsTransitive)
                    .Select(usage => usage.Project)
                    .Distinct()
                    .ToList();

                int position = targets.Count + 1;
                await app.InvokeAsync(() => setBusy($"Fetching versions of {package.Id} ({position}/{selected.Count})...")).ConfigureAwait(false);
                PackageVersionList versions = await versionSource.GetVersionsAsync(package.Id, solutionDirectory).ConfigureAwait(false);
                targets.Add(new BulkTarget(package, projects, versions));
            }

            IReadOnlyList<BulkTarget>? chosen = await app.InvokeAsync(() =>
            {
                setBusy(null);
                return PickTargets(targets);
            }).ConfigureAwait(false);

            if (chosen is not { Count: > 0 })
            {
                return false;
            }

            var plans = new List<PackageUpdatePlan>();
            foreach (BulkTarget item in chosen)
            {
                await app.InvokeAsync(() => setBusy($"Finding where {item.Package.Id} versions are set...")).ConfigureAwait(false);
                plans.Add(await planner.PlanAsync(item.Package, item.Projects, item.Target!).ConfigureAwait(false));
            }

            bool confirmed = await app.InvokeAsync(() =>
            {
                setBusy(null);
                return ConfirmBulk(plans, solutionDirectory);
            }).ConfigureAwait(false);

            if (!confirmed)
            {
                return false;
            }

            PackageUpdater.Apply(plans);
            return true;
        }
        catch (Exception ex)
        {
            await app.InvokeAsync(() =>
            {
                setBusy(null);
                MessageBox.ErrorQuery(app, "Bulk update failed", ex.Message, "_OK");
            }).ConfigureAwait(false);
            return false;
        }
    }

    private IReadOnlyList<PackageSummary>? PickPackages(IReadOnlyList<PackageSummary> packages, PackageChecks completedChecks)
    {
        using var dialog = new BulkPackagePickerDialog(packages, completedChecks);
        app.Run(dialog);
        return dialog.Result;
    }

    private IReadOnlyList<BulkTarget>? PickTargets(IReadOnlyList<BulkTarget> targets)
    {
        using var dialog = new BulkTargetDialog(targets, target => PickVersion(target.Package, target.Projects, target.Versions));
        app.Run(dialog);
        return dialog.Result;
    }

    private string? PickVersion(
        PackageSummary package,
        IReadOnlyCollection<ProjectInfo> projects,
        PackageVersionList versions,
        string? context = null)
    {
        string problems = string.Join("\n", versions.Problems.Select(p => p.Message));

        if (versions.Versions.Count == 0)
        {
            MessageBox.ErrorQuery(app, $"Update {package.Id}", $"No versions of {package.Id} were found.\n{problems}".TrimEnd(), "_OK");
            return null;
        }

        string? latest = UpdateFormatter.LatestFor(package, projects);
        string description = (context ?? UpdateFormatter.DescribeScope(package, projects))
            + (problems.Length > 0 ? $"\nSome sources failed:\n{problems}" : "");

        using var dialog = new VersionPickerDialog(
            package.Id,
            description,
            versions.Versions,
            UpdateFormatter.VersionLabels(versions.Versions, package.ResolvedVersions, latest),
            UpdateFormatter.DefaultVersionIndex(versions.Versions, latest));

        app.Run(dialog);
        return dialog.Result;
    }

    private bool Confirm(PackageUpdatePlan plan, string solutionDirectory)
    {
        string title = $"Update {plan.PackageId}";
        string text = UpdateFormatter.FormatPlan(plan, solutionDirectory);

        if (!plan.HasChanges)
        {
            MessageBox.Query(app, title, text, "_OK");
            return false;
        }

        // Cancel is last, so it is the default button: Enter alone never writes files.
        return MessageBox.Query(app, title, text, "_Update", "_Cancel") == 0;
    }

    private bool ConfirmBulk(IReadOnlyList<PackageUpdatePlan> plans, string solutionDirectory)
    {
        IReadOnlyList<DetailLine> lines = UpdateFormatter.FormatPlans(plans, solutionDirectory);

        if (!plans.Any(plan => plan.HasChanges))
        {
            LinesDialog.Show(app, "Bulk update", lines);
            return false;
        }

        using var dialog = new BulkUpdateConfirmationDialog(lines);
        app.Run(dialog);
        return dialog.Result;
    }
}

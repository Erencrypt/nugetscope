using NugetScope.Core.Cli.ListPackage;
using NugetScope.Core.IO;
using NugetScope.Core.Cli.Restore;
using NugetScope.Core.Packages;
using NugetScope.Core.Scanning;
using NugetScope.Core.Solutions;

namespace NugetScope.Core.Cli;

/// <summary>
/// Package data via the dotnet CLI: one <c>dotnet restore</c>, then the base <c>dotnet list package</c> and one call per
/// status check, all with <c>--no-restore</c> and run in parallel (they only read restore output). A failing status
/// check is reported as a problem and left out of <see cref="PackageScanResult.CompletedChecks"/>; only a failing base
/// list fails the scan.
/// </summary>
public sealed class DotnetCliPackageSource(IProcessRunner processRunner) : IPackageSource
{
    public async Task<PackageScanResult> ScanAsync(
        SolutionInfo solution,
        PackageScanOptions options,
        IProgress<ScanStage>? progress = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<RestoreDiagnostic> restoreDiagnostics = [];
        if (options.Restore)
        {
            progress?.Report(ScanStage.Restoring);
            restoreDiagnostics = await RestoreAsync(solution, cancellationToken).ConfigureAwait(false);
        }

        progress?.Report(ScanStage.ListingPackages);

        Task<ListPackageReport> baseList = ListAsync(solution, ListPackageQuery.Packages, options, cancellationToken);
        var statusLists = ListPackageArguments.StatusQueries(options.Checks)
            .Select(status => TryListStatusAsync(solution, status.Query, status.Check, options, cancellationToken))
            .ToList();

        await Task.WhenAll(statusLists.Append<Task>(baseList)).ConfigureAwait(false);

        var completedChecks = PackageChecks.None;
        var statusReports = new List<ListPackageReport>();
        var statusProblems = new List<PackageProblem>();

        foreach (StatusOutcome outcome in statusLists.Select(t => t.Result))
        {
            if (outcome.Report is not null)
            {
                statusReports.Add(outcome.Report);
            }

            if (outcome.Completed)
            {
                completedChecks |= outcome.Check;
            }
            else if (outcome.Failure is not null)
            {
                statusProblems.Add(outcome.Failure);
            }
        }

        ListPackageReport merged = ListPackageReportMerger.Merge(baseList.Result, statusReports);
        merged = await AddDependencyPathsAsync(merged, solution, cancellationToken).ConfigureAwait(false);

        return ScanResultBuilder.Build(solution, merged, restoreDiagnostics, completedChecks, statusProblems);
    }

    private async Task<ListPackageReport> AddDependencyPathsAsync(
        ListPackageReport report,
        SolutionInfo solution,
        CancellationToken cancellationToken)
    {
        var requests = report.Projects
            .SelectMany(project => project.Value.Packages
                .Where(package => package.IsTransitive && package.Vulnerabilities.Count > 0)
                .Select(package => (ProjectPath: project.Key, Package: package)))
            .ToList();

        if (requests.Count == 0)
        {
            return report;
        }

        var projects = report.Projects.ToDictionary(
            project => project.Key,
            project => project.Value,
            PathNormalizer.Comparer);

        foreach (var request in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ProjectInfo? project = solution.Projects.FirstOrDefault(candidate =>
                PathNormalizer.Comparer.Equals(candidate.FilePath, request.ProjectPath));
            if (project is null)
            {
                continue;
            }

            IReadOnlyList<PackageDependencyPath> paths = await GetDependencyPathsAsync(
                    project, request.Package, cancellationToken)
                .ConfigureAwait(false);
            if (paths.Count == 0)
            {
                continue;
            }

            ListedProject listedProject = projects[request.ProjectPath];
            var packages = listedProject.Packages
                .Select(package => string.Equals(package.TargetFramework, request.Package.TargetFramework, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(package.Id, request.Package.Id, StringComparison.OrdinalIgnoreCase)
                    ? package with { DependencyPaths = paths }
                    : package)
                .ToList();
            projects[request.ProjectPath] = listedProject with { Packages = packages };
        }

        return report with { Projects = projects };
    }

    private async Task<IReadOnlyList<PackageDependencyPath>> GetDependencyPathsAsync(
        ProjectInfo project,
        PackageReference package,
        CancellationToken cancellationToken)
    {
        try
        {
            ProcessResult result = await RunDotnetAsync(
                    ["nuget", "why", project.FilePath, package.Id, "--framework", package.TargetFramework],
                    new SolutionInfo(project.FilePath, [project]),
                    cancellationToken)
                .ConfigureAwait(false);

            return result.ExitCode == 0 ? ParseDependencyPaths(result.StandardOutput, package.Id) : [];
        }
        catch (PackageSourceException)
        {
            // Ownership is supplemental information; keep the vulnerability result if the graph query fails.
            return [];
        }
    }

    private static IReadOnlyList<PackageDependencyPath> ParseDependencyPaths(string output, string packageId)
    {
        var paths = new List<PackageDependencyPath>();
        var path = new List<string>();

        foreach (string line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            int connector = line.IndexOf("──", StringComparison.Ordinal);
            if (connector < 0)
            {
                continue;
            }

            int indentation = line.TakeWhile(char.IsWhiteSpace).Count();
            int depth = Math.Max(0, (indentation - 2) / 4);
            if (path.Count > depth)
            {
                path.RemoveRange(depth, path.Count - depth);
            }

            string node = line[(connector + 2)..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            string id = node.Split('@', 2)[0];
            path.Add(id);

            if (string.Equals(id, packageId, StringComparison.OrdinalIgnoreCase))
            {
                paths.Add(new PackageDependencyPath(path.ToList()));
            }
        }

        return paths.Distinct().ToList();
    }

    private async Task<IReadOnlyList<RestoreDiagnostic>> RestoreAsync(SolutionInfo solution, CancellationToken cancellationToken)
    {
        ProcessResult result = await RunDotnetAsync(
                ["restore", solution.FilePath, "--verbosity", "quiet", "-nologo"],
                solution,
                cancellationToken)
            .ConfigureAwait(false);

        // A failed restore is not fatal: its errors are attached to the affected projects.
        return RestoreOutputParser.Parse(result.StandardOutput + "\n" + result.StandardError);
    }

    private async Task<ListPackageReport> ListAsync(
        SolutionInfo solution,
        ListPackageQuery query,
        PackageScanOptions options,
        CancellationToken cancellationToken)
    {
        // Vulnerability reporting always includes transitive packages, even when the dashboard hides them.
        bool includeTransitive = options.IncludeTransitive || query == ListPackageQuery.Vulnerable;
        var arguments = ListPackageArguments.Build(solution.FilePath, query, includeTransitive);
        ProcessResult result = await RunDotnetAsync(arguments, solution, cancellationToken).ConfigureAwait(false);

        try
        {
            // Exit code 1 is normal when any project has a problem; the JSON is still complete.
            return ListPackageParser.Parse(result.StandardOutput);
        }
        catch (FormatException ex)
        {
            throw new PackageSourceException(
                $"Could not read 'dotnet list package' output for the {Describe(query)} query (exit code {result.ExitCode}). {result.StandardError}".TrimEnd(),
                ex);
        }
    }

    private async Task<StatusOutcome> TryListStatusAsync(
        SolutionInfo solution,
        ListPackageQuery query,
        PackageChecks check,
        PackageScanOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            ListPackageReport report = await ListAsync(solution, query, options, cancellationToken).ConfigureAwait(false);

            // A solution-level error (e.g. an unreachable feed) means some packages went unchecked.
            bool completed = !report.Problems.Any(p => p.Level == ProblemLevel.Error);
            return new StatusOutcome(check, report, completed, Failure: null);
        }
        catch (PackageSourceException ex)
        {
            var failure = new PackageProblem(ProblemLevel.Warning, $"The {Describe(query)} check failed: {ex.Message}");
            return new StatusOutcome(check, Report: null, Completed: false, failure);
        }
    }

    private Task<ProcessResult> RunDotnetAsync(
        IReadOnlyList<string> arguments,
        SolutionInfo solution,
        CancellationToken cancellationToken) =>
        DotnetCommand.RunAsync(processRunner, arguments, solution.DirectoryPath, cancellationToken);

    private static string Describe(ListPackageQuery query) => query switch
    {
        ListPackageQuery.Outdated => "outdated",
        ListPackageQuery.Deprecated => "deprecated",
        ListPackageQuery.Vulnerable => "vulnerable",
        _ => "package list",
    };

    private sealed record StatusOutcome(PackageChecks Check, ListPackageReport? Report, bool Completed, PackageProblem? Failure);
}

using NuGet.Versioning;
using NugetScope.Core.Analysis;
using NugetScope.Core.IO;
using NugetScope.Core.Packages;
using NugetScope.Core.Solutions;

namespace NugetScope.Core.Updates;

/// <summary>
/// Works out which files an update changes: evaluates every project that uses the package to find where its
/// version is declared (csproj, <c>VersionOverride</c>, or a central <c>PackageVersion</c>), then locates the
/// exact value in each file. Reads only; nothing is written.
/// </summary>
public sealed class PackageUpdatePlanner(IProjectEvaluator evaluator)
{
    private const int MaxParallelEvaluations = 4;

    /// <param name="projects">Projects to update; others are evaluated too, to list everyone a shared version affects.</param>
    /// <exception cref="ArgumentException"><paramref name="targetVersion"/> is not a valid NuGet version.</exception>
    public async Task<PackageUpdatePlan> PlanAsync(
        PackageSummary package,
        IReadOnlyCollection<ProjectInfo> projects,
        string targetVersion,
        CancellationToken cancellationToken = default)
    {
        if (!NuGetVersion.TryParse(targetVersion, out _))
        {
            throw new ArgumentException($"'{targetVersion}' is not a valid package version.", nameof(targetVersion));
        }

        using var throttle = new SemaphoreSlim(MaxParallelEvaluations);
        ProjectDeclarations[] located = await Task.WhenAll(package.Usages
                .Where(u => !u.IsTransitive)
                .GroupBy(u => u.Project)
                .Select(g => LocateAsync(
                    package.Id,
                    g.Key,
                    g.SelectMany(u => u.TargetFrameworks).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    throttle,
                    cancellationToken)))
            .ConfigureAwait(false);

        var selected = located.Where(l => projects.Contains(l.Project)).ToList();
        var notes = selected.Where(l => l.Problem is not null).Select(l => $"{l.Project.Name}: {l.Problem}").ToList();
        var edits = new List<PlannedEdit>();

        foreach (VersionDeclaration declaration in selected.SelectMany(l => l.Declarations).Distinct())
        {
            var affected = located.Where(l => l.Declarations.Contains(declaration)).Select(l => l.Project).ToList();
            string fileName = Path.GetFileName(declaration.FilePath);

            try
            {
                VersionLocation location = ProjectFileVersionFinder.Find(
                    TextFile.Read(declaration.FilePath).Text, declaration.Kind, package.Id);

                if (location.Value.Contains("$(", StringComparison.Ordinal))
                {
                    notes.Add($"{fileName}: the version comes from an MSBuild property ({location.Value}); change that property by hand.");
                }
                else if (string.Equals(location.Value, targetVersion, StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add($"{fileName}: already {targetVersion}.");
                }
                else
                {
                    edits.Add(new PlannedEdit(declaration, location.Value, targetVersion, affected));
                }
            }
            catch (Exception ex) when (ex is PackageUpdateException or IOException or UnauthorizedAccessException)
            {
                notes.Add($"{fileName}: {ex.Message}");
            }
        }

        return new PackageUpdatePlan(package.Id, targetVersion, edits, notes);
    }

    /// <summary>Plans a direct reference that pins a transitive package at the selected version.</summary>
    public async Task<PackageUpdatePlan> PlanTransitivePinAsync(
        string packageId,
        IReadOnlyCollection<ProjectInfo> projects,
        IReadOnlyDictionary<ProjectInfo, IReadOnlyList<string>> targetFrameworks,
        string targetVersion,
        CancellationToken cancellationToken = default)
    {
        if (!NuGetVersion.TryParse(targetVersion, out _))
        {
            throw new ArgumentException($"'{targetVersion}' is not a valid NuGet version.", nameof(targetVersion));
        }

        var edits = new List<PlannedEdit>();
        var notes = new List<string>();
        var itemsToAdd = new List<(string FilePath, string ItemName, string PackageId, string? Version, ProjectInfo Project)>();

        foreach (ProjectInfo project in projects)
        {
            IReadOnlyList<string> frameworks = targetFrameworks.GetValueOrDefault(project) ?? [];
            IReadOnlyList<string?> evaluations = frameworks.Count > 0 ? [.. frameworks] : [null];
            var projectEvaluations = new List<ProjectEvaluation>();

            foreach (string? framework in evaluations)
            {
                try
                {
                    projectEvaluations.Add(await evaluator.EvaluateAsync(project.FilePath, framework, cancellationToken).ConfigureAwait(false));
                }
                catch (PackageSourceException ex)
                {
                    notes.Add($"{project.Name}: could not inspect the project ({ex.Message}).");
                    projectEvaluations.Clear();
                    break;
                }
            }

            if (projectEvaluations.Count == 0)
            {
                continue;
            }

            if (projectEvaluations.Any(evaluation => evaluation.PackageReferences.Any(item => IsPackage(item, packageId))))
            {
                notes.Add($"{project.Name}: {packageId} already has a PackageReference; no new reference was added.");
                continue;
            }

            if (projectEvaluations.Select(evaluation => evaluation.UsesCentralPackageManagement).Distinct().Count() > 1)
            {
                notes.Add($"{project.Name}: central package management differs by target framework; no reference was added.");
                continue;
            }

            bool usesCpm = projectEvaluations[0].UsesCentralPackageManagement;
            if (!usesCpm)
            {
                itemsToAdd.Add((project.FilePath, "PackageReference", packageId, targetVersion, project));
                continue;
            }

            EvaluatedPackageItem?[] existingVersions = projectEvaluations
                .Select(evaluation => evaluation.PackageVersions.LastOrDefault(item => IsPackage(item, packageId)))
                .ToArray();
            if (existingVersions.Any(item => item is not null) && existingVersions.Any(item => item is null))
            {
                notes.Add($"{project.Name}: {packageId} has framework-specific central versions that cannot be pinned safely in one change.");
                continue;
            }

            if (existingVersions.All(item => item is not null))
            {
                VersionDeclaration[] declarations = existingVersions
                    .OfType<EvaluatedPackageItem>()
                    .Select(item => new VersionDeclaration(item.DefiningFile, VersionDeclarationKind.PackageVersion))
                    .Distinct()
                    .ToArray();
                if (declarations.Length != 1)
                {
                    notes.Add($"{project.Name}: {packageId} has multiple central version declarations; no pin was added.");
                    continue;
                }

                VersionDeclaration declaration = declarations[0];
                try
                {
                    string current = TextFile.Read(declaration.FilePath).Text;
                    VersionLocation location = ProjectFileVersionFinder.Find(current, declaration.Kind, packageId);
                    if (location.Value.Contains("$(", StringComparison.Ordinal))
                    {
                        notes.Add($"{Path.GetFileName(declaration.FilePath)}: the version comes from an MSBuild property ({location.Value}); no pin was added.");
                        continue;
                    }

                    if (!string.Equals(location.Value, targetVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        edits.Add(new PlannedEdit(declaration, location.Value, targetVersion, [project]));
                    }
                }
                catch (Exception ex) when (ex is PackageUpdateException or IOException or UnauthorizedAccessException)
                {
                    notes.Add($"{Path.GetFileName(declaration.FilePath)}: {ex.Message}");
                    continue;
                }
            }
            else
            {
                string[] centralFiles = projectEvaluations
                    .SelectMany(evaluation => evaluation.PackageVersions)
                    .Select(item => item.DefiningFile)
                    .Distinct(PathNormalizer.Comparer)
                    .ToArray();
                if (centralFiles.Length != 1)
                {
                    notes.Add($"{project.Name}: CPM is enabled, but one central PackageVersion file could not be identified safely. No version pin was added.");
                    continue;
                }

                itemsToAdd.Add((centralFiles[0], "PackageVersion", packageId, targetVersion, project));
            }

            itemsToAdd.Add((project.FilePath, "PackageReference", packageId, null, project));
        }

        var fileChanges = new Dictionary<string, (string Expected, string Changed, List<(string ItemName, string PackageId, string? Version, List<ProjectInfo> Projects)> Items)>(PathNormalizer.Comparer);
        foreach (var projectItems in itemsToAdd.GroupBy(item => item.Project))
        {
            var staged = new Dictionary<string, (string Expected, string Changed, List<(string ItemName, string PackageId, string? Version, List<ProjectInfo> Projects)> Items)>(PathNormalizer.Comparer);
            try
            {
                foreach (var fileItems in projectItems.GroupBy(item => item.FilePath, PathNormalizer.Comparer))
                {
                    string expected;
                    string changed;
                    var additionsForFile = new List<(string ItemName, string PackageId, string? Version, List<ProjectInfo> Projects)>();
                    if (fileChanges.TryGetValue(fileItems.Key, out var existing))
                    {
                        expected = existing.Expected;
                        changed = existing.Changed;
                        additionsForFile.AddRange(existing.Items.Select(item =>
                            (item.ItemName, item.PackageId, item.Version, item.Projects.ToList())));
                    }
                    else
                    {
                        TextFile file = TextFile.Read(fileItems.Key);
                        expected = changed = file.Text;
                    }

                    foreach (var item in fileItems)
                    {
                        int existingItem = additionsForFile.FindIndex(candidate =>
                            candidate.ItemName == item.ItemName
                            && string.Equals(candidate.PackageId, item.PackageId, StringComparison.OrdinalIgnoreCase));
                        if (existingItem >= 0)
                        {
                            var current = additionsForFile[existingItem];
                            if (!current.Projects.Contains(item.Project))
                            {
                                current.Projects.Add(item.Project);
                            }

                            continue;
                        }

                        changed = ProjectFilePackageAdder.Add(changed, item.ItemName, item.PackageId, item.Version);
                        additionsForFile.Add((item.ItemName, item.PackageId, item.Version, [item.Project]));
                    }

                    staged[fileItems.Key] = (expected, changed, additionsForFile);
                }

                foreach (var (path, state) in staged)
                {
                    fileChanges[path] = state;
                }
            }
            catch (Exception ex) when (ex is PackageUpdateException or IOException or UnauthorizedAccessException)
            {
                notes.Add($"{projectItems.Key.Name}: could not plan the direct reference ({ex.Message}).");
                for (int index = edits.Count - 1; index >= 0; index--)
                {
                    PlannedEdit edit = edits[index];
                    if (!edit.AffectedProjects.Contains(projectItems.Key))
                    {
                        continue;
                    }

                    ProjectInfo[] remainingProjects = edit.AffectedProjects
                        .Where(project => project != projectItems.Key)
                        .ToArray();
                    if (remainingProjects.Length == 0)
                    {
                        edits.RemoveAt(index);
                    }
                    else
                    {
                        edits[index] = edit with { AffectedProjects = remainingProjects };
                    }
                }
            }
        }

        var additions = fileChanges.Select(change => new PlannedFileAddition(
                change.Key,
                change.Value.Expected,
                change.Value.Changed,
                string.Join(Environment.NewLine, change.Value.Items.Select(item =>
                    $"<{item.ItemName} Include=\"{item.PackageId}\"{(item.Version is null ? "" : $" Version=\"{item.Version}\"")} />")),
                change.Value.Items.SelectMany(item => item.Projects).Distinct().ToList()))
            .ToList();

        edits = edits
            .GroupBy(edit => edit.Declaration)
            .Select(group => group.First() with { AffectedProjects = group.SelectMany(edit => edit.AffectedProjects).Distinct().ToList() })
            .ToList();

        return new PackageUpdatePlan(packageId, targetVersion, edits, notes) { Additions = additions };
    }

    private async Task<ProjectDeclarations> LocateAsync(
        string packageId,
        ProjectInfo project,
        IReadOnlyList<string> targetFrameworks,
        SemaphoreSlim throttle,
        CancellationToken cancellationToken)
    {
        var declarations = new HashSet<VersionDeclaration>();

        // Multi-targeted projects can declare versions per framework, so evaluate each framework in use.
        IReadOnlyList<string?> frameworks = targetFrameworks.Count > 0 ? [.. targetFrameworks] : [null];
        foreach (string? framework in frameworks)
        {
            ProjectEvaluation evaluation;
            await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                evaluation = await evaluator.EvaluateAsync(project.FilePath, framework, cancellationToken).ConfigureAwait(false);
            }
            catch (PackageSourceException ex)
            {
                return new ProjectDeclarations(project, [], ex.Message);
            }
            finally
            {
                throttle.Release();
            }

            if (evaluation.FindDeclaration(packageId) is { } declaration)
            {
                declarations.Add(declaration);
            }
        }

        return declarations.Count == 0
            ? new ProjectDeclarations(project, [], $"no version for {packageId} was found in the project's MSBuild files.")
            : new ProjectDeclarations(project, declarations, null);
    }

    private sealed record ProjectDeclarations(ProjectInfo Project, IReadOnlyCollection<VersionDeclaration> Declarations, string? Problem);

    private static bool IsPackage(EvaluatedPackageItem item, string packageId) =>
        string.Equals(item.Id, packageId, StringComparison.OrdinalIgnoreCase);
}

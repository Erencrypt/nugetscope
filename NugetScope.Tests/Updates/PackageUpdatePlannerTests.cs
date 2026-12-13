using NugetScope.Core.Analysis;
using NugetScope.Core.Solutions;
using NugetScope.Core.Updates;
using NugetScope.Tests.Support;

namespace NugetScope.Tests.Updates;

public sealed class PackageUpdatePlannerTests : IDisposable
{
    private readonly TempDirectory _repo = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Central_version_is_one_edit_that_lists_every_project_using_it()
    {
        string props = _repo.CreateFile("Directory.Packages.props", """
            <Project>
              <ItemGroup><PackageVersion Include="Newtonsoft.Json" Version="13.0.1" /></ItemGroup>
            </Project>
            """);
        ProjectInfo a = Project("A"), b = Project("B");
        var central = new ProjectEvaluation(
            UsesCentralPackageManagement: true,
            [new EvaluatedPackageItem("Newtonsoft.Json", null, null, "ignored.csproj")],
            [new EvaluatedPackageItem("Newtonsoft.Json", "13.0.1", null, props)]);
        var evaluator = new FakeProjectEvaluator().On(a.FilePath, central).On(b.FilePath, central);

        PackageUpdatePlan plan = await new PackageUpdatePlanner(evaluator)
            .PlanAsync(Package("Newtonsoft.Json", a, b), [a], "13.0.3", Ct);

        PlannedEdit edit = Assert.Single(plan.Edits);
        Assert.Equal(VersionDeclarationKind.PackageVersion, edit.Declaration.Kind);
        Assert.Equal(("13.0.1", "13.0.3"), (edit.OldValue, edit.NewValue));
        Assert.Equal([a, b], edit.AffectedProjects);
        Assert.Empty(plan.Notes);
    }

    [Fact]
    public async Task Property_versions_and_unreadable_projects_become_notes_instead_of_edits()
    {
        ProjectInfo a = Project("A", """
            <Project><ItemGroup><PackageReference Include="X" Version="$(XVersion)" /></ItemGroup></Project>
            """);
        ProjectInfo broken = Project("Broken");
        var evaluator = new FakeProjectEvaluator().On(a.FilePath, new ProjectEvaluation(
            false, [new EvaluatedPackageItem("X", "1.0.0", null, a.FilePath)], []));

        PackageUpdatePlan plan = await new PackageUpdatePlanner(evaluator)
            .PlanAsync(Package("X", a, broken), [a, broken], "2.0.0", Ct);

        Assert.False(plan.HasChanges);
        Assert.Equal(2, plan.Notes.Count);
        Assert.Contains(plan.Notes, n => n.Contains("$(XVersion)"));
        Assert.Contains(plan.Notes, n => n.StartsWith("Broken:"));
    }

    [Fact]
    public async Task Transitive_pin_adds_a_versioned_reference_and_applies_it()
    {
        const string original = "<Project>\r\n  <ItemGroup>\r\n    <PackageReference Include=\"Parent\" Version=\"1.0.0\" />\r\n  </ItemGroup>\r\n</Project>\r\n";
        ProjectInfo project = Project("Pin", original);
        var evaluator = new FakeProjectEvaluator().On(project.FilePath, new ProjectEvaluation(
            false,
            [new EvaluatedPackageItem("Parent", "1.0.0", null, project.FilePath)],
            []));

        PackageUpdatePlan plan = await new PackageUpdatePlanner(evaluator).PlanTransitivePinAsync(
            "Leaf", [project], new Dictionary<ProjectInfo, IReadOnlyList<string>> { [project] = ["net10.0"] }, "2.0.0", Ct);

        PlannedFileAddition addition = Assert.Single(plan.Additions);
        Assert.Contains("<PackageReference Include=\"Leaf\" Version=\"2.0.0\" />", addition.NewText);
        Assert.Contains("\r\n", addition.NewText);
        PackageUpdater.Apply(plan);

        Assert.Equal(addition.NewText, File.ReadAllText(project.FilePath));
    }

    [Fact]
    public async Task Transitive_pin_uses_the_central_version_file_when_CPM_is_enabled()
    {
        string props = _repo.CreateFile("Directory.Packages.props", "<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Parent\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n");
        ProjectInfo project = Project("CentralPin", "<Project>\n  <ItemGroup>\n    <PackageReference Include=\"Parent\" />\n  </ItemGroup>\n</Project>\n");
        var evaluator = new FakeProjectEvaluator().On(project.FilePath, new ProjectEvaluation(
            true,
            [new EvaluatedPackageItem("Parent", null, null, project.FilePath)],
            [new EvaluatedPackageItem("Parent", "1.0.0", null, props)]));

        PackageUpdatePlan plan = await new PackageUpdatePlanner(evaluator).PlanTransitivePinAsync(
            "Leaf", [project], new Dictionary<ProjectInfo, IReadOnlyList<string>> { [project] = ["net10.0"] }, "2.0.0", Ct);

        Assert.Equal(2, plan.Additions.Count);
        PackageUpdater.Apply(plan);

        Assert.Contains("<PackageReference Include=\"Leaf\" />", File.ReadAllText(project.FilePath));
        Assert.Contains("<PackageVersion Include=\"Leaf\" Version=\"2.0.0\" />", File.ReadAllText(props));
    }

    private ProjectInfo Project(string name, string content = "<Project />") =>
        new(name, _repo.CreateFile($"{name}/{name}.csproj", content), null);

    private static PackageSummary Package(string id, params ProjectInfo[] projects) =>
        new(id, projects.Select(p => new PackageUsage(p, ["net10.0"], "1.0.0", "1.0.0", IsTransitive: false)).ToList());
}

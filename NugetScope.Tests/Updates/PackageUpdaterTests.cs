using System.Text;
using NugetScope.Core.Updates;
using NugetScope.Tests.Support;

namespace NugetScope.Tests.Updates;

public sealed class PackageUpdaterTests : IDisposable
{
    private const string Csproj = "<Project>\r\n  <ItemGroup>\r\n    <PackageReference Include=\"X\" Version=\"1.0.0\" />\r\n  </ItemGroup>\r\n</Project>";

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    [Fact]
    public void Writes_only_the_new_version_and_keeps_the_bom()
    {
        string path = WriteWithBom("A.csproj", Csproj);

        PackageUpdater.Apply(Plan(path, oldValue: "1.0.0"));

        byte[] expected = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Csproj.Replace("1.0.0", "2.0.0"))];
        Assert.Equal(expected, File.ReadAllBytes(path));
    }

    [Fact]
    public void Applies_multiple_package_plans_to_the_same_file()
    {
        string content = "<Project><ItemGroup><PackageReference Include=\"X\" Version=\"1.0.0\" /><PackageReference Include=\"Y\" Version=\"1.0.0\" /></ItemGroup></Project>";
        string path = WriteWithBom("A.csproj", content);
        PackageUpdatePlan[] plans =
        [
            Plan(path, "X", "1.0.0", "2.0.0"),
            Plan(path, "Y", "1.0.0", "3.0.0"),
        ];

        PackageUpdater.Apply(plans);

        Assert.Equal(content.Replace("X\" Version=\"1.0.0", "X\" Version=\"2.0.0")
            .Replace("Y\" Version=\"1.0.0", "Y\" Version=\"3.0.0"), File.ReadAllText(path));
    }

    [Fact]
    public void Writes_nothing_when_a_file_in_any_package_plan_changed_since_preview()
    {
        string unchanged = WriteWithBom("A.csproj", "<Project><PackageReference Include=\"X\" Version=\"1.0.0\" /></Project>");
        string changed = WriteWithBom("B.csproj", "<Project><PackageReference Include=\"Y\" Version=\"1.5.0\" /></Project>");
        PackageUpdatePlan[] plans =
        [
            Plan(unchanged, "X", "1.0.0", "2.0.0"),
            Plan(changed, "Y", "1.0.0", "3.0.0"),
        ];

        Assert.Throws<PackageUpdateException>(() => PackageUpdater.Apply(plans));
        Assert.Contains("1.0.0", File.ReadAllText(unchanged));
    }

    [Fact]
    public void Writes_nothing_when_any_file_changed_since_the_plan()
    {
        string unchanged = WriteWithBom("A.csproj", Csproj);
        string changed = WriteWithBom("B.csproj", Csproj.Replace("1.0.0", "1.5.0"));
        var plan = new PackageUpdatePlan("X", "2.0.0", [Edit(unchanged, "1.0.0"), Edit(changed, "1.0.0")], []);

        Assert.Throws<PackageUpdateException>(() => PackageUpdater.Apply(plan));
        Assert.Contains("1.0.0", File.ReadAllText(unchanged));
    }

    [Fact]
    public void Does_not_overwrite_a_file_changed_since_a_package_item_addition_was_planned()
    {
        string path = WriteWithBom("A.csproj", "<Project />");
        string expected = File.ReadAllText(path);
        string planned = ProjectFilePackageAdder.Add(expected, "PackageReference", "Leaf", "2.0.0");
        var plan = new PackageUpdatePlan("Leaf", "2.0.0", [], [])
        {
            Additions = [new PlannedFileAddition(path, expected, planned, "<PackageReference Include=\"Leaf\" Version=\"2.0.0\" />", [])],
        };
        File.WriteAllText(path, "<Project><PropertyGroup /></Project>");

        Assert.Throws<PackageUpdateException>(() => PackageUpdater.Apply(plan));
        Assert.Equal("<Project><PropertyGroup /></Project>", File.ReadAllText(path));
    }

    private string WriteWithBom(string name, string content)
    {
        string path = Path.Combine(_repo.Path, name);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    private static PackageUpdatePlan Plan(string path, string oldValue) => new("X", "2.0.0", [Edit(path, oldValue)], []);

    private static PackageUpdatePlan Plan(string path, string packageId, string oldValue, string newValue) =>
        new(packageId, newValue, [new PlannedEdit(new VersionDeclaration(path, VersionDeclarationKind.PackageReference), oldValue, newValue, [])], []);

    private static PlannedEdit Edit(string path, string oldValue) =>
        new(new VersionDeclaration(path, VersionDeclarationKind.PackageReference), oldValue, "2.0.0", []);
}

using NugetScope.Core.Analysis;
using NugetScope.Core.Packages;
using NugetScope.Tui.Formatting;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace NugetScope.Tui.Dialogs;

/// <summary>Lets users choose several direct package references before planning one batch update.</summary>
internal sealed class BulkPackagePickerDialog : Dialog<IReadOnlyList<PackageSummary>>
{
    private readonly IReadOnlyList<PackageChoice> _choices;
    private readonly Button _cancelButton;

    public BulkPackagePickerDialog(IReadOnlyList<PackageSummary> packages, PackageChecks completedChecks)
    {
        _choices = packages.Select(package => new PackageChoice(package)
        {
            Selected = (package.Status & (PackageStatus.Outdated | PackageStatus.Mismatch)) != PackageStatus.None,
        }).ToList();

        Title = "Bulk update";
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);

        var description = new Label
        {
            Text = "Space toggles a package. Outdated and mismatched direct packages start selected.",
            Width = Dim.Fill(),
        };

        var table = new TableView
        {
            Y = Pos.Bottom(description) + 1,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            FullRowSelect = true,
            ViewportSettings = ViewportSettingsFlags.HasScrollBars,
        };
        var rows = new EnumerableTableSource<PackageChoice>(_choices, new Dictionary<string, Func<PackageChoice, object>>
        {
            ["Package"] = row => row.Package.Id,
            ["Version(s)"] = row => string.Join(", ", row.Package.ResolvedVersions),
            ["Latest"] = row => row.Package.LatestVersion ?? "",
            ["Status"] = row => StatusFormatter.FormatStatus(row.Package.Status, row.Package.HighestSeverity, completedChecks),
        });
        var checkboxRows = new CheckBoxTableSourceWrapperByObject<PackageChoice>(
            table,
            rows,
            row => row.Selected,
            (row, selected) => row.Selected = selected);
        table.Table = new PackageCheckboxTableSource(checkboxRows);
        table.Update();
        Add(description, table);

        var continueButton = new Button { Text = "_Continue" };
        _cancelButton = new Button { Text = "_Cancel" };
        AddButton(continueButton);
        AddButton(_cancelButton);

        Initialized += (_, _) => table.SetFocus();
    }

    protected override bool OnAccepting(CommandEventArgs args)
    {
        View? source = null;
        args.Context?.Source?.TryGetTarget(out source);

        if (source != _cancelButton)
        {
            Result = _choices.Where(choice => choice.Selected).Select(choice => choice.Package).ToList();
        }

        return base.OnAccepting(args);
    }

    private sealed class PackageChoice(PackageSummary package)
    {
        public PackageSummary Package { get; } = package;

        public bool Selected { get; set; }
    }

    private sealed class PackageCheckboxTableSource(ITableSource source) : ITableSource
    {
        public string[] ColumnNames
        {
            get
            {
                string[] columnNames = source.ColumnNames;
                columnNames[0] = "✓ ";
                return columnNames;
            }
        }

        public int Columns => source.Columns;

        public int Rows => source.Rows;

        public object this[int row, int column] => source[row, column];
    }
}

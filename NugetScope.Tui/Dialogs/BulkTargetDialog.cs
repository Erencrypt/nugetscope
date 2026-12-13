using NugetScope.Core.Updates;
using NugetScope.Tui.Updates;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace NugetScope.Tui.Dialogs;

/// <summary>
/// Shows the target version of every selected package at once. A policy (patch, minor, latest) fills in all
/// targets; Enter on a row picks one version by hand. Result is the packages that will be updated, or null if cancelled.
/// </summary>
internal sealed class BulkTargetDialog : Dialog<IReadOnlyList<BulkTarget>>
{
    private readonly IReadOnlyList<BulkTarget> _targets;
    private readonly Func<BulkTarget, string?> _pickVersion;
    private readonly TableView _table;
    private readonly Label _summary;
    private readonly Button _applyButton;
    private readonly Button _prereleaseButton;

    private UpdatePolicy _policy = UpdatePolicy.Minor;
    private bool _includePrerelease;

    /// <param name="pickVersion">Lets the user choose one version for a package; null when cancelled.</param>
    public BulkTargetDialog(IReadOnlyList<BulkTarget> targets, Func<BulkTarget, string?> pickVersion)
    {
        _targets = targets;
        _pickVersion = pickVersion;

        Title = "Bulk update targets";
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);

        Button patch = PolicyButton("_Patch", UpdatePolicy.Patch);
        Button minor = PolicyButton("_Minor", UpdatePolicy.Minor);
        Button latest = PolicyButton("_Latest", UpdatePolicy.Latest);
        minor.X = Pos.Right(patch) + 1;
        latest.X = Pos.Right(minor) + 1;

        _prereleaseButton = new Button { Text = PrereleaseText(), X = Pos.Right(latest) + 3 };
        _prereleaseButton.Accepting += (_, e) =>
        {
            _includePrerelease = !_includePrerelease;
            _prereleaseButton.Text = PrereleaseText();
            Recompute();
            e.Handled = true;
        };

        _summary = new Label { Y = Pos.Bottom(patch), Width = Dim.Fill() };

        _table = new TableView
        {
            Y = Pos.Bottom(_summary) + 1,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            FullRowSelect = true,
            ViewportSettings = ViewportSettingsFlags.HasScrollBars,
        };
        _table.Table = new EnumerableTableSource<BulkTarget>(_targets, new Dictionary<string, Func<BulkTarget, object>>
        {
            ["Package"] = row => row.Package.Id,
            ["Current"] = row => row.Current ?? "",
            ["Target"] = row => row.TargetText,
            ["Bump"] = row => row.Bump,
        });
        _table.Accepting += (_, e) =>
        {
            if (_table.Value?.SelectedCell.Y is not int index || index < 0 || index >= _targets.Count)
            {
                return;
            }

            e.Handled = true;
            BulkTarget row = _targets[index];
            string? picked = _pickVersion(row);
            if (picked is not null)
            {
                row.Target = picked;
                row.IsCustom = true;
                Refresh();
            }
        };

        Add(patch, minor, latest, _prereleaseButton, _summary, _table);

        AddButton(new Button { Text = "_Cancel" });
        _applyButton = new Button { Text = "_Apply" };
        AddButton(_applyButton);

        Recompute();
        Initialized += (_, _) => _table.SetFocus();
    }

    // Dialog<T> closes on any Accept. Only the Apply button sets a result; Enter in the table is handled by
    // the table's own Accepting handler (per-row picker) and must not close the dialog.
    protected override bool OnAccepting(CommandEventArgs args)
    {
        View? source = null;
        args.Context?.Source?.TryGetTarget(out source);

        if (source == _table)
        {
            return true;
        }

        if (source == _applyButton)
        {
            Result = _targets.Where(target => target.Target is not null).ToList();
        }

        return base.OnAccepting(args);
    }

    private Button PolicyButton(string text, UpdatePolicy policy)
    {
        var button = new Button { Text = text };
        button.Accepting += (_, e) =>
        {
            _policy = policy;
            Recompute();
            e.Handled = true;
        };
        return button;
    }

    private string PrereleaseText() => _includePrerelease ? "P_rerelease: on" : "P_rerelease: off";

    /// <summary>Applies the policy to every row that was not picked by hand.</summary>
    private void Recompute()
    {
        foreach (BulkTarget target in _targets.Where(target => !target.IsCustom))
        {
            target.Target = VersionPolicy.Pick(target.Versions.Versions, target.Current, _policy, _includePrerelease);
        }

        Refresh();
    }

    private void Refresh()
    {
        int patch = _targets.Count(t => t.Bump == "patch");
        int minor = _targets.Count(t => t.Bump == "minor");
        int major = _targets.Count(t => t.Bump == "major");
        int upToDate = _targets.Count(t => t.Target is null);

        _summary.Text = $"Policy: {_policy}. {patch} patch, {minor} minor, {major} major, {upToDate} up to date. Enter picks a version for one package.";
        _table.Update();
        _table.SetNeedsDraw();
    }
}

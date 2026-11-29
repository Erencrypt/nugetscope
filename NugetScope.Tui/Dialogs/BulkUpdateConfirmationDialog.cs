using NugetScope.Tui.Formatting;
using NugetScope.Tui.Views;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace NugetScope.Tui.Dialogs;

/// <summary>Scrollable confirmation for all edits in a bulk update.</summary>
internal sealed class BulkUpdateConfirmationDialog : Dialog<bool>
{
    private readonly Button _updateButton;

    public BulkUpdateConfirmationDialog(IReadOnlyList<DetailLine> lines)
    {
        Title = "Confirm bulk update";
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);

        var pane = new DetailPane { Width = Dim.Fill(), Height = Dim.Fill(), BorderStyle = LineStyle.None };
        pane.ShowLines(lines);
        Add(pane);

        _updateButton = new Button { Text = "_Update" };
        AddButton(_updateButton);
        AddButton(new Button { Text = "_Cancel" });
        Initialized += (_, _) => pane.FocusList();
    }

    protected override bool OnAccepting(CommandEventArgs args)
    {
        View? source = null;
        args.Context?.Source?.TryGetTarget(out source);

        if (source == _updateButton)
        {
            Result = true;
        }

        return base.OnAccepting(args);
    }
}
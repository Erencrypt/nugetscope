using NugetScope.Core.Analysis;
using NugetScope.Core.Packages;
using NugetScope.Core.Scanning;
using NugetScope.Core.Solutions;
using NugetScope.Core.Unused;
using NugetScope.Tui.Dialogs;
using NugetScope.Tui.Export;
using NugetScope.Tui.Formatting;
using NugetScope.Tui.State;
using NugetScope.Tui.Threading;
using NugetScope.Tui.Updates;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace NugetScope.Tui.Views;

internal sealed class MainWindow : Window
{
    private readonly IApplication _app;
    private readonly SolutionScanner _scanner;
    private readonly string _solutionPath;
    private readonly PackageUpdateFlow _updateFlow;
    private readonly UnusedPackageDetector _unusedDetector;

    private readonly DashboardState _state = new();
    private readonly Tabs _tabs;
    private readonly IReadOnlyList<PackagePage> _pages;

    private CancellationTokenSource? _loadCancellation;
    private bool _tabHeadersStale;
    private readonly TextSpinner _spinner;
    private string _headerText = "";
    private string _summaryText = "";
    private bool _isLoading;
    private bool _isUpdating;
    private bool _checkingUnused;
    private string? _busyText;

    public MainWindow(
        IApplication app,
        SolutionScanner scanner,
        PackageUpdateFlow updateFlow,
        UnusedPackageDetector unusedDetector,
        string solutionPath)
    {
        _app = app;
        _scanner = scanner;
        _updateFlow = updateFlow;
        _unusedDetector = unusedDetector;
        _solutionPath = solutionPath;

        // A SpinnerView can't sit inside a border title, so the title text carries the spinner frame.
        _spinner = new TextSpinner(app);
        _spinner.Changed += (_, _) => UpdateTitle();

        HeaderText = Path.GetFileName(solutionPath);

        // Only the top border line, which carries the title; the tabs frame already outlines the content.
        Border.Thickness = new Thickness(0, 1, 0, 0);

        _pages = Enum.GetValues<PackageStatusFilter>().Select(status => new PackagePage(_state, status)).ToList();

        MenuBar menuBar = CreateMenuBar();
        StatusBar statusBar = CreateStatusBar();

        _tabs = new Tabs { X = 0, Y = Pos.Bottom(menuBar), Width = Dim.Fill(), Height = Dim.Fill(statusBar) };
        _tabs.Add([.. _pages]);

        // Tabs gives each page a 1-cell left/right/bottom border (no setting for it); keep only the header rows on top.
        // Verified to survive tab switches, reloads and resizes, with navigation unchanged.
        foreach (PackagePage page in _pages)
        {
            page.Border.Thickness = page.Border.Thickness with { Left = 0, Right = 0, Bottom = 0 };
            IgnoreUpOnTabHeader(page);
            page.UpdateRequested += (_, _) => StartUpdate();
        }

        // Tabs binds Up to "previous tab". Without it, Up falls through to Terminal.Gui's app-wide Up
        // (previous tab stop), so Up on the table's top row goes to the search field.
        _tabs.KeyBindings.Remove(Key.CursorUp);

        Add(menuBar, _tabs, statusBar);
        KeepTabHeadersInSync();

        Initialized += (_, _) =>
        {
            _tabs.Value = _pages[0];
            _pages[0].FocusTable();
            StartLoad();
        };
    }

    // Solution summary and loading status live in the window's top border title.
    private string HeaderText
    {
        set
        {
            _headerText = value;
            UpdateTitle();
        }
    }

    private PackagePage CurrentPage => _tabs.Value as PackagePage ?? _pages[0];

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _loadCancellation?.Cancel();
            _loadCancellation?.Dispose();
            _spinner.Dispose();
        }

        base.Dispose(disposing);
    }

    private void UpdateTitle() =>
        Title = _spinner.IsSpinning
            ? $"nugetscope {_spinner.Frame} {_headerText}"
            : $"nugetscope - {_headerText}";


    // A tab header binds Up itself and forwards it to Tabs ("previous tab"). Up on a header should do nothing,
    // so consume it there. The header view is created lazily, hence the SubViewAdded hook.
    private static void IgnoreUpOnTabHeader(View page)
    {
        if (page.Border.View is not BorderView border)
        {
            return;
        }

        if (border.TitleView is { } existing)
        {
            ConsumeUp(existing);
        }

        border.SubViewAdded += (_, e) =>
        {
            if (e.SubView is TitleView header)
            {
                ConsumeUp(header);
            }
        };

        static void ConsumeUp(View header) => header.KeyDown += (_, key) =>
        {
            if (key == Key.CursorUp)
            {
                key.Handled = true;
            }
        };
    }

    // Tabs positions its headers before the pages re-measure their titles, so after a title (count) changes the
    // headers keep the old widths until the next layout, leaving artifacts. Lay Tabs out once more when that happens.
    private void KeepTabHeadersInSync()
    {
        foreach (PackagePage page in _pages)
        {
            page.TitleChanged += (_, _) => _tabHeadersStale = true;
        }

        _tabs.SubViewsLaidOut += (_, _) =>
        {
            if (!_tabHeadersStale)
            {
                return;
            }

            _tabHeadersStale = false;
            _tabs.SetNeedsLayout();
            _tabs.Layout();
        };
    }

    private MenuBar CreateMenuBar() => new(
    [
        new MenuBarItem("_File",
        [
            new MenuItem("_Reload", "Scan the solution again", StartLoad, Key.F5),
            new MenuItem("_Problems", "Show restore and scan problems", ShowProblems, Key.P.WithCtrl),
            new MenuItem("_Export report...", "Save the scan results as a Markdown report", () => MarkdownExport.Run(_app, _state, _solutionPath), Key.S.WithCtrl)
            {
                BindKeyToApplication = true,
            },
            new MenuItem("_Quit", "Exit nugetscope", RequestStop, Key.Q.WithCtrl),
        ]),
        new MenuBarItem("_Package",
        [
            new MenuItem("_Update...", "Update the selected package, after confirming the exact changes", StartUpdate, Key.U.WithCtrl),
            new MenuItem("_Bulk update...", "Select packages, then review all file edits once", StartBulkUpdate, Key.B.WithCtrl)
            {
                BindKeyToApplication = true,
            },
        ]),
        new MenuBarItem("_View",
        [
            new MenuItem("_Search", "Search this tab", () => CurrentPage.FocusSearch(), Key.F.WithCtrl),
            new MenuItem("_Details", "Focus the details, or go back to the list", () => CurrentPage.ToggleDetailsFocus(), Key.O.WithCtrl),
            new MenuItem("_Group", "Switch between by package and by project", _state.ToggleGrouping, Key.G.WithCtrl),
            // Keys of menu-only items fire app-wide only with BindKeyToApplication (the others come from the status bar).
            new MenuItem("_Transitive packages", "Show or hide transitive packages", ToggleTransitive, Key.T.WithCtrl)
            {
                BindKeyToApplication = true,
            },
            new MenuItem("_Next tab", "Select the next tab", SelectNextTab, Key.F3) { BindKeyToApplication = true },
            .. _pages.Select(page => new MenuItem(
                StatusFormatter.Describe(page.Status),
                $"Show the {StatusFormatter.Describe(page.Status)} tab",
                () => SelectPage(page),
                Key.Empty)),
        ]),
        new MenuBarItem("_Help",
        [
            new MenuItem("_Keys and statuses", "Keys, navigation and what each status means", ShowHelp, Key.F1) { BindKeyToApplication = true },
        ]),
    ]);

    private StatusBar CreateStatusBar() => new(
    [
        new Shortcut(Key.F5, "Reload", StartLoad),
        new Shortcut(Key.F.WithCtrl, "Search", () => CurrentPage.FocusSearch()),
        new Shortcut(Key.U.WithCtrl, "Update", StartUpdate),
        new Shortcut(Key.B.WithCtrl, "Bulk", StartBulkUpdate),
        new Shortcut(Key.G.WithCtrl, "Group", _state.ToggleGrouping),
        new Shortcut(Key.P.WithCtrl, "Problems", ShowProblems),
        new Shortcut(Key.O.WithCtrl, "Details", () => CurrentPage.ToggleDetailsFocus()),
        new Shortcut(Key.Q.WithCtrl, "Quit", RequestStop),
    ]);

    private void SelectNextTab() => SelectPage(_pages[(_pages.ToList().IndexOf(CurrentPage) + 1) % _pages.Count]);

    private void SelectPage(PackagePage page)
    {
        _tabs.Value = page;
        page.FocusTable();
    }

    // Must be called on the UI thread. Cancels any scan still in flight.
    private void StartLoad()
    {
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = new CancellationTokenSource();

        _ = LoadAsync(_state.ShowTransitive, _loadCancellation.Token);
    }

    // The first time transitive packages are shown, the scan has to run again with them included.
    private void ToggleTransitive()
    {
        if (_state.ToggleTransitive() || (_isLoading && _state.ShowTransitive))
        {
            StartLoad();
        }
    }

    private async Task LoadAsync(bool includeTransitive, CancellationToken cancellationToken)
    {
        var options = PackageScanOptions.Default with { IncludeTransitive = includeTransitive };
        SetLoading(ScanStage.ReadingSolution);
        var progress = new UiProgress<ScanStage>(_app, SetLoading);

        try
        {
            // Task.Run keeps the CLI work and JSON parsing off the UI thread entirely.
            SolutionScan scan = await Task.Run(
                    () => _scanner.ScanAsync(_solutionPath, options, progress, cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);

            OnUiThread(cancellationToken, () => ShowScan(scan, includeTransitive, cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Superseded by a newer load or the window closed.
        }
        catch (Exception ex)
        {
            // Includes SolutionLoadException/PackageSourceException; never let a fire-and-forget task fail silently.
            OnUiThread(cancellationToken, () => ShowError(ex.Message));
        }
    }

    private void OnUiThread(CancellationToken cancellationToken, Action action) =>
        _app.Invoke(() =>
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                action();
            }
        });

    private void SetLoading(ScanStage stage)
    {
        _isLoading = true;
        _checkingUnused = false; // A check still running belongs to the previous scan and was cancelled.
        _spinner.Start();
        HeaderText = stage switch
        {
            ScanStage.ReadingSolution => "Reading solution...",
            ScanStage.Restoring => "Restoring packages...",
            ScanStage.ListingPackages => "Listing packages and checking for updates, deprecations and vulnerabilities...",
            _ => "Loading...",
        };
    }

    private void ShowScan(SolutionScan scan, bool includesTransitive, CancellationToken cancellationToken)
    {
        _isLoading = false;
        _spinner.Stop();
        _state.Load(scan, includesTransitive);

        int packageCount = _state.Packages.Count;
        int failedProjects = scan.Packages.Projects.Count(p => p.HasErrors);

        _summaryText = string.Join(" | ", new[]
        {
            scan.Solution.Name,
            $"{scan.Solution.Projects.Count} projects",
            $"{packageCount} packages",
            failedProjects > 0 ? $"{failedProjects} project(s) with errors (Ctrl+P)" : "",
        }.Where(part => part.Length > 0));

        if (packageCount == 0)
        {
            _pages[0].ShowLines(ProblemsFormatter.Count(scan.Packages) > 0
                ? ProblemsFormatter.Format(scan.Packages)
                : [new DetailLine("No package references found.")]);
        }

        StartUnusedCheck(scan, cancellationToken);
    }

    // The possibly-unused check runs after the scan: the dashboard is usable meanwhile and results fill in when ready.
    // A reload cancels it together with the scan.
    private void StartUnusedCheck(SolutionScan scan, CancellationToken cancellationToken)
    {
        _checkingUnused = true;
        RefreshHeader();
        _ = CheckUnusedAsync(scan, cancellationToken);
    }

    private async Task CheckUnusedAsync(SolutionScan scan, CancellationToken cancellationToken)
    {
        UnusedPackageReport report;
        try
        {
            report = await Task.Run(() => _unusedDetector.DetectAsync(scan.Packages, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return; // Superseded by a newer scan.
        }
        catch (Exception ex)
        {
            // Never fail silently: every project is reported as skipped, with the reason (Ctrl+P).
            report = new UnusedPackageReport(
                new Dictionary<ProjectInfo, IReadOnlySet<string>>(),
                scan.Packages.Projects.ToDictionary(p => p.Project, _ => ex.Message));
        }

        OnUiThread(cancellationToken, () =>
        {
            _checkingUnused = false;
            _state.SetUnused(report);
            RefreshHeader();
        });
    }

    private void ShowError(string message)
    {
        _isLoading = false;
        _checkingUnused = false;
        _spinner.Stop();
        _state.Clear();
        HeaderText = _summaryText = "Scan failed. Press F5 to retry.";

        _pages[0].ShowMessage(message);
    }

    // The flow runs in the background and shows its own dialogs; a successful update rescans (and restores).
    private void StartUpdate()
    {
        if (_isLoading || _isUpdating)
        {
            MessageBox.Query(_app, "Update", "Wait for the current scan or update to finish.", "_OK");
            return;
        }

        if (CurrentPage.SelectedRow is not { Package: { } package } row)
        {
            MessageBox.Query(_app, "Update", "Select a package to update.", "_OK");
            return;
        }

        if (row.UpdateProjects.Count == 0)
        {
            if (!package.IsTransitiveOnly || !package.Status.HasFlag(PackageStatus.Vulnerable))
            {
                MessageBox.Query(_app, "Update", $"{package.Id} is only a transitive dependency here.", "_OK");
                return;
            }

            StartTransitivePin(package);
            return;
        }

        _isUpdating = true;
        _ = UpdateAsync(package, row.UpdateProjects);
    }

    private void StartTransitivePin(PackageSummary package)
    {
        IReadOnlyCollection<ProjectInfo> projects = package.Usages
            .Where(usage => usage.IsTransitive && usage.IsVulnerable)
            .Select(usage => usage.Project)
            .Distinct()
            .ToList();
        var targetFrameworks = package.Usages
            .Where(usage => usage.IsTransitive && usage.IsVulnerable)
            .GroupBy(usage => usage.Project)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)group.SelectMany(usage => usage.TargetFrameworks)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList());

        var owners = package.Usages
            .Where(usage => usage.IsTransitive && usage.IsVulnerable)
            .SelectMany(usage => usage.DependencyPaths.Select(path => (usage.Project, OwnerId: path.PackageIds.FirstOrDefault())))
            .Where(path => path.OwnerId is not null)
            .Select(path => _state.Packages.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, path.OwnerId, StringComparison.OrdinalIgnoreCase)
                && candidate.Usages.Any(usage => usage.Project == path.Project && !usage.IsTransitive)))
            .OfType<PackageSummary>()
            .Distinct()
            .ToList();
        PackageSummary? ownerWithUpdate = _state.CompletedChecks.HasFlag(PackageChecks.Outdated)
            ? owners.FirstOrDefault(owner => owner.Status.HasFlag(PackageStatus.Outdated))
            : null;

        if (ownerWithUpdate is not null)
        {
            IReadOnlyList<ProjectInfo> ownerProjects = ownerWithUpdate.Usages
                .Where(usage => !usage.IsTransitive)
                .Select(usage => usage.Project)
                .Distinct()
                .ToList();
            int? choice = MessageBox.Query(
                _app,
                "Vulnerable transitive package",
                $"{ownerWithUpdate.Id} has a newer version available and brings in vulnerable {package.Id}. Updating the parent is the preferred first step.",
                "_Update parent",
                "_Pin transitive package",
                "_Cancel");

            if (choice == 0)
            {
                _isUpdating = true;
                _ = UpdateAsync(ownerWithUpdate, ownerProjects);
                return;
            }

            if (choice != 1)
            {
                return;
            }
        }
        else
        {
            string checkNote = _state.CompletedChecks.HasFlag(PackageChecks.Outdated)
                ? "No newer owner package version was found, or its dependency path could not be determined."
                : "Owner package update availability is unknown because the outdated check did not complete.";
            int? choice = MessageBox.Query(
                _app,
                "Pin vulnerable transitive package",
                $"{checkNote}\nAdd {package.Id} as a direct reference to pin a selected version? This can affect dependency compatibility; review the file changes before applying.",
                "_Pin transitive package",
                "_Cancel");

            if (choice != 0)
            {
                return;
            }
        }

        _isUpdating = true;
        _ = PinTransitiveAsync(package, projects, targetFrameworks);
    }

    private void StartBulkUpdate()
    {
        if (_isLoading || _isUpdating)
        {
            MessageBox.Query(_app, "Bulk update", "Wait for the current scan or update to finish.", "_OK");
            return;
        }

        List<PackageSummary> packages = _state.Packages
            .Where(package => package.Usages.Any(usage => !usage.IsTransitive))
            .OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (packages.Count == 0)
        {
            MessageBox.Query(_app, "Bulk update", "No direct package references are available to update.", "_OK");
            return;
        }

        _isUpdating = true;
        _ = BulkUpdateAsync(packages, _state.CompletedChecks);
    }

    private async Task UpdateAsync(PackageSummary package, IReadOnlyList<ProjectInfo> projects)
    {
        string solutionDirectory = Path.GetDirectoryName(Path.GetFullPath(_solutionPath))!;
        bool applied = await Task.Run(() => _updateFlow.RunAsync(package, projects, solutionDirectory, SetBusy)).ConfigureAwait(false);

        _app.Invoke(() =>
        {
            _isUpdating = false;
            if (applied)
            {
                StartLoad();
            }
        });
    }

    private async Task PinTransitiveAsync(
        PackageSummary package,
        IReadOnlyCollection<ProjectInfo> projects,
        IReadOnlyDictionary<ProjectInfo, IReadOnlyList<string>> targetFrameworks)
    {
        string solutionDirectory = Path.GetDirectoryName(Path.GetFullPath(_solutionPath))!;
        bool applied = await Task.Run(() => _updateFlow.RunTransitivePinAsync(
                package, projects, targetFrameworks, solutionDirectory, SetBusy))
            .ConfigureAwait(false);

        _app.Invoke(() =>
        {
            _isUpdating = false;
            if (applied)
            {
                StartLoad();
            }
        });
    }

    private async Task BulkUpdateAsync(IReadOnlyList<PackageSummary> packages, PackageChecks completedChecks)
    {
        string solutionDirectory = Path.GetDirectoryName(Path.GetFullPath(_solutionPath))!;
        bool applied = await Task.Run(() => _updateFlow.RunBulkAsync(packages, completedChecks, solutionDirectory, SetBusy))
            .ConfigureAwait(false);

        _app.Invoke(() =>
        {
            _isUpdating = false;
            if (applied)
            {
                StartLoad();
            }
        });
    }

    // Busy text with the spinner, or back to the solution summary when null.
    private void SetBusy(string? text)
    {
        _busyText = text;
        RefreshHeader();
    }

    // After a scan: an update's busy text wins, then the unused check's progress, then the plain summary.
    private void RefreshHeader()
    {
        string? activity = _busyText ?? (_checkingUnused ? $"{_summaryText} | checking for unused packages..." : null);

        if (activity is null)
        {
            _spinner.Stop();
            HeaderText = _summaryText;
        }
        else
        {
            _spinner.Start();
            HeaderText = activity;
        }
    }

    private void ShowHelp() => LinesDialog.Show(_app, "Help", HelpFormatter.Format());

    private void ShowProblems()
    {
        IReadOnlyList<DetailLine> lines = _state.Scan is null
            ? [new DetailLine("No scan results yet.")]
            : ProblemsFormatter.Format(_state.Scan.Packages, _state.Unused?.Skipped);
        LinesDialog.Show(_app, "Problems", lines);
    }
}

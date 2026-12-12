using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XcpNgCenter.Shell.Services;

namespace XcpNgCenter.Shell.ViewModels;

public sealed partial class InventoryViewModel : ObservableObject
{
    private readonly InventoryMode _mode;
    private readonly IEnumerable<InfraTreeNode> _roots;
    private readonly ShellAppSettings _settings;
    private readonly Action<InventoryRow> _open;
    private InventoryRow[] _all = [];
    private CancellationTokenSource? _stop;

    public InventoryViewModel(InventoryMode mode, IEnumerable<InfraTreeNode> roots,
        ShellAppSettings settings, Action<InventoryRow> open)
    {
        _mode = mode;
        _roots = roots;
        _settings = settings;
        _open = open;
        Refresh();
    }

    public bool Bulk => _mode == InventoryMode.Bulk;
    public bool Health => _mode == InventoryMode.Health;
    public string Heading => Bulk ? "Bulk VM actions" : Health ? "Host and storage health" : "Search infrastructure";
    public string Help => Bulk ? "Select VMs across pools. Actions run one at a time. Unavailable actions are skipped."
        : Health ? "Cached data · Review unavailable metrics, connection issues or usage of 90% and above."
        : "Find pools, hosts, VMs, storage and networks. Star a VM or host for quick access.";
    public IReadOnlyList<string> Operations { get; } = ["Start", "Shut down", "Reboot"];

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private bool _onlyFavorites;
    [ObservableProperty] private bool _onlyIssues;
    [ObservableProperty] private InventoryRow[] _rows = [];
    [ObservableProperty] private InventoryRow? _current;
    [ObservableProperty] private int _operationIndex;
    [ObservableProperty] private bool _running;
    [ObservableProperty] private int _completed;
    [ObservableProperty] private int _total;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private int _selectedCount;
    [ObservableProperty] private string _count = "";
    [ObservableProperty] private string _emptyMessage = "";

    partial void OnQueryChanged(string value) => Filter();
    partial void OnOnlyFavoritesChanged(bool value) => Filter();
    partial void OnOnlyIssuesChanged(bool value) => Filter();

    [RelayCommand]
    private void Refresh()
    {
        if (Running) return;
        var selected = _all.Where(r => r.Selected).Select(r => (r.Connection, r.Uuid)).ToHashSet();
        foreach (var row in _all) row.PropertyChanged -= RowChanged;
        _all = InventoryRow.Read(_roots, _mode).ToArray();
        foreach (var row in _all)
        {
            row.Favorite = row.FavoriteKey is { } key && _settings.IsFavorite(key);
            row.Selected = selected.Contains((row.Connection, row.Uuid));
            row.PropertyChanged += RowChanged;
        }
        SelectedCount = _all.Count(r => r.Selected);
        Status = Health ? $"Updated at {DateTime.Now:T}" : "";
        Filter();
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(InventoryRow.Selected) && sender is InventoryRow item)
            SelectedCount += item.Selected ? 1 : -1;
    }

    private void Filter()
    {
        var text = Query.Trim();
        Rows = _all.Where(row => (!OnlyFavorites || row.Favorite) && (!OnlyIssues || row.NeedsAttention)
                && (text.Length == 0 || row.Matches(text)))
            .OrderByDescending(row => Health ? row.NeedsAttention : row.Favorite).ToArray();
        Count = Health ? $"{Rows.Length} shown · {Rows.Count(r => r.NeedsAttention)} to review" : $"{Rows.Length} shown";
        EmptyMessage = Rows.Length != 0 ? "" : _all.Length == 0 ? "Connect to a server and refresh to load inventory."
            : OnlyFavorites ? "No matching favorites. Clear the filter and star a VM or host."
            : OnlyIssues && text.Length == 0 ? "No current warnings." : "No matches. Try another name or clear the filters.";
        Current = Rows.FirstOrDefault();
    }

    [RelayCommand]
    private void Favorite(InventoryRow row)
    {
        if (row.FavoriteKey is not { } key) return;
        try
        {
            _settings.SetFavorite(key, !row.Favorite);
            foreach (var item in _all.Where(r => r.FavoriteKey == key)) item.Favorite = _settings.IsFavorite(key);
            Filter();
        }
        catch (Exception) { Status = "Could not save favorites. Check your profile folder permissions."; }
    }

    [RelayCommand]
    private void Open()
    {
        if (!Bulk && Current != null) _open(Current);
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var row in _all) row.Selected = false;
    }

    [RelayCommand]
    private void Stop()
    {
        _stop?.Cancel();
        Status = "Stopping after the active VM action finishes…";
    }

    internal static string DescribeSelection(IReadOnlyList<InventoryRow> rows)
    {
        const int previewCount = 10;
        static string Label(string text) =>
            (text.Length > 80 ? text[..79] + "…" : text).Replace('\r', ' ').Replace('\n', ' ');

        var preview = string.Join("\n", rows.Take(previewCount).Select(row =>
            $"{Label(row.Scope)}   /   {Label(row.Title)}  ·  {Label(IdentifierPrivacy.Uuid(row.Uuid))}"));
        return rows.Count <= previewCount ? preview : $"{preview}\nand {rows.Count - previewCount} more";
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (Running || OperationIndex < 0 || OperationIndex >= Operations.Count) return;
        var rows = _all.Where(row => row.Selected).ToArray();
        if (rows.Length == 0) { Status = "Select at least one VM."; return; }
        if (IdentifierPrivacy.HideVmNames)
        {
            Status = "Show VM names in Settings before confirming bulk actions.";
            return;
        }
        var operation = (BulkVmOperations.Operation)OperationIndex;
        var eligible = rows.Count(row => row.CurrentVm() is { } vm && BulkVmOperations.Allowed(vm, operation));
        if (eligible == 0)
        {
            Status = "None of the selected VMs currently allow this action. Refresh or choose another operation.";
            return;
        }
        var label = Operations[OperationIndex];
        var hidden = rows.Length - Rows.Count(row => row.Selected);
        var names = DescribeSelection(rows);
        var confirm = await ShellConfirmPrompt.ConfirmAsync(new ShellConfirmRequest
        {
            Title = $"{label} {rows.Length} selected VM(s)?",
            Message = $"{eligible} of {rows.Length} currently eligible.\n" + (hidden > 0 ? $"{hidden} selected VM(s) are outside the current filter.\n\n" : "") +
                (operation == BulkVmOperations.Operation.Start ? "Only halted VMs will start."
                    : "This interrupts running workloads. Only clean guest operations will be requested.") + "\n\n" + names,
            AcceptLabel = label
        });
        if (!confirm) return;
        Running = true;
        using var stop = _stop = new CancellationTokenSource();
        Completed = 0;
        Total = rows.Length;
        foreach (var row in _all) row.Outcome = "";
        Query = "";
        Status = $"{label} · 0 of {Total}";
        try
        {
            var success = await BulkVmOperations.RunAsync(rows, operation, row => row.CurrentVm(),
                (vm, op) => ShellActionRunner.RunAndWaitAsync(BulkVmOperations.Create(vm, op)),
                count => { Completed = count; Status = $"{label} · {count} of {Total}"; }, stop.Token);
            Status = $"{success} completed · {Completed - success} failed or skipped · {Total - Completed} not started";
            ClearSelection();
        }
        finally { _stop = null; Running = false; }
    }
}

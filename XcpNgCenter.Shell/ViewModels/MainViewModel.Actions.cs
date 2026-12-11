using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XenAdmin;
using XenAdmin.Actions;
using XenAdmin.Actions.HostActions;
using XenAdmin.Actions.VMActions;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.Views;
using Task = System.Threading.Tasks.Task;

namespace XcpNgCenter.Shell.ViewModels;

public partial class MainViewModel
{
    private readonly Dictionary<ActionBase, ActionLogRow> _logRows = new();
    private Window? _consolePopOut;

    public ObservableCollection<ActionLogRow> ActionLogRows { get; } = new();

    public bool HasActionLogRows => ActionLogRows.Count > 0;

    [ObservableProperty]
    private string _actionStatusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowVmActionBar))]
    [NotifyPropertyChangedFor(nameof(CanStartVm))]
    [NotifyPropertyChangedFor(nameof(CanShutdownVm))]
    [NotifyPropertyChangedFor(nameof(CanRebootVm))]
    [NotifyPropertyChangedFor(nameof(CanSuspendVm))]
    [NotifyPropertyChangedFor(nameof(CanResumeVm))]
    [NotifyPropertyChangedFor(nameof(CanPauseVm))]
    [NotifyPropertyChangedFor(nameof(CanUnpauseVm))]
    [NotifyPropertyChangedFor(nameof(ShowSuspendToggle))]
    [NotifyPropertyChangedFor(nameof(SuspendToggleLabel))]
    [NotifyPropertyChangedFor(nameof(ShowPauseToggle))]
    [NotifyPropertyChangedFor(nameof(PauseToggleLabel))]
    [NotifyPropertyChangedFor(nameof(CanForceShutdownVm))]
    [NotifyPropertyChangedFor(nameof(CanForceRebootVm))]
    [NotifyPropertyChangedFor(nameof(CanEditVm))]
    [NotifyPropertyChangedFor(nameof(CanCloneVm))]
    [NotifyPropertyChangedFor(nameof(CanCopyVm))]
    [NotifyPropertyChangedFor(nameof(CanExportVm))]
    [NotifyPropertyChangedFor(nameof(CanMigrateVm))]
    [NotifyPropertyChangedFor(nameof(CanCrossPoolMigrateVm))]
    [NotifyPropertyChangedFor(nameof(CanMoveVm))]
    [NotifyPropertyChangedFor(nameof(CanDeleteVm))]
    [NotifyPropertyChangedFor(nameof(CanAttachIso))]
    [NotifyPropertyChangedFor(nameof(CanEjectIso))]
    [NotifyPropertyChangedFor(nameof(ShowConsoleIsoBar))]
    [NotifyPropertyChangedFor(nameof(CanOpenRdp))]
    [NotifyPropertyChangedFor(nameof(ShowPoolStorageActions))]
    [NotifyPropertyChangedFor(nameof(CanImportExportVm))]
    [NotifyCanExecuteChangedFor(nameof(StartVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShutdownVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(ForceShutdownVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(RebootVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(ForceRebootVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(SuspendVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResumeVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(PauseVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(UnpauseVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(ToggleSuspendVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(TogglePauseVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(EditVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(CloneVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(MigrateVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(CrossPoolMigrateVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteVmCommand))]
    [NotifyCanExecuteChangedFor(nameof(AttachIsoCommand))]
    [NotifyCanExecuteChangedFor(nameof(EjectIsoCommand))]
    [NotifyCanExecuteChangedFor(nameof(ApplyConsoleIsoCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenRdpCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportExportVmCommand))]
    private VM? _selectedVm;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHostContextActions))]
    [NotifyPropertyChangedFor(nameof(CanRebootHost))]
    [NotifyPropertyChangedFor(nameof(CanShutdownHost))]
    [NotifyPropertyChangedFor(nameof(CanRestartToolstack))]
    [NotifyPropertyChangedFor(nameof(CanEnterMaintenanceMode))]
    [NotifyPropertyChangedFor(nameof(CanExitMaintenanceMode))]
    [NotifyPropertyChangedFor(nameof(CanPowerOnHost))]
    [NotifyPropertyChangedFor(nameof(CanEditHost))]
    [NotifyCanExecuteChangedFor(nameof(RebootHostCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShutdownHostCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestartToolstackCommand))]
    [NotifyCanExecuteChangedFor(nameof(EnterMaintenanceModeCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExitMaintenanceModeCommand))]
    [NotifyCanExecuteChangedFor(nameof(PowerOnHostCommand))]
    [NotifyCanExecuteChangedFor(nameof(EditHostCommand))]
    private Host? _selectedHost;

    [ObservableProperty]
    private bool _isConsolePoppedOut;

    private bool _suppressConsoleIsoSelection;
    private readonly ConsoleIsoSelection _consoleIsoSelection = new();

    public ObservableCollection<IsoOption> ConsoleIsoOptions { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyConsoleIsoCommand))]
    private IsoOption? _selectedConsoleIso;

    [ObservableProperty]
    private string _attachedIsoLabel = "Empty — no ISO inserted";

    [ObservableProperty]
    private bool _hasConsoleIsoOptions;

    public bool ShowVmActionBar => SelectedVm != null;

    public bool ShowConsoleIsoBar => SelectedVm != null;

    public bool ShowPoolStorageActions => SelectedConnection is { IsConnected: true };

    public bool CanStartVm => SelectedVm?.power_state is vm_power_state.Halted or vm_power_state.Suspended;

    public bool CanShutdownVm => SelectedVm?.power_state == vm_power_state.Running;

    public bool CanRebootVm => SelectedVm?.power_state == vm_power_state.Running;

    public bool CanSuspendVm => SelectedVm?.power_state == vm_power_state.Running;

    public bool CanResumeVm => SelectedVm?.power_state == vm_power_state.Suspended;

    public bool CanPauseVm => SelectedVm?.power_state == vm_power_state.Running;

    public bool CanUnpauseVm => SelectedVm?.power_state == vm_power_state.Paused;

    /// <summary>Single toolbar control that Suspends when running or Resumes when suspended.</summary>
    public bool ShowSuspendToggle => CanSuspendVm || CanResumeVm;

    public string SuspendToggleLabel => CanResumeVm ? "Resume" : "Suspend";

    /// <summary>Single toolbar control that Pauses when running or Unpauses when paused.</summary>
    public bool ShowPauseToggle => CanPauseVm || CanUnpauseVm;

    public string PauseToggleLabel => CanUnpauseVm ? "Unpause" : "Pause";

    public bool CanForceShutdownVm =>
        SelectedVm?.power_state is vm_power_state.Running or vm_power_state.Paused or vm_power_state.Suspended;

    public bool CanForceRebootVm =>
        SelectedVm?.power_state is vm_power_state.Running or vm_power_state.Paused;

    public bool CanEditVm => SelectedVm != null;

    public bool CanCloneVm =>
        SelectedVm is { is_a_template: false, Locked: false, allowed_operations: { } ops }
        && ops.Contains(vm_operations.clone);

    public bool CanCopyVm =>
        SelectedVm is { is_a_template: false, Locked: false, power_state: not vm_power_state.Suspended, allowed_operations: { } ops }
        && (ops.Contains(vm_operations.copy) || ops.Contains(vm_operations.clone));

    public bool CanExportVm =>
        SelectedVm != null && VmExportViewModel.CanExport(SelectedVm);

    public bool CanImportExportVm => SelectedConnection is { IsConnected: true };

    public bool CanMigrateVm =>
        SelectedVm is { is_a_template: false, Locked: false, power_state: vm_power_state.Running, allowed_operations: { } ops } vm
        && (
            (ops.Contains(vm_operations.pool_migrate)
             && vm.Connection.Cache.Hosts.Count(h => h.enabled && h.IsLive()) > 1)
            || (ops.Contains(vm_operations.migrate_send)
                && vm.SRs().All(sr => sr != null && !sr.HBALunPerVDI())
                && !ShellStoragePicker.HasCbtEnabledDisks(vm)
                && !Helpers.FeatureForbidden(vm.Connection, Host.RestrictCrossPoolMigrate)
                && vm.Connection.Cache.Hosts.Count(h => h.enabled && h.IsLive()
                                                       && (vm.resident_on == null
                                                           || h.opaque_ref != vm.resident_on.opaque_ref)) > 0)
        );

    public bool CanCrossPoolMigrateVm =>
        SelectedVm is { is_a_template: false, Locked: false, allowed_operations: { } ops } vm
        && ops.Contains(vm_operations.migrate_send)
        && vm.SRs().All(sr => sr != null && !sr.HBALunPerVDI())
        && !ShellStoragePicker.HasCbtEnabledDisks(vm)
        && !Helpers.FeatureForbidden(vm.Connection, Host.RestrictCrossPoolMigrate)
        && ConnectionsManager.XenConnectionsCopy.Count(c => c is { IsConnected: true }) >= 1
        && ShellStoragePicker.HasEligibleMigrateSendHosts(vm);

    public bool CanMoveVm =>
        SelectedVm is { is_a_template: false, Locked: false, power_state: vm_power_state.Halted } vm
        && !ShellStoragePicker.HasCbtEnabledDisks(vm)
        && (vm.CanBeMoved() || CanPreferMigrateSendMove(vm));

    public bool CanDeleteVm =>
        SelectedVm is { is_a_template: false, Locked: false, power_state: vm_power_state.Halted, allowed_operations: { } ops }
        && ops.Contains(vm_operations.destroy);

    /// <summary>
    /// Matches WinForms <c>CrossPoolMigrateCommand.CanRun</c> (migrate_send + non–LUN-per-VDI SRs).
    /// </summary>
    private static bool CanUseMigrateSend(VM vm) =>
        vm.allowed_operations?.Contains(vm_operations.migrate_send) == true
        && vm.SRs().All(sr => sr != null && !sr.HBALunPerVDI());

    /// <summary>
    /// WinForms <c>MoveVMCommand</c>: open migrate_send Move wizard when licensed, CBT-clear,
    /// and at least one eligible destination host exists; else fall back to simple Move dialog.
    /// </summary>
    private static bool CanPreferMigrateSendMove(VM vm) =>
        CanUseMigrateSend(vm)
        && !Helpers.FeatureForbidden(vm.Connection, Host.RestrictCrossPoolMigrate)
        && ShellStoragePicker.HasEligibleMigrateSendHosts(vm);

    public bool CanAttachIso => SelectedVm != null;

    public bool CanEjectIso => SelectedVm != null && ShellIsoLibrary.GetAttachedIso(SelectedVm) != null;

    public bool CanApplyConsoleIso =>
        SelectedVm != null
        && SelectedConsoleIso != null
        && (ShellIsoLibrary.GetAttachedIso(SelectedVm)?.opaque_ref != SelectedConsoleIso.Vdi.opaque_ref);

    public bool ShowVmContextActions => SelectedVm != null;

    public bool ShowHostContextActions => SelectedHost != null;

    public bool ShowPoolContextActions =>
        SelectedInfraNode is { Kind: InfraNodeKind.Pool or InfraNodeKind.Host, Server.Connection.IsConnected: true };

    public bool CanRebootHost => SelectedHost?.IsLive() == true;

    public bool CanShutdownHost => SelectedHost?.IsLive() == true && !HasActiveHostAction(SelectedHost);

    public bool CanRestartToolstack => SelectedHost?.IsLive() == true;

    public bool CanEnterMaintenanceMode =>
        SelectedHost is { } host
        && host.IsLive()
        && host.enabled
        && Helpers.GetCoordinator(host.Connection) != null;

    public bool CanExitMaintenanceMode =>
        SelectedHost is { } host
        && host.IsLive()
        && !host.enabled
        && Helpers.GetCoordinator(host.Connection) != null;

    public bool CanPowerOnHost => SelectedHost is { } host && !host.IsLive();

    public bool CanEditHost => SelectedHost != null;

    private static bool HasActiveHostAction(Host host)
    {
        foreach (var action in ConnectionsManager.History)
        {
            if (action is HostAbstractAction hostAction
                && !hostAction.Cancelled
                && !hostAction.IsCompleted
                && host.Connection == hostAction.Connection)
            {
                return true;
            }
        }

        return false;
    }

    public bool CanAddServer => true;

    public bool CanDisconnectSelected
    {
        get
        {
            var server = SelectedInfraNode?.Server ?? SelectedServer;
            return server is { IsConnected: true, Connection: not null };
        }
    }

    public bool CanCancelConnectSelected
    {
        get
        {
            var server = SelectedInfraNode?.Server ?? SelectedServer;
            return server is { IsConnecting: true };
        }
    }

    public bool CanReconnectSelected
    {
        get
        {
            var server = SelectedInfraNode?.Server ?? SelectedServer;
            return server is { IsDisconnected: true };
        }
    }

    public bool CanRemoveSelected
    {
        get
        {
            var server = SelectedInfraNode?.Server ?? SelectedServer;
            return server != null;
        }
    }

    public bool ShowEmbeddedConsole => HasConsoleFrame && !IsConsolePoppedOut;

    public bool ShowConsoleReattach => IsConsolePoppedOut;

    private void InitializeActionHistoryUi()
    {
        ActionLogRows.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasActionLogRows));
        ConnectionsManager.History.CollectionChanged += OnHistoryCollectionChanged;
        foreach (var action in ConnectionsManager.History.AsEnumerable().ToList())
            InsertLogRow(action, index: 0);
    }

    private void DisposeActionHistoryUi()
    {
        ConnectionsManager.History.CollectionChanged -= OnHistoryCollectionChanged;
        foreach (var row in _logRows.Values)
            row.Dispose();
        _logRows.Clear();
        ActionLogRows.Clear();
        CloseConsolePopOut();
        ShellBootstrap.ActionHistory?.Dispose();
    }

    private void OnHistoryCollectionChanged(object? sender, CollectionChangeEventArgs e)
    {
        void Apply()
        {
            switch (e.Action)
            {
                case CollectionChangeAction.Add when e.Element is ActionBase added:
                    InsertLogRow(added, index: 0);
                    break;
                case CollectionChangeAction.Remove when e.Element is ActionBase removed:
                    RemoveLogRow(removed);
                    break;
                case CollectionChangeAction.Remove when e.Element is List<ActionBase> range:
                    foreach (var a in range)
                        RemoveLogRow(a);
                    break;
                case CollectionChangeAction.Refresh:
                    foreach (var existing in _logRows.Values)
                        existing.Dispose();
                    ActionLogRows.Clear();
                    _logRows.Clear();
                    foreach (var action in ConnectionsManager.History.AsEnumerable().Reverse())
                        InsertLogRow(action, ActionLogRows.Count);
                    break;
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Dispatcher.UIThread.Post(Apply);
    }

    private void InsertLogRow(ActionBase action, int index)
    {
        if (_logRows.ContainsKey(action))
            return;
        var row = new ActionLogRow(action);
        _logRows[action] = row;
        if (index < 0 || index > ActionLogRows.Count)
            ActionLogRows.Add(row);
        else
            ActionLogRows.Insert(index, row);
    }

    private void RemoveLogRow(ActionBase action)
    {
        if (!_logRows.Remove(action, out var row))
            return;
        row.Dispose();
        ActionLogRows.Remove(row);
    }

    private void RefreshSelectedVm()
    {
        var node = SelectedInfraNode ?? _pinnedInfraNode;
        var vm = ResolveVm(node);
        // Cache updates mutate the same VM instance in place — always re-notify Can*.
        SelectedVm = vm;
        SelectedHost = ResolveHostNode(node);
        RefreshConsoleIsoOptions();
        NotifyVmPowerCanExecuteChanged();
        OnPropertyChanged(nameof(ShowPoolStorageActions));
        OnPropertyChanged(nameof(ShowVmContextActions));
        OnPropertyChanged(nameof(ShowHostContextActions));
        OnPropertyChanged(nameof(ShowPoolContextActions));
        OnPropertyChanged(nameof(CanDisconnectSelected));
        OnPropertyChanged(nameof(CanCancelConnectSelected));
        OnPropertyChanged(nameof(CanReconnectSelected));
        OnPropertyChanged(nameof(CanRemoveSelected));
        OnPropertyChanged(nameof(ShowEmbeddedConsole));
        OnPropertyChanged(nameof(ShowConsoleReattach));
    }

    private void RefreshConsoleIsoOptions()
    {
        var available = SelectedVm == null ? [] : ShellIsoLibrary.Enumerate(SelectedVm).ToList();
        var attached = SelectedVm == null ? null : ShellIsoLibrary.GetAttachedIso(SelectedVm);
        // Capture the pending choice before clearing the collection: the bound ComboBox
        // can clear SelectedConsoleIso as soon as its existing item is removed.
        var next = _consoleIsoSelection.Refresh(SelectedVm, SelectedConsoleIso, available, attached);
        _suppressConsoleIsoSelection = true;
        try
        {
            ConsoleIsoOptions.Clear();
            AttachedIsoLabel = ShellIsoLibrary.FormatAttachedLabel(SelectedVm);
            foreach (var iso in available)
                ConsoleIsoOptions.Add(iso);

            HasConsoleIsoOptions = ConsoleIsoOptions.Count > 0;
            SelectedConsoleIso = next;
        }
        finally
        {
            _suppressConsoleIsoSelection = false;
        }

        OnPropertyChanged(nameof(CanEjectIso));
        OnPropertyChanged(nameof(CanApplyConsoleIso));
        ApplyConsoleIsoCommand.NotifyCanExecuteChanged();
        EjectIsoCommand.NotifyCanExecuteChanged();
    }

    private void NotifyVmPowerCanExecuteChanged()
    {
        RefreshHaCommand();
        RefreshAdCommand();
        RefreshDrCommand();
        OnPropertyChanged(nameof(CanStartVm));
        OnPropertyChanged(nameof(CanOpenRdp));
        OpenRdpCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanShutdownVm));
        OnPropertyChanged(nameof(CanRebootVm));
        OnPropertyChanged(nameof(CanSuspendVm));
        OnPropertyChanged(nameof(CanResumeVm));
        OnPropertyChanged(nameof(CanPauseVm));
        OnPropertyChanged(nameof(CanUnpauseVm));
        OnPropertyChanged(nameof(ShowSuspendToggle));
        OnPropertyChanged(nameof(SuspendToggleLabel));
        OnPropertyChanged(nameof(ShowPauseToggle));
        OnPropertyChanged(nameof(PauseToggleLabel));
        OnPropertyChanged(nameof(CanForceShutdownVm));
        OnPropertyChanged(nameof(CanForceRebootVm));
        OnPropertyChanged(nameof(CanEditVm));
        OnPropertyChanged(nameof(CanCloneVm));
        OnPropertyChanged(nameof(CanCopyVm));
        OnPropertyChanged(nameof(CanExportVm));
        OnPropertyChanged(nameof(CanMigrateVm));
        OnPropertyChanged(nameof(CanCrossPoolMigrateVm));
        OnPropertyChanged(nameof(CanMoveVm));
        OnPropertyChanged(nameof(CanDeleteVm));
        OnPropertyChanged(nameof(CanAttachIso));
        OnPropertyChanged(nameof(CanEjectIso));
        OnPropertyChanged(nameof(CanApplyConsoleIso));
        OnPropertyChanged(nameof(ShowVmActionBar));
        OnPropertyChanged(nameof(ShowConsoleIsoBar));
        OnPropertyChanged(nameof(ShowVmContextActions));
        OnPropertyChanged(nameof(ShowPoolContextActions));
        OnPropertyChanged(nameof(ShowPoolStorageActions));
        OnPropertyChanged(nameof(CanDisconnectSelected));
        OnPropertyChanged(nameof(CanCancelConnectSelected));
        OnPropertyChanged(nameof(CanReconnectSelected));
        OnPropertyChanged(nameof(CanRemoveSelected));
        OnPropertyChanged(nameof(CanImportExportVm));
        OnPropertyChanged(nameof(ShowHostContextActions));
        OnPropertyChanged(nameof(CanRebootHost));
        OnPropertyChanged(nameof(CanShutdownHost));
        OnPropertyChanged(nameof(CanRestartToolstack));
        OnPropertyChanged(nameof(CanEnterMaintenanceMode));
        OnPropertyChanged(nameof(CanExitMaintenanceMode));
        OnPropertyChanged(nameof(CanPowerOnHost));
        OnPropertyChanged(nameof(CanEditHost));
        StartVmCommand.NotifyCanExecuteChanged();
        ShutdownVmCommand.NotifyCanExecuteChanged();
        ForceShutdownVmCommand.NotifyCanExecuteChanged();
        RebootVmCommand.NotifyCanExecuteChanged();
        ForceRebootVmCommand.NotifyCanExecuteChanged();
        SuspendVmCommand.NotifyCanExecuteChanged();
        ResumeVmCommand.NotifyCanExecuteChanged();
        PauseVmCommand.NotifyCanExecuteChanged();
        UnpauseVmCommand.NotifyCanExecuteChanged();
        ToggleSuspendVmCommand.NotifyCanExecuteChanged();
        TogglePauseVmCommand.NotifyCanExecuteChanged();
        EditVmCommand.NotifyCanExecuteChanged();
        CloneVmCommand.NotifyCanExecuteChanged();
        CopyVmCommand.NotifyCanExecuteChanged();
        ExportVmCommand.NotifyCanExecuteChanged();
        MigrateVmCommand.NotifyCanExecuteChanged();
        CrossPoolMigrateVmCommand.NotifyCanExecuteChanged();
        MoveVmCommand.NotifyCanExecuteChanged();
        DeleteVmCommand.NotifyCanExecuteChanged();
        AttachIsoCommand.NotifyCanExecuteChanged();
        EjectIsoCommand.NotifyCanExecuteChanged();
        ApplyConsoleIsoCommand.NotifyCanExecuteChanged();
        DisconnectSelectedCommand.NotifyCanExecuteChanged();
        CancelConnectSelectedCommand.NotifyCanExecuteChanged();
        ReconnectSelectedCommand.NotifyCanExecuteChanged();
        RemoveSelectedCommand.NotifyCanExecuteChanged();
        ImportExportVmCommand.NotifyCanExecuteChanged();
        RebootHostCommand.NotifyCanExecuteChanged();
        ShutdownHostCommand.NotifyCanExecuteChanged();
        RestartToolstackCommand.NotifyCanExecuteChanged();
        EnterMaintenanceModeCommand.NotifyCanExecuteChanged();
        ExitMaintenanceModeCommand.NotifyCanExecuteChanged();
        PowerOnHostCommand.NotifyCanExecuteChanged();
        EditHostCommand.NotifyCanExecuteChanged();
    }

    private static VM? ResolveVm(InfraTreeNode? node)
    {
        if (node is not { Kind: InfraNodeKind.Vm, OpaqueRef: { } opaque, Server.Connection: { IsConnected: true } conn })
            return null;
        return conn.Resolve(new XenRef<VM>(opaque));
    }

    private Host? ResolveHostNode(InfraTreeNode? node)
    {
        if (node is not { Kind: InfraNodeKind.Host, OpaqueRef: { } opaque, Server.Connection: { IsConnected: true } conn })
            return null;
        return conn.Resolve(new XenRef<Host>(opaque));
    }

    private IXenConnection? SelectedConnection =>
        (SelectedInfraNode ?? _pinnedInfraNode)?.Server?.Connection
        ?? SelectedServer?.Connection
        ?? SelectedVm?.Connection
        ?? SelectedHost?.Connection;

    private Host? ResolveSelectedHost()
    {
        var node = SelectedInfraNode ?? _pinnedInfraNode;
        var hostNode = ResolveHostNode(node);
        if (hostNode != null)
            return hostNode;

        var conn = SelectedConnection;
        if (conn is not { IsConnected: true })
            return null;

        return Helpers.GetCoordinator(conn) ?? conn.Cache.Hosts.FirstOrDefault();
    }

    private void RunAction(AsyncAction action)
    {
        ShellActionRunner.Run(action, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });

        // Host power actions should flip the tree icon to yellow immediately, before
        // xapi publishes current_operations / Host_metrics.live changes.
        if (action is RebootHostAction or ShutdownHostAction or HostPowerOnAction)
        {
            RefreshTreeForActionHost(action);
            action.Completed += _ => Dispatcher.UIThread.Post(() =>
            {
                RefreshTreeForActionHost(action);
                // Allow a fresh console session once the power op finishes.
                _activeConsoleKey = null;
                RefreshConsoleProperties(SelectedInfraNode ?? _pinnedInfraNode);
            });
        }
    }

    /// <summary>
    /// Drop any live RFB session aimed at this host (or its control domain) before
    /// reboot/shutdown. Leaving HTTP CONNECT open is a Center-only path that XO/SSH
    /// do not take and can stall host power-off.
    /// </summary>
    private void DisconnectConsoleBeforeHostPowerOp(Host host)
    {
        _activeConsoleKey = null;
        _consoleSession.Stop();
        ConsoleBitmap = null;
        ConsoleViewerStatus = "Console disconnected for host reboot/shutdown.";
        ConsoleInputHint = string.Empty;
        IsConsoleConnecting = false;
        CloseConsolePopOut();
    }

    private void RefreshTreeForActionHost(ActionBase action)
    {
        var server = Servers.FirstOrDefault(s => ReferenceEquals(s.Connection, action.Connection));
        if (server is { IsConnected: true, Connection: { IsConnected: true } conn })
            RebuildTreeForServer(server, conn);
    }

    [RelayCommand]
    private void CancelAction(ActionLogRow? row)
    {
        if (row?.Action is { IsCompleted: false } action && action.CanCancel)
            action.Cancel();
    }

    [RelayCommand]
    private void DismissAction(ActionLogRow? row)
    {
        if (row?.Action is not { IsCompleted: true } action)
            return;
        ConnectionsManager.History.Remove(action);
    }

    [RelayCommand]
    private void DismissCompletedActions()
    {
        var done = ConnectionsManager.History.Where(a => a.IsCompleted).ToList();
        foreach (var action in done)
            ConnectionsManager.History.Remove(action);
    }

    [RelayCommand(CanExecute = nameof(CanStartVm))]
    private void StartVm()
    {
        if (SelectedVm == null)
            return;
        RunAction(new VMStartAction(SelectedVm, ShellVmHaPrompt.WarningDialogHAInvalidConfig, ShellVmHaPrompt.StartDiagnosisForm));
    }

    [RelayCommand(CanExecute = nameof(CanShutdownVm))]
    private void ShutdownVm()
    {
        if (SelectedVm == null)
            return;
        RunAction(new VMCleanShutdown(SelectedVm));
    }

    [RelayCommand(CanExecute = nameof(CanForceShutdownVm))]
    private void ForceShutdownVm()
    {
        if (SelectedVm == null)
            return;
        RunAction(new VMHardShutdown(SelectedVm));
    }

    [RelayCommand(CanExecute = nameof(CanRebootVm))]
    private void RebootVm()
    {
        if (SelectedVm == null)
            return;
        RunAction(new VMCleanReboot(SelectedVm));
    }

    [RelayCommand(CanExecute = nameof(CanForceRebootVm))]
    private void ForceRebootVm()
    {
        if (SelectedVm == null)
            return;
        RunAction(new VMHardReboot(SelectedVm));
    }

    [RelayCommand(CanExecute = nameof(CanSuspendVm))]
    private void SuspendVm()
    {
        if (SelectedVm == null)
            return;
        RunAction(new VMSuspendAction(SelectedVm));
    }

    [RelayCommand(CanExecute = nameof(CanResumeVm))]
    private void ResumeVm()
    {
        if (SelectedVm == null)
            return;
        RunAction(new VMResumeAction(SelectedVm, ShellVmHaPrompt.WarningDialogHAInvalidConfig, ShellVmHaPrompt.StartDiagnosisForm));
    }

    [RelayCommand(CanExecute = nameof(CanPauseVm))]
    private void PauseVm()
    {
        if (SelectedVm == null)
            return;
        RunAction(new VMPause(SelectedVm));
    }

    [RelayCommand(CanExecute = nameof(CanUnpauseVm))]
    private void UnpauseVm()
    {
        if (SelectedVm == null)
            return;
        RunAction(new VMUnPause(SelectedVm));
    }

    [RelayCommand(CanExecute = nameof(ShowSuspendToggle))]
    private void ToggleSuspendVm()
    {
        if (CanResumeVm)
            ResumeVm();
        else if (CanSuspendVm)
            SuspendVm();
    }

    [RelayCommand(CanExecute = nameof(ShowPauseToggle))]
    private void TogglePauseVm()
    {
        if (CanUnpauseVm)
            UnpauseVm();
        else if (CanPauseVm)
            PauseVm();
    }

    [RelayCommand]
    private async Task NewVmAsync()
    {
        var conn = SelectedConnection;
        if (conn is not { IsConnected: true })
        {
            StatusMessage = "Connect to a server before creating a VM.";
            return;
        }

        var owner = GetMainWindow();
        var wizard = new NewVmWizardWindow(conn, ResolveSelectedHost());
        if (owner != null)
            await wizard.ShowDialog(owner);
        else
            wizard.Show();
    }

    [RelayCommand]
    private async Task AddServerAsync()
    {
        var owner = GetMainWindow();
        var dialog = new AddServerWindow(this);
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanImportExportVm))]
    private async Task ImportExportVmAsync()
    {
        var conn = SelectedConnection;
        if (conn is not { IsConnected: true })
        {
            StatusMessage = "Connect to a server before importing or exporting.";
            return;
        }

        var owner = GetMainWindow();
        var choice = new ImportExportChoiceWindow();
        if (owner != null)
            await choice.ShowDialog(owner);
        else
        {
            choice.Show();
            return;
        }

        switch (choice.ResultChoice)
        {
            case ImportExportChoice.Import:
                await ShowImportDialogAsync(conn, owner);
                break;
            case ImportExportChoice.Export:
                await ShowExportDialogAsync(conn, owner);
                break;
            case ImportExportChoice.ImportOvf:
                await ShowOvfImportDialogAsync(conn, owner);
                break;
            case ImportExportChoice.ExportOvf:
                await ShowOvfExportDialogAsync(conn, owner);
                break;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportVm))]
    private async Task ExportVmAsync()
    {
        var conn = SelectedConnection;
        if (conn is not { IsConnected: true })
            return;
        await ShowExportDialogAsync(conn, GetMainWindow());
    }

    private async Task ShowExportDialogAsync(IXenConnection conn, Window? owner)
    {
        var dialog = new VmExportWindow(conn, SelectedVm, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    private async Task ShowImportDialogAsync(IXenConnection conn, Window? owner)
    {
        var dialog = new VmImportWindow(conn, ResolveSelectedHost(), msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    private async Task ShowOvfImportDialogAsync(IXenConnection conn, Window? owner)
    {
        var dialog = new OvfImportWindow(conn, ResolveSelectedHost(), msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    private async Task ShowOvfExportDialogAsync(IXenConnection conn, Window? owner)
    {
        var dialog = new OvfExportWindow(conn, SelectedVm, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanEditVm))]
    private async Task EditVmAsync()
    {
        if (SelectedVm == null)
            return;

        var owner = GetMainWindow();
        var dialog = new VmPropertiesWindow(SelectedVm, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanRebootHost))]
    private async Task RebootHostAsync()
    {
        if (SelectedHost is not { } host)
            return;

        var message = host.HasRunningVMs()
            ? string.Format(Messages.CONFIRM_REBOOT_SERVER, host.Name())
            : string.Format(Messages.CONFIRM_REBOOT_SERVER_NO_VMS, host.Name());

        var accepted = await ShellConfirmPrompt.ConfirmAsync(new ShellConfirmRequest
        {
            Title = ShellResourceText.WithoutMnemonics(Messages.CONFIRM_REBOOT_SERVER_TITLE),
            Message = message,
            AcceptLabel = ShellResourceText.WithoutMnemonics(Messages.CONFIRM_REBOOT_SERVER_YES_BUTTON_LABEL)
        });
        if (!accepted)
            return;

        DisconnectConsoleBeforeHostPowerOp(host);
        RunAction(new RebootHostAction(host, ShellHaNtolPrompt.NtolDialog));
    }

    [RelayCommand(CanExecute = nameof(CanShutdownHost))]
    private async Task ShutdownHostAsync()
    {
        if (SelectedHost is not { } host)
            return;

        var message = host.HasRunningVMs()
            ? string.Format(Messages.CONFIRM_SHUTDOWN_SERVER, host.Name())
            : string.Format(Messages.CONFIRM_SHUTDOWN_SERVER_NO_VMS, host.Name());

        if (Helpers.HostIsCoordinator(host) && host.Connection.Cache.HostCount > 1)
        {
            message += "\n\n" + string.Format(Messages.SHUT_DOWN_POOL_COORDINATOR_SINGLE, host.Name());
        }

        var accepted = await ShellConfirmPrompt.ConfirmAsync(new ShellConfirmRequest
        {
            Title = ShellResourceText.WithoutMnemonics(Messages.CONFIRM_SHUTDOWN_SERVER_TITLE),
            Message = message,
            AcceptLabel = ShellResourceText.WithoutMnemonics(Messages.CONFIRM_SHUTDOWN_SERVER_YES_BUTTON_LABEL)
        });
        if (!accepted)
            return;

        DisconnectConsoleBeforeHostPowerOp(host);
        RunAction(new ShutdownHostAction(host, ShellHaNtolPrompt.NtolDialog));
    }

    [RelayCommand(CanExecute = nameof(CanRestartToolstack))]
    private async Task RestartToolstackAsync()
    {
        if (SelectedHost is not { } host)
            return;

        var accepted = await ShellConfirmPrompt.ConfirmAsync(new ShellConfirmRequest
        {
            Title = ShellResourceText.WithoutMnemonics(Messages.CONFIRM_RESTART_TOOLSTACK_TITLE),
            Message = string.Format(
                Messages.CONFIRM_RESTART_TOOLSTACK_ONE_SERVER,
                host.Name().Ellipsise(30),
                BrandManager.BrandConsole),
            AcceptLabel = "Restart"
        });
        if (!accepted)
            return;

        DisconnectConsoleBeforeHostPowerOp(host);
        RunAction(new RestartToolstackAction(host));
    }

    [RelayCommand(CanExecute = nameof(CanEnterMaintenanceMode))]
    private async Task EnterMaintenanceModeAsync()
    {
        if (SelectedHost is not { } host)
            return;

        var pool = Helpers.GetPool(host.Connection);
        if (pool != null && pool.ha_enabled && host.IsCoordinator())
        {
            await ShellConfirmPrompt.ConfirmAsync(new ShellConfirmRequest
            {
                Title = ShellResourceText.WithoutMnemonics(Messages.HIGH_AVAILABILITY),
                Message = string.Format(
                    Messages.HA_CANNOT_EVACUATE_COORDINATOR,
                    Helpers.GetName(host).Ellipsise(Helpers.DEFAULT_NAME_TRIM_LENGTH)),
                AcceptLabel = "OK",
                ShowCancel = false
            });
            return;
        }

        var vmCount = host.GetRunningVMs().Count;
        var message = vmCount > 0
            ? $"Enter maintenance mode on '{host.Name()}'?\n\n{vmCount} running VM(s) will be migrated off this host when possible."
            : $"Enter maintenance mode on '{host.Name()}'?";

        var accepted = await ShellConfirmPrompt.ConfirmAsync(new ShellConfirmRequest
        {
            Title = ShellResourceText.WithoutMnemonics(Messages.ENTER_MAINTENANCE_MODE),
            Message = message,
            AcceptLabel = ShellResourceText.WithoutMnemonics(Messages.ENTER_MAINTENANCE_MODE_CONTEXT_MENU)
        });
        if (!accepted)
            return;

        RunAction(new EvacuateHostAction(
            host,
            null!,
            ShellHaNtolPrompt.NtolDialog,
            ShellHaNtolPrompt.EnableNtolDialog));
    }

    [RelayCommand(CanExecute = nameof(CanExitMaintenanceMode))]
    private async Task ExitMaintenanceModeAsync()
    {
        if (SelectedHost is not { } host)
            return;

        var toRestore = new List<VM>();
        toRestore.AddRange(host.GetHaltedEvacuatedVMs());
        toRestore.AddRange(host.GetMigratedEvacuatedVMs());
        toRestore.AddRange(host.GetSuspendedEvacuatedVMs());
        toRestore.RemoveAll(vm => vm.resident_on == host.opaque_ref);

        var resume = false;
        if (toRestore.Count > 0)
        {
            var names = string.Join("\n", toRestore.Select(vm => Helpers.GetName(vm)));
            resume = await ShellConfirmPrompt.ConfirmAsync(new ShellConfirmRequest
            {
                Title = ShellResourceText.WithoutMnemonics(Messages.EXIT_MAINTENANCE_MODE),
                Message = string.Format(Messages.EXIT_MAINTENANCE_MODE_PROMPT, names),
                AcceptLabel = "Restore VMs",
                CancelLabel = "Exit only"
            });
        }

        RunAction(new EnableHostAction(host, resume, ShellHaNtolPrompt.EnableNtolDialog));
    }

    [RelayCommand(CanExecute = nameof(CanPowerOnHost))]
    private void PowerOnHost()
    {
        if (SelectedHost is not { } host)
            return;
        RunAction(new HostPowerOnAction(host));
    }

    [RelayCommand(CanExecute = nameof(CanEditHost))]
    private async Task EditHostAsync()
    {
        if (SelectedHost is not { } host)
            return;

        var owner = GetMainWindow();
        var dialog = new HostPropertiesWindow(host, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanCloneVm))]
    private async Task CloneVmAsync()
    {
        if (SelectedVm == null)
            return;

        var owner = GetMainWindow();
        var dialog = new VmCloneWindow(SelectedVm, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanCopyVm))]
    private async Task CopyVmAsync()
    {
        if (SelectedVm == null)
            return;

        var owner = GetMainWindow();
        var dialog = new VmCopyWindow(SelectedVm, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanMigrateVm))]
    private async Task MigrateVmAsync()
    {
        if (SelectedVm == null)
            return;

        var owner = GetMainWindow();
        var dialog = new VmMigrateWindow(SelectedVm, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanCrossPoolMigrateVm))]
    private async Task CrossPoolMigrateVmAsync()
    {
        if (SelectedVm == null)
            return;

        var owner = GetMainWindow();
        var dialog = new VmCrossPoolMigrateWindow(SelectedVm, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanMoveVm))]
    private async Task MoveVmAsync()
    {
        if (SelectedVm == null)
            return;

        var owner = GetMainWindow();
        // WinForms MoveVMCommand: prefer migrate_send Move wizard when available; else VDI copy Move.
        // Prefer only when eligible hosts exist so single-host / restricted pools use VmMoveWindow.
        Window dialog = CanPreferMigrateSendMove(SelectedVm)
            ? new VmCrossPoolMigrateWindow(SelectedVm, msg =>
            {
                ActionStatusMessage = msg;
                StatusMessage = msg;
            }, ShellMigrateWizardMode.Move)
            : new VmMoveWindow(SelectedVm, msg =>
            {
                ActionStatusMessage = msg;
                StatusMessage = msg;
            });

        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanDeleteVm))]
    private async Task DeleteVmAsync()
    {
        if (SelectedVm == null)
            return;

        var owner = GetMainWindow();
        var dialog = new VmDeleteWindow(SelectedVm, msg =>
        {
            ActionStatusMessage = msg;
            StatusMessage = msg;
        });
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
    }

    [RelayCommand(CanExecute = nameof(CanAttachIso))]
    private async Task AttachIsoAsync()
    {
        if (SelectedVm == null)
            return;

        var owner = GetMainWindow();
        var dialog = new IsoAttachWindow(SelectedVm);
        if (owner != null)
            await dialog.ShowDialog(owner);
        else
            dialog.Show();
        RefreshConsoleIsoOptions();
    }

    [RelayCommand(CanExecute = nameof(CanEjectIso))]
    private void EjectIso()
    {
        if (SelectedVm == null)
            return;

        var cdrom = SelectedVm.FindVMCDROM();
        if (cdrom == null)
        {
            StatusMessage = "This VM has no CD/DVD drive.";
            return;
        }

        RunAction(new ChangeVMISOAction(SelectedVm.Connection, SelectedVm, vdi: null, cdrom));
        AttachedIsoLabel = "Empty — no ISO inserted";
        OnPropertyChanged(nameof(CanEjectIso));
        OnPropertyChanged(nameof(CanApplyConsoleIso));
        EjectIsoCommand.NotifyCanExecuteChanged();
        ApplyConsoleIsoCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanApplyConsoleIso))]
    private void ApplyConsoleIso()
    {
        if (SelectedVm == null || SelectedConsoleIso == null || _suppressConsoleIsoSelection)
            return;

        ChangeVmIso(SelectedVm, SelectedConsoleIso.Vdi);
        AttachedIsoLabel = SelectedConsoleIso.Name;
        OnPropertyChanged(nameof(CanEjectIso));
        OnPropertyChanged(nameof(CanApplyConsoleIso));
        EjectIsoCommand.NotifyCanExecuteChanged();
        ApplyConsoleIsoCommand.NotifyCanExecuteChanged();
    }

    private void ChangeVmIso(VM vm, VDI? vdi)
    {
        var cdrom = vm.FindVMCDROM();
        if (cdrom == null)
        {
            var create = new CreateCdDriveAction(vm);
            create.Completed += a =>
            {
                if (!a.Succeeded)
                    return;
                var refreshed = vm.Connection.Resolve(new XenRef<VM>(vm.opaque_ref)) ?? vm;
                var drive = refreshed.FindVMCDROM();
                if (drive != null)
                    ShellActionRunner.Run(new ChangeVMISOAction(refreshed.Connection, refreshed, vdi, drive));
                Dispatcher.UIThread.Post(RefreshConsoleIsoOptions);
            };
            RunAction(create);
            return;
        }

        RunAction(new ChangeVMISOAction(vm.Connection, vm, vdi, cdrom));
    }

    [RelayCommand]
    private async Task NewSrAsync()
    {
        var conn = SelectedConnection;
        if (conn is not { IsConnected: true })
        {
            StatusMessage = "Connect to a server before creating storage.";
            return;
        }

        var host = ResolveSelectedHost();
        if (host == null)
        {
            StatusMessage = "No host available for SR creation.";
            return;
        }

        var owner = GetMainWindow();
        var wizard = new NewSrWizardWindow(conn, host);
        if (owner != null)
            await wizard.ShowDialog(owner);
        else
            wizard.Show();
    }

    [RelayCommand]
    private void RefreshStorage()
    {
        var conn = SelectedConnection;
        if (conn is not { IsConnected: true })
            return;

        var srs = conn.Cache.SRs
            .Where(sr => sr != null && !sr.IsToolsSR() && sr.PBDs.Count > 0)
            .OrderBy(sr => Helpers.GetName(sr), StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (srs.Count == 0)
        {
            StatusMessage = "No attached SRs to refresh.";
            return;
        }

        // Cap concurrency so large pools do not stampede the XenAPI task queue.
        var actions = srs.Select(sr => (AsyncAction)new SrRefreshAction(sr)).ToList();
        RunAction(new ParallelAction(
            "Refresh storage",
            "Refreshing storage…",
            "Storage refreshed.",
            actions,
            conn,
            maxNumberOfParallelActions: 4));
    }

    [RelayCommand]
    private void PopOutConsole()
    {
        if (!HasConsoleFrame || IsConsolePoppedOut)
            return;

        var window = new ConsolePopOutWindow(this);
        _consolePopOut = window;
        IsConsolePoppedOut = true;
        OnPropertyChanged(nameof(ShowEmbeddedConsole));
        OnPropertyChanged(nameof(ShowConsoleReattach));

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_consolePopOut, window))
            {
                _consolePopOut = null;
                IsConsolePoppedOut = false;
                if (!ConsoleSessionSyncPolicy.ViewerActive(SelectedDetailTabIndex, false))
                    SyncLiveConsole(null);
                OnPropertyChanged(nameof(ShowEmbeddedConsole));
                OnPropertyChanged(nameof(ShowConsoleReattach));
            }
        };

        // Ownerless Show() so focusing the pop-out does not raise MainWindow
        // (WinForms undock used the same pattern). Lifetime is still tied via CloseConsolePopOut.
        window.Show();
        window.Activate();
    }

    [RelayCommand]
    private void ReattachConsole()
    {
        SelectedDetailTabIndex = 3;
        CloseConsolePopOut();
    }

    [RelayCommand]
    private void ToggleConsoleDock()
    {
        if (IsConsolePoppedOut)
            ReattachConsole();
        else
            PopOutConsole();
    }

    [RelayCommand]
    private void ToggleConsoleFullScreen()
    {
        if (!HasConsoleFrame)
            return;

        var window = _consolePopOut as ConsolePopOutWindow;
        if (window == null)
        {
            PopOutConsole();
            window = _consolePopOut as ConsolePopOutWindow;
        }

        window?.ToggleFullScreen();
    }

    private bool CanPasteConsoleText => _consoleSession.CanPaste;

    [RelayCommand(CanExecute = nameof(CanPasteConsoleText))]
    private async Task PasteConsoleText()
    {
        var target = _consoleSession.CapturePasteTarget();
        var owner = _consolePopOut ?? GetMainWindow();
        if (target == null || owner == null) return;
        var dialog = new ConsolePasteWindow(target, _consoleSession);
        await dialog.ShowDialog(owner);
    }

    [RelayCommand]
    private void SendCtrlAltDel()
    {
        // X11 keysyms: Control_L, Alt_L, Delete
        const int ControlL = 0xffe3;
        const int AltL = 0xffe9;
        const int Delete = 0xffff;

        _consoleSession.SendKey(true, ControlL);
        _consoleSession.SendKey(true, AltL);
        _consoleSession.SendKey(true, Delete);
        _consoleSession.SendKey(false, Delete);
        _consoleSession.SendKey(false, AltL);
        _consoleSession.SendKey(false, ControlL);
        ConsoleInputHint = "Sent Ctrl+Alt+Del to guest.";
    }

    [RelayCommand(CanExecute = nameof(CanTakeSnapshot))]
    private void TakeSnapshot()
    {
        if (SelectedVm == null || !CanTakeSnapshot || SelectedSnapshotType == null)
            return;

        var name = string.IsNullOrWhiteSpace(NewSnapshotName)
            ? $"{SelectedVm.name_label} snapshot {DateTime.Now:yyyy-MM-dd HH:mm}"
            : NewSnapshotName.Trim();

        RunAction(new VMSnapshotCreateAction(
            SelectedVm,
            name,
            NewSnapshotDescription?.Trim() ?? string.Empty,
            SelectedSnapshotType.Type,
            (_, _, _) => null!));

        NewSnapshotName = string.Empty;
        NewSnapshotDescription = string.Empty;
        SnapshotStatusMessage = $"{SelectedSnapshotType.Label} queued — see Logs.";
    }

    /// <summary>Requests confirmation before reverting a real snapshot of the selected VM.</summary>
    /// <param name="row">The selected snapshot row; null or synthetic rows are ignored.</param>
    /// <returns>Completion of review/queueing, not completion of the server-side revert.</returns>
    [RelayCommand]
    private Task RevertSnapshotAsync(SnapshotItemRow? row) => ReviewSnapshotAsync(row, revert: true);

    /// <summary>Requests confirmation before permanently deleting a real snapshot of the selected VM.</summary>
    /// <param name="row">The selected snapshot row; null or synthetic rows are ignored.</param>
    /// <returns>Completion of review/queueing, not completion of the server-side delete.</returns>
    [RelayCommand]
    private Task DeleteSnapshotAsync(SnapshotItemRow? row) => ReviewSnapshotAsync(row, revert: false);

    /// <summary>Optional confirmation seam for command tests; null uses the production modal prompt.</summary>
    internal Func<ShellConfirmRequest, Task<bool>>? ConfirmSnapshot { get; set; }
    /// <summary>Optional queue seam for command tests; null uses normal RBAC/elevation and action execution.</summary>
    internal Action<AsyncAction>? QueueSnapshotAction { get; set; }

    /// <summary>Confirms a named destructive operation, then re-resolves and validates the original VM/snapshot identities and operation before queueing.</summary>
    /// <param name="row">The selected snapshot row; null or synthetic rows are ignored.</param>
    /// <param name="revert">Whether to revert rather than delete the snapshot.</param>
    /// <returns>Completion after rejection or queueing; accepted server actions continue asynchronously.</returns>
    private async Task ReviewSnapshotAsync(SnapshotItemRow? row, bool revert)
    {
        if (row == null || row.IsNow || row.IsBase || SelectedVm is not { } parent
            || parent.Connection is not { IsConnected: true } conn)
            return;

        var snapshot = conn.Resolve(new XenRef<VM>(row.OpaqueRef));
        var operation = revert ? vm_operations.revert : vm_operations.destroy;
        if (snapshot == null || !snapshot.is_a_snapshot || snapshot.snapshot_of.opaque_ref != parent.opaque_ref
            || !snapshot.allowed_operations.Contains(operation))
        {
            SnapshotStatusMessage = "Snapshot no longer available.";
            return;
        }

        string parentUuid = parent.uuid, snapshotUuid = snapshot.uuid;
        var powerState = parent.power_state;
        var accepted = await (ConfirmSnapshot ?? ShellConfirmPrompt.ConfirmAsync)(new ShellConfirmRequest
        {
            Title = revert ? "Revert snapshot" : "Delete snapshot",
            Message = revert
                ? $"Revert VM '{parent.Name()}' to snapshot '{snapshot.Name()}'?\n\nChanges made since this snapshot will be lost. Create a snapshot first if you need to preserve the current state."
                : $"Permanently delete snapshot '{snapshot.Name()}' of VM '{parent.Name()}'?\n\nYou will no longer be able to restore this snapshot.",
            AcceptLabel = revert ? "Revert" : "Delete"
        });
        if (!accepted) return;

        var currentParent = conn.Resolve(new XenRef<VM>(parent.opaque_ref));
        snapshot = conn.Resolve(new XenRef<VM>(row.OpaqueRef));
        if (!conn.IsConnected || SelectedVm?.Connection != conn || SelectedVm.opaque_ref != parent.opaque_ref
            || currentParent?.uuid != parentUuid || currentParent.power_state != powerState || currentParent.Locked
            || snapshot?.uuid != snapshotUuid || !snapshot.is_a_snapshot || snapshot.Locked
            || snapshot.snapshot_of.opaque_ref != parent.opaque_ref || !snapshot.allowed_operations.Contains(operation))
        {
            SnapshotStatusMessage = "The VM or snapshot changed. Review the selection and try again.";
            return;
        }

        AsyncAction action = revert ? new VMSnapshotRevertAction(snapshot) : new VMSnapshotDeleteAction(snapshot);
        (QueueSnapshotAction ?? RunAction)(action);
        SnapshotStatusMessage = revert ? "Revert queued — see Logs." : "Delete queued — see Logs.";
    }

    private void CloseConsolePopOut()
    {
        var window = _consolePopOut;
        _consolePopOut = null;
        try
        {
            window?.Close();
        }
        catch
        {
            // Best-effort.
        }

        IsConsolePoppedOut = false;
        OnPropertyChanged(nameof(ShowEmbeddedConsole));
        OnPropertyChanged(nameof(ShowConsoleReattach));
    }

    private static Window? GetMainWindow()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            return desktop.MainWindow;
        return null;
    }
}

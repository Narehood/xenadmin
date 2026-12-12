using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XenAdmin;
using XenAdmin.Actions;
using XenAdmin.Core;
using XenAPI;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.Views;
using Task = System.Threading.Tasks.Task;

namespace XcpNgCenter.Shell.ViewModels;

public partial class MainViewModel
{
    [ObservableProperty] private string _scheduleSummary = "";
    [ObservableProperty] private string _scheduleLabel = "Schedule…";
    [ObservableProperty] private bool _canSchedule;

    private void RefreshSchedule()
    {
        CanSchedule = false;
        ScheduleLabel = "Schedule…";
        ScheduleSummary = "Snapshot scheduling is unavailable for this VM or pool.";
        if (SelectedVm is not { } vm || !SnapshotSchedule.Supported(vm)) return;
        if (SnapshotSchedule.HasPolicy(vm))
        {
            if (vm.Connection.Resolve(vm.snapshot_schedule) is not { } policy)
            {
                ScheduleSummary = "Waiting for the assigned schedule to load.";
                return;
            }
            ScheduleSummary = SnapshotSchedule.Describe(policy);
            ScheduleLabel = "Unassign…";
            CanSchedule = true;
        }
        else
        {
            ScheduleSummary = "No schedule assigned.";
            CanSchedule = vm.allowed_operations?.Contains(vm_operations.snapshot) == true;
        }
    }

    [RelayCommand]
    private async Task ScheduleSnapshotsAsync()
    {
        if (GetMainWindow() is not { } owner || !CanSchedule || SelectedVm is not { } vm
            || !SnapshotSchedule.Supported(vm)) return;

        var conn = vm.Connection;
        var reference = vm.opaque_ref;
        var uuid = vm.uuid;
        var name = IdentifierPrivacy.VmName(Helpers.GetName(vm));
        var policyRef = vm.snapshot_schedule?.opaque_ref;
        var previous = SnapshotSchedule.HasPolicy(vm) ? conn.Resolve(vm.snapshot_schedule) : null;
        var previousUuid = previous?.uuid;
        if (previous == null && SnapshotSchedule.HasPolicy(vm)) return;
        try
        {
            VMSS? policy = null;
            if (previous == null)
            {
                var editor = new SnapshotScheduleWindow
                {
                    ValidateCreation = label => SnapshotSchedule.CreationError(
                        conn.Resolve(new XenRef<VM>(reference)), conn.Cache.VMSSs, label)
                };
                var schedule = await editor.ShowDialog<SnapshotSchedule?>(owner);
                if (schedule == null) return;
                policy = schedule.Build(vm);
            }
            var details = SnapshotSchedule.Describe(previous ?? policy!);
            if (!await ShellConfirmPrompt.ConfirmAsync(new ShellConfirmRequest
            {
                Title = previous != null ? "Remove this VM from the schedule?" : "Create a snapshot schedule?",
                Message = $"{name}\n{details}\n\n" + (previous != null
                    ? "Other VMs, the policy and existing snapshots will be left in place."
                    : "The pool will take disk snapshots and expire older scheduled snapshots automatically."),
                AcceptLabel = previous != null ? "Unassign VM" : "Create schedule"
            })) return;

            var current = conn.Resolve(new XenRef<VM>(reference));
            if (current == null || current.uuid != uuid || !ReferenceEquals(current, SelectedVm)
                || !SnapshotSchedule.Supported(current) || current.snapshot_schedule?.opaque_ref != policyRef
                || IdentifierPrivacy.VmName(Helpers.GetName(current)) != name)
                throw new InvalidOperationException("The selected VM changed. Review its schedule again.");

            AsyncAction action;
            if (previous != null)
            {
                var assigned = conn.Resolve(current.snapshot_schedule);
                if (assigned == null || assigned.uuid != previousUuid || SnapshotSchedule.Describe(assigned) != details)
                    throw new InvalidOperationException("The schedule changed. Review it again.");
                action = new RemoveVMsFromPolicyAction(assigned, [new XenRef<VM>(reference)]);
            }
            else
            {
                // Another operator can change the VM or add a policy during confirmation.
                if (SnapshotSchedule.CreationError(current, conn.Cache.VMSSs, policy!.name_label) is { } error)
                    throw new InvalidOperationException(error);
                action = new CreateVMPolicy(policy!, [current], runNow: false);
            }
            var ok = await ShellActionRunner.RunAndWaitAsync(action);
            StatusMessage = ok ? "Snapshot schedule updated." : "Could not update the schedule. See Logs for details.";
            if (ReferenceEquals(current, SelectedVm)) RefreshSchedule();
        }
        catch (Exception ex) { StatusMessage = SnapshotStatusMessage = ex.Message; }
    }
}

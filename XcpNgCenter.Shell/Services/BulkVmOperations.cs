using XenAdmin.Actions;
using XenAdmin.Actions.VMActions;
using XenAPI;
using XcpNgCenter.Shell.ViewModels;
using Task = System.Threading.Tasks.Task;

namespace XcpNgCenter.Shell.Services;

internal static class BulkVmOperations
{
    internal enum Operation { Start, Shutdown, Reboot }

    internal static bool Allowed(VM vm, Operation op)
    {
        if (vm.Locked || vm.is_a_template || vm.is_control_domain || vm.is_a_snapshot || vm.allowed_operations == null)
            return false;
        return op switch
        {
            Operation.Start => vm.power_state == vm_power_state.Halted && vm.allowed_operations.Contains(vm_operations.start),
            Operation.Shutdown => vm.power_state == vm_power_state.Running && vm.allowed_operations.Contains(vm_operations.clean_shutdown),
            Operation.Reboot => vm.power_state == vm_power_state.Running && vm.allowed_operations.Contains(vm_operations.clean_reboot),
            _ => false
        };
    }

    internal static Task<bool> RunActionAsync(VM vm, Operation op) => op switch
    {
        Operation.Start => StartWithRecoveryAsync(
            defer => new VMStartAction(vm, ShellVmHaPrompt.WarningDialogHAInvalidConfig,
                (start, failure) => ShellVmHaPrompt.Diagnose(start, failure, defer)),
            action => ShellActionRunner.RunAndWaitAsync(action)),
        Operation.Shutdown => ShellActionRunner.RunAndWaitAsync(new VMCleanShutdown(vm)),
        Operation.Reboot => ShellActionRunner.RunAndWaitAsync(new VMCleanReboot(vm)),
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    internal static async Task<bool> StartWithRecoveryAsync(
        Func<Action<AsyncAction>, AsyncAction> createStart, Func<AsyncAction, Task<bool>> run)
    {
        // VMStartAction reports the original failure even after the user agrees
        // to lower HA tolerance. Finish that action before running its recovery.
        while (true)
        {
            AsyncAction? recovery = null;
            var start = createStart(approved => recovery = approved);
            if (await run(start)) return true;
            if (recovery == null || !await run(recovery)) return false;
        }
    }

    internal static async Task<int> RunAsync(IReadOnlyList<InventoryRow> rows, Operation op,
        Func<InventoryRow, VM?> resolve, Func<VM, Operation, Task<bool>> run,
        Action<int> progress, CancellationToken token)
    {
        var completed = 0;
        var succeeded = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (token.IsCancellationRequested) break;
            try
            {
                // Re-resolve each target after confirmation and any preceding action.
                var vm = resolve(row);
                if (vm == null || string.IsNullOrWhiteSpace(vm.uuid) || vm.uuid != row.Uuid || !Allowed(vm, op))
                    row.Outcome = "Skipped · VM changed or operation unavailable";
                else if (!seen.Add(vm.uuid))
                    row.Outcome = "Skipped · duplicate VM";
                else
                {
                    row.Outcome = "In progress…";
                    if (await run(vm, op))
                    {
                        succeeded++;
                        row.Outcome = "Completed";
                    }
                    else row.Outcome = "Failed or cancelled · see Logs";
                }
            }
            catch (Exception ex) { row.Outcome = $"Failed ({ex.GetType().Name}) · see Logs"; }
            progress(++completed);
        }
        return succeeded;
    }
}

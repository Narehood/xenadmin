using System.Globalization;
using XenAdmin.Core;
using XenAPI;

namespace XcpNgCenter.Shell.Services;

internal sealed record SnapshotSchedule(string Name, vmss_frequency Frequency, int Hour, int Minute,
    DayOfWeek Day, int Retention)
{
    internal static bool Supported(VM vm) => vm.Connection is { IsConnected: true } connection
        && !vm.is_a_snapshot && !vm.is_a_template && !vm.is_control_domain && !vm.Locked
        && Helpers.FalconOrGreater(connection) && !Helpers.FeatureForbidden(connection, Host.RestrictVMSnapshotSchedule);

    internal static bool HasPolicy(VM vm) => vm.snapshot_schedule?.opaque_ref is { Length: > 0 } value
        && value != "OpaqueRef:NULL";

    internal static string? CreationError(VM? vm, IEnumerable<VMSS> policies, string name)
    {
        if (vm?.allowed_operations?.Contains(vm_operations.snapshot) != true)
            return "This VM no longer permits disk snapshots.";
        if (policies.Any(p => string.Equals(p.name_label, name, StringComparison.OrdinalIgnoreCase)))
            return "A schedule with this name already exists. Choose another name.";
        return null;
    }

    internal static string Describe(VMSS policy)
    {
        var schedule = policy.schedule;
        var time = schedule == null ? "" : policy.frequency switch
        {
            vmss_frequency.hourly => $"at minute {schedule.GetValueOrDefault("min")}",
            _ => $"{schedule.GetValueOrDefault("days")} {schedule.GetValueOrDefault("hour")}:" +
                 $"{schedule.GetValueOrDefault("min")?.PadLeft(2, '0')}"
        };
        return $"{policy.name_label} · {(policy.enabled ? "Enabled" : "Disabled")} · " +
               $"{policy.frequency} {time.Trim()} server time · Keep {policy.retained_snapshots}";
    }

    internal VMSS Build(VM vm)
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Trim().Length > 128)
            throw new ArgumentException("Enter a schedule name up to 128 characters.");
        if (Frequency is not (vmss_frequency.hourly or vmss_frequency.daily or vmss_frequency.weekly)
            || !Enum.IsDefined(Day) || Hour is < 0 or > 23 || Minute is not (0 or 15 or 30 or 45)
            || Retention is < 1 or > 10)
            throw new ArgumentException("Choose a frequency, server time and retention between 1 and 10.");
        var schedule = new Dictionary<string, string> { ["min"] = Minute.ToString(CultureInfo.InvariantCulture) };
        if (Frequency != vmss_frequency.hourly) schedule["hour"] = Hour.ToString(CultureInfo.InvariantCulture);
        if (Frequency == vmss_frequency.weekly) schedule["days"] = Day.ToString().ToLowerInvariant();
        return new VMSS
        {
            Connection = vm.Connection, name_label = Name.Trim(), name_description = "",
            enabled = true, type = vmss_type.snapshot, frequency = Frequency,
            schedule = schedule, retained_snapshots = Retention
        };
    }
}

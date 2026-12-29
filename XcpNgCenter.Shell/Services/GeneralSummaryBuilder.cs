using System.Globalization;
using XenAdmin;
using XenAdmin.Core;
using XenAdmin.Model;
using XenAdmin.Network;
using XenAPI;
using XcpNgCenter.Shell.ViewModels;

namespace XcpNgCenter.Shell.Services;

public static class GeneralSummaryBuilder
{
    public static IReadOnlyList<GeneralPropertyRow> Build(InfraTreeNode? node)
    {
        if (node?.Server is null)
            return Array.Empty<GeneralPropertyRow>();

        if (node.Server.Connection is not { IsConnected: true } conn)
        {
            var server = node.Server;
            return new[]
            {
                new GeneralPropertyRow("Name", string.IsNullOrWhiteSpace(server.Name) ? server.Address : server.Name),
                new GeneralPropertyRow("Address", server.Address),
                new GeneralPropertyRow("Status", server.Status),
                new GeneralPropertyRow("Detail", string.IsNullOrWhiteSpace(server.Summary) ? "—" : server.Summary),
                new GeneralPropertyRow("Username", server.Username)
            };
        }

        return node.Kind switch
        {
            InfraNodeKind.Pool => BuildPool(conn, node),
            InfraNodeKind.Host => BuildHost(conn, node),
            InfraNodeKind.Vm => BuildVm(conn, node),
            InfraNodeKind.Storage => BuildSr(conn, node),
            _ => Array.Empty<GeneralPropertyRow>()
        };
    }

    private static IReadOnlyList<GeneralPropertyRow> BuildPool(IXenConnection conn, InfraTreeNode node)
    {
        var pool = FindPool(conn, node.OpaqueRef) ?? Helpers.GetPoolOfOne(conn);
        var coordinator = Helpers.GetCoordinator(conn);
        var hosts = conn.Cache.Hosts?.Length ?? 0;
        var vms = conn.Cache.VMs?.Count(vm => vm.IsRealVm()) ?? 0;
        var srs = conn.Cache.SRs?.Count(sr => sr != null && !sr.IsToolsSR() && sr.Show(false)) ?? 0;
        var networks = conn.Cache.Networks?.Count(n => n != null && n.Show(false)) ?? 0;

        var rows = new List<GeneralPropertyRow>
        {
            new("Name", IdentifierPrivacy.ClusterName(pool != null ? Helpers.GetName(pool) : node.Title)),
            new("Address", IdentifierPrivacy.Address(conn.HostnameWithPort)),
            new("Coordinator", coordinator != null ? IdentifierPrivacy.ServerName(Helpers.GetName(coordinator)) : "—"),
            new("Hosts", hosts.ToString()),
            new("VMs", vms.ToString()),
            new("Storage repositories", srs.ToString()),
            new("Networks", networks.ToString())
        };

        if (pool != null)
        {
            rows.Add(new("HA", pool.ha_enabled ? "Enabled" : "Disabled"));
            if (pool.ha_enabled)
                rows.Add(new("HA host failures to tolerate", pool.ha_host_failures_to_tolerate.ToString()));

            rows.Add(new("UUID", IdentifierPrivacy.Uuid(pool.uuid)));
            AddTags(rows, pool);

            if (!string.IsNullOrWhiteSpace(pool.name_description))
                rows.Add(new("Description", pool.name_description));
        }

        return rows;
    }

    private static IReadOnlyList<GeneralPropertyRow> BuildHost(IXenConnection conn, InfraTreeNode node)
    {
        var host = FindHost(conn, node.OpaqueRef);
        if (host == null)
            return new[] { new GeneralPropertyRow("Name", IdentifierPrivacy.ServerName(node.Title)) };

        var rows = new List<GeneralPropertyRow>
        {
            new("Name", IdentifierPrivacy.ServerName(Helpers.GetName(host))),
            new("Address", IdentifierPrivacy.Address(string.IsNullOrWhiteSpace(host.address) ? host.hostname : host.address)),
            new("Role", Helpers.HostIsCoordinator(host) ? "Coordinator" : "Member"),
            new("Product", FormatHostProduct(host)),
            new("Enabled", FormatHostEnabled(host))
        };

        AddHostCpu(rows, conn, host);

        var metrics = conn.Resolve(host.metrics);
        if (metrics != null)
        {
            rows.Add(new("Memory total", Util.MemorySizeStringSuitableUnits(metrics.memory_total, true)));
            rows.Add(new("Memory free", Util.MemorySizeStringSuitableUnits(host.memory_available_calc(), true)));
        }

        var bios = host.bios_strings;
        var software = host.software_version;
        AddHostDetail(rows, "Manufacturer", bios?.GetValueOrDefault("system-manufacturer"),
            software?.GetValueOrDefault("oem_manufacturer"));
        AddHostDetail(rows, "Server model", bios?.GetValueOrDefault("system-product-name"),
            software?.GetValueOrDefault("oem_model"));
        AddHostDetail(rows, "BIOS vendor", bios?.GetValueOrDefault("bios-vendor"));
        AddHostDetail(rows, "BIOS version", bios?.GetValueOrDefault("bios-version"));
        AddHostDetail(rows, "Build number", host.BuildNumberRaw());
        AddHostDetail(rows, "Xen version", software?.GetValueOrDefault("xen"));
        AddHostDetail(rows, "XAPI version", host.GetXapiVersion(), software?.GetValueOrDefault("xapi"));
        AddHostDetail(rows, "Linux kernel", software?.GetValueOrDefault("linux"));

        var uptime = host.Uptime();
        if (uptime != null)
            rows.Add(new("Server uptime", uptime.ToString()));

        var agentUptime = host.AgentUptime();
        if (agentUptime != null)
            rows.Add(new("Toolstack uptime", agentUptime.ToString()));

        var iqn = host.GetIscsiIqn();
        if (!string.IsNullOrWhiteSpace(iqn))
            rows.Add(new("iSCSI IQN", iqn));

        rows.Add(new("Autoboot VMs", host.GetVmAutostartEnabled() ? "Enabled" : "Disabled"));

        if (host.external_auth_type == Auth.AUTH_TYPE_AD &&
            !string.IsNullOrWhiteSpace(host.external_auth_service_name))
        {
            rows.Add(new("AD domain", host.external_auth_service_name));
        }

        rows.Add(new("UUID", IdentifierPrivacy.Uuid(host.uuid)));
        AddTags(rows, host);

        var description = software == null ? host.name_description : host.Description();
        if (!string.IsNullOrWhiteSpace(description))
            rows.Add(new("Description", description));

        return rows;
    }

    private static void AddHostCpu(List<GeneralPropertyRow> rows, IXenConnection conn, Host host)
    {
        var info = host.cpu_info;
        var model = Reported(info?.GetValueOrDefault("modelname"));
        var vendor = Reported(info?.GetValueOrDefault("vendor"));
        decimal.TryParse(info?.GetValueOrDefault("speed")?.Trim(), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var speed);

        // Older hosts may only have individual CPU records. Resolve just the missing fields from this host.
        if (host.host_CPUs is { } cpus)
        {
            foreach (var cpuRef in cpus)
            {
                if (model != null && vendor != null && speed > 0)
                    break;
                if (conn.Resolve(cpuRef) is not { } cpu)
                    continue;
                model ??= Reported(cpu.modelname);
                vendor ??= Reported(cpu.vendor);
                if (speed <= 0 && cpu.speed > 0)
                    speed = cpu.speed;
            }
        }

        AddHostDetail(rows, "CPU model", model);
        AddHostDetail(rows, "CPU vendor", vendor);
        if (speed > 0)
            rows.Add(new("CPU speed", $"{speed:0.###} MHz"));

        var logical = host.CpuCount();
        if (logical <= 0)
            logical = host.host_CPUs?.Count ?? 0;
        var sockets = host.CpuSockets();
        var threads = Topology("threads_per_core");
        var cores = Topology("cores_per_socket");
        // CpuCount includes SMT threads. Dividing by sockets alone can double the physical core count.
        if (cores == 0 && logical > 0 && sockets > 0 && threads > 0 && logical % ((long)sockets * threads) == 0)
            cores = logical / sockets / threads;

        AddCount("Logical CPUs", logical);
        AddCount("CPU sockets", sockets);
        AddCount("Cores per socket", cores);
        AddCount("Threads per core", threads);
        AddCount("NUMA nodes", Topology("nr_nodes"));

        int Topology(string key)
        {
            if (int.TryParse(info?.GetValueOrDefault(key), out var count) && count > 0)
                return count;
            return int.TryParse(host.cpu_configuration?.GetValueOrDefault(key), out count) && count > 0 ? count : 0;
        }

        void AddCount(string label, int count)
        {
            if (count > 0)
                rows.Add(new(label, count.ToString()));
        }
    }

    private static readonly HashSet<string> MissingHostValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "unknown", "(unknown)", "N/A", "None", "Not Specified", "Default string", "To Be Filled By O.E.M.",
        "System Manufacturer", "System Product Name"
    };

    private static string? Reported(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) || MissingHostValues.Contains(trimmed) ? null : trimmed;
    }

    private static void AddHostDetail(List<GeneralPropertyRow> rows, string label, string? value, string? fallback = null)
    {
        if ((Reported(value) ?? Reported(fallback)) is { } detail)
            rows.Add(new(label, detail));
    }

    private static IReadOnlyList<GeneralPropertyRow> BuildVm(IXenConnection conn, InfraTreeNode node)
    {
        var vm = FindVm(conn, node.OpaqueRef);
        if (vm == null)
            return new[] { new GeneralPropertyRow("Name", IdentifierPrivacy.VmName(node.Title)) };

        var home = vm.Home();
        var rows = new List<GeneralPropertyRow>
        {
            new("Name", IdentifierPrivacy.VmName(Helpers.GetName(vm))),
            new("Power state", FormatPowerState(vm.power_state)),
            new("Home server", home != null ? IdentifierPrivacy.ServerName(Helpers.GetName(home)) : "—"),
            new("OS", string.IsNullOrWhiteSpace(vm.GetOSName()) ? "—" : vm.GetOSName()),
            new("Virtualization mode", vm.IsHVM() ? "HVM" : "PV"),
            new("vCPUs", FormatVcpus(vm)),
            new("Memory", Util.MemorySizeStringSuitableUnits(vm.memory_static_max, true))
        };

        if (vm.memory_dynamic_min != vm.memory_dynamic_max ||
            vm.memory_dynamic_max != vm.memory_static_max)
        {
            rows.Add(new(
                "Dynamic memory",
                $"{Util.MemorySizeStringSuitableUnits(vm.memory_dynamic_min, true)} – {Util.MemorySizeStringSuitableUnits(vm.memory_dynamic_max, true)}"));
        }

        var ips = CollectVmIps(conn, vm);
        if (ips.Count > 0)
        {
            var display = IdentifierPrivacy.HideIpAddresses
                ? IdentifierPrivacy.Placeholder
                : string.Join(", ", ips);
            rows.Add(new("IP addresses", display));
        }

        var runningTime = vm.RunningTime();
        if (runningTime != null)
            rows.Add(new("Uptime", runningTime.ToString()));

        AddVirtualisationStatus(rows, vm);

        if (!string.IsNullOrWhiteSpace(vm.AffinityServerString()) &&
            !string.Equals(vm.AffinityServerString(), home != null ? Helpers.GetName(home) : null, StringComparison.Ordinal))
        {
            rows.Add(new("Affinity", vm.AffinityServerString()));
        }

        rows.Add(new("UUID", IdentifierPrivacy.Uuid(vm.uuid)));
        AddTags(rows, vm);

        var description = vm.Description();
        if (!string.IsNullOrWhiteSpace(description))
            rows.Add(new("Description", description));

        return rows;
    }

    private static IReadOnlyList<GeneralPropertyRow> BuildSr(IXenConnection conn, InfraTreeNode node)
    {
        var sr = FindSr(conn, node.OpaqueRef);
        if (sr == null)
            return new[] { new GeneralPropertyRow("Name", node.Title) };

        var rows = new List<GeneralPropertyRow>
        {
            new("Name", Helpers.GetName(sr)),
            new("Type", sr.FriendlyTypeName()),
            new("Shared", sr.shared ? "Yes" : "No")
        };

        if (sr.content_type != SR.Content_Type_ISO && sr.GetSRType(false) != SR.SRTypes.udev)
            rows.Add(new("Size", sr.SizeString()));

        var used = Util.DiskSizeString(sr.physical_utilisation);
        var free = Util.DiskSizeString(sr.FreeSpace());
        rows.Add(new("Used", used));
        rows.Add(new("Free", free));

        var scsiId = sr.GetScsiID();
        if (!string.IsNullOrWhiteSpace(scsiId))
            rows.Add(new("SCSI ID", scsiId));

        var pool = Helpers.GetPool(conn);
        if (pool != null)
            rows.Add(new("Pool", Helpers.GetName(pool)));
        else
        {
            var coordinator = Helpers.GetCoordinator(conn);
            if (coordinator != null)
                rows.Add(new("Server", Helpers.GetName(coordinator)));
        }

        rows.Add(new("UUID", sr.uuid));
        AddTags(rows, sr);

        if (!string.IsNullOrWhiteSpace(sr.name_description))
            rows.Add(new("Description", sr.name_description));

        return rows;
    }

    private static string FormatHostProduct(Host host)
    {
        var brand = Reported(host.ProductBrand());
        var version = Reported(host.ProductVersionText()) ?? Reported(host.ProductVersion());
        if (brand == null)
            return version ?? "—";
        return version == null ? brand : $"{brand} {version}";
    }

    private static string FormatHostEnabled(Host host)
    {
        if (!host.IsLive())
            return "Not live";
        if (!host.enabled)
            return host.MaintenanceMode() ? "Maintenance mode" : "Disabled";
        return "Yes";
    }

    private static string FormatPowerState(vm_power_state state) => state switch
    {
        vm_power_state.Running => "Running",
        vm_power_state.Halted => "Halted",
        vm_power_state.Paused => "Paused",
        vm_power_state.Suspended => "Suspended",
        _ => state.ToString()
    };

    private static string FormatVcpus(VM vm)
    {
        if (vm.VCPUs_max > 0 && vm.VCPUs_max != vm.VCPUs_at_startup)
            return $"{vm.VCPUs_at_startup} (max {vm.VCPUs_max})";
        return vm.VCPUs_at_startup.ToString();
    }

    private static List<string> CollectVmIps(IXenConnection conn, VM vm)
    {
        var ips = new List<string>();
        foreach (var vif in conn.ResolveAll(vm.VIFs))
        {
            if (vif == null)
                continue;
            var network = conn.Resolve(vif.network);
            if (network != null && network.IsGuestInstallerNetwork())
                continue;

            foreach (var ip in vif.IPAddresses())
            {
                if (!string.IsNullOrWhiteSpace(ip) && !ips.Contains(ip))
                    ips.Add(ip);
            }
        }

        return ips;
    }

    private static void AddVirtualisationStatus(List<GeneralPropertyRow> rows, VM vm)
    {
        if (vm.power_state != vm_power_state.Running)
            return;

        var gm = vm.Connection?.Resolve(vm.guest_metrics);
        if (gm == null)
        {
            rows.Add(new("Guest tools", "Not reported"));
            return;
        }

        var drivers = gm.PV_drivers_installed()
            ? (gm.PV_drivers_up_to_date ? "Installed (up to date)" : "Installed (update available)")
            : "Not installed";
        rows.Add(new("Guest tools", drivers));
    }

    private static void AddTags(List<GeneralPropertyRow> rows, IXenObject xenObject)
    {
        var tags = Tags.GetTags(xenObject);
        if (tags is { Length: > 0 })
            rows.Add(new("Tags", string.Join(", ", tags.OrderBy(t => t))));
    }

    private static Pool? FindPool(IXenConnection conn, string? opaqueRef)
        => string.IsNullOrEmpty(opaqueRef)
            ? null
            : conn.Resolve(new XenRef<Pool>(opaqueRef));

    private static Host? FindHost(IXenConnection conn, string? opaqueRef)
        => string.IsNullOrEmpty(opaqueRef)
            ? null
            : conn.Resolve(new XenRef<Host>(opaqueRef));

    private static VM? FindVm(IXenConnection conn, string? opaqueRef)
        => string.IsNullOrEmpty(opaqueRef)
            ? null
            : conn.Resolve(new XenRef<VM>(opaqueRef));

    private static SR? FindSr(IXenConnection conn, string? opaqueRef)
        => string.IsNullOrEmpty(opaqueRef)
            ? null
            : conn.Resolve(new XenRef<SR>(opaqueRef));
}

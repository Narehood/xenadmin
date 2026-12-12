using System.IO.Compression;
using System.IO.Pipes;
using XenAdmin.Actions;
using XenAdmin.Core;
using XenAPI;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace XcpNgCenter.Shell.Tests;

public sealed class DesktopFeaturesTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("desktop-features-");

    [Fact]
    public void ReportExportsRecognizedStagesOnlyAndKeepsRepeatLaunchesSeparate()
    {
        var log = new StartupDiagnostics(() => _root.FullName);
        log.Trace("process-start");
        log.Trace("bootstrap-done");
        log.RecordFailure(new Exception("private-host"));
        log.Trace("process-start");
        log.Trace("secret-fake-stage");
        log.MarkReady();
        var history = DesktopDiagnostics.ReadHistory(_root.FullName);
        Assert.Equal(["Ready", "Failed after bootstrap-done"], history.Select(l => l.Stage));
        var report = DesktopDiagnostics.Report(history, null);
        Assert.DoesNotContain("secret", report);
        Assert.DoesNotContain("private-host", report);
        Assert.DoesNotContain("pid=", report);
        Assert.DoesNotContain(_root.Name, report);
    }

    [Fact]
    public void IntegrityCountsMissingAndChangedFilesWithoutExtractingPaths()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            foreach (var file in new[] { "CORECLR.dll", "XcpNgCenter.Shell.exe", "XcpNgCenter.Shell.dll",
                "../outside.dll", @"..\outside.dll", @"C:\root.dll", "a/other.exe", "file:alternate.dll" })
            {
                using var writer = new StreamWriter(zip.CreateEntry(file).Open());
                writer.Write("good");
            }
        }
        File.WriteAllText(Path.Combine(_root.FullName, "coreclr.dll"), "good");
        File.WriteAllText(Path.Combine(_root.FullName, "XcpNgCenter.Shell.exe"), "oops");
        stream.Position = 0;
        var result = DesktopDiagnostics.CompareZip(stream, _root.FullName, TestContext.Current.CancellationToken);
        Assert.Equal(new DesktopDiagnostics.Integrity(3, 1, 1), result);
        Assert.Equal(2, _root.GetFiles().Length);
    }

    [Fact]
    public void LocalPackageRejectsDuplicateRootNamesAndReleasesTheFile()
    {
        var path = Path.Combine(_root.FullName, "test.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var file in new[] { "coreclr.dll", "XcpNgCenter.Shell.exe", "XcpNgCenter.Shell.dll", "CORECLR.DLL" })
                zip.CreateEntry(file);
        }
        Assert.Throws<InvalidDataException>(() =>
            DesktopDiagnostics.CompareLocalZip(path, _root.FullName, TestContext.Current.CancellationToken));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    [Fact]
    public async Task DesktopReadinessUsesAnExplicitPerLaunchSignal()
    {
        var id = Guid.NewGuid().ToString("N");
        using var listener = new NamedPipeServerStream("xcpng-" + id, PipeDirection.In, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var wait = listener.WaitForConnectionAsync(timeout.Token);
        Assert.False(wait.IsCompleted);
        var signal = ShellUpdateInstaller.SignalReadyAsync(id);
        await wait;
        var buffer = new byte[1];
        await listener.ReadExactlyAsync(buffer, timeout.Token);
        Assert.True(await signal);
        Assert.Equal(1, buffer[0]);
    }

    [Fact]
    public async Task MissingBrokerReturnsUnconfirmedInsteadOfFailingStartup()
    {
        Assert.False(await ShellUpdateInstaller.SignalReadyAsync(Guid.NewGuid().ToString("N"), 50));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task MissingCacheRootRejectsRestartBeforeCheckingTheBroker(string? cacheRoot)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => ShellUpdateInstaller.WaitForRestartBrokerAsync(
            _root.FullName, cacheRoot, TimeSpan.FromSeconds(1), _ => throw new InvalidOperationException()));
        Assert.Empty(_root.GetFileSystemInfos());
    }

    [Fact]
    public void BrokerLossCannotAuthorizeRollbackOrCleanup()
    {
        var prefix = Path.Combine(_root.FullName, "broker");
        Assert.Equal(ShellUpdateInstaller.RestartDecision.Unknown,
            ShellUpdateInstaller.WaitForRestartDecision(prefix, TimeSpan.Zero));
        File.WriteAllText(prefix + ".restore", "ignored input");
        Assert.Equal(ShellUpdateInstaller.RestartDecision.Restore,
            ShellUpdateInstaller.WaitForRestartDecision(prefix, TimeSpan.FromSeconds(1)));
        File.WriteAllText(prefix + ".accepted", "");
        Assert.Equal(ShellUpdateInstaller.RestartDecision.Accepted,
            ShellUpdateInstaller.WaitForRestartDecision(prefix, TimeSpan.FromSeconds(1)));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(3, false, true)]
    [InlineData(2, true, true)]
    [InlineData(4, false, false)]
    public void HiddenConsoleDoesNotKeepTunnelOpen(int tab, bool detached, bool active) =>
        Assert.Equal(active, ConsoleSessionSyncPolicy.ViewerActive(tab, detached));

    [Fact]
    public void SnapshotCreationRechecksPermissionsAndNamesWhenTheCacheChanges()
    {
        var vm = new VM { allowed_operations = [vm_operations.snapshot] };
        var policies = new List<VMSS>();
        Assert.Null(SnapshotSchedule.CreationError(vm, policies, "Nightly"));
        policies.Add(new VMSS { name_label = "nightly" });
        Assert.Contains("already exists", SnapshotSchedule.CreationError(vm, policies, "Nightly"));
        vm.allowed_operations = [];
        Assert.Contains("no longer permits", SnapshotSchedule.CreationError(vm, policies, "Weekly"));
        Assert.NotNull(SnapshotSchedule.CreationError(null, policies, "Weekly"));
    }

    [Theory]
    [InlineData(vmss_frequency.hourly, 1)]
    [InlineData(vmss_frequency.daily, 2)]
    [InlineData(vmss_frequency.weekly, 3)]
    public void PoolScheduleUsesServerTimeAndBoundedRetention(vmss_frequency frequency, int fields)
    {
        var definition = new SnapshotSchedule(" Nightly ", frequency, 2, 45, DayOfWeek.Tuesday, 7);
        var policy = definition.Build(new VM());
        Assert.Equal("Nightly", policy.name_label);
        Assert.True(policy.enabled);
        Assert.Equal(vmss_type.snapshot, policy.type);
        Assert.Equal(7, policy.retained_snapshots);
        Assert.Equal(fields, policy.schedule.Count);
        Assert.Equal("45", policy.schedule["min"]);
        if (fields >= 2) Assert.Equal("2", policy.schedule["hour"]);
        if (fields == 3) Assert.Equal("tuesday", policy.schedule["days"]);
        Assert.Throws<ArgumentException>(() => (definition with { Retention = 11 }).Build(new VM()));
        Assert.Throws<ArgumentException>(() => (definition with { Retention = 0 }).Build(new VM()));
        Assert.Throws<ArgumentException>(() => (definition with { Minute = 1 }).Build(new VM()));
        Assert.Throws<ArgumentException>(() => (definition with { Name = " " }).Build(new VM()));
    }

    [Fact]
    public void SearchUsesDisplayedNamesAndFavoritesSurviveReopen()
    {
        using var server = new JsonRpcTransportTests.RpcServer();
        using var conn = HeartbeatLifecycleTests.Connection(server);
        conn.Cache.UpdateFrom(conn, [
            new ObjectChange(typeof(VM), "vm", new VM { uuid = "vm-id", name_label = "private-guest" }),
            new ObjectChange(typeof(Host_metrics), "metrics", new Host_metrics { live = true, memory_total = 100, memory_free = 5 })]);
        var host = conn.Resolve(new XenRef<Host>("synthetic-host"));
        host.metrics = new("metrics");
        host.enabled = true;
        var node = new ServerNode { Connection = conn, IsConnected = true };
        var root = new InfraTreeNode { Server = node, Kind = InfraNodeKind.Host, Title = "Host A",
            OpaqueRef = "synthetic-host", StatusTooltip = "Connected" };
        root.Children.Add(new InfraTreeNode { Server = node, Kind = InfraNodeKind.Vm, Title = "Guest A", OpaqueRef = "vm" });
        var path = Path.Combine(_root.FullName, "settings.json");
        using var settings = new ShellAppSettings(path);
        var search = new InventoryViewModel(InventoryMode.Search, [root], settings, _ => { });
        search.Query = "private-guest";
        Assert.Empty(search.Rows);
        search.Query = "gUeSt a";
        var guest = Assert.Single(search.Rows);
        search.FavoriteCommand.Execute(guest);
        Assert.True(guest.Favorite);
        using var restored = new ShellAppSettings(path);
        var saved = new InventoryViewModel(InventoryMode.Search, [root], restored, _ => { }) { OnlyFavorites = true };
        Assert.Equal("Guest A", Assert.Single(saved.Rows).Title);
        Assert.DoesNotContain("Guest A", File.ReadAllText(path));
        var dashboard = new InventoryViewModel(InventoryMode.Health, [root], settings, _ => { }) { OnlyIssues = true };
        Assert.Equal(95d, Assert.Single(dashboard.Rows).Usage);
        Assert.Null(InventoryRow.Percent(0, 0));
        Assert.Equal(100d, InventoryRow.Percent(110, 100));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public void BulkConfirmationBoundsNamesAndReportsExactlyHowManyWereOmitted()
    {
        var rows = Enumerable.Range(1, 5000).Select(i => new InventoryRow
        {
            Node = new InfraTreeNode(), Scope = "Pool\nA", Title = i == 1 ? new string('a', 5000) : $"Guest {i}"
        }).ToArray();
        var preview = InventoryViewModel.DescribeSelection(rows);
        Assert.Equal(11, preview.Split('\n').Length);
        Assert.Contains("Guest 10", preview);
        Assert.DoesNotContain("Guest 11", preview);
        Assert.EndsWith("and 4990 more", preview);
        Assert.True(preview.Length < 1000);
        Assert.DoesNotContain("more", InventoryViewModel.DescribeSelection(rows[..10]));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task BulkStartWaitsForApprovedHaChangeAndUsesRetryResult(bool lowered, bool retrySucceeded)
    {
        using var connection = new XenAdmin.Network.XenConnection();
        AsyncAction ActionFor(string title) => new DelegatedAsyncAction(connection, title, null, null, _ => { }, true);
        var change = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        Action<AsyncAction>? approve = null;
        var operation = BulkVmOperations.StartWithRecoveryAsync(defer =>
        {
            approve = defer;
            return ActionFor("start");
        }, action =>
        {
            if (action.Title == "lower") return change.Task;
            if (++attempts == 1)
            {
                approve!(ActionFor("lower"));
                return Task.FromResult(false);
            }
            retryStarted.SetResult();
            return retry.Task;
        });
        Assert.False(operation.IsCompleted);
        Assert.Equal(1, attempts);
        change.SetResult(lowered);
        if (lowered)
        {
            await retryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(operation.IsCompleted);
            retry.SetResult(retrySucceeded);
        }
        Assert.Equal(lowered && retrySucceeded, await operation);
        Assert.Equal(lowered ? 2 : 1, attempts);
    }

    [Fact]
    public async Task BulkChecksIdentityStateAndAllowedOperationsBeforeEachDispatch()
    {
        var rows = Enumerable.Range(0, 6).Select(i => new InventoryRow
        {
            Title = $"Guest {i}", Scope = "Test", Node = new InfraTreeNode(), Uuid = i.ToString()
        }).ToArray();
        var vms = rows.Select(row => new VM { uuid = row.Uuid, power_state = vm_power_state.Running,
            allowed_operations = [vm_operations.clean_reboot] }).ToArray();
        vms[2].uuid = "replacement";
        vms[3].allowed_operations = [vm_operations.hard_reboot];
        vms[4].is_control_domain = true;
        List<string> sent = [];
        List<int> progress = [];
        var successes = await BulkVmOperations.RunAsync(rows, BulkVmOperations.Operation.Reboot,
            row => vms[Array.IndexOf(rows, row)], (vm, op) =>
            {
                sent.Add(vm.uuid);
                vms[1].power_state = vm_power_state.Halted;
                return Task.FromResult(vm.uuid == "0");
            }, progress.Add, TestContext.Current.CancellationToken);
        Assert.Equal(["0", "5"], sent);
        Assert.Equal([1, 2, 3, 4, 5, 6], progress);
        Assert.Equal(1, successes);
        Assert.Contains("Failed", rows[5].Outcome);
    }

    [Fact]
    public async Task BulkStopLeavesRemainingTargetsAlone()
    {
        using var stop = new CancellationTokenSource();
        var row = new InventoryRow { Title = "VM", Scope = "Test", Node = new InfraTreeNode(), Uuid = "id" };
        var invoked = 0;
        var successes = await BulkVmOperations.RunAsync([row, row], BulkVmOperations.Operation.Start,
            _ => new VM { uuid = "id", power_state = vm_power_state.Halted, allowed_operations = [vm_operations.start] },
            (_, _) => { stop.Cancel(); return Task.FromResult(true); }, _ => invoked++, stop.Token);
        Assert.Equal(1, successes);
        Assert.Equal(1, invoked);
    }

    public void Dispose() => _root.Delete(true);
}

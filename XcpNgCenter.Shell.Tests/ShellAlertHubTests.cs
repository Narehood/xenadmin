using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using Avalonia.Threading;
using XenAdmin.Alerts;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using XcpNgCenter.Shell.Alerts;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace XcpNgCenter.Shell.Tests;

[Collection("Infrastructure rendering")]
public sealed class ShellAlertHubTests(InfrastructureRenderingFixture rendering)
{
    [Fact]
    public Task SeedPublishesOneSortedBatchAndSkipsExistingAndFilteredMessages()
        => WithShell((main, hub) =>
        {
            using var server = Server("one");
            var changes = Enumerable.Range(0, 128).Select(i => Add($"m-{i}", i * 37 % 128)).ToList();
            changes.Add(Add("graph", 500, "VM_STARTED"));
            changes.Add(Add("squelched", 501, "HA_POOL_OVERCOMMITTED"));
            changes.Add(Add("alarm", 502, "ALARM"));
            server.Cache.UpdateFrom(server, changes);
            var existing = ShellMessageAlert.ParseMessage(server.Resolve(new XenRef<Message>("m-0")));
            Alert.AddAlert(existing);
            var original = Assert.Single(main.AlertItems);
            var notifications = new List<NotifyCollectionChangedAction>();
            main.AlertItems.CollectionChanged += (_, e) => notifications.Add(e.Action);
            var commandUpdates = 0;
            main.DismissAllAlertsCommand.CanExecuteChanged += (_, _) => commandUpdates++;
            var additions = 0;
            void OnChanged(object? sender, CollectionChangeEventArgs e)
            {
                if (e.Action == CollectionChangeAction.Add) additions++;
            }
            Alert.RegisterAlertCollectionChanged(OnChanged);
            try
            {
                hub.Attach(server);
                hub.Attach(server);
            }
            finally { Alert.DeregisterAlertCollectionChanged(OnChanged); }

            Assert.Equal(1, additions);
            Assert.Equal(1, commandUpdates);
            Assert.Equal([NotifyCollectionChangedAction.Reset], notifications);
            Assert.Equal(129, Alert.AlertCount);
            Assert.Equal(129, main.AlertCount);
            Assert.Equal("99+", main.AlertsBadgeText);
            Assert.Equal(129, main.AlertItems.Select(row => row.Alert.uuid).Distinct().Count());
            Assert.Same(original, main.AlertItems[^1]);
            Assert.IsType<ShellAlarmMessageAlert>(main.AlertItems[0].Alert);
            Assert.Equal(new[] { 502 }.Concat(Enumerable.Range(0, 128).Reverse()),
                main.AlertItems.Select(row => (int)(row.Alert.Timestamp - Epoch).TotalSeconds));
        });

    [Fact]
    public Task FilteredSeedStillDeliversLiveMessages()
        => WithShell((main, hub) =>
        {
            using var server = Server("one");
            server.Cache.UpdateFrom(server, [Add("graph", 1, "VM_STARTED"), Add("quiet", 2, "HA_POOL_OVERCOMMITTED")]);
            var notifications = new List<NotifyCollectionChangedAction>();
            main.AlertItems.CollectionChanged += (_, e) => notifications.Add(e.Action);
            hub.Attach(server);
            Assert.Empty(notifications);
            Assert.False(main.HasAlertItems);

            server.Cache.UpdateFrom(server, [Add("live")]);
            Assert.Equal([NotifyCollectionChangedAction.Add], notifications);
            Assert.Equal("live", Assert.Single(main.AlertItems).Alert.uuid);
            Assert.True(main.HasAlertsBadge);

            main.AlertItems[0].Alert.Dismissing = true;
            Alert.RefreshAlertAt(0);
            Assert.Empty(main.AlertItems);
            Assert.False(main.HasAlertsBadge);
        });

    [Fact]
    public Task OneUnformattableAlertDoesNotHideTheRestOfTheBatch()
        => WithShell((main, hub) =>
        {
            using var server = Server("one");
            server.Cache.UpdateFrom(server, [Add("old"), Add("broken"), Add("new")]);
            Alert.AddAlert(new BrokenAlert(server.Resolve(new XenRef<Message>("broken"))));
            hub.Attach(server);
            Assert.Equal(["new", "old"], Ids(main));
            Assert.Equal(Alert.NonDismissingAlertCount, main.AlertCount);
        });

    private sealed class BrokenAlert(Message message) : ShellMessageAlert(message)
    {
        public override string Description => throw new FormatException("Synthetic alert formatting error");
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(20, false)]
    [InlineData(128, false)]
    [InlineData(129, true)]
    public Task SecondServerResetsTheExistingHistoryOnlyForLargeBatches(int incoming, bool reset)
        => WithShell((main, hub) =>
        {
            using var first = Server("first");
            using var second = Server("second");
            first.Cache.UpdateFrom(first, Enumerable.Range(0, 500).Select(i => Add($"a-{i}", i * 2)).ToList());
            second.Cache.UpdateFrom(second, Enumerable.Range(0, incoming).Select(i => Add($"b-{i}", i * 2 + 1)).ToList());
            hub.Attach(first);
            var selected = main.AlertItems[250];
            selected.IsSelected = true;
            var changes = new List<NotifyCollectionChangedAction>();
            main.AlertItems.CollectionChanged += (_, e) => changes.Add(e.Action);

            hub.Attach(second);

            if (reset)
                Assert.Equal([NotifyCollectionChangedAction.Reset], changes);
            else
                Assert.Equal(Enumerable.Repeat(NotifyCollectionChangedAction.Add, incoming), changes);
            Assert.Equal(500 + incoming, main.AlertCount);
            Assert.Same(selected, main.AlertItems[250]);
            Assert.True(selected.IsSelected);
            Assert.Equal(["b-1", "a-1", "b-0", "a-0"], Ids(main).TakeLast(4));

            changes.Clear();
            hub.Detach(second);
            Assert.Equal([NotifyCollectionChangedAction.Reset], changes);
            Assert.Equal(500, main.AlertCount);
            Assert.Same(selected, main.AlertItems[250]);
            Assert.True(selected.IsSelected);
        });

    [Fact]
    public Task OtherServersKeepTheirRowsSelectionAndPendingDismissalAcrossBatches()
        => WithShell((main, hub) =>
        {
            using var a = Server("one");
            using var b = Server("two");
            a.Cache.UpdateFrom(a, [Add("same"), Add("a"), Add("pending", -1)]);
            b.Cache.UpdateFrom(b, [Add("same"), Add("b"), Add("newest", 1)]);
            hub.Attach(a);
            var selected = main.AlertItems[1];
            selected.IsSelected = true;
            var pending = main.AlertItems[2];
            pending.Alert.Dismissing = true;
            pending.RefreshDismissable();

            hub.Attach(b);
            Assert.Equal(["newest", "b", "same", "a", "same", "pending"], Ids(main));
            Assert.Same(b, main.AlertItems[2].Alert.Connection);
            Assert.Same(selected, main.AlertItems[4]);
            Assert.Same(pending, main.AlertItems[5]);
            Assert.False(pending.CanDismiss);
            Assert.Equal(5, main.AlertCount);
            Assert.True(main.DismissSelectedAlertsCommand.CanExecute(null));
            Assert.True(main.DismissAllAlertsCommand.CanExecute(null));

            var notifications = new List<NotifyCollectionChangedAction>();
            main.AlertItems.CollectionChanged += (_, e) => notifications.Add(e.Action);
            b.Cache.UpdateFrom(b, [Add("live"), Add("hidden", 2, "VM_CLONED"),
                Add("quiet", 3, "HA_POOL_OVERCOMMITTED"), Remove("same")]);
            Assert.Equal([NotifyCollectionChangedAction.Add, NotifyCollectionChangedAction.Remove], notifications);
            Assert.Equal(["newest", "live", "b", "a", "same", "pending"], Ids(main));
            hub.Detach(b);
            Assert.Same(selected, main.AlertItems[1]);
            Assert.True(selected.IsSelected);
            Assert.True(main.HasSelectedAlerts);
            Assert.Equal(2, main.AlertCount);
            a.Cache.UpdateFrom(a, [Remove("same")]);
            Assert.False(main.HasSelectedAlerts);
            Assert.False(main.DismissSelectedAlertsCommand.CanExecute(null));
            hub.Detach(a);
            Assert.Empty(main.AlertItems);
            Assert.False(main.HasAlertsBadge);
            Assert.False(main.DismissAllAlertsCommand.CanExecute(null));
        });

    [Fact]
    public Task CacheChangesDuringSeedAreAppliedAfterTheBatch()
        => WithShell((main, hub) =>
        {
            using var server = Server("one");
            server.Cache.UpdateFrom(server, [Add("first"), Add("second")]);
            void OnSeed(object? sender, NotifyCollectionChangedEventArgs e)
            {
                main.AlertItems.CollectionChanged -= OnSeed;
                UpdateOnWorker(server, Remove("first"), Add("late"));
            }
            main.AlertItems.CollectionChanged += OnSeed;
            hub.Attach(server);
            Assert.Equal(["second", "first"], Ids(main));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(["late", "second"], Ids(main));
            Assert.Equal(2, main.AlertCount);
        });

    [Fact]
    public Task LiveChangesCannotOvertakeQueuedChangesForTheSameReference()
        => WithShell((main, hub) =>
        {
            using var server = Server("one");
            server.Cache.UpdateFrom(server, [Add("same")]);
            hub.Attach(server);
            UpdateOnWorker(server, Remove("same"), Add("temporary"));
            server.Cache.UpdateFrom(server, [Add("same", 1), Remove("temporary")]);
            Dispatcher.UIThread.RunJobs();

            var current = Assert.IsType<ShellMessageAlert>(Assert.Single(main.AlertItems).Alert);
            Assert.Same(server.Resolve(new XenRef<Message>("same")), current.Message);
            Assert.Equal(1, main.AlertCount);
        });

    [Fact]
    public Task QueuedChangesCannotCrossDetachReattachOrDisposal()
        => WithShell((main, hub) =>
        {
            using var server = Server("one");
            server.Cache.UpdateFrom(server, [Add("same"), Add("old")]);
            hub.Attach(server);
            UpdateOnWorker(server, Remove("same"), Add("obsolete"));
            Assert.Equal(["old", "same"], Ids(main));

            hub.Detach(server);
            server.Cache.UpdateFrom(server, [Remove("old"), Remove("obsolete"), Add("same", 1)]);
            hub.Attach(server);
            var replacement = Assert.Single(main.AlertItems);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(replacement, Assert.Single(main.AlertItems));
            Assert.Equal("same", replacement.Alert.uuid);
            Assert.Equal(1, main.AlertCount);

            UpdateOnWorker(server, Add("after-dispose"));
            hub.Dispose();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(main.AlertItems);
            Assert.Equal(0, Alert.AlertCount);
            Assert.Equal(0, main.AlertCount);
        });

    private Task WithShell(Action<MainViewModel, ShellAlertHub> test)
        => rendering.Run(() =>
        {
            // Isolate all profile paths and suppress startup update checks, as in the desktop smoke test.
            var profile = typeof(ShellPaths).GetField("_smokeRoot", BindingFlags.NonPublic | BindingFlags.Static)!;
            var previous = profile.GetValue(null);
            var root = Directory.CreateTempSubdirectory("shell-alerts-");
            profile.SetValue(null, root.FullName);
            try
            {
                using var settings = new ShellAppSettings();
                using var main = new MainViewModel(new SavedServerStore(), settings);
                var hub = (ShellAlertHub)typeof(MainViewModel)
                    .GetField("_alertHub", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main)!;
                test(main, hub);
            }
            finally
            {
                profile.SetValue(null, previous);
                root.Delete(recursive: true);
            }
        });

    private static readonly DateTime Epoch = new(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);

    private static XenConnection Server(string name)
    {
        var server = new XenConnection { Hostname = name, FriendlyName = name };
        server.Cache.UpdateFrom(server, [
            new ObjectChange(typeof(Pool), "pool", new Pool { uuid = "p", name_label = name, master = new("host") }),
            new ObjectChange(typeof(Host), "host", new Host { uuid = "h", name_label = name })
        ]);
        return server;
    }

    private static ObjectChange Add(string id, int seconds = 0, string name = "FAILED_LOGIN_ATTEMPTS")
        => new(typeof(Message), id, new Message
        {
            uuid = id, name = name, cls = cls.Host, obj_uuid = "h", body = id, priority = 3,
            timestamp = Epoch.AddSeconds(seconds)
        });

    private static ObjectChange Remove(string id) => new(typeof(Message), id, null);

    private static string[] Ids(MainViewModel main) => main.AlertItems.Select(row => row.Alert.uuid).ToArray();

    // Queue the real cache notifications without letting the UI drain them until the test is ready.
    private static void UpdateOnWorker(XenConnection server, params ObjectChange[] changes)
        => Task.Factory.StartNew(() =>
        {
            Assert.False(Dispatcher.UIThread.CheckAccess());
            server.Cache.UpdateFrom(server, changes);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();
}

using System.ComponentModel;
using System.Reflection;
using Avalonia.Threading;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

[Collection("Infrastructure rendering")]
public sealed class SavedServerStartupTests(InfrastructureRenderingFixture rendering)
{
    [Fact]
    public Task RestoresDistinctEndpointsInOrderAndPinsTheFirstWithoutLiveTreeUpdates()
    {
        using var protection = MainPasswordProtection.Create("synthetic main password");
        return WithProfile(new(2, protection.Metadata, [
            new("[invalid", "ignored"),
            new("zeta.invalid", "first", protection.Protect("synthetic server password")),
            new("ZETA.invalid:443", "duplicate"),
            new("zeta.invalid:8443", "second"),
            new("alpha.invalid", "third")
        ]), model =>
        {
            Assert.True(model.RequiresMainPassword);
            Assert.Equal(["zeta.invalid", "zeta.invalid:8443", "alpha.invalid"],
                model.Servers.Select(s => s.Address));
            Assert.Equal(["first", "second", "third"], model.Servers.Select(s => s.Username));
            Assert.Equal([443, 8443, 443], model.Servers.Select(s => s.Port));
            Assert.Equal(model.Servers.Count, model.InfrastructureRoots.Count);
            for (var i = 0; i < model.Servers.Count; i++)
            {
                var server = model.Servers[i];
                var root = model.InfrastructureRoots[i];
                Assert.Same(server, root.Server);
                Assert.True(server.IsDisconnected);
                Assert.Null(server.Connection);
                Assert.Null(server.Password);
                Assert.Equal($"placeholder:{server.Address}", root.OpaqueRef);
                Assert.Same(ShellStatusIcons.HostDisconnected, root.StatusIcon);
            }
            Assert.Equal(0, model.LayoutChanges);
            Assert.Same(model.Servers[0], model.SelectedServer);
            Assert.Same(model.InfrastructureRoots[0], model.SelectedInfraNode);
            model.SelectedInfraNode = null;
            Dispatcher.UIThread.RunJobs();
            Assert.Same(model.InfrastructureRoots[0], model.SelectedInfraNode);
        });
    }

    [Fact]
    public Task CancellingAConnectionStillReplacesAndSelectsOnlyItsExistingRoot() =>
        WithProfile(new(2, null, [new("one.invalid", "first"), new("two.invalid", "second")]), model =>
        {
            var first = model.InfrastructureRoots[0];
            var second = model.InfrastructureRoots[1];
            model.SelectedInfraNode = second;
            model.Servers[1].IsConnecting = true;
            var changes = model.LayoutChanges;
            model.CancelConnectSelectedCommand.Execute(null);

            Assert.Equal(changes + 1, model.LayoutChanges);
            Assert.Equal(2, model.InfrastructureRoots.Count);
            Assert.Same(first, model.InfrastructureRoots[0]);
            Assert.NotSame(second, model.InfrastructureRoots[1]);
            Assert.Same(model.Servers[1], model.InfrastructureRoots[1].Server);
            Assert.Same(model.InfrastructureRoots[1], model.SelectedInfraNode);
            Assert.True(model.CanReconnectSelected);
        });

    [Fact]
    public Task NoValidEndpointKeepsTheWelcomePage() =>
        WithProfile(new(2, null, [new("[invalid", "ignored")]), model =>
        {
            Assert.Empty(model.Servers);
            Assert.Empty(model.InfrastructureRoots);
            Assert.True(model.ShowWelcome);
            Assert.Null(model.SelectedInfraNode);
            Assert.Null(model.SelectedServer);
        });

    private Task WithProfile(SavedServerStore.Document profile, Action<ObservedModel> check) => rendering.Run(() =>
    {
        // The serialized rendering collection lets us scope desktop smoke mode to this
        // test. It isolates default paths and disables the background update check.
        var smokeRoot = typeof(ShellPaths).GetField("_smokeRoot", BindingFlags.NonPublic | BindingFlags.Static)!;
        var previous = smokeRoot.GetValue(null);
        var directory = Directory.CreateTempSubdirectory("saved-server-startup-");
        try
        {
            smokeRoot.SetValue(null, directory.FullName);
            using var settings = new ShellAppSettings { AutoReconnectSavedServers = false };
            var store = new SavedServerStore();
            store.Commit(profile);
            using var model = new ObservedModel(store, settings);
            check(model);
        }
        finally
        {
            smokeRoot.SetValue(null, previous);
            directory.Delete(recursive: true);
        }
    });

    private sealed class ObservedModel(SavedServerStore store, ShellAppSettings settings) : MainViewModel(store, settings)
    {
        public int LayoutChanges { get; private set; }

        protected override void OnPropertyChanged(PropertyChangedEventArgs e)
        {
            // HasServers becomes true on the first add, before the first placeholder.
            if (e.PropertyName == nameof(HasServers) && HasServers)
                TreeLayoutChanging += () => LayoutChanges++;
            base.OnPropertyChanged(e);
        }
    }
}

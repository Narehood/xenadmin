using System.Reflection;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using XcpNgCenter.Shell.Views;
using XenAdmin.Core;
using XenAPI;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace XcpNgCenter.Shell.Tests;

[Collection("Infrastructure rendering")]
public sealed class StorageViewportTests(InfrastructureRenderingFixture rendering)
{
    [Fact]
    public Task StorageRowsFollowTheViewportAndCurrentSelection()
        => rendering.Run(() =>
        {
            // Install Fluent before constructing MainWindow so the tab templates load.
            var theme = new FluentTheme();
            var app = Application.Current!;
            var root = Directory.CreateTempSubdirectory("storage-viewport-");
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var profile = typeof(ShellPaths).GetField("_smokeRoot", flags)!;
            var privacy = typeof(IdentifierPrivacy).GetField("_settings", flags)!;
            var previousRoot = profile.GetValue(null);
            var previousSettings = privacy.GetValue(null);
            MainWindow? window = null;
            try
            {
                // As in desktop smoke tests, isolate settings and disable automatic update checks.
                profile.SetValue(null, root.FullName);
                app.Styles.Add(theme);
                window = new MainWindow { Width = 1400, Height = 920 };
                CheckStorageTab(window);
            }
            finally
            {
                window?.Close();
                app.Styles.Remove(theme);
                privacy.SetValue(null, previousSettings);
                profile.SetValue(null, previousRoot);
                root.Delete(recursive: true);
            }
        });

    private static void CheckStorageTab(MainWindow window)
    {
        using var rpc = new JsonRpcTransportTests.RpcServer();
        using var connection = HeartbeatLifecycleTests.Connection(rpc);
        connection.Session.opaque_ref = null; // No logout request for this synthetic connection.
        const int count = 500;
        var disks = Enumerable.Range(0, count).Select(i => new XenRef<VDI>($"d-{i}")).ToList();
        connection.Cache.UpdateFrom(connection, [
            new ObjectChange(typeof(SR), "large", new SR { VDIs = disks }),
            new ObjectChange(typeof(SR), "small", new SR { VDIs = [new("single")] }),
            new ObjectChange(typeof(SR), "empty", new SR()),
            new ObjectChange(typeof(VDI), "single", new VDI { name_label = "Only disk", managed = true, SR = new("small") }),
            .. disks.Select((disk, i) => new ObjectChange(typeof(VDI), disk.opaque_ref, new VDI
            {
                name_label = $"Disk {i:D3}", type = vdi_type.user, managed = true,
                virtual_size = (i + 1L) << 30, sharable = i % 2 == 0, SR = new("large")
            }))
        ]);

        using var settings = new ShellAppSettings();
        using var main = new MainViewModel(new SavedServerStore(), settings);
        var server = new ServerNode { Connection = connection, IsConnected = true };
        main.Servers.Add(server);
        window.DataContext = main;
        window.Show();
        main.SelectedDetailTabIndex = 1;
        Select("large");
        var rows = Assert.Single(window.GetVisualDescendants().OfType<ItemsControl>(),
            control => ReferenceEquals(control.ItemsSource, main.StorageItems));
        var scroll = Assert.Single(rows.GetVisualAncestors().OfType<ScrollViewer>());
        Assert.Equal(count, rows.ItemCount);
        Assert.True(Shows("Virtual disks"));
        Assert.True(Shows(count.ToString()));
        Assert.True(Shows("Repositories"));
        CheckRow(0, "Disk 000");

        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Layout();
        scroll.ScrollToEnd();
        CheckRow(count - 1, "Disk 499");
        connection.Resolve(disks[^1]).name_label = "Renamed";
        main.NotifyPrivacyChanged(); // Refresh the same selection while scrolled to the end.
        CheckRow(count - 1, "Renamed");
        scroll.ScrollToHome();
        CheckRow(0, "Disk 000");

        Select("small");
        Assert.Single(rows.GetRealizedContainers());
        CheckRow(0, "Only disk");
        Select("empty");
        CheckEmpty();
        Select("large");
        scroll.ScrollToEnd();
        CheckRow(count - 1, "Renamed");
        main.DisconnectSelectedCommand.Execute(null);
        Layout();
        Assert.Empty(main.StorageTotals);
        CheckEmpty();

        void Select(string key)
        {
            main.SelectedInfraNode = new InfraTreeNode { Kind = InfraNodeKind.Storage, Server = server, OpaqueRef = key };
            Layout();
        }

        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        bool Shows(string text) => scroll.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsEffectivelyVisible && t.Text == text);

        void CheckEmpty()
        {
            Assert.Empty(main.StorageItems);
            Assert.Empty(rows.GetRealizedContainers());
            Assert.True(Shows("No storage objects for this selection."));
            Assert.False(Shows("Repositories"));
        }

        void CheckRow(int index, string name)
        {
            Layout();
            // Allow room for different font metrics and cached rows around the viewport.
            Assert.InRange(rows.GetRealizedContainers().Count(), 1, 32);
            var row = main.StorageItems[index];
            Assert.Equal(name, row.Primary);
            var container = rows.ContainerFromIndex(index);
            Assert.NotNull(container);
            Assert.Same(row, container.DataContext);
            var cells = container.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToArray();
            Assert.Equal([row.Primary, row.Size, row.Secondary, row.Meta, row.Detail], cells.Select(t => t.Text));
            Assert.All(cells, t => Assert.Equal(t.Text, ControlAutomationPeer.CreatePeerForElement(t).GetName()));
            var position = container.TranslatePoint(default, scroll);
            Assert.NotNull(position);
            Assert.InRange(position.Value.Y, 0, scroll.Bounds.Height - container.Bounds.Height);
        }
    }
}

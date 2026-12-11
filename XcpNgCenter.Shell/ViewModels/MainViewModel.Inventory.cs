using CommunityToolkit.Mvvm.Input;
using XenAPI;
using XcpNgCenter.Shell.Views;
using Task = System.Threading.Tasks.Task;

namespace XcpNgCenter.Shell.ViewModels;

public partial class MainViewModel
{
    [RelayCommand]
    private async Task BrowseInventoryAsync(InventoryMode mode)
    {
        if (GetMainWindow() is not { } owner) return;
        var window = new InventoryWindow();
        window.DataContext = new InventoryViewModel(mode, InfrastructureRoots, _appSettings, row => window.Close(row));
        var item = await window.ShowDialog<InventoryRow?>(owner);
        if (item == null) return;
        // An inventory refresh or reconnect may have replaced a node while the window was open.
        var server = item.Node.Server;
        if (ReferenceEquals(server?.Connection, item.Connection)
            && (item.NetworkRef == null || item.Connection?.Resolve(new XenRef<Network>(item.NetworkRef))?.uuid == item.Uuid))
        {
            foreach (var root in InfrastructureRoots)
            {
                if (!ReferenceEquals(root.Server, server)
                    || !ReferenceEquals(FindByOpaqueRef(root, item.Node.OpaqueRef), item.Node)) continue;
                ExpandAncestors(root, item.Node);
                SelectInfraNode(item.Node);
                if (item.NetworkRef != null) SelectedDetailTabIndex = 2;
                return;
            }
        }
        StatusMessage = "This item is no longer available. Refresh the inventory and try again.";
    }
}

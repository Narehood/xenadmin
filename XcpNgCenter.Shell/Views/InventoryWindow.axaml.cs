using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using XcpNgCenter.Shell.ViewModels;

namespace XcpNgCenter.Shell.Views;

public partial class InventoryWindow : Window
{
    public InventoryWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Filter.Focus();
        Closing += (_, args) =>
        {
            if (DataContext is InventoryViewModel { Running: true } vm)
            {
                args.Cancel = true;
                vm.StopCommand.Execute(null);
            }
        };
    }

    private void OnClose(object? sender, RoutedEventArgs args) => Close();

    private void OnDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (args.Source is TextBlock && DataContext is InventoryViewModel vm)
            vm.OpenCommand.Execute(null);
    }
}

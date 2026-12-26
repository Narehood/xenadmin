using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace XcpNgCenter.Shell.Controls;

public sealed class ActionLogList : ItemsControl, ICustomKeyboardNavigation
{
    protected override Type StyleKeyOverride => typeof(ItemsControl);

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        if (e.Source is not Control button || RowFor(button) is not { } row)
        {
            base.OnGotFocus(e);
            return;
        }

        // ItemsControl would mark the button active, immediately releasing a row
        // kept alive by VirtualizingStackPanel when the user scrolled it offscreen.
        KeyboardNavigation.SetTabOnceActiveElement(this, row);

        // Wrapped rows can shift the viewport after ScrollViewer's initial focus scroll.
        if (e.NavigationMethod == NavigationMethod.Tab)
            Dispatcher.UIThread.Post(() =>
            {
                if (button.IsFocused)
                    button.BringIntoView();
            }, DispatcherPriority.Loaded);
    }

    (bool handled, IInputElement? next) ICustomKeyboardNavigation.GetNext(
        IInputElement element, NavigationDirection direction)
    {
        if (direction is not (NavigationDirection.Next or NavigationDirection.Previous))
            return default;

        // Normal tab order within a row. Across rows use the history index, since recycled
        // containers can appear in any visual order and the next row might not exist yet.
        var forward = direction == NavigationDirection.Next;
        var index = forward ? 0 : ItemCount - 1;
        if (RowFor(element) is { } row)
        {
            var edge = forward ? FocusManager.FindLastFocusableElement(row) : FocusManager.FindFirstFocusableElement(row);
            if (element != edge)
                return default;

            index = IndexFromContainer(row) + (forward ? 1 : -1);
        }

        if (index < 0 || index >= ItemCount)
            return (true, null);

        if (ContainerFromIndex(index) == null)
            ScrollIntoView(index);
        if (ContainerFromIndex(index) is not { } target)
            return default;

        return (true, forward ? FocusManager.FindFirstFocusableElement(target) : FocusManager.FindLastFocusableElement(target));
    }

    private Control? RowFor(object? element) =>
        (element as Visual)?.FindAncestorOfType<Control>(false, c => c.GetVisualParent() == ItemsPanelRoot);
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace XcpNgCenter.Shell.Controls;

public sealed class GlobalAlertList : ItemsControl, ICustomKeyboardNavigation
{
    protected override Type StyleKeyOverride => typeof(ItemsControl);

    (bool handled, IInputElement? next) ICustomKeyboardNavigation.GetNext(
        IInputElement element, NavigationDirection direction)
    {
        if (direction is not (NavigationDirection.Next or NavigationDirection.Previous))
            return default;

        // Leave tabbing within an alert to Avalonia. Across alerts, recycled containers
        // can be out of order and a tall message may leave the next row unrealized.
        var forward = direction == NavigationDirection.Next;
        var step = forward ? 1 : -1;
        var index = forward ? 0 : ItemCount - 1;
        if (element is Visual visual &&
            visual.FindAncestorOfType<Control>(false, c => c.GetVisualParent() == ItemsPanelRoot) is { } row)
        {
            var edge = forward ? FocusManager.FindLastFocusableElement(row) : FocusManager.FindFirstFocusableElement(row);
            if (element != edge)
                return default;
            index = IndexFromContainer(row) + step;
        }

        for (; index >= 0 && index < ItemCount; index += step)
        {
            if (ContainerFromIndex(index) == null)
                ScrollIntoView(index);
            if (ContainerFromIndex(index) is not { } target)
                return default;
            var next = forward ? FocusManager.FindFirstFocusableElement(target) : FocusManager.FindLastFocusableElement(target);
            if (next != null)
                return (true, next);
        }
        return (true, null);
    }
}

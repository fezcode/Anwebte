using Avalonia.Controls;
using Avalonia.Threading;

namespace Anwebte.App.Views;

/// <summary>
/// A destructive button acts on its second click: the first turns its label into "Sure?" for a few seconds. No dialog,
/// so nothing modal blocks the window (or a headless test).
/// </summary>
public static class ConfirmTwice
{
    const string Armed = "confirm-armed";

    public static void Click(Button button, Action act)
    {
        if (button.Tag as string == Armed)
        {
            button.Tag = null;
            if (button.GetValue(OriginalProperty) is { } original) button.Content = original;
            act();
            return;
        }
        button.SetValue(OriginalProperty, button.Content);
        button.Tag = Armed;
        button.Content = button.Content is string ? "Sure?" : button.Content;
        if (button.Content is not string) ToolTip.SetTip(button, "Click again to confirm");
        DispatcherTimer.RunOnce(() =>
        {
            if (button.Tag as string != Armed) return;
            button.Tag = null;
            button.Content = button.GetValue(OriginalProperty);
        }, TimeSpan.FromSeconds(4));
    }

    static readonly Avalonia.AttachedProperty<object?> OriginalProperty =
        Avalonia.AvaloniaProperty.RegisterAttached<Button, Button, object?>("ConfirmOriginal");
}

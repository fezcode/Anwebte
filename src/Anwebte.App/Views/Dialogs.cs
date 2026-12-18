using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anwebte.App.Views;

/// <summary>Small WHDM-styled modal dialogs.</summary>
public static class Dialogs
{
    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string confirmText, bool destructive = true)
    {
        var result = false;
        var dialog = Shell(title, 420);
        var confirm = new Button { Content = confirmText, Classes = { "signal" }, IsDefault = true };
        var cancel = new Button { Content = "Cancel", Classes = { "text" }, IsCancel = true };
        confirm.Click += (_, _) => { result = true; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = Body(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } }, cancel, confirm);
        await dialog.ShowDialog(owner);
        return result;
    }

    /// <summary>Three-way choice; returns the index of the button pressed (the last one on Escape or close).</summary>
    public static async Task<int> ChooseAsync(Window owner, string title, string message, string primary, string secondary, string cancel)
    {
        var result = 2;
        var dialog = Shell(title, 460);
        var a = new Button { Content = primary, Classes = { "signal" }, IsDefault = true };
        var b = new Button { Content = secondary, Classes = { "text" } };
        var c = new Button { Content = cancel, Classes = { "text" }, IsCancel = true };
        a.Click += (_, _) => { result = 0; dialog.Close(); };
        b.Click += (_, _) => { result = 1; dialog.Close(); };
        c.Click += (_, _) => { result = 2; dialog.Close(); };
        dialog.Content = Body(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } }, c, b, a);
        await dialog.ShowDialog(owner);
        return result;
    }

    public static async Task<string?> PromptAsync(Window owner, string title, string label, string initial, string confirmText)
    {
        string? result = null;
        var dialog = Shell(title, 420);
        var box = new TextBox { Text = initial };
        var confirm = new Button { Content = confirmText, Classes = { "signal" }, IsDefault = true };
        var cancel = new Button { Content = "Cancel", Classes = { "text" }, IsCancel = true };
        confirm.Click += (_, _) => { result = box.Text?.Trim(); dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        var content = new StackPanel { Spacing = 6, Children = { new TextBlock { Text = label, Classes = { "fieldLabel" } }, box } };
        dialog.Content = Body(title, content, cancel, confirm);
        dialog.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await dialog.ShowDialog(owner);
        return string.IsNullOrEmpty(result) ? null : result;
    }

    internal static Window Shell(string title, double width) => new()
    {
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        CanResize = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ShowInTaskbar = false,
        ExtendClientAreaToDecorationsHint = true,
        ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.NoChrome,
        ExtendClientAreaTitleBarHeightHint = 0,
        SystemDecorations = SystemDecorations.BorderOnly,
        [!Window.BackgroundProperty] = Application.Current!.GetResourceObservable("WindowFallback").ToBinding(),
        [!Window.ForegroundProperty] = Application.Current!.GetResourceObservable("PageInk").ToBinding(),
        FontSize = 13,
    };

    internal static Control Body(string title, Control content, params Button[] buttons)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in buttons) bar.Children.Add(b);
        return new Border
        {
            [!Border.BorderBrushProperty] = Application.Current!.GetResourceObservable("Rule").ToBinding(),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 16, 20, 16),
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 17, [!TextBlock.FontFamilyProperty] = Application.Current!.GetResourceObservable("Numeric").ToBinding() },
                    content,
                    bar,
                },
            },
        };
    }
}

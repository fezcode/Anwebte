using Anwebte.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Anwebte.App.Views;

public partial class KeyValueTableView : UserControl
{
    public static readonly StyledProperty<string> KeyHeaderProperty = AvaloniaProperty.Register<KeyValueTableView, string>(nameof(KeyHeader), "Key");
    public static readonly StyledProperty<string> ValueHeaderProperty = AvaloniaProperty.Register<KeyValueTableView, string>(nameof(ValueHeader), "Value");
    public static readonly StyledProperty<bool> ShowKindProperty = AvaloniaProperty.Register<KeyValueTableView, bool>(nameof(ShowKind));
    public static readonly StyledProperty<bool> KeysEditableProperty = AvaloniaProperty.Register<KeyValueTableView, bool>(nameof(KeysEditable), true);
    public static readonly StyledProperty<string?> WorkspaceRootProperty = AvaloniaProperty.Register<KeyValueTableView, string?>(nameof(WorkspaceRoot));

    public KeyValueTableView() => InitializeComponent();

    public string KeyHeader { get => GetValue(KeyHeaderProperty); set => SetValue(KeyHeaderProperty, value); }
    public string ValueHeader { get => GetValue(ValueHeaderProperty); set => SetValue(ValueHeaderProperty, value); }
    public bool ShowKind { get => GetValue(ShowKindProperty); set => SetValue(ShowKindProperty, value); }
    public bool KeysEditable { get => GetValue(KeysEditableProperty); set => SetValue(KeysEditableProperty, value); }
    public string? WorkspaceRoot { get => GetValue(WorkspaceRootProperty); set => SetValue(WorkspaceRootProperty, value); }

    void RemoveRow(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is KeyValueRowViewModel row && DataContext is KeyValueTableViewModel table) table.Remove(row);
    }

    async void PickFile(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not KeyValueRowViewModel row || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false, Title = "Choose a file to send" });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) row.Value = FilePaths.ForWorkspace(path, WorkspaceRoot);
    }
}

public static class FilePaths
{
    /// <summary>Paths inside the workspace are stored relative (with '/'), so the request works in any clone.</summary>
    public static string ForWorkspace(string path, string? root)
    {
        if (root is null) return path;
        var rel = Path.GetRelativePath(root, path);
        return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? path : rel.Replace('\\', '/');
    }
}

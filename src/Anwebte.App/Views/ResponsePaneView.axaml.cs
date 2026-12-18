using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Anwebte.App.Views;

public partial class ResponsePaneView : UserControl
{
    public ResponsePaneView() => InitializeComponent();

    ResponseViewModel? Vm => DataContext as ResponseViewModel;

    void ViewClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && (sender as Control)?.Tag is string view) vm.View = view;
    }

    async void CopyClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(vm.DisplayText);
    }

    async void SaveClick(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Result.Body is not { } body || TopLevel.GetTopLevel(this) is not { } top) return;
        var ext = Vm.Language switch { "json" => ".json", "xml" => ".xml", "html" => ".html", "javascript" => ".js", _ => Vm.IsBinary ? ".bin" : ".txt" };
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save response body", SuggestedFileName = "response" + ext });
        if (file is null) return;
        await using var target = await file.OpenWriteAsync();
        await using var source = body.OpenRead();
        await source.CopyToAsync(target);
    }
}

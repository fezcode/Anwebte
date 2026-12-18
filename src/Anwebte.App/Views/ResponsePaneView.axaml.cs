using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Anwebte.App.Views;

public partial class ResponsePaneView : UserControl
{
    ResponseViewModel? _vm;

    public ResponsePaneView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= VmChanged;
            _vm = Vm;
            if (_vm is not null) _vm.PropertyChanged += VmChanged;
            UpdatePreview();
        };
        DetachedFromVisualTree += (_, _) => PreviewHost.Content = null;
    }

    ResponseViewModel? Vm => DataContext as ResponseViewModel;

    void VmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ResponseViewModel.View) or nameof(ResponseViewModel.RawText) or nameof(ResponseViewModel.Visualization)) UpdatePreview();
    }

    /// <summary>The native preview exists only while the Preview view is showing; leaving it tears the browser down.</summary>
    void UpdatePreview()
    {
        var visualize = Vm is { IsVisualizeView: true, CanVisualize: true };
        if (Vm is not { } vm || !(visualize || vm is { IsPreviewView: true, CanPreview: true }))
        {
            PreviewHost.Content = null;
            return;
        }
        var preview = Services.HtmlPreview.Current;
        PreviewHost.Content = preview.IsAvailable
            ? visualize ? preview.Create(vm.Visualization!, allowScripts: true) : preview.Create(vm.RawText!)
            : new TextBlock
            {
                Text = "The preview needs the Microsoft Edge WebView2 runtime, which is not installed on this computer.",
                Margin = new Avalonia.Thickness(18, 16), TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Foreground = Avalonia.Media.Brushes.Black,
            };
    }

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

using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Anwebte.App.Views;

public partial class PerfView : UserControl
{
    public PerfView() => InitializeComponent();

    PerfPageViewModel? Vm => DataContext as PerfPageViewModel;

    async void StartClick(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.RunAsync(); }
    void StopClick(object? sender, RoutedEventArgs e) => Vm?.Stop();

    async void SaveClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { Result: not null } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save the performance report", SuggestedFileName = "performance.html", DefaultExtension = "html" });
        if (file?.TryGetLocalPath() is { } path) await File.WriteAllTextAsync(path, vm.ReportHtml());
    }
}

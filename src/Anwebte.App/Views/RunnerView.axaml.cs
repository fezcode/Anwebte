using Anwebte.App.ViewModels;
using Anwebte.Core.Run;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Anwebte.App.Views;

public partial class RunnerView : UserControl
{
    public RunnerView() => InitializeComponent();

    RunnerPageViewModel? Vm => DataContext as RunnerPageViewModel;

    async void RunClick(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.RunCommand.ExecuteAsync(null); }
    void StopClick(object? sender, RoutedEventArgs e) => Vm?.Cancel();
    void UpClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is RunnerRequestRow r) Vm?.MoveUp(r); }
    void DownClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is RunnerRequestRow r) Vm?.MoveDown(r); }
    async void DeleteRunClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is RunSummary s && Vm is { } vm) await vm.DeleteRunAsync(s); }
    void ClearRunsClick(object? sender, RoutedEventArgs e) { if (sender is Button b && Vm is { } vm) ConfirmTwice.Click(b, () => _ = vm.ClearRunsAsync()); }

    async void RecentClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is RunSummary s && Vm is { } vm) await vm.ShowRunAsync(s); }

    async void BrowseClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Runner data", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("CSV or JSON") { Patterns = ["*.csv", "*.tsv", "*.json"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) vm.DataPath = path;
    }

    async void ExportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || (sender as Control)?.Tag is not string kind || await vm.ExportTextAsync(kind) is not { } text
            || TopLevel.GetTopLevel(this) is not { } top) return;
        var ext = kind switch { "junit" => "xml", "html" => "html", _ => "json" };
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export the run", SuggestedFileName = $"{vm.Title} run.{ext}" });
        if (file is null) return;
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(text);
    }
}

using Anwebte.App.ViewModels;
using Anwebte.Core.Variables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Anwebte.App.Views;

public partial class BodyEditorView : UserControl
{
    public static readonly StyledProperty<Func<VariableScopes?>?> ScopesProperty = AvaloniaProperty.Register<BodyEditorView, Func<VariableScopes?>?>(nameof(Scopes));
    public static readonly StyledProperty<string?> WorkspaceRootProperty = AvaloniaProperty.Register<BodyEditorView, string?>(nameof(WorkspaceRoot));

    public BodyEditorView() => InitializeComponent();

    public Func<VariableScopes?>? Scopes { get => GetValue(ScopesProperty); set => SetValue(ScopesProperty, value); }
    public string? WorkspaceRoot { get => GetValue(WorkspaceRootProperty); set => SetValue(WorkspaceRootProperty, value); }

    async void PickBinary(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not BodyEditorViewModel vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false, Title = "Choose the body file" });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) vm.BinaryFile = FilePaths.ForWorkspace(path, WorkspaceRoot);
    }

    async void FetchSchemaClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is Anwebte.App.ViewModels.BodyEditorViewModel { FetchSchema: { } fetch }) await fetch();
    }
}

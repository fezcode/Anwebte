using Avalonia.Platform.Storage;
using Anwebte.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Anwebte.App.Views;

public partial class SidebarView : UserControl
{
    const string DragFormat = "anwebte/tree-node";
    Point? _pressAt;
    TreeNodeViewModel? _pressed;

    public SidebarView()
    {
        InitializeComponent();
        Tree.AddHandler(DragDrop.DragOverEvent, TreeDragOver);
        Tree.AddHandler(DragDrop.DropEvent, TreeDrop);
    }

    SidebarViewModel Vm => (SidebarViewModel)DataContext!;

    static TreeNodeViewModel? NodeOf(object? sender) => (sender as Control)?.DataContext as TreeNodeViewModel;

    void NodeTapped(object? sender, TappedEventArgs e)
    {
        if (NodeOf(sender) is { IsRenaming: false } node) Vm.Activate(node);
    }

    void NodePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = NodeOf(sender);
        _pressAt = e.GetPosition(this);
    }

    async void NodePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is null || _pressAt is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var d = e.GetPosition(this) - _pressAt.Value;
        if (Math.Abs(d.X) + Math.Abs(d.Y) < 6 || _pressed.IsCollection) return;
        var node = _pressed;
        _pressed = null;
        _pressAt = null;
        var data = new DataObject();
        data.Set(DragFormat, node);
        await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
    }

    void TreeDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DragFormat) && TargetOf(e) is not null ? DragDropEffects.Move : DragDropEffects.None;
    }

    void TreeDrop(object? sender, DragEventArgs e)
    {
        if (e.Data.Get(DragFormat) is TreeNodeViewModel dragged && TargetOf(e) is { } target) Vm.DropOn(target, dragged);
    }

    static TreeNodeViewModel? TargetOf(DragEventArgs e) =>
        (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault()?.DataContext as TreeNodeViewModel;

    async void TreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm.Selected is not { } node || node.IsRenaming) return;
        switch (e.Key)
        {
            case Key.F2: Vm.StartRename(node); e.Handled = true; break;
            case Key.Enter: Vm.Activate(node); e.Handled = true; break;
            case Key.D when e.KeyModifiers == KeyModifiers.Control: Vm.Duplicate(node); e.Handled = true; break;
            case Key.Delete: e.Handled = true; await ConfirmDelete(node); break;
        }
    }

    async Task ConfirmDelete(TreeNodeViewModel node)
    {
        var what = node.IsRequest ? "request" : node.IsCollection ? "collection" : "folder";
        var extra = node.IsFolder && node.Count > 0 ? $" and the {node.Count} requests in it" : "";
        if (TopLevel.GetTopLevel(this) is Window owner
            && await Dialogs.ConfirmAsync(owner, $"Delete {what}", $"Delete \"{node.Name}\"{extra}? The files are removed from the workspace folder.", "Delete"))
            Vm.Delete(node);
    }

    void RenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (NodeOf(sender) is not { } node) return;
        if (e.Key == Key.Enter) { Vm.CommitRename(node); e.Handled = true; Tree.Focus(); }
        else if (e.Key == Key.Escape) { node.IsRenaming = false; e.Handled = true; Tree.Focus(); }
    }

    void RenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (NodeOf(sender) is { } node) Vm.CommitRename(node);
    }

    void RenameAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is TextBox box)
            box.PropertyChanged += (_, a) =>
            {
                if (a.Property == IsVisibleProperty && box.IsVisible)
                {
                    box.Focus();
                    box.SelectAll();
                }
            };
    }

    TreeNodeViewModel? MenuNode(object? sender) => (sender as MenuItem)?.DataContext as TreeNodeViewModel;

    void MenuOpen(object? sender, RoutedEventArgs e) { if (MenuNode(sender) is { } n) Vm.Activate(n); }

    void MenuNewRequest(object? sender, RoutedEventArgs e) { if (MenuNode(sender) is { } n) { Vm.Selected = n; Vm.NewRequest(); } }

    void MenuNewFolder(object? sender, RoutedEventArgs e) { if (MenuNode(sender) is { } n) { Vm.Selected = n; Vm.NewFolder(); } }

    async void MenuExport(object? sender, RoutedEventArgs e)
    {
        if (MenuNode(sender) is not { } n || TopLevel.GetTopLevel(this) is not Window owner || owner.DataContext is not MainWindowViewModel main) return;
        var choice = await Dialogs.ChooseAsync(owner, "Export collection",
            "Include secret values (passwords, tokens, secret variables) in the file? Anyone with the file can read them.",
            "Without secrets", "Include secrets", "Cancel");
        if (choice == 2) return;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Export as Postman v2.1", SuggestedFileName = n.Name + ".postman_collection.json", DefaultExtension = "json",
        });
        if (file?.TryGetLocalPath() is { } path) main.ExportCollection(n, path, includeSecrets: choice == 1);
    }

    async void MenuExportOpenApi(object? sender, RoutedEventArgs e)
    {
        if (MenuNode(sender) is not { } n || TopLevel.GetTopLevel(this) is not Window owner || owner.DataContext is not MainWindowViewModel main) return;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Export as OpenAPI 3.1", SuggestedFileName = n.Name + ".openapi.json", DefaultExtension = "json",
        });
        if (file?.TryGetLocalPath() is { } path) await main.ExportOpenApiAsync(n, path);
    }

    async void MenuDocs(object? sender, RoutedEventArgs e)
    {
        if (MenuNode(sender) is not { } n || TopLevel.GetTopLevel(this) is not Window owner || owner.DataContext is not MainWindowViewModel main) return;
        var file = await owner.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Generate API documentation", SuggestedFileName = n.Name + ".html", DefaultExtension = "html",
        });
        if (file?.TryGetLocalPath() is { } path) await main.GenerateDocsAsync(n, path);
    }

    async void MenuSyncOpenApi(object? sender, RoutedEventArgs e)
    {
        if (MenuNode(sender) is { } n && TopLevel.GetTopLevel(this) is Window { DataContext: MainWindowViewModel main }) await main.SyncOpenApiAsync(n);
    }

    async void MenuCopyCurl(object? sender, RoutedEventArgs e)
    {
        if (MenuNode(sender) is not { Item: Anwebte.Core.Model.RequestItem r } || TopLevel.GetTopLevel(this) is not Window owner
            || owner.DataContext is not MainWindowViewModel main) return;
        var tab = main.Open(r);
        if (owner.Clipboard is { } clipboard && tab.CopyAsCurl() is { } curl) await clipboard.SetTextAsync(curl);
        main.InfoText = "Copied the request as a cURL command.";
    }

    void MenuSettings(object? sender, RoutedEventArgs e) { if (MenuNode(sender) is { } n) Vm.ShowFolderSettings(n); }

    void MenuRename(object? sender, RoutedEventArgs e) { if (MenuNode(sender) is { } n) Vm.StartRename(n); }

    void MenuDuplicate(object? sender, RoutedEventArgs e) { if (MenuNode(sender) is { } n) Vm.Duplicate(n); }

    async void MenuDelete(object? sender, RoutedEventArgs e) { if (MenuNode(sender) is { } n) await ConfirmDelete(n); }

    void NewCollectionClick(object? sender, RoutedEventArgs e) => Vm.NewCollection();

    void NewEnvironmentClick(object? sender, RoutedEventArgs e) => Vm.RequestNewEnvironment();

    void GlobalsClick(object? sender, RoutedEventArgs e) => Vm.ActivateGlobals();

    void CookiesClick(object? sender, RoutedEventArgs e) => Vm.ActivateCookies();

    void MenuPerformance(object? sender, RoutedEventArgs e)
    {
        if (MenuNode(sender)?.Item is Anwebte.Core.Model.FolderItem f) Vm.ActivatePerformance(f);
    }

    void MenuRun(object? sender, RoutedEventArgs e)
    {
        if (MenuNode(sender)?.Item is Anwebte.Core.Model.FolderItem f) Vm.ActivateRunner(f);
    }
    void CompareEnvironmentsClick(object? sender, RoutedEventArgs e) => Vm.ActivateCompareEnvironments();

    void EnvUseClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is EnvironmentRowViewModel r) Vm.UseEnvironment(r); }
    void EnvEditClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is EnvironmentRowViewModel r) Vm.ActivateEnvironment(r); }

    void EnvTapped(object? sender, TappedEventArgs e)
    {
        if (EnvList.SelectedItem is EnvironmentRowViewModel row) Vm.ActivateEnvironment(row);
    }

    void ClearHistoryClick(object? sender, RoutedEventArgs e) { if (sender is Button b) ConfirmTwice.Click(b, Vm.ClearHistory); }
    void HistoryOpenClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is HistoryDayViewModel d) Vm.ActivateHistory(d); }
    void HistoryDeleteDayClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is HistoryDayViewModel d) Vm.DeleteHistoryDay(d); }

    void HistoryTapped(object? sender, TappedEventArgs e)
    {
        if (HistoryList.SelectedItem is HistoryDayViewModel day) Vm.ActivateHistory(day);
    }
}

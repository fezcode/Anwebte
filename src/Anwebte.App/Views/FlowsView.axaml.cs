using Anwebte.App.Controls;
using Anwebte.App.ViewModels;
using Anwebte.Core.Flows;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class FlowsView : UserControl
{
    public FlowsView() => InitializeComponent();

    FlowsPageViewModel? Vm => DataContext as FlowsPageViewModel;
    FlowEditorViewModel? Editor => Vm?.Editor;

    // What the pointer is doing on the canvas: moving a node, or dragging a wire out of a port.
    FlowNodeViewModel? _dragging;
    Point _last;
    FlowPortViewModel? _wire;

    void NewClick(object? sender, RoutedEventArgs e) => Vm?.NewFlow();

    void FlowSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 1 && e.AddedItems[0] is FlowListing f) Vm?.Open(f);
    }

    // Deleting takes a second click on the same button ("Sure?"), so a stray click never removes a flow.
    void DeleteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.DataContext is not FlowListing f) return;
        if (b.Tag as string != "armed")
        {
            b.Tag = "armed";
            b.Content = "Sure?";
            return;
        }
        Vm?.DeleteFlow(f);
    }

    void AddNodeClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is FlowNodeKind kind) Editor?.AddNode(kind);
    }

    void AddRequestChosen(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox box || box.SelectedItem is not FlowRequestChoice r) return;
        Editor?.AddRequestNode(r);
        box.SelectedItem = null;
    }

    void SaveClick(object? sender, RoutedEventArgs e) => Editor?.Save();
    async void RunClick(object? sender, RoutedEventArgs e) { if (Editor is { } ed) await ed.RunAsync(); }
    void StopClick(object? sender, RoutedEventArgs e) => Editor?.Stop();

    void RemoveWireClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is FlowEdgeViewModel edge) Editor?.Disconnect(edge);
    }

    void DeleteNodeClick(object? sender, RoutedEventArgs e)
    {
        if (Editor is { Selected: { } n } ed) ed.Remove(n);
    }

    static FlowEdgeLayer? Layer(object? surface) => (surface as Panel)?.Children.OfType<FlowEdgeLayer>().FirstOrDefault();

    void SurfacePressed(object? sender, PointerPressedEventArgs e)
    {
        if (Editor is not { } editor || sender is not Panel surface || !e.GetCurrentPoint(surface).Properties.IsLeftButtonPressed) return;
        var at = e.GetPosition(surface);
        if ((e.Source as StyledElement)?.DataContext is FlowPortViewModel port)
        {
            _wire = port;
            e.Pointer.Capture(surface);
            e.Handled = true;
            return;
        }
        // Clicks in the inspector-like text of a node still select it; only the title bar moves it.
        if (editor.NodeAt(at) is { } node)
        {
            editor.Selected = node;
            if (at.Y - node.Y <= FlowNodeViewModel.HeaderHeight)
            {
                _dragging = node;
                _last = at;
                e.Pointer.Capture(surface);
            }
            e.Handled = true;
            return;
        }
        editor.Selected = null;
    }

    void SurfaceMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Panel surface) return;
        var at = e.GetPosition(surface);
        if (_dragging is { } node)
        {
            node.MoveBy(at.X - _last.X, at.Y - _last.Y);
            _last = at;
        }
        else if (_wire is { } port)
            Layer(surface)?.Preview((port.Node.PortPoint(port.Name), at));
    }

    void SurfaceReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Panel surface) return;
        if (_wire is { } port && Editor is { } editor && editor.NodeAt(e.GetPosition(surface)) is { } target)
            editor.Connect(port.Node, port.Name, target);
        Layer(surface)?.Preview(null);
        _wire = null;
        _dragging = null;
        e.Pointer.Capture(null);
    }
}

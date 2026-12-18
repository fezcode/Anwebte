using Anwebte.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Anwebte.App.Controls;

/// <summary>
/// The wires of a flow, under its nodes: a curve from each output port to the input of the node it feeds, in the
/// signal ink (faint for "fail" and "false"), plus the wire being dragged.
/// </summary>
public sealed class FlowEdgeLayer : Control
{
    public static readonly StyledProperty<FlowEditorViewModel?> EditorProperty = AvaloniaProperty.Register<FlowEdgeLayer, FlowEditorViewModel?>(nameof(Editor));

    FlowEditorViewModel? _subscribed;
    (Point From, Point To)? _preview;

    public FlowEditorViewModel? Editor { get => GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

    public FlowEdgeLayer() => IsHitTestVisible = false;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != EditorProperty) return;
        if (_subscribed is not null) _subscribed.GeometryChanged -= InvalidateVisual;
        _subscribed = Editor;
        if (_subscribed is not null) _subscribed.GeometryChanged += InvalidateVisual;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_subscribed is not null) _subscribed.GeometryChanged -= InvalidateVisual;
        _subscribed = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_subscribed is null && Editor is not null) { _subscribed = Editor; _subscribed.GeometryChanged += InvalidateVisual; }
    }

    /// <summary>Shows (or with null, hides) the wire the user is dragging from a port.</summary>
    public void Preview((Point From, Point To)? wire)
    {
        _preview = wire;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Editor is not { } editor) return;
        var signal = new Pen(ThemeBrushes.Get("SignalInk"), 2, lineCap: PenLineCap.Round);
        var faint = new Pen(ThemeBrushes.Get("FaintInk"), 2, dashStyle: new DashStyle([3, 2], 0), lineCap: PenLineCap.Round);
        foreach (var e in editor.Edges) Wire(context, e.IsNegative ? faint : signal, e.Start, e.End);
        if (_preview is { } p) Wire(context, new Pen(ThemeBrushes.Get("SignalInk"), 2, dashStyle: new DashStyle([2, 2], 0)), p.From, p.To);
    }

    static void Wire(DrawingContext context, Pen pen, Point from, Point to)
    {
        // A wire back to the left bends a short way out of each end instead of sweeping across the canvas.
        var bend = to.X >= from.X ? Math.Max(40, (to.X - from.X) / 2) : 60;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(from, false);
            g.CubicBezierTo(new Point(from.X + bend, from.Y), new Point(to.X - bend, to.Y), to);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, geometry);
        context.DrawEllipse(pen.Brush, null, to, 3, 3);
    }
}

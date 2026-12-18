using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anwebte.App.Controls;

/// <summary>
/// A fixed 40×18 pill with a short method or protocol label, colored like WHDM's file-type tags:
/// text in the theme's method color, fill the same color at 18%.
/// </summary>
public sealed class MethodTag : Border
{
    public static readonly StyledProperty<string?> MethodProperty = AvaloniaProperty.Register<MethodTag, string?>(nameof(Method));

    readonly TextBlock _text = new()
    {
        FontSize = 10,
        FontWeight = FontWeight.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 1, 0, 0),
    };

    IDisposable? _subscription;

    public MethodTag()
    {
        Width = 40;
        Height = 18;
        CornerRadius = new CornerRadius(3);
        Child = _text;
        _text[!TextBlock.FontFamilyProperty] = this.GetResourceObservable("Numeric").ToBinding();
    }

    public string? Method
    {
        get => GetValue(MethodProperty);
        set => SetValue(MethodProperty, value);
    }

    public string Label => LabelFor(Method);

    public static string LabelFor(string? method) => (method ?? "").Trim().ToUpperInvariant() switch
    {
        "DELETE" => "DEL",
        "OPTIONS" => "OPT",
        "GRAPHQL" => "GQL",
        "WEBSOCKET" => "WS",
        "GRPC" => "gRPC",
        var m when m.Length > 5 => m[..5],
        var m => m,
    };

    public static string ColorKeyFor(string? method) => (method ?? "").Trim().ToUpperInvariant() switch
    {
        "GET" => "MethodGet",
        "POST" => "MethodPost",
        "PUT" => "MethodPut",
        "PATCH" => "MethodPatch",
        "DELETE" => "MethodDelete",
        "HEAD" => "MethodHead",
        "OPTIONS" => "MethodOptions",
        _ => "MethodOther",
    };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MethodProperty) Refresh();
    }

    protected override void OnAttachedToLogicalTree(Avalonia.LogicalTree.LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        Refresh();
    }

    protected override void OnDetachedFromLogicalTree(Avalonia.LogicalTree.LogicalTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromLogicalTree(e);
        _subscription?.Dispose();
        _subscription = null;
    }

    void Refresh()
    {
        _text.Text = Label;
        _subscription?.Dispose();
        _subscription = this.GetResourceObservable(ColorKeyFor(Method)).Subscribe(new Observer(value =>
        {
            if (value is ISolidColorBrush brush)
            {
                _text.Foreground = brush;
                Background = new SolidColorBrush(brush.Color, 0.18);
            }
        }));
    }

    sealed class Observer(Action<object?> next) : IObserver<object?>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(object? value) => next(value);
    }
}

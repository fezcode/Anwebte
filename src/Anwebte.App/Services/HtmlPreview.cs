using Avalonia.Controls;

namespace Anwebte.App.Services;

/// <summary>Renders an HTML response body. The real one is WebView2; tests swap in a fake.</summary>
public interface IHtmlPreview
{
    bool IsAvailable { get; }
    /// <param name="allowScripts">Inline scripts may run (the visualizer); the network stays blocked either way.</param>
    Control Create(string html, bool allowScripts = false);
}

public static class HtmlPreview
{
    public static readonly IHtmlPreview Default = new WebView2Preview();
    public static IHtmlPreview Current { get; set; } = Default;
}

public sealed class WebView2Preview : IHtmlPreview
{
    bool? _available;

    public bool IsAvailable => _available ??= Probe();

    static bool Probe()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString() is { Length: > 0 }; }
        catch (Exception e) when (e is Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException or DllNotFoundException or BadImageFormatException) { return false; }
    }

    public Control Create(string html, bool allowScripts = false) => new WebView2Host(html, allowScripts);
}

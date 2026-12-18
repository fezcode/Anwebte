using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Anwebte.Core.State;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Microsoft.Web.WebView2.Core;

namespace Anwebte.App.Services;

/// <summary>
/// A WebView2 inside a native child window. The page is shown offline and inert: scripts off, every
/// network fetch answered with 403, and navigation away from the page cancelled.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WebView2Host(string html, bool allowScripts = false) : NativeControlHost
{
    static Task<CoreWebView2Environment>? _environment;

    IntPtr _hwnd;
    CoreWebView2Controller? _controller;
    bool _allowNavigation;
    bool _closed;

    /// <summary>The environment is shared; its data folder lives with the other per-user files.</summary>
    static Task<CoreWebView2Environment> Environment() => _environment ??= CoreWebView2Environment.CreateAsync(null,
        Path.Combine(AppPaths.FromEnvironment().Root, "webview2"),
        new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = false,
            // DNS prefetch and preconnect from <link rel=…> happen below WebResourceRequested; turn them off too.
            AdditionalBrowserArguments = "--dns-prefetch-disable",
        });

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        _hwnd = CreateWindowExW(0, "Static", "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN, 0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        _ = InitAsync();
        return new PlatformHandle(_hwnd, "HWND");
    }

    async Task InitAsync()
    {
        try
        {
            var env = await Environment();
            if (_closed) return;
            var controller = await env.CreateCoreWebView2ControllerAsync(_hwnd);
            if (_closed) { controller.Close(); return; }
            _controller = controller;
            var visualizer = allowScripts ? VisualizerPage.Build(html) : null;
            Harden(controller.CoreWebView2, env, allowScripts, () =>
            {
                if (!_allowNavigation) return false;
                _allowNavigation = false;
                return true;
            }, visualizer);
            Resize();
            _allowNavigation = true;
            if (visualizer is not null)
            {
                await controller.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(VisualizerPage.DisableScript);
                controller.CoreWebView2.Navigate(VisualizerPage.Address);
            }
            else controller.CoreWebView2.NavigateToString(html);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // The pane falls back to text only when the runtime is missing up front; a failure here leaves the area blank.
            System.Diagnostics.Debug.WriteLine("WebView2 preview failed: " + e.Message);
            if (_environment is { IsFaulted: true }) _environment = null;
        }
    }

    /// <summary>Scripts, host objects, dev tools and autofill off; every non-data fetch answered 403; navigation only when <paramref name="allowNavigation"/> says so; no new windows.</summary>
    public static void Harden(CoreWebView2 web, CoreWebView2Environment env, bool allowScripts, Func<bool> allowNavigation, VisualizerPage? page = null)
    {
        var s = web.Settings;
        // Scripts only for the visualizer's own inline code; every fetch below is still refused.
        s.IsScriptEnabled = allowScripts;
        s.IsWebMessageEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.AreDevToolsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        // Every source (the document, iframes, workers): the old two-argument filter misses iframes.
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        web.WebResourceRequested += (_, e) =>
        {
            if (page is not null && e.Request.Uri == VisualizerPage.Address)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(page.Html);
                e.Response = env.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK",
                    $"Content-Type: text/html; charset=utf-8\nContent-Security-Policy: {page.ContentSecurityPolicy}\nCache-Control: no-store");
                return;
            }
            if (!e.Request.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                e.Response = env.CreateWebResourceResponse(null, 403, "Blocked by ANWEBTE preview", "");
        };
        web.NavigationStarting += (_, e) => { if (!allowNavigation()) e.Cancel = true; };
        web.NewWindowRequested += (_, e) => e.Handled = true;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Resize();
    }

    void Resize()
    {
        if (_controller is null) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        _controller.Bounds = new System.Drawing.Rectangle(0, 0, (int)Math.Ceiling(Bounds.Width * scale), (int)Math.Ceiling(Bounds.Height * scale));
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        _closed = true;
        _controller?.Close();
        _controller = null;
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
        _hwnd = IntPtr.Zero;
    }

    const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyWindow(IntPtr hwnd);
}

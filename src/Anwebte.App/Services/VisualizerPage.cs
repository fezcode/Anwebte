namespace Anwebte.App.Services;

/// <summary>
/// How a visualization is shown: from a virtual address answered from memory (no 2 MB limit), with a
/// Content-Security-Policy that refuses every connection, frame, worker and form, and a document-creation script that
/// removes the network APIs a policy does not cover (WebRTC) or that WebView2's request filter does not see
/// (WebSockets, workers). Inline scripts and styles run; images only as data: URLs.
/// </summary>
public sealed record VisualizerPage(string Html, string ContentSecurityPolicy)
{
    public const string Address = "https://visualizer.anwebte.invalid/";

    public const string Policy = "default-src 'none'; script-src 'unsafe-inline' 'unsafe-eval'; style-src 'unsafe-inline'; img-src data:; font-src data:; "
        + "media-src data:; connect-src 'none'; frame-src 'none'; child-src 'none'; worker-src 'none'; object-src 'none'; form-action 'none'; base-uri 'none'; manifest-src 'none'";

    /// <summary>Runs before any page script: these constructors and APIs are gone for the page.</summary>
    public const string DisableScript = """
        (function () {
          var names = ['RTCPeerConnection', 'webkitRTCPeerConnection', 'RTCDataChannel', 'RTCSessionDescription', 'RTCIceCandidate',
                       'WebSocket', 'WebSocketStream', 'EventSource', 'Worker', 'SharedWorker', 'WebTransport', 'BroadcastChannel'];
          names.forEach(function (n) { try { Object.defineProperty(window, n, { value: undefined, writable: false, configurable: false }); } catch (e) { } });
          try { Object.defineProperty(navigator, 'serviceWorker', { value: undefined, configurable: false }); } catch (e) { }
          try { Object.defineProperty(navigator, 'sendBeacon', { value: function () { return false; }, configurable: false }); } catch (e) { }
          try { window.open = function () { return null; }; } catch (e) { }
        })();
        """;

    public static VisualizerPage Build(string html) =>
        // The policy also travels inside the page, in case the header is ever not applied.
        new($"<meta http-equiv=\"Content-Security-Policy\" content=\"{Policy}\">\n" + html, Policy);
}

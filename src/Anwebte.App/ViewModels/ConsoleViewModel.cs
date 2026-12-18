using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Anwebte.Core.Run;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed record ConsoleLine(DateTimeOffset At, string Level, string Text, string? Source)
{
    public string BrushKey => Level switch { "error" => "StatusServerError", "warn" => "StatusRedirect", "info" => "SignalInk", _ => "PageInk" };
    public string TimeText => At.LocalDateTime.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
}

/// <summary>One send in the console: its script output and the raw exchange (credentials masked).</summary>
public sealed partial class ConsoleGroup : ObservableObject
{
    readonly ConsoleViewModel _owner;

    public ConsoleGroup(ConsoleViewModel owner, string title, string statusBrushKey, IReadOnlyList<ConsoleLine> entries, string rawRequest, string rawResponse)
    {
        _owner = owner;
        Title = title;
        StatusBrushKey = statusBrushKey;
        Entries = entries;
        RawRequest = rawRequest;
        RawResponse = rawResponse;
    }

    public string Title { get; }
    public string StatusBrushKey { get; }
    public IReadOnlyList<ConsoleLine> Entries { get; }
    public string RawRequest { get; }
    public string RawResponse { get; }
    public IReadOnlyList<ConsoleLine> VisibleEntries => Entries.Where(_owner.Shows).ToList();
    [ObservableProperty] bool _showRaw;

    internal void Refresh() => OnPropertyChanged(nameof(VisibleEntries));
}

/// <summary>The window's console: one group per send, newest last, with level filters.</summary>
public sealed partial class ConsoleViewModel : ObservableObject
{
    public const int MaxGroups = 200;
    static readonly HashSet<string> Masked = new(StringComparer.OrdinalIgnoreCase) { "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Api-Key" };

    public ObservableCollection<ConsoleGroup> Groups { get; } = new();
    [ObservableProperty] bool _isOpen;
    [ObservableProperty] bool _showLog = true;
    [ObservableProperty] bool _showInfo = true;
    [ObservableProperty] bool _showWarn = true;
    [ObservableProperty] bool _showError = true;
    [ObservableProperty] int _errorCount;

    partial void OnShowLogChanged(bool value) => RefreshAll();
    partial void OnShowInfoChanged(bool value) => RefreshAll();
    partial void OnShowWarnChanged(bool value) => RefreshAll();
    partial void OnShowErrorChanged(bool value) => RefreshAll();

    void RefreshAll() { foreach (var g in Groups) g.Refresh(); }

    internal bool Shows(ConsoleLine l) => l.Level switch { "error" => ShowError, "warn" => ShowWarn, "info" => ShowInfo, _ => ShowLog };

    public void Clear()
    {
        Groups.Clear();
        ErrorCount = 0;
    }

    public void Add(string requestName, SendOutcome outcome)
    {
        var r = outcome.Response;
        var status = outcome.Skipped ? "skipped" : r.IsError ? r.ErrorMessage ?? "error" : $"{r.Status} {r.Reason}".Trim();
        var title = $"{DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  {r.Method} {r.ResolvedUrl}  ·  {status}  ·  {Math.Round(r.Timings.Total.TotalMilliseconds)} ms  ·  {requestName}";
        var brush = outcome.Skipped || r.IsError ? "StatusServerError" : r.Status switch { < 300 => "StatusOk", < 400 => "StatusRedirect", < 500 => "StatusClientError", _ => "StatusServerError" };
        var lines = outcome.Console.Select(c => new ConsoleLine(c.At, c.Level, c.Text, c.Source)).ToList();

        var req = new StringBuilder($"{r.Method} {r.ResolvedUrl}\n");
        foreach (var (k, v) in r.RequestHeaders) req.Append(k).Append(": ").Append(Mask(k, v)).Append('\n');
        var resp = new StringBuilder();
        if (!r.IsError)
        {
            resp.Append($"HTTP/{r.HttpVersion?.ToString() ?? "1.1"} {r.Status} {r.Reason}\n");
            foreach (var (k, v) in r.Headers) resp.Append(k).Append(": ").Append(Mask(k, v)).Append('\n');
            if (r.Body is { IsBinary: false } b) resp.Append('\n').Append(b.ReadText(4000));
        }
        else resp.Append(r.ErrorMessage);

        Groups.Add(new ConsoleGroup(this, title, brush, lines, req.ToString().TrimEnd(), resp.ToString().TrimEnd()));
        while (Groups.Count > MaxGroups) Groups.RemoveAt(0);
        ErrorCount += lines.Count(l => l.Level == "error");
    }

    /// <summary>Credentials in the raw view show their scheme only: "Bearer ••••".</summary>
    static string Mask(string key, string value)
    {
        if (!Masked.Contains(key)) return value;
        var space = value.IndexOf(' ');
        return key.EndsWith("Authorization", StringComparison.OrdinalIgnoreCase) && space > 0 ? value[..space] + " ••••" : "••••";
    }
}

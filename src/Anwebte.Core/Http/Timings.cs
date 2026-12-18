namespace Anwebte.Core.Http;

public sealed record Timings(TimeSpan Dns, TimeSpan Connect, TimeSpan Tls, TimeSpan Wait, TimeSpan Download, TimeSpan Total)
{
    public static readonly Timings Zero = new(default, default, default, default, default, default);
}

/// <summary>Collects connection timings for one send; filled by the connect callback and the TLS event listener.</summary>
internal sealed class TimingRecorder
{
    public static readonly HttpRequestOptionsKey<TimingRecorder> Key = new("anwebte.timing");
    public static readonly AsyncLocal<TimingRecorder?> Current = new();

    public TimeSpan Dns;
    public TimeSpan Connect;
    public long TlsStart;
    public long TlsStop;
    public CertificateInfo? Certificate;

    public TimeSpan Tls => TlsStart > 0 && TlsStop > TlsStart ? System.Diagnostics.Stopwatch.GetElapsedTime(TlsStart, TlsStop) : TimeSpan.Zero;
}

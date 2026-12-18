namespace Anwebte.Core.Model;

public sealed class RequestSettings
{
    public bool FollowRedirects { get; set; } = true;
    public bool VerifyTls { get; set; } = true;
    /// <summary>Null uses the app default; 0 means no timeout.</summary>
    public int? TimeoutMs { get; set; }
    /// <summary>"1.1", "2" or "3".</summary>
    public string HttpVersion { get; set; } = "1.1";
    public bool UseCookies { get; set; } = true;
    /// <summary>False sends this request directly even when a proxy is configured.</summary>
    public bool UseProxy { get; set; } = true;
    /// <summary>0 means unlimited.</summary>
    public long MaxResponseBytes { get; set; }

    public RequestSettings Clone() => (RequestSettings)MemberwiseClone();
}

namespace Anwebte.Core.Http;

internal static class MimeTypes
{
    static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".json"] = "application/json", [".xml"] = "application/xml", [".txt"] = "text/plain", [".csv"] = "text/csv",
        [".html"] = "text/html", [".htm"] = "text/html", [".js"] = "application/javascript", [".css"] = "text/css",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif",
        [".webp"] = "image/webp", [".svg"] = "image/svg+xml", [".pdf"] = "application/pdf", [".zip"] = "application/zip",
        [".gz"] = "application/gzip", [".mp3"] = "audio/mpeg", [".mp4"] = "video/mp4", [".wav"] = "audio/wav",
    };

    public static string For(string path) => Map.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream");
}

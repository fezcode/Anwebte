namespace Anwebte.Core.Model;

/// <summary>A saved example: a response (and optionally the request that produced it) kept beside a request.</summary>
public sealed class ExampleSpec
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public int Status { get; set; } = 200;
    public string Reason { get; set; } = "";
    public List<KeyValueRow> Headers { get; set; } = new();
    public string Body { get; set; } = "";
    public string Language { get; set; } = "text";
    public RequestSpec? Request { get; set; }
}

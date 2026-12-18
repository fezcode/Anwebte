namespace Anwebte.Core.Model;

public enum BodyMode { None, FormData, UrlEncoded, Raw, Binary, GraphQL }

public enum RawLanguage { Json, Xml, Text, Html, JavaScript }

public sealed class RequestBody
{
    public BodyMode Mode { get; set; }
    public RawLanguage Language { get; set; }
    public string Raw { get; set; } = "";
    public List<KeyValueRow> UrlEncoded { get; set; } = new();
    public List<FormRow> FormData { get; set; } = new();
    public string? BinaryFile { get; set; }
    public string GraphQLQuery { get; set; } = "";
    public string GraphQLVariables { get; set; } = "";
    /// <summary>The operation to run when the query document defines several (sent as operationName).</summary>
    public string GraphQLOperation { get; set; } = "";

    public RequestBody Clone() => new()
    {
        Mode = Mode, Language = Language, Raw = Raw,
        UrlEncoded = new(UrlEncoded), FormData = new(FormData),
        BinaryFile = BinaryFile, GraphQLQuery = GraphQLQuery, GraphQLVariables = GraphQLVariables, GraphQLOperation = GraphQLOperation,
    };
}

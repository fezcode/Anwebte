namespace Anwebte.Core.Model;

/// <summary>Everything a request file holds.</summary>
public sealed class RequestSpec
{
    public string Name { get; set; } = "";
    /// <summary>http (the default), websocket, socketio, sse or soap: see <see cref="RequestKinds"/>.</summary>
    public string Kind { get; set; } = RequestKinds.Http;
    public string Description { get; set; } = "";
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public List<KeyValueRow> Params { get; set; } = new();
    public List<KeyValueRow> PathVariables { get; set; } = new();
    public List<KeyValueRow> Headers { get; set; } = new();
    public RequestBody Body { get; set; } = new();
    public AuthSpec Auth { get; set; } = new();
    public RequestSettings Settings { get; set; } = new();
    public ScriptSet Scripts { get; set; } = new();
    public List<Assertion> Assertions { get; set; } = new();
    public List<Capture> Captures { get; set; } = new();
    public SocketSpec Socket { get; set; } = new();
    public Soap.SoapSpec Soap { get; set; } = new();
    public GrpcSpec Grpc { get; set; } = new();
    public MqttSpec Mqtt { get; set; } = new();
    /// <summary>The OpenAPI operation this request was generated from ("GET /pets/{petId}"), for sync and contract checks.</summary>
    public string Operation { get; set; } = "";

    public RequestSpec Clone() => new()
    {
        Name = Name, Kind = Kind, Description = Description, Method = Method, Url = Url,
        Params = new(Params), PathVariables = new(PathVariables), Headers = new(Headers),
        Body = Body.Clone(), Auth = Auth.Clone(), Settings = Settings.Clone(), Scripts = Scripts.Clone(),
        Assertions = new(Assertions), Captures = new(Captures), Socket = Socket.Clone(), Soap = Soap.Clone(), Grpc = Grpc.Clone(), Mqtt = Mqtt.Clone(), Operation = Operation,
    };
}

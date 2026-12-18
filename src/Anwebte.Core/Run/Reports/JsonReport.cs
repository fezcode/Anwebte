using System.Text.Json;
using System.Text.Json.Serialization;

namespace Anwebte.Core.Run;

/// <summary>A run as JSON: everything the runner recorded, plus totals.</summary>
public static class JsonReport
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    sealed record Document(string Name, string? Environment, DateTimeOffset Started, DateTimeOffset Finished, int Iterations, bool Cancelled,
        string? StoppedReason, int TestsTotal, int TestsPassed, int TestsFailed, int RequestsFailed, List<RunStep> Steps);

    public static string Write(RunResult r) => JsonSerializer.Serialize(new Document(r.Name, r.Environment, r.Started, r.Finished, r.Iterations, r.Cancelled,
        r.StoppedReason, r.TestsTotal, r.TestsPassed, r.TestsFailed, r.RequestsFailed, r.Steps), Options);

    public static RunResult Read(string json)
    {
        var d = JsonSerializer.Deserialize<Document>(json, Options) ?? throw new JsonException("empty report");
        return new RunResult
        {
            Name = d.Name, Environment = d.Environment, Started = d.Started, Finished = d.Finished, Iterations = d.Iterations,
            Cancelled = d.Cancelled, StoppedReason = d.StoppedReason, Steps = d.Steps ?? [],
        };
    }
}

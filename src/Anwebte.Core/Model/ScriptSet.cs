namespace Anwebte.Core.Model;

public sealed class ScriptSet
{
    public string Pre { get; set; } = "";
    public string Test { get; set; } = "";

    public ScriptSet Clone() => new() { Pre = Pre, Test = Test };
}

namespace Anwebte.Core.Model;

public sealed class EnvironmentDef
{
    public string Slug { get; set; } = "";
    public string Name { get; set; } = "";
    public List<VariableDef> Variables { get; set; } = new();
}

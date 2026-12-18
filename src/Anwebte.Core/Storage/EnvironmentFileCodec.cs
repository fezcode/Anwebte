using Anwebte.Core.Model;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.Storage;

/// <summary>Reads and writes <c>&lt;slug&gt;.env.piml</c> and <c>globals.piml</c>. Secret values are never written.</summary>
public static class EnvironmentFileCodec
{
    public const string Extension = ".env.piml";
    public const string GlobalsFile = "globals.piml";

    public static string Write(EnvironmentDef env)
    {
        var root = new PimlObject { { "anwebte", 1 }, { "name", new PimlString(env.Name) } };
        if (env.Variables.Count > 0) root.Add("variables", VariablesCodec.Write(env.Variables));
        return Piml.Piml.Write(root);
    }

    public static EnvironmentDef Read(string slug, string text)
    {
        var root = Piml.Piml.Parse(text);
        return new EnvironmentDef { Slug = slug, Name = Str(root, "name") ?? slug, Variables = VariablesCodec.Read(root) };
    }

    public static string WriteGlobals(IEnumerable<VariableDef> globals)
    {
        var root = new PimlObject { { "anwebte", 1 } };
        var arr = VariablesCodec.Write(globals);
        if (arr.Count > 0) root.Add("variables", arr);
        return Piml.Piml.Write(root);
    }

    public static List<VariableDef> ReadGlobals(string text) => VariablesCodec.Read(Piml.Piml.Parse(text));
}

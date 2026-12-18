using Anwebte.Core.Model;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.Storage;

internal static class VariablesCodec
{
    public static PimlArray Write(IEnumerable<VariableDef> vars)
    {
        var arr = new PimlArray();
        foreach (var v in vars)
        {
            var o = new PimlObject { { "key", new PimlString(v.Key) } };
            if (v.Secret) o.Add("secret", true);
            else o.Add("value", new PimlString(v.Value));
            if (!v.Enabled) o.Add("disabled", true);
            arr.Add(o);
        }
        return arr;
    }

    public static List<VariableDef> Read(PimlObject root, string key = "variables") =>
        Items(root, key).Select(o => new VariableDef(
            Str(o, "key") ?? "",
            Bool(o, "secret", false) ? "" : Str(o, "value") ?? "",
            Bool(o, "secret", false),
            !Bool(o, "disabled", false))).ToList();
}

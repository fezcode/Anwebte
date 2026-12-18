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
            var o = new PimlObject();
            PutExact(o, "key", v.Key);
            if (v.Secret) o.Add("secret", true);
            else PutExact(o, "value", v.Value);
            if (!v.Enabled) o.Add("disabled", true);
            arr.Add(o);
        }
        return arr;
    }

    public static List<VariableDef> Read(PimlObject root, string key = "variables") =>
        Items(root, key).Select(o => new VariableDef(
            Exact(o, "key") ?? "",
            Bool(o, "secret", false) ? "" : Exact(o, "value") ?? "",
            Bool(o, "secret", false),
            !Bool(o, "disabled", false))).ToList();
}

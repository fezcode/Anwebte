using Jint;
using Jint.Native;

namespace Anwebte.Scripting;

/// <summary>
/// Bundled JavaScript libraries, parsed once per process and evaluated once per script run on first require().
/// Each is a UMD bundle run with its own module/exports, so it never touches the script's globals.
/// </summary>
internal sealed class Libraries
{
    static readonly Dictionary<string, string> Files = new(StringComparer.Ordinal)
    {
        ["chai"] = "lib.chai.js",
        ["lodash"] = "lib.lodash.js",
        ["moment"] = "lib.moment.js",
        ["crypto-js"] = "lib.crypto-js.js",
        ["ajv"] = "lib.ajv.js",
        ["tv4"] = "lib.tv4.js",
        ["uuid"] = "lib.uuid.js",
        ["handlebars"] = "lib.handlebars.js",
    };

    static readonly Dictionary<string, Lazy<Prepared<Acornima.Ast.Script>>> Prepared = Files.ToDictionary(
        f => f.Key,
        f => new Lazy<Prepared<Acornima.Ast.Script>>(() => Engine.PrepareScript(
            "(function () { var module = { exports: {} }; var exports = module.exports; var define = undefined;\n" +
            JintScriptEngine.Resource(f.Value) + "\n;return module.exports; })()", "anwebte:" + f.Key)));

    readonly Dictionary<string, JsValue> _loaded = new(StringComparer.Ordinal);

    public static bool Has(string name) => Files.ContainsKey(name);

    public JsValue Require(Engine engine, string name)
    {
        if (_loaded.TryGetValue(name, out var v)) return v;
        if (!Prepared.TryGetValue(name, out var p)) throw new Jint.Runtime.JavaScriptException(engine.Intrinsics.Error, $"{name} is not available in ANWEBTE scripts");
        v = engine.Evaluate(p.Value);
        _loaded[name] = v;
        return v;
    }
}

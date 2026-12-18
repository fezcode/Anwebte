using Anwebte.Core.Model;
using Piml;
using static Anwebte.Core.Storage.PimlMap;

namespace Anwebte.Core.Storage;

/// <summary>Reads and writes <c>collection.piml</c> and <c>folder.piml</c>.</summary>
public static class FolderFileCodec
{
    public const string CollectionFile = "collection.piml";
    public const string FolderFile = "folder.piml";

    /// <summary>Sidecar base name for a folder's own files; slugs never start with '_', so it cannot clash with a request.</summary>
    public static string SidecarBase(FolderItem f) => f is CollectionItem ? "_collection" : "_folder";

    public static RequestFileOutput Write(FolderItem folder)
    {
        var sidecars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var b = SidecarBase(folder);
        var root = new PimlObject { { "anwebte", 1 }, { "name", new PimlString(folder.Name) } };
        RequestFileCodec.PutText(root, "description", folder.Description, b + ".description.md", sidecars);
        if (RequestFileCodec.WriteAuth(folder.Auth) is { } auth) root.Add("auth", auth);
        if (folder.Variables.Count > 0) root.Add("variables", VariablesCodec.Write(folder.Variables));
        if (folder is CollectionItem { OpenApi.Length: > 0 } linked) root.Add("openapi", new PimlString(linked.OpenApi));
        var scripts = RequestFileCodec.WriteScripts(folder.Scripts, b, sidecars);
        if (scripts.Count > 0) root.Add("scripts", scripts);
        if (folder.Children.Count > 0)
        {
            var order = new PimlArray();
            foreach (var c in folder.Children) order.Add(new PimlString(c.Slug));
            root.Add("order", order);
        }
        return new RequestFileOutput(Piml.Piml.Write(root), sidecars);
    }

    /// <summary>Fills <paramref name="folder"/> from file text and returns the child order it lists.</summary>
    public static List<string> Read(FolderItem folder, string text, Func<string, string?> readSidecar)
    {
        var root = Piml.Piml.Parse(text);
        folder.Name = Str(root, "name") ?? folder.Name;
        folder.Description = RequestFileCodec.ReadText(root, "description", readSidecar);
        if (Obj(root, "auth") is { } auth) folder.Auth = RequestFileCodec.ReadAuth(auth);
        folder.Variables = VariablesCodec.Read(root);
        if (folder is CollectionItem collection) collection.OpenApi = Str(root, "openapi") ?? "";
        if (Obj(root, "scripts") is { } scripts)
        {
            folder.Scripts.Pre = RequestFileCodec.ReadText(scripts, "pre", readSidecar);
            folder.Scripts.Test = RequestFileCodec.ReadText(scripts, "test", readSidecar);
        }
        return Strings(root, "order").ToList();
    }
}

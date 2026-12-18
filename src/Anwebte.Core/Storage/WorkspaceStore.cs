using System.Collections.Concurrent;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Piml;

namespace Anwebte.Core.Storage;

/// <summary>Reads a workspace folder into a <see cref="Workspace"/> and writes every change back to disk.</summary>
/// <summary>What the store last did to a path: the file's write time and length after a write, or length -1 when it removed it.</summary>
public sealed record OwnWrite(DateTime At, DateTime LastWriteUtc, long Length);

public sealed class WorkspaceStore(Workspace ws, SecretVault vault, ConcurrentDictionary<string, OwnWrite>? ownWrites = null)
{
    public const string MarkerFile = "anwebte.piml";
    const string CollectionsDir = "collections";
    const string EnvironmentsDir = "environments";

    static readonly string[] SidecarSuffixes =
    [
        ".description.md", ".body.json", ".body.xml", ".body.txt", ".body.html", ".body.js",
        ".pre.js", ".test.js", ".query.graphql", ".variables.json",
    ];

    public Workspace Workspace => ws;
    public SecretVault Vault => vault;

    /// <summary>Files this store wrote, moved or deleted, so a watcher can tell its own changes from outside ones.</summary>
    public ConcurrentDictionary<string, OwnWrite> OwnWrites { get; } = ownWrites ?? new(StringComparer.OrdinalIgnoreCase);

    void NoteOwn(string path)
    {
        var full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        OwnWrites[full] = info.Exists
            ? new OwnWrite(DateTime.UtcNow, info.LastWriteTimeUtc, info.Length)
            : new OwnWrite(DateTime.UtcNow, default, -1);
    }

    // ---------------- open / create ----------------

    public static Workspace Create(string root, string name)
    {
        Directory.CreateDirectory(root);
        var marker = Path.Combine(root, MarkerFile);
        if (File.Exists(marker)) throw new InvalidOperationException("This folder already holds an ANWEBTE workspace.");
        var id = Guid.NewGuid().ToString("N");
        AtomicFile.WriteAllText(marker, Piml.Piml.Write(new PimlObject
        {
            { "anwebte", 1 }, { "id", new PimlString(id) }, { "name", new PimlString(name) },
        }));
        Directory.CreateDirectory(Path.Combine(root, CollectionsDir));
        Directory.CreateDirectory(Path.Combine(root, EnvironmentsDir));
        return new Workspace { Root = Path.GetFullPath(root), Id = id, Name = name };
    }

    public static bool IsWorkspace(string root) => File.Exists(Path.Combine(root, MarkerFile));

    public static Workspace Open(string root)
    {
        root = Path.GetFullPath(root);
        var marker = Path.Combine(root, MarkerFile);
        if (!File.Exists(marker)) throw new InvalidOperationException("Not an ANWEBTE workspace");
        var m = Piml.Piml.Parse(File.ReadAllText(marker));
        var ws = new Workspace
        {
            Root = root,
            Id = PimlMap.Str(m, "id") ?? throw new InvalidOperationException("anwebte.piml has no id"),
            Name = PimlMap.Str(m, "name") ?? Path.GetFileName(root),
        };

        var globals = Path.Combine(root, EnvironmentFileCodec.GlobalsFile);
        if (File.Exists(globals))
            Guard(ws, globals, () => ws.Globals = EnvironmentFileCodec.ReadGlobals(File.ReadAllText(globals)));

        var envDir = Path.Combine(root, EnvironmentsDir);
        if (Directory.Exists(envDir))
        {
            foreach (var file in Directory.EnumerateFiles(envDir, "*" + EnvironmentFileCodec.Extension).Order(StringComparer.OrdinalIgnoreCase))
            {
                var slug = Path.GetFileName(file)[..^EnvironmentFileCodec.Extension.Length];
                Guard(ws, file, () => ws.Environments.Add(EnvironmentFileCodec.Read(slug, File.ReadAllText(file))));
            }
            ws.Environments.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        }

        var collDir = Path.Combine(root, CollectionsDir);
        if (Directory.Exists(collDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(collDir))
            {
                var c = new CollectionItem { Slug = Path.GetFileName(dir), Name = Path.GetFileName(dir) };
                LoadFolder(ws, c, dir, FolderFileCodec.CollectionFile);
                ws.Collections.Add(c);
            }
            ws.Collections.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        }
        return ws;
    }

    static void LoadFolder(Workspace ws, FolderItem folder, string dir, string fileName)
    {
        var order = new List<string>();
        var file = Path.Combine(dir, fileName);
        if (File.Exists(file))
            Guard(ws, file, () => order = FolderFileCodec.Read(folder, File.ReadAllText(file), Sidecar(dir)));

        var children = new List<WorkspaceItem>();
        foreach (var sub in Directory.EnumerateDirectories(dir).Where(d => !d.EndsWith(ExampleFiles.FolderSuffix, StringComparison.OrdinalIgnoreCase)))
        {
            var f = new FolderItem { Slug = Path.GetFileName(sub), Name = Path.GetFileName(sub), Parent = folder };
            LoadFolder(ws, f, sub, FolderFileCodec.FolderFile);
            children.Add(f);
        }
        foreach (var req in Directory.EnumerateFiles(dir, "*" + RequestFileCodec.Extension))
        {
            var slug = Path.GetFileName(req)[..^RequestFileCodec.Extension.Length];
            Guard(ws, req, () => children.Add(new RequestItem
            {
                Slug = slug, Parent = folder, Spec = RequestFileCodec.Read(File.ReadAllText(req), Sidecar(dir)),
            }));
        }

        var rank = order.Select((s, i) => (s, i)).GroupBy(x => x.s).ToDictionary(g => g.Key, g => g.First().i);
        folder.Children = children
            .OrderBy(c => rank.TryGetValue(c.Slug, out var i) ? i : int.MaxValue)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    static Func<string, string?> Sidecar(string dir) => name =>
    {
        var path = Path.Combine(dir, name);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    };

    static void Guard(Workspace ws, string file, Action read)
    {
        try { read(); }
        catch (PimlSyntaxException e) { ws.Errors.Add(new LoadError(Rel(ws, file), e.Message, e.Line)); }
        catch (Exception e) when (e is PimlException or InvalidDataException or IOException)
        {
            ws.Errors.Add(new LoadError(Rel(ws, file), e.Message, null));
        }
    }

    static string Rel(Workspace ws, string full) => Path.GetRelativePath(ws.Root, full).Replace('\\', '/');

    // ---------------- paths ----------------

    public string DirOf(FolderItem f) => Path.Combine(ws.Root, f.RelativePath.Replace('/', Path.DirectorySeparatorChar));

    public string FileOf(RequestItem r) => Path.Combine(DirOf(r.Parent!), r.Slug + RequestFileCodec.Extension);

    public string FileOf(FolderItem f) => Path.Combine(DirOf(f), f is CollectionItem ? FolderFileCodec.CollectionFile : FolderFileCodec.FolderFile);

    public string FileOf(EnvironmentDef env) => Path.Combine(ws.Root, EnvironmentsDir, env.Slug + EnvironmentFileCodec.Extension);

    // ---------------- create ----------------

    public CollectionItem CreateCollection(string name)
    {
        var slug = Slug.Unique(Slug.From(name), s => ws.Collections.Any(c => c.Slug == s) || Directory.Exists(Path.Combine(ws.Root, CollectionsDir, s)));
        var c = new CollectionItem { Slug = slug, Name = name };
        Directory.CreateDirectory(DirOf(c));
        ws.Collections.Add(c);
        SaveFolder(c);
        return c;
    }

    public FolderItem CreateFolder(FolderItem parent, string name)
    {
        var f = new FolderItem { Slug = UniqueChildSlug(parent, Slug.From(name)), Name = name, Parent = parent };
        Directory.CreateDirectory(DirOf(f));
        parent.Children.Add(f);
        SaveFolder(f);
        SaveFolder(parent);
        return f;
    }

    public RequestItem CreateRequest(FolderItem parent, string name, RequestSpec? spec = null)
    {
        spec ??= new RequestSpec();
        spec.Name = name;
        var r = new RequestItem { Slug = UniqueChildSlug(parent, Slug.From(name)), Parent = parent, Spec = spec };
        parent.Children.Add(r);
        Save(r);
        SaveFolder(parent);
        return r;
    }

    string UniqueChildSlug(FolderItem parent, string desired, WorkspaceItem? except = null) =>
        Slug.Unique(desired, s =>
            parent.Children.Any(c => c != except && c.Slug == s)
            || except?.Slug != s && (File.Exists(Path.Combine(DirOf(parent), s + RequestFileCodec.Extension))
                                     || Directory.Exists(Path.Combine(DirOf(parent), s))));

    // ---------------- save ----------------

    public void Save(RequestItem r)
    {
        var dir = DirOf(r.Parent!);
        var output = RequestFileCodec.Write(r.Spec, r.Slug);
        WriteSidecars(dir, r.Slug, output.Sidecars);
        Write(FileOf(r), output.Text);
        SyncAuthVault(r.Spec.Auth, r.RelativePath);
        vault.Save();
    }

    public void SaveFolder(FolderItem f)
    {
        var dir = DirOf(f);
        Directory.CreateDirectory(dir);
        var output = FolderFileCodec.Write(f);
        WriteSidecars(dir, FolderFileCodec.SidecarBase(f), output.Sidecars);
        Write(FileOf(f), output.Text);
        SyncAuthVault(f.Auth, f.RelativePath);
        SyncSecretVariables(f.Variables, key => SecretKeys.Var(f.RelativePath, key), SecretKeys.Var(f.RelativePath, ""));
        vault.Save();
    }

    public EnvironmentDef CreateEnvironment(string name)
    {
        var slug = Slug.Unique(Slug.From(name), s => ws.Environments.Any(e => e.Slug == s));
        var env = new EnvironmentDef { Slug = slug, Name = name };
        ws.Environments.Add(env);
        SaveEnvironment(env);
        return env;
    }

    public void SaveEnvironment(EnvironmentDef env)
    {
        Write(FileOf(env), EnvironmentFileCodec.Write(env));
        SyncSecretVariables(env.Variables, key => SecretKeys.Env(env.Slug, key), SecretKeys.Env(env.Slug, ""));
        vault.Save();
    }

    public void DeleteEnvironment(EnvironmentDef env)
    {
        DeleteFile(FileOf(env));
        ws.Environments.Remove(env);
        vault.RemovePrefix(SecretKeys.Env(env.Slug, ""));
        vault.Save();
    }

    public void SaveGlobals()
    {
        Write(Path.Combine(ws.Root, EnvironmentFileCodec.GlobalsFile), EnvironmentFileCodec.WriteGlobals(ws.Globals));
        SyncSecretVariables(ws.Globals, SecretKeys.Global, SecretKeys.Global(""));
        vault.Save();
    }

    /// <summary>Literal sensitive auth values go to the vault; fields no longer secret are removed from it.</summary>
    void SyncAuthVault(AuthSpec auth, string ownerPath)
    {
        foreach (var (field, value) in auth.Fields)
        {
            var key = SecretKeys.Auth(ownerPath, field);
            if (RequestFileCodec.IsVaulted(field, value))
            {
                vault.Set(key, value);
                auth.VaultFields.Add(field);
            }
            else if (auth.VaultFields.Remove(field))
            {
                vault.Set(key, null);
            }
        }
    }

    /// <summary>Secret values go to the vault (an empty value keeps the stored one); keys no longer secret are dropped.</summary>
    void SyncSecretVariables(List<VariableDef> vars, Func<string, string> keyOf, string prefix)
    {
        var secretKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in vars.Where(v => v.Secret))
        {
            var key = keyOf(v.Key);
            secretKeys.Add(key);
            if (v.Value.Length > 0) vault.Set(key, v.Value);
        }
        foreach (var k in vault.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && !secretKeys.Contains(k)
                                                && !k[prefix.Length..].Contains('/')).ToList())
            vault.Set(k, null);
    }

    void WriteSidecars(string dir, string baseName, IReadOnlyDictionary<string, string> sidecars)
    {
        foreach (var suffix in SidecarSuffixes)
        {
            var name = baseName + suffix;
            var path = Path.Combine(dir, name);
            if (sidecars.TryGetValue(name, out var content)) Write(path, content);
            else if (File.Exists(path)) DeleteFile(path);
        }
    }

    void Write(string path, string text)
    {
        AtomicFile.WriteAllText(path, text);
        NoteOwn(path);
    }

    void DeleteFile(string path)
    {
        if (!File.Exists(path)) return;
        File.Delete(path);
        NoteOwn(path);
    }

    // ---------------- examples ----------------

    public string SnapshotFileOf(RequestItem r) => Path.Combine(DirOf(r.Parent!), r.Slug + Run.SnapshotFiles.Suffix);

    /// <summary>The request's approved snapshot, or null.</summary>
    public Run.Snapshot? LoadSnapshot(RequestItem r)
    {
        var file = SnapshotFileOf(r);
        if (!File.Exists(file)) return null;
        try { return Run.SnapshotFiles.Read(File.ReadAllText(file)); }
        catch (Exception e) when (e is IOException or Piml.PimlException) { return null; }
    }

    public void SaveSnapshot(RequestItem r, Run.Snapshot snapshot) => Write(SnapshotFileOf(r), Run.SnapshotFiles.Write(snapshot));

    public void DeleteSnapshot(RequestItem r) => DeleteFile(SnapshotFileOf(r));

    public string ExamplesDirOf(RequestItem r) => Path.Combine(DirOf(r.Parent!), r.Slug + ExampleFiles.FolderSuffix);

    public IReadOnlyList<ExampleSpec> Examples(RequestItem r)
    {
        var dir = ExamplesDirOf(r);
        if (!Directory.Exists(dir)) return [];
        var list = new List<ExampleSpec>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.piml").Order(StringComparer.OrdinalIgnoreCase))
        {
            try { list.Add(ExampleFiles.Read(Path.GetFileNameWithoutExtension(file), File.ReadAllText(file))); }
            catch (Exception e) when (e is PimlException or IOException) { }
        }
        return list;
    }

    public ExampleSpec SaveExample(RequestItem r, ExampleSpec example)
    {
        var dir = ExamplesDirOf(r);
        Directory.CreateDirectory(dir);
        if (example.Slug.Length == 0)
            example.Slug = Slug.Unique(Slug.From(example.Name), s => File.Exists(Path.Combine(dir, s + ".piml")));
        Write(Path.Combine(dir, example.Slug + ".piml"), ExampleFiles.Write(example));
        return example;
    }

    public void DeleteExample(RequestItem r, ExampleSpec example) => DeleteFile(Path.Combine(ExamplesDirOf(r), example.Slug + ".piml"));

    // ---------------- rename / move / duplicate / delete ----------------

    public void Rename(WorkspaceItem item, string newName)
    {
        var oldPath = item.RelativePath;
        var newSlug = item switch
        {
            CollectionItem => Slug.Unique(Slug.From(newName), s => s != item.Slug
                && (ws.Collections.Any(c => c.Slug == s) || Directory.Exists(Path.Combine(ws.Root, CollectionsDir, s)))),
            _ => UniqueChildSlug(item.Parent!, Slug.From(newName), item),
        };
        if (newSlug != item.Slug) Relocate(item, item.Parent, newSlug);
        item.Name = newName;
        SaveItem(item);
        if (item.Parent is { } p) SaveFolder(p);
        MoveVaultKeys(oldPath, item.RelativePath);
    }

    public void Move(WorkspaceItem item, FolderItem newParent, int index)
    {
        if (item is CollectionItem) throw new InvalidOperationException("Collections cannot be moved into folders.");
        if (item is FolderItem f && (newParent == f || newParent.Ancestors().Contains(f)))
            throw new InvalidOperationException("A folder cannot move into itself.");
        var oldParent = item.Parent!;
        var oldPath = item.RelativePath;
        oldParent.Children.Remove(item);
        if (oldParent != newParent)
        {
            var slug = UniqueChildSlug(newParent, item.Slug);
            Relocate(item, newParent, slug);
            SaveFolder(oldParent);
        }
        newParent.Children.Insert(Math.Clamp(index, 0, newParent.Children.Count), item);
        SaveFolder(newParent);
        MoveVaultKeys(oldPath, item.RelativePath);
    }

    public RequestItem Duplicate(RequestItem item)
    {
        var parent = item.Parent!;
        var spec = item.Spec.Clone();
        spec.Name = item.Name + " copy";
        var copy = new RequestItem { Slug = UniqueChildSlug(parent, Slug.From(spec.Name)), Parent = parent, Spec = spec };
        parent.Children.Insert(parent.Children.IndexOf(item) + 1, copy);
        foreach (var field in spec.Auth.VaultFields.Where(f => !spec.Auth.Fields.ContainsKey(f)))
            vault.Set(SecretKeys.Auth(copy.RelativePath, field), vault.Get(SecretKeys.Auth(item.RelativePath, field)));
        Save(copy);
        SaveFolder(parent);
        return copy;
    }

    public void Delete(WorkspaceItem item)
    {
        var rel = item.RelativePath;
        switch (item)
        {
            case RequestItem r:
                DeleteFile(FileOf(r));
                WriteSidecars(DirOf(r.Parent!), r.Slug, new Dictionary<string, string>());
                if (Directory.Exists(ExamplesDirOf(r))) Directory.Delete(ExamplesDirOf(r), recursive: true);
                if (File.Exists(SnapshotFileOf(r))) DeleteFile(SnapshotFileOf(r));
                break;
            case FolderItem f:
                if (Directory.Exists(DirOf(f))) Directory.Delete(DirOf(f), recursive: true);
                NoteOwn(DirOf(f));
                break;
        }
        if (item is CollectionItem c) ws.Collections.Remove(c);
        else
        {
            item.Parent!.Children.Remove(item);
            SaveFolder(item.Parent);
        }
        vault.RemovePrefix("auth/" + rel + "/");
        vault.RemovePrefix("vars/" + rel + "/");
        vault.Save();
    }

    /// <summary>Moves an item's files to a new parent and/or slug.</summary>
    void Relocate(WorkspaceItem item, FolderItem? newParent, string newSlug)
    {
        switch (item)
        {
            case RequestItem r:
            {
                var oldDir = DirOf(r.Parent!);
                var newDir = DirOf(newParent!);
                Directory.CreateDirectory(newDir);
                MoveFile(Path.Combine(oldDir, r.Slug + RequestFileCodec.Extension), Path.Combine(newDir, newSlug + RequestFileCodec.Extension));
                foreach (var suffix in SidecarSuffixes)
                {
                    var from = Path.Combine(oldDir, r.Slug + suffix);
                    if (File.Exists(from)) MoveFile(from, Path.Combine(newDir, newSlug + suffix));
                }
                var examples = Path.Combine(oldDir, r.Slug + ExampleFiles.FolderSuffix);
                if (Directory.Exists(examples)) Directory.Move(examples, Path.Combine(newDir, newSlug + ExampleFiles.FolderSuffix));
                var snapshot = Path.Combine(oldDir, r.Slug + Run.SnapshotFiles.Suffix);
                if (File.Exists(snapshot)) MoveFile(snapshot, Path.Combine(newDir, newSlug + Run.SnapshotFiles.Suffix));
                break;
            }
            case FolderItem f:
            {
                var from = DirOf(f);
                var to = newParent is null
                    ? Path.Combine(ws.Root, CollectionsDir, newSlug)
                    : Path.Combine(DirOf(newParent), newSlug);
                Directory.Move(from, to);
                NoteOwn(from);
                NoteOwn(to);
                break;
            }
        }
        item.Slug = newSlug;
        item.Parent = newParent;
    }

    void MoveFile(string from, string to)
    {
        File.Move(from, to, overwrite: false);
        NoteOwn(from);
        NoteOwn(to);
    }

    void SaveItem(WorkspaceItem item)
    {
        if (item is RequestItem r) Save(r);
        else if (item is FolderItem f) SaveFolder(f);
    }

    void MoveVaultKeys(string oldPath, string newPath)
    {
        if (oldPath == newPath) return;
        vault.RenamePrefix("auth/" + oldPath + "/", "auth/" + newPath + "/");
        vault.RenamePrefix("vars/" + oldPath + "/", "vars/" + newPath + "/");
        vault.Save();
    }
}

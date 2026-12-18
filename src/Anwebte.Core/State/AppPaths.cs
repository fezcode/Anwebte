namespace Anwebte.Core.State;

/// <summary>Where ANWEBTE keeps per-user files: %APPDATA%\fezcode\Anwebte unless ANWEBTE_HOME is set.</summary>
public sealed class AppPaths(string root)
{
    public string Root { get; } = root;

    public static string DefaultRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "fezcode", "Anwebte");

    public static AppPaths FromEnvironment() =>
        new(Environment.GetEnvironmentVariable("ANWEBTE_HOME") is { Length: > 0 } home ? home : DefaultRoot());

    public string Settings => Path.Combine(Ensure(Root), "settings.piml");
    public string Recent => Path.Combine(Ensure(Root), "recent.piml");
    public string Themes => Ensure(Path.Combine(Root, "themes"));
    public string Temp => Ensure(Path.Combine(Root, "temp"));
    public string WorkspaceState(string workspaceId) => Ensure(Path.Combine(Root, "workspaces", workspaceId));

    static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}

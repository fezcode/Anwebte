namespace Anwebte.App.Services;

/// <summary>
/// Which window buttons ANWEBTE draws in its own title bar: Windows caption buttons on the right, or macOS-style
/// traffic lights on the left (macOS and Linux). Tests flip it to check both.
/// </summary>
public static class WindowChrome
{
    public static bool UseTrafficLights { get; set; } = !OperatingSystem.IsWindows();
}

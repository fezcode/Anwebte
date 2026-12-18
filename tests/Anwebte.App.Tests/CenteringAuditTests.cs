using Anwebte.App.ViewModels;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Anwebte.App.Tests;

/// <summary>
/// Renders every screen and measures, in pixels, whether the text of each control (text box, button, combo box, tab,
/// list row) sits in the middle of it: the empty rows above the text against the empty rows below.
/// </summary>
public class CenteringAuditTests : IDisposable
{
    readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    /// <summary>One control whose text is off centre.</summary>
    public sealed record Offender(string Screen, string Control, string Text, double Top, double Bottom)
    {
        public override string ToString() => $"{Screen,-14} {Control,-16} top {Top,4:0} bottom {Bottom,4:0}  \"{Text}\"";
    }

    static readonly Type[] Audited = [typeof(TextBox), typeof(Button), typeof(ComboBox), typeof(ToggleButton), typeof(TabItem), typeof(ListBoxItem), typeof(TreeViewItem), typeof(ComboBoxItem)];

    /// <summary>Text shown inside the control: its own text box text or watermark, or the first text block in its content.</summary>
    static (Visual Visual, string Text)? TextOf(Control c)
    {
        foreach (var v in c.GetVisualDescendants())
        {
            if (v is TextBlock { IsEffectivelyVisible: true } tb && !string.IsNullOrWhiteSpace(tb.Text) && tb.Bounds.Width > 2) return (tb, tb.Text!);
            if (v is TextPresenter { IsEffectivelyVisible: true } tp && !string.IsNullOrWhiteSpace(tp.Text)) return (tp, tp.Text!);
        }
        return null;
    }

    static int Distance(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    /// <remarks>
    /// The gaps may differ by 2 (text 1 px off its exact centre): layout snaps to whole pixels, so a text body whose
    /// true centre falls between two pixels lands half a pixel off one way or the other.
    /// </remarks>
    public static List<Offender> Audit(Window w, string screen, Visual? within = null, double tolerance = 2)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var frame = w.CaptureRenderedFrame()!;
        Directory.CreateDirectory(Path.Combine(ShellLayoutTests.ArtifactDir, "screens"));
        frame.Save(Path.Combine(ShellLayoutTests.ArtifactDir, "screens", $"{screen}-{Application.Current!.ActualThemeVariant}.png"));
        var px = new Pixel(frame);
        var found = new List<Offender>();
        foreach (var c in (within ?? w).GetVisualDescendants().OfType<Control>())
        {
            // A tree row is audited by its header row (PART_LayoutRoot), not the whole item with its children.
            var treeRow = c.Name == "PART_LayoutRoot" && c.FindAncestorOfType<TreeViewItem>() is not null;
            if (!(treeRow || Audited.Any(t => t.IsInstanceOfType(c))) || !c.IsEffectivelyVisible || c.Bounds.Height is < 14 or > 44) continue;
            if (c is TreeViewItem) continue;
            if (TextOf(c) is not { } t) continue;
            if (c.TranslatePoint(new Point(0, 0), w) is not { } origin || t.Visual.TranslatePoint(new Point(0, 0), w) is not { } textAt) continue;
            var border = c is TemplatedControl tc ? tc.BorderThickness : default;
            int top = (int)Math.Ceiling(origin.Y + border.Top), bottom = (int)Math.Floor(origin.Y + c.Bounds.Height - border.Bottom) - 1;
            int left = (int)Math.Max(origin.X, textAt.X), right = (int)Math.Min(origin.X + c.Bounds.Width, textAt.X + t.Visual.Bounds.Width) - 1;
            if (top < 0 || left < 0 || bottom >= px.Height || right >= px.Width || bottom - top < 8 || right - left < 4) continue;
            // The background is the colour of the first and last rows inside the border, in the text's columns.
            var bg = px.At((left + right) / 2, top + 1);
            // Ink: a clear step from the background (lower only when the whole control is low contrast).
            var strongest = 0;
            for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                    strongest = Math.Max(strongest, Distance(px.At(x, y), bg));
            // A fixed contrast step matches what the eye reads as the glyph; faint themes still clear it.
            var threshold = Math.Min(90, Math.Max(40, strongest * 0.45));
            var ink = new int[bottom - top + 1];
            for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                    if (Distance(px.At(x, y), bg) > threshold) ink[y - top]++;
            // Rows that are nearly all ink are lines (an underline, a focus bar), not text.
            var width = right - left + 1;
            for (var i = 0; i < ink.Length; i++) if (ink[i] > width * 0.7) ink[i] = 0;
            var max = ink.Max();
            if (max == 0) continue;
            // The text's body runs from its first inked row (cap or ascender tops) to its baseline, the last dense row:
            // descender tails (g, p, y) are thin and hang below it.
            var first = Array.FindIndex(ink, n => n >= 2);
            var baseline = Array.FindLastIndex(ink, n => n >= max * 0.3);
            if (first < 0 || baseline < first) continue;
            double gapTop = first, gapBottom = ink.Length - 1 - baseline;
            if (Math.Abs(gapTop - gapBottom) > tolerance)
            {
                var dir = Path.Combine(ShellLayoutTests.ArtifactDir, "centering");
                Directory.CreateDirectory(dir);
                Crop(px, (int)origin.X, (int)origin.Y, (int)c.Bounds.Width, (int)c.Bounds.Height, Path.Combine(dir, $"{screen}-{found.Count:00}-{c.GetType().Name}.png"));
                found.Add(new Offender(screen, c.GetType().Name + (c.Name is { Length: > 0 } n ? "#" + n : ""), t.Text.Length > 30 ? t.Text[..30] : t.Text, gapTop, gapBottom));
            }
        }
        return found;
    }

    /// <summary>Saves the control's pixels four times larger, for a person to look at.</summary>
    static void Crop(Pixel px, int x0, int y0, int w, int h, string path)
    {
        const int k = 4;
        using var bmp = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(w * k, h * k), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            var row = new byte[w * k * 4];
            for (var y = 0; y < h * k; y++)
            {
                for (var x = 0; x < w * k; x++)
                {
                    int sx = x0 + x / k, sy = y0 + y / k;
                    var c = sx < px.Width && sy < px.Height ? px.At(sx, sy) : Colors.Black;
                    row[x * 4] = c.B; row[x * 4 + 1] = c.G; row[x * 4 + 2] = c.R; row[x * 4 + 3] = 255;
                }
                System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, row.Length);
            }
        }
        bmp.Save(path);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public Task Every_Screen_Centers_Its_Text() => Run(Theming.AppearanceMode.Dark);

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public Task Every_Screen_Centers_Its_Text_Light() => Run(Theming.AppearanceMode.Light);

    async Task Run(Theming.AppearanceMode mode)
    {
        new Theming.ThemeManager { Mode = mode }.Apply(Application.Current!);
        var root = _dir.File("ws");
        WorkspaceStore.Create(root, "W");
        var s = WorkspaceSession.Open(root, new AppPaths(_dir.File("home")), new FakeProtector(), a => a());
        var env = s.Store.CreateEnvironment("Local");
        env.Variables.Add(new VariableDef("base", "https://api.example.com"));
        s.Store.SaveEnvironment(env);
        var c = s.Store.CreateCollection("Users API");
        var get = s.Store.CreateRequest(c, "Get user", new RequestSpec { Url = "{{base}}/users/1" });
        s.Store.CreateRequest(c, "Create user", new RequestSpec { Method = "POST", Url = "{{base}}/users" });
        s.History.Add(new HistoryEntry(DateTimeOffset.Now, "GET", "https://api.example.com/users/1", 200, 84, 120, null, new RequestSpec { Url = "https://api.example.com/users/1" }, null));
        var vm = new MainWindowViewModel(s, new Theming.ThemeManager { Mode = mode });
        vm.SidebarVm.Rebuild();
        foreach (var n in vm.SidebarVm.Collections) n.IsExpanded = true;
        var w = new Views.MainWindow { DataContext = vm, Width = 1400, Height = 860 };
        w.Show();
        var all = new List<Offender>();
        all.AddRange(Audit(w, "empty"));

        var tab = vm.Open(get);
        tab.Response = new ResponseViewModel(new ResponseResult
        {
            Status = 200, Reason = "OK", Method = "GET", ResolvedUrl = "https://api.example.com/users/1",
            Body = ResponseBody.FromText("{\"id\":1,\"name\":\"Ada\"}", "application/json"), Headers = [new("Content-Type", "application/json")],
        });
        await tab.Response.LoadAsync();
        all.AddRange(Audit(w, "request"));
        vm.OpenEnvironment(s.Workspace.Environments.Single());
        all.AddRange(Audit(w, "environment"));
        vm.OpenFlows();
        ((FlowsPageViewModel)vm.Editor!).NewFlow();
        all.AddRange(Audit(w, "flows"));
        vm.OpenMocks();
        all.AddRange(Audit(w, "mocks"));
        vm.OpenSchedules();
        all.AddRange(Audit(w, "schedules"));
        vm.OpenCapture();
        all.AddRange(Audit(w, "capture"));
        vm.SidebarVm.ActivateRunner(c);
        all.AddRange(Audit(w, "runner"));
        vm.SidebarVm.ActivateHistory(vm.SidebarVm.History[0]);
        all.AddRange(Audit(w, "history"));
        w.OpenSettings();
        all.AddRange(Audit(w, "settings", w.FindControl<Control>("SettingsLayer")));
        var settings = (SettingsViewModel)w.FindControl<Control>("SettingsLayer")!.DataContext!;
        foreach (var section in new[] { 1, 2, 3 })
        {
            settings.Section = section;
            all.AddRange(Audit(w, "settings-" + section, w.FindControl<Control>("SettingsLayer")));
        }

        var report = string.Join(Environment.NewLine, all.Distinct());
        File.WriteAllText(Path.Combine(ShellLayoutTests.ArtifactDir, $"centering-{mode}.txt"), report);
        w.CaptureRenderedFrame()!.Save(Path.Combine(ShellLayoutTests.ArtifactDir, $"centering-settings-{mode}.png"));
        w.Close();
        s.Dispose();
        Assert.True(all.Count == 0, $"{all.Count} controls are off centre:{Environment.NewLine}{report}");
    }
}

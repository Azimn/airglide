#if DEBUG
using Drawing = System.Drawing;

namespace Airglide;

// Runs every transition of the mark, the composer and the pointer on a real desktop,
// measures frame pacing while each one plays and keeps a picture of each state.
static class MotionReport
{
    static readonly List<string> lines = new();
    public static string Folder
    {
        get
        {
            string report = Program.Option("--test") ?? "checks.txt";
            string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!, "artifacts");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    public static void Add(FrameSummary summary)
    {
        lines.Add(summary.Line);
        Checks.Check(summary.Frames > 0, "Frame pacing · " + summary.Line);
    }

    public static void Note(string line) => lines.Add(line);

    public static void Save()
    {
        var header = new[]
        {
            $"Airglide motion  ·  {Environment.OSVersion}  ·  {DateTime.UtcNow:u}",
            $"Render tier {RenderCapability.Tier >> 16}  ·  animations {(Animate ? "on" : "reduced")}  ·  " +
            $"{Forms.Screen.AllScreens.Length} display(s), primary {Forms.Screen.PrimaryScreen!.Bounds.Width}x{Forms.Screen.PrimaryScreen.Bounds.Height}",
            "Each line: frames counted, median, 95th percentile and worst interval between frames, longest interface stall, frames slower than 45 per second.",
            ""
        };
        File.WriteAllLines(Path.Combine(Folder, "motion.txt"), header.Concat(lines));
    }

    /// Saves the pixels of a screen rectangle as they are composed on the display.
    public static Drawing.Bitmap Snap(string name, Drawing.Rectangle pixels)
    {
        pixels.Intersect(Forms.SystemInformation.VirtualScreen);
        if (pixels.Width < 1 || pixels.Height < 1) pixels = new(0, 0, 1, 1);
        var bitmap = new Drawing.Bitmap(pixels.Width, pixels.Height);
        using (var g = Drawing.Graphics.FromImage(bitmap)) g.CopyFromScreen(pixels.Location, Drawing.Point.Empty, pixels.Size);
        bitmap.Save(Path.Combine(Folder, name + ".png"), Drawing.Imaging.ImageFormat.Png);
        return bitmap;
    }
}

partial class Bar
{
    Drawing.Rectangle Pixels()
    {
        var origin = PointToScreen(new Point(0, 0));
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return new((int)origin.X, (int)origin.Y, (int)Math.Ceiling(ActualWidth * scale), (int)Math.Ceiling(ActualHeight * scale));
    }

    Drawing.Rectangle Around(double x, double y, int reach = 170)
    {
        var s = desktop.Screen;
        return new(s.Left + (int)(x * s.Width) - reach, s.Top + (int)(y * s.Height) - reach, reach * 2, reach * 2);
    }

    [Check(Order = 100)]
    static async Task MotionPacingAcrossTransitions()
    {
        using var bar = new Bar(new());
        try
        {
            MotionReport.Add(await FramePacing.Measure("invoke", 0.6, () => bar.Open(expand: false)));
            MotionReport.Add(await FramePacing.Measure("home idle", 1.2));
            MotionReport.Snap("home", bar.Pixels()).Dispose();
            MotionReport.Add(await FramePacing.Measure("unfold", 0.5, () => bar.SetExpanded(true)));
            MotionReport.Snap("unfolded", bar.Pixels()).Dispose();
            MotionReport.Add(await FramePacing.Measure("fold", 0.5, () => bar.SetExpanded(false)));

            // A microphone level that rises and falls, the way speech does.
            var voice = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            var spoken = Stopwatch.StartNew();
            voice.Tick += (_, _) => bar.logo.Level = .5 + .5 * Math.Sin(spoken.Elapsed.TotalSeconds * 9);
            voice.Start();
            MotionReport.Add(await FramePacing.Measure("listen", 1.0));
            MotionReport.Snap("listening", bar.Pixels()).Dispose();
            voice.Stop();
            bar.logo.Level = 0;

            MotionReport.Add(await FramePacing.Measure("act: pointer to a highlight", 1.2,
                () => bar.desktop.Show(new("highlight", "Start menu", .3, .4, .2, .15))));
            MotionReport.Snap("highlight", bar.Around(.4, .475, 260)).Dispose();
            MotionReport.Add(await FramePacing.Measure("act: pointer to a note", 1.2,
                () => bar.desktop.Show(new("point", "Look here", .6, .5))));
            MotionReport.Snap("note", bar.Around(.6, .5, 330)).Dispose();
            MotionReport.Add(await FramePacing.Measure("dismiss pointer", 0.4, bar.desktop.Clear));

            MotionReport.Add(await FramePacing.Measure("think", 0.5, () => bar.Submit("/demo")));
            MotionReport.Snap("working", bar.Pixels()).Dispose();
            MotionReport.Add(await FramePacing.Measure("second assistant", 1.4,
                () => bar.Submit("while you are doing that, can u /demo too")));
            MotionReport.Add(await FramePacing.Measure("stop", 0.5, bar.ResetSession));
            MotionReport.Add(await FramePacing.Measure("complete: reply", 0.9, () => bar.Submit("Can you hear me?")));
            MotionReport.Snap("reply", bar.Pixels()).Dispose();
            bar.Reset();
        }
        finally
        {
            bar.ResetSession();
            bar.Hide();
            MotionReport.Save();
        }
    }
}
#endif

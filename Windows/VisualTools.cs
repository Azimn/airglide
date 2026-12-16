using System.Windows.Interop;
using Drawing = System.Drawing;

namespace Airglide;

/// Captures part of a display straight from the screen. Airglide's bar, pointer and
/// settings keep themselves out of captures; windows that hold results stay in.
sealed class LiveScreenCaptureProvider : ScreenCaptureProvider
{
    /// A locked or non-interactive session has no desktop to capture.
    public bool HasPermission() => Forms.SystemInformation.UserInteractive;

    static Forms.Screen Find(DesktopDisplay display, string changed)
    {
        var screen = SystemDisplays.Screen(display) ?? throw new UserIssue("Target display is no longer available.");
        if (SystemDisplays.Area(screen.Bounds) != display.Bounds) throw new UserIssue(changed);
        return screen;
    }

    static void LeaveOutOwnWindows()
    {
        var app = Application.Current;
        if (app == null || !app.Dispatcher.CheckAccess()) return;
        foreach (Window window in app.Windows)
        {
            if (Equals(window.Tag, Tools.Content)) continue;
            nint handle = new WindowInteropHelper(window).Handle;
            if (handle != 0) Desktop.Exclude(handle);
        }
    }

    public Task<(byte[] PngData, CGSize PixelSize)> CaptureRegion(CGRect normalizedRect, DesktopDisplay display, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!HasPermission()) throw new UserIssue("Allow screen capture in Settings before capturing a screen region.");
        var region = VisualGeometry.ValidateNormalizedRect(normalizedRect);
        var screen = Find(display, "Display target changed before capture. Retry on the active display.");
        LeaveOutOwnWindows();
        var crop = VisualGeometry.CropPixels(region, screen.Bounds.Width, screen.Bounds.Height);
        if (crop.IsNull || crop.Width < 1 || crop.Height < 1) throw new UserIssue("Could not crop captured region to PNG.");
        int width = (int)crop.Width, height = (int)crop.Height;
        byte[] png;
        try
        {
            using var bitmap = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Drawing.Graphics.FromImage(bitmap))
                g.CopyFromScreen(screen.Bounds.X + (int)crop.X, screen.Bounds.Y + (int)crop.Y, 0, 0, new(width, height));
            using var bytes = new MemoryStream();
            bitmap.Save(bytes, Drawing.Imaging.ImageFormat.Png);
            png = bytes.ToArray();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            throw new UserIssue("Could not crop captured region to PNG.", e);
        }
        token.ThrowIfCancellationRequested();
        Find(display, "Display target changed during capture.");
        return Task.FromResult((png, new CGSize(width, height)));
    }
}

partial class VisualTools
{
    /// Runs a visual request on the display an Airglide window works on.
    public Task<string> Perform(string input, Desktop display, CancellationToken token = default) =>
        Perform(input, SystemDisplays.Host(display.Screen), token);
}

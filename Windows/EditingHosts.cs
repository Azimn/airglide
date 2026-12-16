using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace Airglide;

// The Windows half of the editing hosts. The documents themselves are in Core/EditingHosts.cs.
// Here Windows imaging reads the photo formats Core does not read itself.

static class EditingHostsSetup
{
    [ModuleInitializer]
    internal static void Register() => PhotoDocument.Decoder = Decode;

    /// Any image Windows can open (JPEG, BMP, GIF, TIFF, HEIF with its codec, interlaced PNG), as plain pixels.
    internal static Raster? Decode(string url)
    {
        try
        {
            using var file = File.OpenRead(url);
            var frame = BitmapDecoder.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            var picture = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int width = picture.PixelWidth, height = picture.PixelHeight;
            if (width <= 0 || height <= 0) return null;
            var pixels = new byte[width * height * 4];
            picture.CopyPixels(pixels, width * 4, 0);
            for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            return new Raster(width, height, pixels);
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException or ArgumentException
            or InvalidOperationException or UnauthorizedAccessException or OverflowException)
        {
            return null;
        }
    }
}

#if DEBUG
static class EditingHostsChecks
{
    [Check]
    static async Task DocumentsSaveFilesThatWindowsOpens()
    {
        string folder = Path.Combine(Path.GetTempPath(), "airglide-hosts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var display = new CGRect(0, 0, 1920, 1080);
        try
        {
            // A dim photo saved as JPEG, which only Windows imaging reads.
            const int width = 160, height = 120;
            var dim = new byte[width * height * 4];
            for (int i = 0; i < dim.Length; i += 4) { dim[i] = 43; dim[i + 1] = 38; dim[i + 2] = 36; dim[i + 3] = 255; }
            string photo = Path.Combine(folder, "Dim Room.jpg");
            var jpeg = new JpegBitmapEncoder { QualityLevel = 95 };
            jpeg.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, dim, width * 4)));
            using (var file = File.Create(photo)) jpeg.Save(file);

            var tools = new EditingTools(folder) { SecondsHandStepInterval = TimeSpan.FromMilliseconds(5) };
            string opened = await tools.Perform($"Edit this photo \"{photo}\"", display);
            var before = tools.Photo!.Render().Inspection;
            string saved = await tools.Perform("Save photo as Bright Room", display);
            var reopened = EditingHostsSetup.Decode(Path.Combine(folder, "Bright Room.png"));
            Checks.Check(opened.StartsWith("Photo 160x120 · layers 1/1 visible") && before.EditedMeanLuminance > before.OriginalMeanLuminance &&
                saved.StartsWith("Saved Bright Room.png") && reopened is { Width: 160, Height: 120 } &&
                reopened.Pixels[0] > dim[2] + 20, "A JPEG photo is brightened without touching the original and reopens as PNG → " + saved);
            await tools.Perform("Go back", display);
            Checks.Check(tools.Photo.Layers.Count == 0 && File.ReadAllBytes(photo).Length > 0, "Undo removes the photo's adjustment layer");

            await tools.Perform("Open the shader tool", display);
            await tools.Perform("Make a two-by-two grid", display);
            string shader = await tools.Perform("Save shader as Stage Grid", display);
            var preview = EditingHostsSetup.Decode(Path.Combine(folder, "Stage Grid.png"));
            Checks.Check(shader.Contains("4/4 forms") && preview is { Width: 384, Height: 384 } &&
                File.ReadAllText(Path.Combine(folder, "Stage Grid.glsl")).Contains("vec2(2.0, 2.0)"),
                "The shader preview Windows opens shows the grid its code describes → " + shader);

            await tools.Perform("Make a new square document 675", display);
            await tools.Perform("Draw a clock", display);
            await tools.Perform("Set clock to 11:08", display);
            string moved = await tools.Perform("Move the seconds hand 3", display);
            string clock = await tools.Perform("Save clock as Station Clock", display);
            var svg = System.Xml.Linq.XDocument.Load(Path.Combine(folder, "Station Clock.svg")).Root!;
            var second = svg.Elements().First(node => (string?)node.Attribute("id") == "second-hand");
            Checks.Check(moved.StartsWith("Moved seconds hand 3 steps to 18.0°") && svg.Name.LocalName == "svg" && svg.Elements().Count() == 17 &&
                (string?)second.Attribute("data-rotation") == "18.00" && (string?)svg.Attribute("width") == "675.00",
                "The clock is saved as SVG text with every hand an object of its own → " + clock);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
#endif

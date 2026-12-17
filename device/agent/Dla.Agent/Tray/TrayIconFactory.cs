using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;

namespace Dla.Agent.Tray;

/// <summary>
/// Builds the tray icons from the Digital Life Analyzer logo (dla-logo.ico, embedded in the exe).
/// Tracking ON shows the logo as it is; tracking OFF shows the same logo in grey, with the hands
/// darkened a little so they stay clear at 16 px. A thin light outline (1 px at 16 px) is added around
/// the ring in these tray frames only, so the ring stays visible on a dark taskbar. No image file is
/// read from disk at run time.
/// </summary>
internal static class TrayIconFactory
{
    private const string ResourceName = "dla-logo.ico";

    /// <summary>The outline colour: a light grey that shows on a dark taskbar.</summary>
    private const int OutlineGrey = 0xE0;

    /// <summary>The sizes the tray can ask for (100% to 200% display scaling).</summary>
    private static readonly int[] Sizes = [16, 24, 32, 48];

    public static Icon Create(bool trackingOn)
    {
        var frames = ReadFrames();
        var png = new List<(int Size, byte[] Data)>();
        foreach (var (size, bitmap) in frames)
        {
            using (bitmap)
            {
                if (!trackingOn) Grey(bitmap);
                using var ms = new MemoryStream();
                bitmap.Save(ms, ImageFormat.Png);
                png.Add((size, ms.ToArray()));
            }
        }
        return new Icon(new MemoryStream(BuildIco(png)));
    }

    /// <summary>The small frames of the embedded logo, each decoded from its PNG data.</summary>
    private static List<(int Size, Bitmap Bitmap)> ReadFrames()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The logo is not embedded in the program.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var b = buffer.ToArray();

        var frames = new List<(int, Bitmap)>();
        int count = BitConverter.ToUInt16(b, 4);
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + 16 * i;
            int size = b[entry] == 0 ? 256 : b[entry];
            if (Array.IndexOf(Sizes, size) < 0) continue;
            int length = BitConverter.ToInt32(b, entry + 8);
            int offset = BitConverter.ToInt32(b, entry + 12);
            using var ms = new MemoryStream(b, offset, length);
            using var decoded = new Bitmap(ms);
            frames.Add((size, WithOutline(decoded, size)));
        }
        return frames;
    }

    /// <summary>
    /// Draws the logo a little smaller (to leave room) and adds a light outline just outside its edge:
    /// 1 px at 16 px, 2 px at 32 px. The outline is a soft edge: it follows the logo's own anti-aliasing.
    /// </summary>
    private static Bitmap WithOutline(Bitmap logo, int size)
    {
        int r = Math.Max(1, size / 16);
        using var small = new Bitmap(size, size);
        using (var g = Graphics.FromImage(small))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.DrawImage(logo, new Rectangle(r, r, size - 2 * r, size - 2 * r));
        }

        var result = new Bitmap(size, size);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                var c = small.GetPixel(x, y);
                int near = 0;   // the strongest logo pixel within r pixels
                for (int dy = -r; dy <= r; dy++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= size || ny >= size) continue;
                        near = Math.Max(near, small.GetPixel(nx, ny).A);
                    }

                double a = c.A / 255.0;
                double o = near / 255.0 * (1 - a);   // the outline shows only where the logo does not cover
                double outA = a + o;
                if (outA <= 0) { result.SetPixel(x, y, Color.Transparent); continue; }
                int Mix(int logoChannel) => (int)Math.Round((logoChannel * a + OutlineGrey * o) / outA);
                result.SetPixel(x, y, Color.FromArgb((int)Math.Round(outA * 255), Mix(c.R), Mix(c.G), Mix(c.B)));
            }
        }
        return result;
    }

    /// <summary>Greys the logo and its outline. The curve keeps white white and darkens the mid-tones (the clock hands).</summary>
    private static void Grey(Bitmap bitmap)
    {
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                var c = bitmap.GetPixel(x, y);
                double lum = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
                int g = (int)Math.Round(255.0 * Math.Pow(lum, 1.6));
                bitmap.SetPixel(x, y, Color.FromArgb(c.A, g, g, g));
            }
        }
    }

    /// <summary>Packs PNG frames into the bytes of an .ico file.</summary>
    private static byte[] BuildIco(List<(int Size, byte[] Data)> frames)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((ushort)0);
        w.Write((ushort)1);
        w.Write((ushort)frames.Count);
        int offset = 6 + 16 * frames.Count;
        foreach (var (size, data) in frames)
        {
            w.Write((byte)size);
            w.Write((byte)size);
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write(data.Length);
            w.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in frames) w.Write(data);
        w.Flush();
        return ms.ToArray();
    }
}

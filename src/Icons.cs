using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace SmartNetSwitch;

/// <summary>
/// Icons drawn right here: a colored tile with a Segoe Fluent Icons glyph.
/// Blue = Wi-Fi, green = Ethernet, purple = another adapter (VPN), gray = no route.
/// </summary>
public static class Icons
{
    static readonly Color Blue = Color.FromArgb(0x25, 0x63, 0xEB), Green = Color.FromArgb(0x12, 0x9B, 0x4A),
        Purple = Color.FromArgb(0x7C, 0x3A, 0xED), Gray = Color.FromArgb(0x6B, 0x72, 0x80),
        Pending = Color.FromArgb(0x9A, 0xA1, 0xAC), Amber = Color.FromArgb(0xF5, 0x9E, 0x0B);

    const string GlyphWifi = "\uE701", GlyphEthernet = "\uE839", GlyphGlobe = "\uE774";

    static readonly string FontName = new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }
        .FirstOrDefault(n => { using var f = new FontFamilyProbe(n); return f.Exists; }) ?? "Segoe MDL2 Assets";

    sealed class FontFamilyProbe(string name) : IDisposable
    {
        readonly Font _font = new(name, 10);
        public bool Exists => string.Equals(_font.Name, name, StringComparison.OrdinalIgnoreCase);
        public void Dispose() => _font.Dispose();
    }

    public static Bitmap Draw(Link kind, bool pending, bool warn, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        Color bg = pending ? Pending : kind switch { Link.Wifi => Blue, Link.Cable => Green, Link.Other => Purple, _ => Gray };
        float radius = size * 0.24f;
        using (var tile = Rounded(new RectangleF(0, 0, size, size), radius))
        using (var brush = new SolidBrush(bg))
            g.FillPath(brush, tile);

        string glyph = kind switch { Link.Wifi => GlyphWifi, Link.Cable => GlyphEthernet, _ => GlyphGlobe };
        using (var font = new Font(FontName, size * 0.66f, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            g.DrawString(glyph, font, Brushes.White, new RectangleF(0, size * 0.02f, size, size), fmt);

        if (kind == Link.None)
        {
            // No route: the globe, struck through.
            using var cut = new Pen(bg, size * 0.20f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var line = new Pen(Color.White, size * 0.085f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            float a = size * 0.24f, b = size * 0.76f;
            g.DrawLine(cut, a, a, b, b);
            g.DrawLine(line, a, a, b, b);
        }

        if (warn)
        {
            // Amber dot: what Windows uses is not what was asked for.
            float d = size * 0.44f, x = size - d, y = size - d;
            using var ring = new SolidBrush(Color.FromArgb(0x1F, 0x1F, 0x1F));
            using var dot = new SolidBrush(Amber);
            g.FillEllipse(ring, x, y, d, d);
            float inset = Math.Max(1f, size * 0.045f);
            g.FillEllipse(dot, x + inset, y + inset, d - 2 * inset, d - 2 * inset);
        }
        return bmp;
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---- in-memory icons (tray) ----
    static readonly Dictionary<(Link, bool, bool, int), Icon> Cache = [];

    public static Icon Get(Link kind, bool pending, bool warn, int size)
    {
        var key = (kind, pending, warn, size);
        if (!Cache.TryGetValue(key, out var icon))
        {
            using var bmp = Draw(kind, pending, warn, size);
            Cache[key] = icon = Icon.FromHandle(bmp.GetHicon());   // lives as long as the app does
        }
        return icon;
    }

    // ---- .ico files on disk (shortcuts) ----
    static readonly int[] IcoSizes = [16, 20, 24, 32, 40, 48, 64, 256];

    public static string IcoPath(Link kind, bool warn = false) => Path.Combine(Paths.Icons, kind switch
    {
        Link.Wifi => warn ? "wifi-warn.ico" : "wifi.ico",
        Link.Cable => warn ? "cable-warn.ico" : "cable.ico",
        Link.Other => "other.ico",
        _ => "offline.ico",
    });

    public static void EnsureIcoFiles(bool force = false)
    {
        Paths.Ensure();
        foreach (var kind in Enum.GetValues<Link>())
            foreach (bool warn in new[] { false, true })
            {
                string path = IcoPath(kind, warn);
                if (!force && File.Exists(path)) continue;
                try { File.WriteAllBytes(path, BuildIco(kind, warn)); } catch { }
            }
    }

    static byte[] BuildIco(Link kind, bool warn)
    {
        var images = IcoSizes.Select(s =>
        {
            using var bmp = Draw(kind, false, warn && kind is Link.Wifi or Link.Cable, s);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();

        using var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)images.Length);
        int offset = 6 + 16 * images.Length;
        for (int i = 0; i < images.Length; i++)
        {
            int s = IcoSizes[i];
            w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((ushort)1); w.Write((ushort)32);
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
        w.Flush();
        return output.ToArray();
    }

    /// <summary>Sample sheet to review the drawing: SmartNetSwitch.exe --icons out.png</summary>
    public static void WritePreview(string path)
    {
        int[] sizes = [16, 24, 32, 48, 96];
        var rows = new (Link, bool, bool)[] { (Link.Wifi, false, false), (Link.Cable, false, false), (Link.Other, false, false),
            (Link.None, false, false), (Link.Wifi, false, true), (Link.Cable, false, true), (Link.Wifi, true, false), (Link.Cable, true, false) };
        using var sheet = new Bitmap(sizes.Sum() + 20 * (sizes.Length + 1), rows.Length * 110 + 10);
        using var g = Graphics.FromImage(sheet);
        g.Clear(Color.FromArgb(32, 32, 32));
        for (int r = 0; r < rows.Length; r++)
        {
            int x = 20;
            foreach (int s in sizes)
            {
                using var bmp = Draw(rows[r].Item1, rows[r].Item2, rows[r].Item3, s);
                g.DrawImageUnscaled(bmp, x, r * 110 + 10);
                x += s + 20;
            }
        }
        sheet.Save(path, ImageFormat.Png);
    }

    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr handle);
}

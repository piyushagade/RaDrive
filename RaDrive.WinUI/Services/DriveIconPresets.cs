using System.IO.Compression;

namespace RaDrive.Services;

/// <summary>
/// Generates crisp 64x64 PNG-in-ICO built-in drive icon presets (Cloud, NAS, Vault, Media, Work, Dev)
/// with zero external binary dependencies.
/// </summary>
public static class DriveIconPresets
{
    public sealed record IconPreset(string Id, string Label, string Glyph, string ColorHex);

    public static readonly IReadOnlyList<IconPreset> All =
    [
        new("cloud", "Cloud", "\uE753", "#0078D4"),
        new("nas", "NAS", "\uE968", "#475569"),
        new("vault", "Vault", "\uE72E", "#10893E"),
        new("media", "Media", "\uE8B2", "#7C3AED"),
        new("work", "Work", "\uE821", "#D97706"),
        new("dev", "Dev", "\uE756", "#E05A2B")
    ];

    public static string EnsurePresetIconFile(string appDataDir, string presetId)
    {
        var preset = All.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase)) ?? All[0];
        var iconsDir = Path.Combine(appDataDir, "Icons");
        Directory.CreateDirectory(iconsDir);
        var icoPath = Path.Combine(iconsDir, $"preset_{preset.Id}.ico");

        if (File.Exists(icoPath)) return icoPath;

        var (r, g, b) = ParseHex(preset.ColorHex);
        var pngBytes = BuildDriveBadgePng(64, r, g, b, preset.Id);
        var icoBytes = WrapPngAsIco(pngBytes, 64, 64);
        File.WriteAllBytes(icoPath, icoBytes);
        return icoPath;
    }

    private static byte[] BuildDriveBadgePng(int size, byte br, byte bg, byte bb, string presetId)
    {
        // Render a crisp rounded-square gradient drive badge with an inner white emblem
        var raw = new byte[size * (1 + size * 4)];
        const int radius = 14;

        for (int y = 0; y < size; y++)
        {
            int rowStart = y * (1 + size * 4);
            raw[rowStart] = 0; // PNG filter type 0 (None)

            for (int x = 0; x < size; x++)
            {
                int px = rowStart + 1 + x * 4;
                if (!InsideRoundedRect(x, y, 2, 2, size - 4, size - 4, radius))
                {
                    continue; // transparent
                }

                // Subtle vertical gradient
                double t = (double)y / size;
                byte r = Clamp(br * (1.08 - 0.22 * t));
                byte g = Clamp(bg * (1.08 - 0.22 * t));
                byte b = Clamp(bb * (1.08 - 0.22 * t));
                byte a = 255;

                // Crisp subtle border
                if (!InsideRoundedRect(x, y, 4, 4, size - 8, size - 8, radius - 2))
                {
                    r = Clamp(r + 24);
                    g = Clamp(g + 24);
                    b = Clamp(b + 24);
                }

                // Draw simple recognizable geometric emblem in white
                if (IsEmblemPixel(x, y, size, presetId))
                {
                    r = 255; g = 255; b = 255;
                }

                raw[px] = r;
                raw[px + 1] = g;
                raw[px + 2] = b;
                raw[px + 3] = a;
            }
        }

        using var ms = new MemoryStream();
        // PNG Signature
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // IHDR
        using (var ihdr = new MemoryStream())
        {
            WriteBE32(ihdr, (uint)size);
            WriteBE32(ihdr, (uint)size);
            ihdr.WriteByte(8); // bit depth
            ihdr.WriteByte(6); // RGBA
            ihdr.WriteByte(0); // compression
            ihdr.WriteByte(0); // filter
            ihdr.WriteByte(0); // interlace
            WriteChunk(ms, "IHDR", ihdr.ToArray());
        }

        // IDAT (zlib-wrapped deflate)
        byte[] zlibData;
        using (var zms = new MemoryStream())
        {
            zms.WriteByte(0x78);
            zms.WriteByte(0x9C);
            using (var ds = new DeflateStream(zms, CompressionLevel.Optimal, leaveOpen: true))
            {
                ds.Write(raw, 0, raw.Length);
            }
            WriteBE32(zms, Adler32(raw));
            zlibData = zms.ToArray();
        }
        WriteChunk(ms, "IDAT", zlibData);

        // IEND
        WriteChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static bool IsEmblemPixel(int x, int y, int size, string presetId)
    {
        int cx = size / 2;
        int cy = size / 2;
        return presetId switch
        {
            "cloud" =>
                // Cloud silhouette: 3 circles + flat base
                DistSq(x, y, cx - 10, cy + 4) <= 81 ||
                DistSq(x, y, cx + 10, cy + 5) <= 64 ||
                DistSq(x, y, cx - 1, cy - 4) <= 121 ||
                (x >= cx - 12 && x <= cx + 11 && y >= cy + 2 && y <= cy + 12),

            "vault" =>
                // Padlock: shackle ring + body
                (x >= cx - 12 && x <= cx + 12 && y >= cy - 1 && y <= cy + 15) ||
                (DistSq(x, y, cx, cy - 4) <= 100 && DistSq(x, y, cx, cy - 4) >= 49 && y <= cy),

            "nas" =>
                // 3 stacked server bars with status LED cutouts
                ((y >= 16 && y <= 23) || (y >= 28 && y <= 35) || (y >= 40 && y <= 47)) &&
                x >= 16 && x <= 48 && !(x >= 40 && x <= 44 && (y == 19 || y == 20 || y == 31 || y == 32 || y == 43 || y == 44)),

            "media" =>
                // Play triangle
                x >= 23 && x <= 45 && Math.Abs(y - cy) <= (45 - x) * 0.65,

            "work" =>
                // Briefcase: handle + body
                (x >= 16 && x <= 48 && y >= 24 && y <= 46) ||
                (x >= 24 && x <= 40 && y >= 17 && y <= 24 && !(x >= 27 && x <= 37 && y >= 20 && y <= 24)),

            _ => // "dev": chevron >_
                (Math.Abs((y - cy) - (x - 20)) <= 2 && x >= 17 && x <= 30 && y >= cy - 10 && y <= cy) ||
                (Math.Abs((cy - y) - (x - 20)) <= 2 && x >= 17 && x <= 30 && y >= cy && y <= cy + 10) ||
                (x >= 33 && x <= 47 && y >= cy + 7 && y <= cy + 10)
        };
    }

    private static int DistSq(int x1, int y1, int x2, int y2) => (x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2);

    private static bool InsideRoundedRect(int x, int y, int rx, int ry, int rw, int rh, int r)
    {
        if (x < rx || y < ry || x >= rx + rw || y >= ry + rh) return false;
        int left = rx + r;
        int right = rx + rw - r - 1;
        int top = ry + r;
        int bottom = ry + rh - r - 1;

        if (x < left && y < top) return DistSq(x, y, left, top) <= r * r;
        if (x > right && y < top) return DistSq(x, y, right, top) <= r * r;
        if (x < left && y > bottom) return DistSq(x, y, left, bottom) <= r * r;
        if (x > right && y > bottom) return DistSq(x, y, right, bottom) <= r * r;
        return true;
    }

    private static byte[] WrapPngAsIco(byte[] pngBytes, int width, int height)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write((ushort)1);
        bw.Write((byte)(width >= 256 ? 0 : width));
        bw.Write((byte)(height >= 256 ? 0 : height));
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((ushort)1);
        bw.Write((ushort)32);
        bw.Write((uint)pngBytes.Length);
        bw.Write((uint)22);
        bw.Write(pngBytes);
        bw.Flush();
        return ms.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        WriteBE32(s, (uint)data.Length);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes, 0, 4);
        if (data.Length > 0) s.Write(data, 0, data.Length);
        uint crc = Crc32(typeBytes, data);
        WriteBE32(s, crc);
    }

    private static void WriteBE32(Stream s, uint val)
    {
        s.WriteByte((byte)(val >> 24));
        s.WriteByte((byte)(val >> 16));
        s.WriteByte((byte)(val >> 8));
        s.WriteByte((byte)val);
    }

    private static uint Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        foreach (var d in data)
        {
            a = (a + d) % 65521;
            b = (b + a) % 65521;
        }
        return (b << 16) | a;
    }

    private static uint Crc32(byte[] type, byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in type) crc = UpdateCrc(crc, b);
        foreach (var b in data) crc = UpdateCrc(crc, b);
        return crc ^ 0xFFFFFFFF;
    }

    private static uint UpdateCrc(uint crc, byte b)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        return crc;
    }

    private static (byte R, byte G, byte B) ParseHex(string hex)
    {
        var c = hex.TrimStart('#');
        return (
            byte.Parse(c[..2], System.Globalization.NumberStyles.HexNumber),
            byte.Parse(c[2..4], System.Globalization.NumberStyles.HexNumber),
            byte.Parse(c[4..6], System.Globalization.NumberStyles.HexNumber));
    }

    private static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
}

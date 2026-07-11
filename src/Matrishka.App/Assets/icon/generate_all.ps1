# Regenerates the multi-platform icon set (Linux PNGs, windows/app.ico, macos/app.icns)
# from a master 1024-px PNG. Run from anywhere:
#   ./generate_all.ps1                                  # uses Matrishka_icon.png next to this script
#   ./generate_all.ps1 -Source path\to\master.png -OutDir path\to\out
param(
    [string]$Source = (Join-Path $PSScriptRoot 'Matrishka_icon.png'),
    [string]$OutDir = $PSScriptRoot
)

Add-Type -AssemblyName System.Drawing

$code = @'
using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Collections.Generic;

public static class IconGen {

    public static byte[] ResizePng(Bitmap src, int size) {
        Bitmap dst = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(dst)) {
            g.CompositingMode = CompositingMode.SourceOver;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(src, new Rectangle(0, 0, size, size));
        }
        using (MemoryStream ms = new MemoryStream()) {
            dst.Save(ms, ImageFormat.Png);
            dst.Dispose();
            return ms.ToArray();
        }
    }

    public static void WritePng(Bitmap src, int size, string path) {
        byte[] data = ResizePng(src, size);
        File.WriteAllBytes(path, data);
    }

    // ICO: header + N entries + N PNG blobs. Each entry references a PNG (Vista+ supports PNG in ICO).
    public static void BuildIco(Bitmap src, int[] sizes, string path) {
        List<byte[]> blobs = new List<byte[]>();
        foreach (int s in sizes) blobs.Add(ResizePng(src, s));

        using (FileStream fs = new FileStream(path, FileMode.Create))
        using (BinaryWriter w = new BinaryWriter(fs)) {
            // ICONDIR
            w.Write((ushort)0);      // reserved
            w.Write((ushort)1);      // type 1 = icon
            w.Write((ushort)sizes.Length);

            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++) {
                int s = sizes[i];
                byte width  = (byte)(s >= 256 ? 0 : s);
                byte height = (byte)(s >= 256 ? 0 : s);
                w.Write(width);
                w.Write(height);
                w.Write((byte)0);        // palette
                w.Write((byte)0);        // reserved
                w.Write((ushort)1);      // planes
                w.Write((ushort)32);     // bpp
                w.Write((uint)blobs[i].Length);
                w.Write((uint)offset);
                offset += blobs[i].Length;
            }
            foreach (byte[] b in blobs) w.Write(b);
        }
    }

    // ICNS: 'icns' + totalSize(BE u32) + chunks(type[4] + size[BE u32 incl 8] + PNG)
    public static void BuildIcns(Bitmap src, string path) {
        // Modern PNG-encoded ICNS chunk types (parallel arrays for C# 5 compat)
        string[] types = new string[] { "icp4","icp5","icp6","ic07","ic08","ic09","ic10","ic11","ic12","ic13","ic14" };
        int[]    pix   = new int[]    {     16,    32,    64,    128,   256,   512,  1024,    32,    64,   256,   512  };

        Dictionary<int, byte[]> cache = new Dictionary<int, byte[]>();
        for (int k = 0; k < pix.Length; k++) {
            if (!cache.ContainsKey(pix[k])) cache[pix[k]] = ResizePng(src, pix[k]);
        }

        using (MemoryStream body = new MemoryStream()) {
            for (int k = 0; k < types.Length; k++) {
                byte[] png = cache[pix[k]];
                byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(types[k]);
                body.Write(typeBytes, 0, 4);
                uint chunkSize = (uint)(8 + png.Length);
                WriteUInt32BE(body, chunkSize);
                body.Write(png, 0, png.Length);
            }
            byte[] bodyBytes = body.ToArray();
            using (FileStream fs = new FileStream(path, FileMode.Create)) {
                byte[] magic = System.Text.Encoding.ASCII.GetBytes("icns");
                fs.Write(magic, 0, 4);
                WriteUInt32BE(fs, (uint)(8 + bodyBytes.Length));
                fs.Write(bodyBytes, 0, bodyBytes.Length);
            }
        }
    }

    static void WriteUInt32BE(Stream s, uint v) {
        s.WriteByte((byte)(v >> 24));
        s.WriteByte((byte)(v >> 16));
        s.WriteByte((byte)(v >> 8));
        s.WriteByte((byte)(v));
    }

    public static void Generate(string srcPath, string outDir) {
        Bitmap src = (Bitmap)Image.FromFile(srcPath);
        Console.WriteLine("Source: " + src.Width + "x" + src.Height);

        string win = Path.Combine(outDir, "windows");
        string mac = Path.Combine(outDir, "macos");
        string lin = Path.Combine(outDir, "linux");
        Directory.CreateDirectory(win);
        Directory.CreateDirectory(mac);
        Directory.CreateDirectory(lin);

        // Windows ICO — 16, 24, 32, 48, 64, 128, 256
        int[] icoSizes = { 16, 24, 32, 48, 64, 128, 256 };
        BuildIco(src, icoSizes, Path.Combine(win, "app.ico"));
        Console.WriteLine("Wrote app.ico (" + string.Join(",", icoSizes) + ")");

        // macOS ICNS
        BuildIcns(src, Path.Combine(mac, "app.icns"));
        Console.WriteLine("Wrote app.icns");

        // Linux: hicolor-style set of PNGs
        int[] linSizes = { 16, 22, 24, 32, 48, 64, 96, 128, 192, 256, 512, 1024 };
        foreach (int s in linSizes) {
            WritePng(src, s, Path.Combine(lin, s + "x" + s + ".png"));
        }
        Console.WriteLine("Wrote Linux PNGs: " + string.Join(",", linSizes));

        // Also place a high-res master PNG copy at top of outDir
        WritePng(src, 1024, Path.Combine(outDir, "icon_1024.png"));
        WritePng(src, 512,  Path.Combine(outDir, "icon_512.png"));

        src.Dispose();
        Console.WriteLine("Done. Output in: " + outDir);
    }
}
'@

Add-Type -TypeDefinition $code -ReferencedAssemblies System.Drawing -Language CSharp

[IconGen]::Generate($Source, $OutDir)

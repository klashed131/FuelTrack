// v0.15.1: small previews (360 px JPEG, about 20 KB) for photos on the server, so lists stay fast with thousands of photos.
// New photos bring a preview from the phone; older photos get one made here (Windows GDI+, built into Windows - no extra
// package). Made once, kept next to the photo as "<photo>.t.jpg". (c) 2026 Faraz Moula. All rights reserved.
using System.Runtime.InteropServices;

namespace FuelTrack.Server.Services;

public static class Thumbnails
{
    public const int Side = 360;
    private static readonly object Gate = new();
    private static IntPtr _token;
    private static bool _failed;

    public static string PathFor(string full) => full + ".t.jpg";

    /// <summary>Makes the preview if it is missing. True when the preview exists afterwards.</summary>
    public static bool Ensure(string full)
    {
        var t = PathFor(full);
        if (File.Exists(t)) return true;
        if (_failed || !OperatingSystem.IsWindows() || !File.Exists(full)) return false;
        try
        {
            lock (Gate)
            {
                if (_token == IntPtr.Zero)
                {
                    var input = new StartupInput { GdiplusVersion = 1 };
                    if (GdiplusStartup(out _token, ref input, IntPtr.Zero) != 0) { _failed = true; return false; }
                }
            }
            if (GdipLoadImageFromFile(full, out var img) != 0) return false;
            try
            {
                GdipGetImageWidth(img, out var w); GdipGetImageHeight(img, out var h);
                if (w == 0 || h == 0) return false;
                var scale = Math.Min(1.0, (double)Side / Math.Max(w, h));
                int tw = Math.Max(1, (int)Math.Round(w * scale)), th = Math.Max(1, (int)Math.Round(h * scale));
                if (GdipCreateBitmapFromScan0(tw, th, 0, 0x00022009 /* 32bpp RGB */, IntPtr.Zero, out var bmp) != 0) return false;
                try
                {
                    if (GdipGetImageGraphicsContext(bmp, out var g) != 0) return false;
                    try
                    {
                        GdipSetInterpolationMode(g, 7 /* high quality bicubic */);
                        GdipSetPixelOffsetMode(g, 4 /* high quality */);
                        if (GdipDrawImageRectI(g, img, 0, 0, tw, th) != 0) return false;
                    }
                    finally { GdipDeleteGraphics(g); }
                    var jpeg = new Guid("557CF401-1A04-11D3-9A73-0000F81EF32E");
                    var tmp = t + ".tmp";
                    if (GdipSaveImageToFile(bmp, tmp, ref jpeg, IntPtr.Zero) != 0) { try { File.Delete(tmp); } catch { } return false; }
                    File.Move(tmp, t, true);
                    return true;
                }
                finally { GdipDisposeImage(bmp); }
            }
            finally { GdipDisposeImage(img); }
        }
        catch (DllNotFoundException) { _failed = true; return false; }
        catch (EntryPointNotFoundException) { _failed = true; return false; }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInput { public uint GdiplusVersion; public IntPtr DebugEventCallback; public int SuppressBackgroundThread; public int SuppressExternalCodecs; }

    [DllImport("gdiplus.dll")] private static extern int GdiplusStartup(out IntPtr token, ref StartupInput input, IntPtr output);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] private static extern int GdipLoadImageFromFile(string file, out IntPtr image);
    [DllImport("gdiplus.dll")] private static extern int GdipGetImageWidth(IntPtr image, out uint width);
    [DllImport("gdiplus.dll")] private static extern int GdipGetImageHeight(IntPtr image, out uint height);
    [DllImport("gdiplus.dll")] private static extern int GdipCreateBitmapFromScan0(int w, int h, int stride, int format, IntPtr scan0, out IntPtr bitmap);
    [DllImport("gdiplus.dll")] private static extern int GdipGetImageGraphicsContext(IntPtr image, out IntPtr graphics);
    [DllImport("gdiplus.dll")] private static extern int GdipSetInterpolationMode(IntPtr graphics, int mode);
    [DllImport("gdiplus.dll")] private static extern int GdipSetPixelOffsetMode(IntPtr graphics, int mode);
    [DllImport("gdiplus.dll")] private static extern int GdipDrawImageRectI(IntPtr graphics, IntPtr image, int x, int y, int w, int h);
    [DllImport("gdiplus.dll")] private static extern int GdipDeleteGraphics(IntPtr graphics);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] private static extern int GdipSaveImageToFile(IntPtr image, string file, ref Guid encoder, IntPtr parameters);
    [DllImport("gdiplus.dll")] private static extern int GdipDisposeImage(IntPtr image);
}

/// <summary>Makes previews for the photos that don't have one yet (oldest work first, a little at a time).</summary>
public class ThumbnailBackfill(IServiceScopeFactory scopes, ILogger<ThumbnailBackfill> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), stop);
        while (!stop.IsCancellationRequested)
        {
            var made = 0;
            try
            {
                using var scope = scopes.CreateScope();
                var files = scope.ServiceProvider.GetRequiredService<FileStorage>();
                foreach (var dir in new[] { files.Under("photos") })
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var f in Directory.EnumerateFiles(dir, "*.jpg", SearchOption.AllDirectories))
                    {
                        if (stop.IsCancellationRequested || made >= 300) break;
                        if (f.EndsWith(".t.jpg", StringComparison.OrdinalIgnoreCase) || File.Exists(Thumbnails.PathFor(f))) continue;
                        if (Thumbnails.Ensure(f)) made++;
                    }
                }
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Preview backfill"); }
            if (made > 0) log.LogInformation("Made {N} photo previews", made);
            await Task.Delay(made >= 300 ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes(30), stop);
        }
    }
}

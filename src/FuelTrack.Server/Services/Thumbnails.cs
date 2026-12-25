// v0.15.1: small previews (360 px JPEG, about 20 KB) for photos on the server, so lists stay fast with thousands of photos.
// New photos bring a preview from the phone; older photos get one made here (Windows GDI+, built into Windows - no extra
// package). Made once, kept next to the photo as "<photo>.t.jpg". (c) 2026 Faraz Moula. All rights reserved.
using System.Runtime.InteropServices;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public static class Thumbnails
{
    public const int Side = 360;
    private static readonly object Gate = new();
    private static IntPtr _token;
    private static bool _failed;

    public static string PathFor(string full) => full + ".t.jpg";

    /// <summary>Makes the preview if it is missing. True when the preview exists afterwards.</summary>
    public static bool Ensure(string full) => File.Exists(PathFor(full)) || MakeAsync(full, PathFor(full), null, Side).GetAwaiter().GetResult();

    // v0.15.5: pictures are made by ONE background worker at low priority, never on the threads that answer the portal and
    // the app (making them there slowed every screen and button when many photos were opened at once)
    private static readonly System.Collections.Concurrent.BlockingCollection<(string full, string target, int[]? box, int side, TaskCompletionSource<bool> done)> Work = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<bool>> Queued = new();
    private static readonly Thread Worker = StartWorker();
    private static Thread StartWorker()
    {
        var t = new Thread(() =>
        {
            foreach (var w in Work.GetConsumingEnumerable())
            {
                bool ok;
                try { ok = File.Exists(w.target) || RenderNow(w.full, w.target, w.box, w.side); } catch { ok = false; }
                Queued.TryRemove(w.target, out _);
                w.done.TrySetResult(ok);
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Photo previews" };
        t.Start();
        return t;
    }

    /// <summary>Asks the worker for a picture (the same picture asked twice is made once).</summary>
    public static Task<bool> MakeAsync(string full, string target, int[]? box, int side)
    {
        if (File.Exists(target)) return Task.FromResult(true);
        if (_failed || !OperatingSystem.IsWindows() || !File.Exists(full)) return Task.FromResult(false);
        _ = Worker;
        return Queued.GetOrAdd(target, _ =>
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Work.Add((full, target, box, side, tcs));
            return tcs.Task;
        });
    }

    /// <summary>For the photo request: waits a moment for the picture; if it isn't ready yet the whole photo (or the phone's
    /// preview) is sent now and the picture is ready next time.</summary>
    public static async Task<string> ItemImageAsync(string full, string? cropBox, bool thumb)
    {
        var (target, box, side) = Want(full, cropBox, thumb);
        if (target is null) return full;
        if (File.Exists(target)) return target;
        var job = MakeAsync(full, target, box, side);
        if (await Task.WhenAny(job, Task.Delay(2500)) == job && job.Result) return target;
        return thumb && File.Exists(PathFor(full)) ? PathFor(full) : full;
    }

    private static (string? target, int[]? box, int side) Want(string full, string? cropBox, bool thumb)
    {
        if (ParseBox(cropBox) is int[] b && File.Exists(full))
            return ($"{full}.c{b[0]}-{b[1]}-{b[2]}-{b[3]}{(thumb ? ".t" : "")}.jpg", b, thumb ? Side : 1000);
        return thumb ? (PathFor(full), null, Side) : (null, null, 0);
    }

    /// <summary>v0.15.2: parses "ymin,xmin,ymax,xmax" (0-1000).</summary>
    public static int[]? ParseBox(string? box)
    {
        if (string.IsNullOrWhiteSpace(box)) return null;
        var p = box.Split(',');
        if (p.Length != 4) return null;
        var v = new int[4];
        for (var k = 0; k < 4; k++) if (!int.TryParse(p[k], out v[k])) return null;
        return v[2] > v[0] && v[3] > v[1] ? v : null;
    }

    /// <summary>v0.15.2: the picture to show for an item: its own part of a shared photo (made once and kept), or the whole
    /// photo. thumb = the small version for lists. Falls back to the whole photo when the part can't be made.</summary>
    public static string ItemImage(string full, string? cropBox, bool thumb)
    {
        var (target, box, side) = Want(full, cropBox, thumb);
        if (target is null) return full;
        if (File.Exists(target) || MakeAsync(full, target, box, side).GetAwaiter().GetResult()) return target;
        return thumb && File.Exists(PathFor(full)) ? PathFor(full) : full;
    }

    /// <summary>Draws the photo (or the boxed part of it, with a small margin) into a JPEG whose long side is at most maxSide.</summary>
    private static bool RenderNow(string full, string target, int[]? box, int maxSide)
    {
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
                int sx = 0, sy = 0, sw = (int)w, sh = (int)h;
                if (box is { Length: 4 })
                {
                    double my = (box[2] - box[0]) * .06, mx = (box[3] - box[1]) * .06;
                    double y0 = Math.Max(0, box[0] - my), x0 = Math.Max(0, box[1] - mx), y1 = Math.Min(1000, box[2] + my), x1 = Math.Min(1000, box[3] + mx);
                    sx = (int)(x0 / 1000 * w); sy = (int)(y0 / 1000 * h);
                    sw = Math.Max(8, (int)((x1 - x0) / 1000 * w)); sh = Math.Max(8, (int)((y1 - y0) / 1000 * h));
                    sw = Math.Min(sw, (int)w - sx); sh = Math.Min(sh, (int)h - sy);
                    if (sw < 8 || sh < 8) return false;
                }
                var scale = Math.Min(1.0, (double)maxSide / Math.Max(sw, sh));
                int tw = Math.Max(1, (int)Math.Round(sw * scale)), th = Math.Max(1, (int)Math.Round(sh * scale));
                if (GdipCreateBitmapFromScan0(tw, th, 0, 0x00022009 /* 32bpp RGB */, IntPtr.Zero, out var bmp) != 0) return false;
                try
                {
                    if (GdipGetImageGraphicsContext(bmp, out var g) != 0) return false;
                    try
                    {
                        GdipSetInterpolationMode(g, 7 /* high quality bicubic */);
                        GdipSetPixelOffsetMode(g, 4 /* high quality */);
                        if (GdipDrawImageRectRectI(g, img, 0, 0, tw, th, sx, sy, sw, sh, 2 /* pixels */, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0) return false;
                    }
                    finally { GdipDeleteGraphics(g); }
                    var jpeg = new Guid("557CF401-1A04-11D3-9A73-0000F81EF32E");
                    var tmp = target + ".tmp";
                    if (GdipSaveImageToFile(bmp, tmp, ref jpeg, IntPtr.Zero) != 0) { try { File.Delete(tmp); } catch { } return false; }
                    File.Move(tmp, target, true);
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
    [DllImport("gdiplus.dll")] private static extern int GdipDrawImageRectRectI(IntPtr graphics, IntPtr image, int dx, int dy, int dw, int dh,
        int sx, int sy, int sw, int sh, int unit, IntPtr attributes, IntPtr callback, IntPtr callbackData);
    [DllImport("gdiplus.dll")] private static extern int GdipDeleteGraphics(IntPtr graphics);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] private static extern int GdipSaveImageToFile(IntPtr image, string file, ref Guid encoder, IntPtr parameters);
    [DllImport("gdiplus.dll")] private static extern int GdipDisposeImage(IntPtr image);
}

/// <summary>Makes previews for the photos that don't have one yet (a little at a time), and (v0.15.2) asks Tarahum AI once
/// where each item is on older photos shared by several items.</summary>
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
                        if (stop.IsCancellationRequested || made >= 60) break;
                        if (f.EndsWith(".t.jpg", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).Contains(".jpg.", StringComparison.OrdinalIgnoreCase) || File.Exists(Thumbnails.PathFor(f))) continue;
                        if (await Thumbnails.MakeAsync(f, Thumbnails.PathFor(f), null, Thumbnails.Side)) { made++; await Task.Delay(300, stop); }   // gently, in between the team's own requests
                    }
                }
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Preview backfill"); }
            if (made > 0) log.LogInformation("Made {N} photo previews", made);
            var placed = 0;
            try { placed = await PlaceOldItemsAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Item crops for older photos"); }
            if (placed > 0) { log.LogInformation("Placed the items on {N} older shared photos", placed); made = Math.Max(made, 60); }
            await Task.Delay(made >= 60 ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(30), stop);
        }
    }

    private async Task<int> PlaceOldItemsAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var ai = sp.GetRequiredService<AiService>();
        var files = sp.GetRequiredService<FileStorage>();
        if (!await ai.VisionReadyAsync(ct)) return 0;
        var shared = await db.FleetItems.Where(i => i.PhotoPath != null && i.PhotoId != Guid.Empty && i.AiJson != null)
            .GroupBy(i => i.PhotoId)
            .Where(g => g.Count() > 1 && g.All(i => i.CropBox == null) && g.Max(i => i.CropTries) < 2)
            .Select(g => g.Key).Take(10).ToListAsync(ct);
        var done = 0;
        foreach (var pid in shared)
        {
            var list = await db.FleetItems.Where(i => i.PhotoId == pid).OrderBy(i => i.Id).ToListAsync(ct);
            // new photos already carry the place in what Tarahum AI read
            FleetCollectionService.SetCrops(list);
            if (list.Any(i => i.CropBox != null)) { await db.SaveChangesAsync(ct); done++; continue; }
            var full = files.FullPath(list[0].PhotoPath!);
            if (!File.Exists(full)) { foreach (var i in list) i.CropTries = 2; await db.SaveChangesAsync(ct); continue; }
            var names = list.Select(i => $"{i.Count} x {i.Category}{(string.IsNullOrWhiteSpace(i.Description) ? "" : " - " + i.Description)}").ToList();
            var boxes = await ai.LocateItemsAsync(await File.ReadAllBytesAsync(full, ct), names, ct);
            if (boxes is null) break;                       // Tarahum AI not reachable now: later, try not counted
            for (var k = 0; k < list.Count; k++)
            {
                list[k].CropTries++;
                if (boxes.TryGetValue(k, out var b)) list[k].CropBox = string.Join(",", b);
            }
            await db.SaveChangesAsync(ct);
            done++;
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
        return done;
    }
}

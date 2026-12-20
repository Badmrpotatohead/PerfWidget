using System;
using System.Collections.Generic;
using System.Linq;

namespace PerfWidget;

public readonly record struct RectPx(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

/// <summary>
/// Validates and resolves window placement in physical screen pixels against each monitor's actual working area,
/// avoiding mixed-DPI coordinate drift and non-existent dead zones inside the virtual-screen bounding box.
/// </summary>
public static class WindowPlacement
{
    const int MarginPx = 16;
    const int MinGrabWidthPx = 80;
    const int GrabBarHeightPx = 40;
    const int MinGrabHeightPx = 28;
    const int MinVisibleHeightPx = 80;

    public static (int X, int Y) DefaultPosition(RectPx primaryWorkArea, int winWidthPx)
    {
        int w = Math.Max(1, winWidthPx);
        int x = Math.Max(primaryWorkArea.Left, primaryWorkArea.Right - w - MarginPx);
        int y = primaryWorkArea.Top + MarginPx;
        return (x, y);
    }

    public static (int X, int Y) Resolve(
        IReadOnlyList<RectPx> workAreas,
        RectPx primaryWorkArea,
        int? savedX,
        int? savedY,
        int winWidthPx,
        int winHeightPx)
    {
        int w = winWidthPx > 0 ? winWidthPx : 380;
        int h = winHeightPx > 0 ? winHeightPx : 200;

        if (savedX is not int x || savedY is not int y)
            return DefaultPosition(primaryWorkArea, w);

        int grabH = Math.Min(GrabBarHeightPx, h);
        int minGrabW = Math.Min(MinGrabWidthPx, w);
        int minGrabH = Math.Min(MinGrabHeightPx, grabH);
        int minVisH = Math.Min(MinVisibleHeightPx, h);

        var areas = workAreas.Count > 0 ? workAreas : new[] { primaryWorkArea };
        RectPx? bestArea = null;
        long bestOverlap = 0;

        foreach (var wa in areas)
        {
            int ix = Math.Max(0, Math.Min(x + w, wa.Right) - Math.Max(x, wa.Left));
            int iy = Math.Max(0, Math.Min(y + grabH, wa.Bottom) - Math.Max(y, wa.Top));
            if (ix < minGrabW || iy < minGrabH) continue;
            if (y > wa.Bottom - minVisH) continue;

            long overlap = (long)ix * iy;
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                bestArea = wa;
            }
        }

        if (bestArea is not RectPx target)
            return DefaultPosition(primaryWorkArea, w);

        int clampedY = Math.Max(target.Top, y);
        return (x, clampedY);
    }
}

/// <summary>Short record of automatic window moves, so a misplaced widget after a restart can be explained.</summary>
public static class PlacementLog
{
    public static void Write(string line)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.DataDir);
            string path = System.IO.Path.Combine(AppPaths.DataDir, "placement.log");
            var fi = new System.IO.FileInfo(path);
            if (fi.Exists && fi.Length > 128 * 1024) fi.Delete();
            System.IO.File.AppendAllText(path, $"{DateTime.Now:s} {line}\n");
        }
        catch { }
    }
}

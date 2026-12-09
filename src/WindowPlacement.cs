// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Text.Json;

namespace LocalMedia;

// The main window's last normal bounds and maximized state. Machine-specific,
// so it lives next to the library in window.json rather than in backups.
sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized)
{
    const string FileName = "window.json";

    public static WindowPlacement? Load(string directory)
    {
        try
        {
            string file = Path.Combine(directory, FileName);
            if (!File.Exists(file) || new FileInfo(file).Length > 4096) return null;
            var value = JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(file));
            return value is { Width: > 0, Height: > 0 } ? value : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    public void Save(string directory)
    {
        try
        {
            string file = Path.Combine(directory, FileName), stage = file + ".tmp";
            File.WriteAllText(stage, JsonSerializer.Serialize(this));
            File.Move(stage, file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // Fits saved bounds onto a screen that is still connected: the screen with
    // the largest overlap, or the primary one. Never larger than its work area
    // and never smaller than the minimum size the work area allows.
    public static Rectangle Clamp(Rectangle saved, IReadOnlyList<Rectangle> workAreas, Size minimum)
    {
        if (workAreas.Count == 0) return saved;
        Rectangle area = workAreas[0]; long best = -1;
        foreach (var candidate in workAreas)
        {
            var overlap = Rectangle.Intersect(candidate, saved);
            long size = overlap.IsEmpty ? 0 : (long)overlap.Width * overlap.Height;
            if (size > best) { best = size; area = candidate; }
        }
        if (best == 0)
        {
            // Off every screen: centre on the primary work area.
            area = workAreas[0];
            saved.Location = new Point(area.Left + Math.Max(0, (area.Width - saved.Width) / 2), area.Top + Math.Max(0, (area.Height - saved.Height) / 2));
        }
        int width = Math.Clamp(saved.Width, Math.Min(minimum.Width, area.Width), area.Width);
        int height = Math.Clamp(saved.Height, Math.Min(minimum.Height, area.Height), area.Height);
        int x = Math.Clamp(saved.X, area.Left, area.Right - width);
        int y = Math.Clamp(saved.Y, area.Top, area.Bottom - height);
        return new Rectangle(x, y, width, height);
    }

    // The minimum window size, scaled, but never larger than the work area.
    public static Size Minimum(float scale, Rectangle workArea) =>
        new(Math.Min((int)(900 * scale), workArea.Width), Math.Min((int)(620 * scale), workArea.Height));
}

public sealed partial class MainWindow
{
    bool placementRestored;

    void RestorePlacement()
    {
        if (WindowPlacement.Load(store.DirectoryPath) is not { } saved) return;
        var areas = Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
        var primary = Screen.PrimaryScreen?.WorkingArea ?? areas.FirstOrDefault();
        var ordered = areas.OrderByDescending(a => a == primary).ToArray();
        var bounds = WindowPlacement.Clamp(new Rectangle(saved.X, saved.Y, saved.Width, saved.Height), ordered, MinimumSize);
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        if (saved.Maximized) WindowState = FormWindowState.Maximized;
        placementRestored = true;
    }

    void SavePlacement()
    {
        if (!IsHandleCreated) return;
        // Video presentation and browse fullscreen keep the real frame aside.
        (Rectangle bounds, FormWindowState state) = immersiveVideo && full ? (videoFullscreenBounds, videoFullscreenState)
            : full ? (priorBounds, priorWindowState)
            : (WindowState == FormWindowState.Normal ? Bounds : RestoreBounds, WindowState);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        new WindowPlacement(bounds.X, bounds.Y, bounds.Width, bounds.Height, state == FormWindowState.Maximized).Save(store.DirectoryPath);
    }
}

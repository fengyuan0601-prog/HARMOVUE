// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Drawing2D;

namespace LocalMedia;

sealed class MusicAtmosphere : GlassCanvas
{
    readonly System.Windows.Forms.Timer frames = new() { Interval = UiTheme.Durations.Spectrum };
    readonly (float X, float Y, float Speed, float Length)[] drops;
    ProcessSpectrum? spectrum;
    Rectangle spectrumArea, rainArea;
    Color tone;
    bool clean, running, requestedSpectrum;
    long spectrumRetryAt, renderRetryAt;
    int spectrumFailures, renderFailures;
    Task? retiringSpectrum;
    public bool SpectrumAvailable => Environment.OSVersion.Version.Build >= 20348 && spectrumFailures < 3 && renderFailures < 3;
    int rain;
    float phase;
    string? track;

    public MusicAtmosphere()
    {
        var random = new Random(2647);
        drops = Enumerable.Range(0, 84).Select(_ => (random.NextSingle(), random.NextSingle(),
            .6f + random.NextSingle(), 5 + random.NextSingle() * 14)).ToArray();
        frames.Tick += (_, _) =>
        {
            if (!Visible) { StopEffects(); return; }
            if (spectrum?.Failed == true)
            {
                spectrumFailures++;
                spectrumRetryAt = Environment.TickCount64 + 3000;
                StopSpectrum();
            }
            if (rain > 0 && !rainArea.IsEmpty)
            {
                phase = phase >= 2000 ? 0 : phase + frames.Interval * .00024f;
                Invalidate(rainArea);
            }
            if (spectrum != null && !spectrumArea.IsEmpty) Invalidate(spectrumArea);
        };
    }

    public void SetRainArea(Rectangle area)
    {
        if (area == rainArea) return;
        var previous = rainArea;
        rainArea = area;
        if (HasTint) { Invalidate(true); return; }
        if (!previous.IsEmpty) Invalidate(previous);
        if (!area.IsEmpty) Invalidate(area);
    }

    public void SetSpectrumArea(Rectangle area)
    {
        if (area == spectrumArea) return;
        var previous = spectrumArea; spectrumArea = area;
        Invalidate(previous); Invalidate(area);
    }

    public void SetCover(Image? cover)
    {
        tone = Color.Empty;
        if (cover != null)
        {
            using var sample = new Bitmap(cover, 12, 12);
            int r = 0, g = 0, b = 0, count = 0;
            for (int y = 1; y < 11; y++)
                for (int x = 1; x < 11; x++)
                {
                    Color c = sample.GetPixel(x, y);
                    if (c.A < 96 || c.GetBrightness() < .13f || c.GetBrightness() > .87f) continue;
                    r += c.R; g += c.G; b += c.B; count++;
                }
            if (count > 0)
            {
                int grey = (r + g + b) / (count * 3);
                tone = Color.FromArgb((r / count + grey) / 2, (g / count + grey) / 2, (b / count + grey) / 2);
            }
        }
        Invalidate(true);
    }

    public void UpdateEffects(bool pure, bool playing, int rainLevel, bool showSpectrum, string? mediaId)
    {
        if (track != mediaId)
        {
            track = mediaId;
            spectrum?.Clear();
        }
        if (showSpectrum != requestedSpectrum)
        {
            StopSpectrum(); spectrumFailures = 0; spectrumRetryAt = 0;
        }
        rainLevel = Math.Clamp(rainLevel, 0, 3);
        bool changed = clean != pure || running != playing || rain != rainLevel || requestedSpectrum != showSpectrum;
        clean = pure; running = playing; rain = rainLevel; requestedSpectrum = showSpectrum;
        // With system animations off the rain is drawn still and the live
        // spectrum is not sampled; the page keeps its static atmosphere.
        if (playing && Visible && UiMotion.Enabled && renderFailures < 3 && Environment.TickCount64 >= renderRetryAt)
        {
            if (showSpectrum && SpectrumAvailable && spectrum is null && retiringSpectrum is not { IsCompleted: false }
                && Environment.TickCount64 >= spectrumRetryAt)
                spectrum = new ProcessSpectrum();
            // Rain remains ambient. Limit how often its surface repaints
            // while retaining a faster cadence for spectrum-only playback.
            int interval = rain > 0 ? UiTheme.Durations.Ambient : UiTheme.Durations.Spectrum;
            if (frames.Interval != interval) frames.Interval = interval;
            if ((rain > 0 || spectrum != null) && !frames.Enabled) frames.Start();
            if (rain == 0 && spectrum == null) frames.Stop();
        }
        else StopEffects();
        if (changed) Invalidate(true);
    }

    void StopSpectrum()
    {
        if (spectrum is not { } previous) return;
        spectrum = null;
        retiringSpectrum = previous.Completion;
        previous.Dispose();
    }
    void StopEffects() { frames.Stop(); StopSpectrum(); }

    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) StopEffects(); }
    // The cover-coloured wash is part of the page material, so labels and
    // buttons repainting their parent receive it too (no untinted patches).
    protected override bool HasTint => !clean && !tone.IsEmpty && !UiTheme.HighContrast && ClientSize.Width > 1;
    Bitmap? tint;
    (Color Color, float Center) tintKey;
    protected override void PaintTint(Graphics graphics)
    {
        // Sample the smooth wash once. Rasterizing a full-size path gradient
        // for each line of a scrolling song can take longer than the frame.
        float center = rainArea.IsEmpty ? .3f : (rainArea.Left + rainArea.Width / 2f) / ClientSize.Width;
        var color = Color.FromArgb(UiTheme.IsLight ? 46 : 56, tone);
        if (tint == null || tintKey != (color, center))
        {
            tint ??= new Bitmap(256, 160, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var paint = Graphics.FromImage(tint);
            paint.Clear(Color.Transparent);
            using var shape = new GraphicsPath();
            shape.AddEllipse(0, 0, tint.Width, tint.Height);
            using var wash = new PathGradientBrush(shape)
            {
                CenterPoint = new PointF(center * tint.Width, .45f * tint.Height),
                CenterColor = color, SurroundColors = [Color.FromArgb(0, tone)]
            };
            paint.FillRectangle(wash, 0, 0, tint.Width, tint.Height);
            tintKey = (color, center);
        }
        graphics.DrawImage(tint, ClientRectangle);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (ClientSize.Width < 2 || ClientSize.Height < 2 || UiTheme.HighContrast) return;
        if (!running || renderFailures >= 3 || Environment.TickCount64 < renderRetryAt) return;
        try
        {
            if (rain > 0 && e.ClipRectangle.IntersectsWith(rainArea))
            {
                float s = DeviceDpi / 96f;
                using var streak = new Pen(Color.FromArgb(23 + rain * 3, UiTheme.Ink), Math.Max(1, s));
                for (int i = 0; i < rain * 28; i++)
                {
                    var drop = drops[i];
                    float x = rainArea.Left + 2 * s + drop.X * Math.Max(0, rainArea.Width - 2 * s);
                    float y = rainArea.Top + (drop.Y + phase * drop.Speed) % 1f * rainArea.Height;
                    e.Graphics.DrawLine(streak, x, y, x - 1.5f * s, Math.Min(y + drop.Length * s, rainArea.Bottom - 1));
                }
            }
            if (spectrum is { } source && spectrumArea.Width > 0 && spectrumArea.Height > 0)
            {
                var samples = source.Bands;
                float pitch = (float)spectrumArea.Width / samples.Length;
                using var brush = new SolidBrush(Color.FromArgb(170, UiTheme.Accent));
                for (int i = 0; i < samples.Length; i++)
                {
                    float height = samples[i] * spectrumArea.Height;
                    if (height >= 1) e.Graphics.FillRectangle(brush, spectrumArea.Left + i * pitch, spectrumArea.Bottom - height, Math.Max(1, pitch * .61f), height);
                }
            }
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            renderFailures++;
            renderRetryAt = Environment.TickCount64 + 3000;
            StopEffects();
        }
    }
    protected override void Dispose(bool disposing) { if (disposing) { StopEffects(); frames.Dispose(); tint?.Dispose(); } base.Dispose(disposing); }
}

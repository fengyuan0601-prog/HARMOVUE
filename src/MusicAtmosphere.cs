// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Drawing2D;

namespace LocalMedia;

sealed class MusicAtmosphere : GlassCanvas
{
    readonly System.Windows.Forms.Timer frames = new() { Interval = 42 };
    readonly (float X, float Y, float Speed, float Length)[] drops;
    ProcessSpectrum? spectrum;
    Rectangle spectrumArea;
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
        DoubleBuffered = true;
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
            float previous = phase;
            phase = phase >= 2000 ? 0 : phase + .012f;
            if (rain == 0) { Invalidate(spectrumArea); return; }

            using var dirty = new Region();
            dirty.MakeEmpty();
            if (spectrum != null) dirty.Union(spectrumArea);
            for (int i = 0; i < rain * 28; i++)
            {
                var drop = drops[i];
                float x = drop.X * Width;
                dirty.Union(RainBounds(x, DropY(drop.Y, drop.Speed, previous), drop.Length));
                dirty.Union(RainBounds(x, DropY(drop.Y, drop.Speed, phase), drop.Length));
            }
            Invalidate(dirty);
        };
    }

    float DropY(float start, float speed, float offset) => (start + offset * speed) % 1f * Height;
    static Rectangle RainBounds(float x, float y, float length) =>
        Rectangle.Ceiling(new RectangleF(x - 4, y - 2, 7, length + 4));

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
        Invalidate();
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
        if (playing && Visible && renderFailures < 3 && Environment.TickCount64 >= renderRetryAt)
        {
            if (showSpectrum && SpectrumAvailable && spectrum is null && retiringSpectrum is not { IsCompleted: false }
                && Environment.TickCount64 >= spectrumRetryAt)
                spectrum = new ProcessSpectrum();
            if ((rain > 0 || spectrum != null) && !frames.Enabled) frames.Start();
            if (rain == 0 && spectrum == null) frames.Stop();
        }
        else StopEffects();
        if (changed) Invalidate();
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
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (ClientSize.Width < 2 || ClientSize.Height < 2) return;
        if (!clean && !tone.IsEmpty)
        {
            using var wash = new LinearGradientBrush(ClientRectangle, Color.FromArgb(49, tone), Color.FromArgb(0, tone), LinearGradientMode.Horizontal);
            e.Graphics.FillRectangle(wash, e.ClipRectangle);
        }
        if (!running || renderFailures >= 3 || Environment.TickCount64 < renderRetryAt) return;
        try
        {
            if (rain > 0)
            {
                using var streak = new Pen(Color.FromArgb(23 + rain * 3, UiTheme.Ink));
                for (int i = 0; i < rain * 28; i++)
                {
                    var drop = drops[i];
                    float x = drop.X * Width, y = DropY(drop.Y, drop.Speed, phase);
                    if (!e.ClipRectangle.IntersectsWith(RainBounds(x, y, drop.Length))) continue;
                    e.Graphics.DrawLine(streak, x, y, x - 1.5f, y + drop.Length);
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
    protected override void Dispose(bool disposing) { if (disposing) { StopEffects(); frames.Dispose(); } base.Dispose(disposing); }
}

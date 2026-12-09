// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LocalMedia;

// A child surface with its own compositing, for controls above video or for
// solid details over the Acrylic library. Child HWNDs stay focusable.
sealed class VideoControlSurface : Panel
{
    const int Layered = 0x80000;
    const int ExtendedStyle = -20;
    const uint AlphaFlag = 2;
    // Translucency is a property of the material, not an animation: it does
    // not depend on the system "show animations" switch. High contrast is
    // always opaque.
    const byte OverlayOpacity = 228;
    readonly bool translucent;
    bool canBlend = true;
    byte appliedOpacity;

    [DllImport("user32.dll", EntryPoint = "SetLayeredWindowAttributes")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetOpacity(nint window, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowStyle(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    static extern int SetWindowStyle(nint window, int index, int value);

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 2) && canBlend)
                parameters.ExStyle |= Layered;
            return parameters;
        }
    }

    // A translucent surface sits over video and uses the dark overlay
    // material in both themes; its descendants paint with the dark roles
    // (UiTheme.OverlayScope). An opaque surface follows the app theme.
    public bool DarkOverlay => translucent;

    public VideoControlSurface(bool translucent = true)
    {
        this.translucent = translucent;
        SetStyle(ControlStyles.ResizeRedraw, true);
        BackColor = translucent ? UiTheme.OverlaySurface : UiTheme.Elevated;
    }

    protected override void OnPaintBackground(PaintEventArgs e) => GlassCanvas.PaintSurface(this, e.Graphics);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        appliedOpacity = 0;
        ApplyOpacity();
    }

    public void RefreshBlend()
    {
        if (translucent) BackColor = UiTheme.OverlaySurface;
        else if (SystemInformation.HighContrast) BackColor = SystemColors.Window;
        appliedOpacity = 0;
        ApplyOpacity();
        Invalidate(true);
    }

    void ApplyOpacity()
    {
        if (!IsHandleCreated || !canBlend) return;
        byte opacity = translucent && !SystemInformation.HighContrast ? OverlayOpacity : (byte)255;
        if (appliedOpacity == opacity) return;
        int style = GetWindowStyle(Handle, ExtendedStyle);
        if ((style & Layered) != 0 && SetOpacity(Handle, 0, opacity, AlphaFlag))
            appliedOpacity = opacity;
        else
        {
            canBlend = false;
            SetWindowStyle(Handle, ExtendedStyle, style & ~Layered);
            Invalidate(true);
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        var previous = Region;
        if (ClientSize.Width < 2 || ClientSize.Height < 2) Region = null;
        else
        {
            using var shape = UiTheme.Round(ClientRectangle, UiTheme.Corner.Panel * DeviceDpi / 96f);
            Region = new Region(shape);
        }
        previous?.Dispose();
    }
}

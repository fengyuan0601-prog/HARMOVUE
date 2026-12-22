// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HARMOVUE contributors

using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace LocalMedia;

sealed class SettingsToggle : Control
{
    bool isChecked, spacePressed;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked
    {
        get => isChecked;
        set
        {
            if (isChecked == value) return;
            isChecked = value; Invalidate();
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }
    public event EventHandler? CheckedChanged;
    public SettingsToggle()
    {
        AutoSize = false; Size = new Size(52, 32); Cursor = Cursors.Hand; TabStop = true;
        AccessibleRole = AccessibleRole.CheckButton;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick | ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
        BackColor = Color.Transparent;
    }
    protected override void OnClick(EventArgs e)
    {
        if (Enabled) { Focus(); Checked = !Checked; }
        base.OnClick(e);
    }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Focus(); base.OnMouseDown(e); }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Handle Space here before the form's global playback shortcut sees it.
        if (keyData == Keys.Space && Enabled) { spacePressed = true; return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override bool IsInputKey(Keys keyData) => keyData == Keys.Space || base.IsInputKey(keyData);
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space && spacePressed)
        {
            spacePressed = false; e.Handled = true;
            if (Enabled) OnClick(EventArgs.Empty);
        }
        base.OnKeyUp(e);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { spacePressed = false; base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnPaintBackground(PaintEventArgs e) => GlassCanvas.PaintParent(this, e.Graphics);
    protected override void OnPaint(PaintEventArgs e)
    {
        float scale = DeviceDpi / 96f;
        var bounds = new RectangleF((Width - 44 * scale) / 2, (Height - 24 * scale) / 2, 44 * scale, 24 * scale);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = UiTheme.Round(bounds, 12 * scale);
        bool enabled = Enabled;
        // Off state uses the Track role (>= 3:1 on glass) so the switch reads
        // as a control, not as a floating dot; disabled is flat and neutral.
        Color track = !enabled ? UiTheme.DisabledFill : Checked ? UiTheme.Signal : UiTheme.Track;
        Color thumb = !enabled ? UiTheme.Disabled : Checked ? UiTheme.PrimaryInk : UiTheme.IsLight && !UiTheme.HighContrast ? Color.White : UiTheme.Surface;
        e.Graphics.FillPath(UiTheme.SharedBrush(track), path);
        e.Graphics.FillEllipse(UiTheme.SharedBrush(thumb), bounds.X + (Checked ? 23 : 3) * scale, bounds.Y + 3 * scale, 18 * scale, 18 * scale);
        if (Focused && ShowFocusCues) UiTheme.FocusRing(e.Graphics, bounds, 12 * scale, scale);
    }
    protected override AccessibleObject CreateAccessibilityInstance() => new ToggleAccessibility(this);
    sealed class ToggleAccessibility(SettingsToggle owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleRole Role => AccessibleRole.CheckButton;
        public override AccessibleStates State => base.State | AccessibleStates.Focusable | (owner.Checked ? AccessibleStates.Checked : AccessibleStates.None);
        public override string? DefaultAction => owner.Checked ? "关闭" : "开启";
        public override void DoDefaultAction() { if (owner.Enabled) owner.OnClick(EventArgs.Empty); }
    }
}

// Keep the native action focusable. Both lines of copy belong to that
// control, so one accessible group can paint them without separate HWNDs.
sealed class SettingsRow : GlassCanvas
{
    readonly Control action;
    readonly int actionWidth;
    readonly Font headingFont, detailFont;
    Rectangle heading, detail;
    public SettingsRow(string title, string description, Control action, int width, Font headingFont, Font detailFont)
    {
        this.action = action; actionWidth = width;
        this.headingFont = headingFont; this.detailFont = detailFont;
        AccessibleRole = AccessibleRole.Grouping;
        AccessibleName = title;
        Controls.Add(action);
        SetDetail(description);
    }

    public void SetDetail(string description)
    {
        AccessibleDescription = action.AccessibleDescription = description;
        Invalidate();
    }

    public int Arrange(Graphics graphics, int width, float scale)
    {
        int P(float value) => (int)Math.Round(value * scale);
        int right = P(actionWidth);
        bool stack = width < right + P(210);
        int textWidth = Math.Max(P(100), stack ? width : width - right - P(28));
        int HeightOf(string? text, Font font) => (int)Math.Ceiling(graphics.MeasureString(text, font, textWidth).Height);
        heading = new Rectangle(0, P(14), textWidth, Math.Max(P(23), HeightOf(AccessibleName, headingFont)));
        detail = new Rectangle(0, heading.Bottom + P(2), textWidth, Math.Max(P(20), HeightOf(AccessibleDescription, detailFont)));
        int height = detail.Bottom + P(stack ? 60 : 15);
        action.SetBounds(width - right, stack ? detail.Bottom + P(10) : (height - P(36)) / 2, right, P(36));
        return height;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.DrawString(AccessibleName, headingFont, UiTheme.SharedBrush(UiTheme.Ink), heading);
        g.DrawString(AccessibleDescription, detailFont, UiTheme.SharedBrush(UiTheme.Muted), detail);
        if (!UiTheme.HighContrast) g.FillRectangle(UiTheme.SharedBrush(Color.FromArgb(21, UiTheme.Ink)), 0, Height - 1, Width, 1);
    }
}

sealed class SettingsActionGroup : GlassCanvas
{
    readonly List<(Control Button, int Width)> buttons = [];
    public void Add(Control button, int width) { buttons.Add((button, width)); Controls.Add(button); }
    // DeviceDpi is the system DPI until the window exists, so lay out again once it
    // does and whenever the DPI changes, not only on resize.
    protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Arrange(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Arrange(); }
    void Arrange()
    {
        float scale = DeviceDpi / 96f; int x = 0;
        foreach (var entry in buttons)
        {
            int width = (int)(entry.Width * scale);
            entry.Button.SetBounds(x, 0, width, Height); x += width + (int)(8 * scale);
        }
    }
}

sealed class SettingsDialog : Form
{
    readonly Font headingFont;
    readonly Panel footer;
    internal readonly Panel Header;
    internal readonly Label Heading, Hint;
    internal Panel Actions => footer;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Panel Body { get; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public UiButton SaveButton { get; }
    public SettingsDialog(string title, string description, Size size, float scale, Font font, string? acceptText = "保存")
    {
        int P(float value) => (int)(value * scale);
        Text = title; Icon = Brand.AppIcon(); ShowIcon = false; Font = font; AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(P(size.Width), P(size.Height)); BackColor = UiTheme.Surface; ForeColor = UiTheme.Ink;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; Padding = new Padding(P(28));
        headingFont = new Font(font.FontFamily, UiTheme.TypeScale.Section);
        Header = new Panel { Dock = DockStyle.Top, Height = P(description.Length == 0 ? 54 : 88), BackColor = BackColor };
        Heading = new Label { Text = title, AutoEllipsis = true, UseMnemonic = false, Font = headingFont, ForeColor = UiTheme.Ink, Dock = DockStyle.Top, Height = P(36) };
        Hint = new Label { Text = description, AutoEllipsis = true, UseMnemonic = false, Font = font, ForeColor = UiTheme.Muted, Dock = DockStyle.Fill };
        Header.Controls.Add(Hint); Header.Controls.Add(Heading);
        Body = new Panel { Dock = DockStyle.Fill, BackColor = BackColor };
        footer = new Panel { Dock = DockStyle.Bottom, Height = P(60), BackColor = BackColor };
        bool readOnly = acceptText == null;
        SaveButton = new UiButton { Text = acceptText ?? "关闭", Style = UiButtonStyle.Primary,
            DialogResult = readOnly ? DialogResult.Cancel : DialogResult.OK, AccessibleName = acceptText ?? "关闭" };
        footer.Controls.Add(SaveButton);
        UiButton? cancel = null;
        if (!readOnly)
        {
            cancel = new UiButton { Text = "取消", Style = UiButtonStyle.Quiet, DialogResult = DialogResult.Cancel, AccessibleName = "取消" };
            footer.Controls.Add(cancel);
        }
        // The accept button grows with its label (添加并扫描, 检查并清理) instead of truncating.
        void Arrange()
        {
            int accept = Math.Max(P(96), TextRenderer.MeasureText(SaveButton.Text, SaveButton.Font).Width + P(40));
            SaveButton.SetBounds(footer.Width - accept, P(24), accept, P(36));
            cancel?.SetBounds(footer.Width - accept - P(108), P(24), P(96), P(36));
        }
        HandleCreated += (_, _) => Arrange();
        footer.Resize += (_, _) => Arrange();
        Controls.Add(Body); Controls.Add(footer); Controls.Add(Header);
        AcceptButton = SaveButton; CancelButton = cancel ?? SaveButton; Arrange();
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UiTheme.WindowChrome(this, false); }
    // At 175% and 200% a tall dialog can exceed a 1080p desktop. The buttons
    // stay on screen and the content scrolls instead.
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromControl(Owner ?? (Control)this).WorkingArea;
        if (Width > area.Width || Height > area.Height)
        {
            Body.AutoScroll = true;
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        }
        Location = new Point(Math.Clamp(Left, area.Left, area.Right - Width), Math.Clamp(Top, area.Top, area.Bottom - Height));
    }
    protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) headingFont.Dispose(); }
}

sealed class SettingsChoiceList : ListBox
{
    public SettingsChoiceList()
    {
        BorderStyle = BorderStyle.None; BackColor = UiTheme.Surface; ForeColor = UiTheme.Ink;
        DrawMode = DrawMode.OwnerDrawVariable; IntegralHeight = false;
    }
    protected override void OnMeasureItem(MeasureItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        float scale = DeviceDpi / 96f;
        e.ItemHeight = Math.Max((int)(48 * scale), (int)Math.Ceiling(e.Graphics.MeasureString(Items[e.Index].ToString(), Font, Math.Max(40, Width - (int)(40 * scale))).Height + 24 * scale));
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        float scale = DeviceDpi / 96f;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using (var background = new SolidBrush(BackColor)) e.Graphics.FillRectangle(background, e.Bounds);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (selected)
        {
            using var plate = UiTheme.Round(RectangleF.Inflate(e.Bounds, -UiTheme.FocusInset(scale) - 2 * scale, -UiTheme.FocusInset(scale) - 2 * scale), UiTheme.Corner.Control * scale);
            e.Graphics.FillPath(UiTheme.SharedBrush(UiTheme.AccentSoft), plate);
        }
        using var ink = new SolidBrush(selected ? UiTheme.SelectionInk : ForeColor);
        using var format = new StringFormat { LineAlignment = StringAlignment.Center };
        e.Graphics.DrawString(Items[e.Index].ToString(), Font, ink, new RectangleF(e.Bounds.X + 16 * scale, e.Bounds.Y, e.Bounds.Width - 32 * scale, e.Bounds.Height), format);
        if ((e.State & DrawItemState.Focus) != 0 && (e.State & DrawItemState.NoFocusRect) == 0 && ShowFocusCues)
        {
            float inset = UiTheme.FocusInset(scale);
            UiTheme.FocusRing(e.Graphics, RectangleF.Inflate(e.Bounds, -inset - 2 * scale, -inset - 2 * scale), UiTheme.Corner.Control * scale, scale);
        }
    }
}

sealed class ShortcutCapture : TextBox
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Keys Binding { get; private set; }
    public ShortcutCapture(Keys binding)
    {
        Binding = binding; Text = Describe(binding); ReadOnly = true; BorderStyle = BorderStyle.FixedSingle;
        BackColor = UiTheme.Elevated; ForeColor = UiTheme.Ink; ShortcutsEnabled = false;
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) is Keys.Tab or Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
        if ((keyData & Keys.KeyCode) is not Keys.ControlKey and not Keys.ShiftKey and not Keys.Menu)
        { Binding = keyData; Text = Describe(keyData); SelectAll(); }
        return true;
    }
    internal static string Describe(Keys binding)
    {
        var code = binding & Keys.KeyCode;
        if (code == Keys.None) return "未设置";
        string key = code switch
        {
            Keys.Space => "空格", Keys.Left => "←", Keys.Right => "→", Keys.Up => "↑", Keys.Down => "↓",
            >= Keys.D0 and <= Keys.D9 => ((char)code).ToString(),
            >= Keys.NumPad0 and <= Keys.NumPad9 => "小键盘 " + (code - Keys.NumPad0),
            Keys.Oemcomma => ",", Keys.OemPeriod => ".", Keys.OemMinus => "-", Keys.Oemplus => "=",
            Keys.PageUp => "PageUp", Keys.PageDown => "PageDown", Keys.Enter => "Enter", Keys.Back => "Backspace",
            _ => code.ToString()
        };
        return (binding.HasFlag(Keys.Control) ? "Ctrl + " : "") + (binding.HasFlag(Keys.Shift) ? "Shift + " : "")
            + (binding.HasFlag(Keys.Alt) ? "Alt + " : "") + key;
    }
}

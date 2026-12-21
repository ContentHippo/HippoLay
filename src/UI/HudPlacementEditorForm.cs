using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using HippoLay.Models;

namespace HippoLay.UI;

/// <summary>One-shot screen preview for positioning the HUD in physical pixels.</summary>
internal sealed class HudPlacementEditorForm : Form
{
    private readonly OverlaySettings _settings;
    private readonly Bitmap _hud;
    private readonly Screen[] _screens;
    private readonly FlowLayoutPanel _toolbar;
    private readonly ComboBox _displayPicker;
    private readonly NumericUpDown _x;
    private readonly NumericUpDown _y;
    private readonly Label _captureStatus;
    private readonly Func<Screen, Bitmap>? _captureOverride;
    private Bitmap? _screenshot;
    private Screen _screen;
    private Rectangle _viewport;
    private Point _offset;
    private Point? _grabOffset;
    private bool _syncing;

    public Point PositionOffset => _offset;

    public HudPlacementEditorForm(OverlayForm overlay, OverlaySettings settings, Screen initialScreen, string previewText,
        Func<Screen, Bitmap>? captureOverride = null)
    {
        _settings = settings;
        _captureOverride = captureOverride;
        _screen = initialScreen;
        _screens = Screen.AllScreens;
        _hud = overlay.CreatePlacementBitmap(previewText, settings);

        Text = "HippoLay — Place HUD";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(15, 19, 26);
        Font = new Font("Segoe UI", 10.5f, FontStyle.Regular);

        _toolbar = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
            BackColor = Color.FromArgb(23, 29, 39), ForeColor = Color.White,
            Padding = new Padding(10, 7, 10, 7), Margin = Padding.Empty
        };
        _displayPicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 195, Margin = new Padding(5, 4, 9, 4) };
        for (int i = 0; i < _screens.Length; i++)
        {
            Screen display = _screens[i];
            _displayPicker.Items.Add($"Display {i + 1} · {display.Bounds.Width} × {display.Bounds.Height}");
        }
        _displayPicker.SelectedIndex = Math.Max(0, Array.FindIndex(_screens, s => s.DeviceName == initialScreen.DeviceName));
        _x = MakeCoordinateBox();
        _y = MakeCoordinateBox();
        _captureStatus = MakeLabel("Drag HUD · arrows: 1 px · Shift: 10 px");
        var save = MakeButton("Save position", true);
        var cancel = MakeButton("Cancel", false);
        save.Click += (_, _) => CommitPosition();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        CancelButton = cancel;
        _toolbar.Controls.AddRange([_displayPicker, MakeLabel("X"), _x, MakeLabel("Y"), _y, save, cancel, _captureStatus]);
        Controls.Add(_toolbar);

        _displayPicker.SelectedIndexChanged += (_, _) =>
        {
            int i = _displayPicker.SelectedIndex;
            if (i >= 0 && _screens[i].DeviceName != _screen.DeviceName)
                SetDisplay(_screens[i], preserveOffset: true);
        };
        _x.ValueChanged += (_, _) => CoordinateChanged();
        _y.ValueChanged += (_, _) => CoordinateChanged();
        SetDisplay(_screen, preserveOffset: false);
    }

    private static NumericUpDown MakeCoordinateBox() => new()
    {
        Width = 81, Minimum = 0, Maximum = 100000, Increment = 1,
        Margin = new Padding(2, 4, 9, 4), TextAlign = HorizontalAlignment.Right
    };

    private static Label MakeLabel(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = Color.FromArgb(222, 231, 242),
        Margin = new Padding(5, 8, 3, 6)
    };

    private Button MakeButton(string text, bool primary)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, Height = 32, FlatStyle = FlatStyle.Flat,
            Padding = new Padding(7, 2, 7, 2), Margin = new Padding(4, 2, 4, 2),
            BackColor = primary ? _settings.ResolveDashboardPalette().Primary : Color.FromArgb(50, 60, 75),
            ForeColor = primary ? Color.FromArgb(15, 20, 25) : Color.White
        };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    private void SetDisplay(Screen screen, bool preserveOffset)
    {
        // Capture only on explicit entry/screen selection, before this editor covers that screen.
        // The image remains in memory and is never saved, logged, or uploaded.
        _screenshot?.Dispose();
        _screenshot = null;
        try
        {
            if (_captureOverride is not null) _screenshot = _captureOverride(screen);
            else
            {
                _ = DwmFlush();
                var image = new Bitmap(screen.Bounds.Width, screen.Bounds.Height, PixelFormat.Format32bppRgb);
                try
                {
                    using Graphics g = Graphics.FromImage(image);
                    g.CopyFromScreen(screen.Bounds.Location, Point.Empty, screen.Bounds.Size, CopyPixelOperation.SourceCopy);
                    _screenshot = image;
                }
                catch { image.Dispose(); throw; }
            }
            _captureStatus.Text = "Drag HUD · arrows: 1 px · Shift: 10 px";
        }
        catch (Exception ex)
        {
            Services.AppLogger.Error("HUD placement screen capture", ex);
            _captureStatus.Text = "Screen preview unavailable · drag HUD or enter X/Y";
        }

        _screen = screen;
        _viewport = HudPlacementGeometry.GetViewport(screen.Bounds, _settings.CenterHudOnUltrawide);
        if (_viewport != screen.Bounds) _captureStatus.Text += " · X/Y from safe area";
        Bounds = screen.Bounds;
        Rectangle workArea = Rectangle.Intersect(screen.WorkingArea, _viewport);
        if (workArea.IsEmpty) workArea = _viewport;
        if (!preserveOffset)
            _offset = HudPlacementGeometry.FromScreen(OverlayForm.ResolvePosition(_hud.Size, _settings, _viewport, workArea), _hud.Size, _viewport);
        SetOffset(_offset);
        Invalidate();
    }

    private Rectangle HudRect => new(
        _viewport.Left - _screen.Bounds.Left + _offset.X,
        _viewport.Top - _screen.Bounds.Top + _offset.Y, _hud.Width, _hud.Height);

    private void SetOffset(Point proposed)
    {
        _offset = HudPlacementGeometry.ClampOffset(proposed, _hud.Size, _viewport);
        _syncing = true;
        try
        {
            _x.Maximum = Math.Max(0, _viewport.Width - _hud.Width);
            _y.Maximum = Math.Max(0, _viewport.Height - _hud.Height);
            _x.Value = _offset.X;
            _y.Value = _offset.Y;
        }
        finally { _syncing = false; }
        PositionToolbar();
        Invalidate();
    }

    private void CoordinateChanged()
    {
        if (!_syncing) SetOffset(new Point((int)_x.Value, (int)_y.Value));
    }

    private void CommitPosition()
    {
        // Reading Value commits any coordinate the user has typed but not yet unfocused.
        SetOffset(new Point((int)_x.Value, (int)_y.Value));
        DialogResult = DialogResult.OK;
        Close();
    }

    private void PositionToolbar()
    {
        _toolbar.MaximumSize = new Size(Math.Max(200, ClientSize.Width - 24), 0);
        _toolbar.PerformLayout();
        int x = Math.Max(8, (ClientSize.Width - _toolbar.Width) / 2);
        Rectangle top = new(x, 12, _toolbar.Width, _toolbar.Height);
        int y = top.IntersectsWith(HudRect) ? Math.Max(12, ClientSize.Height - _toolbar.Height - 12) : 12;
        _toolbar.Location = new Point(x, y);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        PositionToolbar();
        ActiveControl = null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        if (_screenshot is not null) g.DrawImageUnscaled(_screenshot, Point.Empty);
        using (var dim = new SolidBrush(Color.FromArgb(35, 0, 0, 0))) g.FillRectangle(dim, ClientRectangle);
        if (_viewport != _screen.Bounds)
        {
            Rectangle safe = new(_viewport.Left - _screen.Bounds.Left, _viewport.Top - _screen.Bounds.Top, _viewport.Width - 1, _viewport.Height - 1);
            using var safePen = new Pen(Color.FromArgb(180, 185, 230, 118), 1.5f) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(safePen, safe);
        }
        Rectangle hud = HudRect;
        using (var background = new SolidBrush(Color.FromArgb(75, 0, 0, 0))) g.FillRectangle(background, hud);
        using (var attributes = new ImageAttributes())
        {
            var matrix = new ColorMatrix { Matrix33 = _settings.Opacity / 255f };
            attributes.SetColorMatrix(matrix);
            g.DrawImage(_hud, hud, 0, 0, _hud.Width, _hud.Height, GraphicsUnit.Pixel, attributes);
        }
        using var border = new Pen(Color.FromArgb(245, 207, 241, 168), 2f);
        g.DrawRectangle(border, hud.X, hud.Y, Math.Max(1, hud.Width - 1), Math.Max(1, hud.Height - 1));
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Rectangle hud = HudRect;
        _grabOffset = hud.Contains(e.Location) ? new Point(e.X - hud.X, e.Y - hud.Y) : Point.Empty;
        ActiveControl = null;
        Capture = true;
        MoveHud(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = _grabOffset.HasValue || HudRect.Contains(e.Location) ? Cursors.SizeAll : Cursors.Cross;
        if (_grabOffset.HasValue) MoveHud(e.Location);
    }

    private void MoveHud(Point mouse)
    {
        if (_grabOffset is not Point grab) return;
        SetOffset(new Point(mouse.X - grab.X - (_viewport.Left - _screen.Bounds.Left),
            mouse.Y - grab.Y - (_viewport.Top - _screen.Bounds.Top)));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_grabOffset.HasValue)
        {
            MoveHud(e.Location);
            _grabOffset = null;
            Capture = false;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) _grabOffset = null;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); return true; }
        if (keyData == Keys.Enter && ActiveControl is not ComboBox) { CommitPosition(); return true; }
        if (ActiveControl is NumericUpDown or ComboBox) return base.ProcessCmdKey(ref msg, keyData);
        int step = (keyData & Keys.Shift) != 0 ? 10 : 1;
        Point delta = (keyData & Keys.KeyCode) switch
        {
            Keys.Left => new(-step, 0), Keys.Right => new(step, 0),
            Keys.Up => new(0, -step), Keys.Down => new(0, step), _ => Point.Empty
        };
        if (delta == Point.Empty) return base.ProcessCmdKey(ref msg, keyData);
        SetOffset(new Point(_offset.X + delta.X, _offset.Y + delta.Y));
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _screenshot?.Dispose(); _hud.Dispose(); }
        base.Dispose(disposing);
    }
}

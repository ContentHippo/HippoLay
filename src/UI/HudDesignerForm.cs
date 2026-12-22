using System.Drawing;
using System.Text.Json;
using HippoLay.Models;

namespace HippoLay.UI;

internal sealed class HudDesignerForm : Form
{
    private readonly List<HudWidget> _widgets;
    private readonly OverlaySettings _settings;
    private readonly Canvas _canvas;
    private readonly ListBox _list = new() { Dock = DockStyle.Fill };
    private readonly NumericUpDown _scale = new() { Minimum = 50, Maximum = 300, Increment = 5 };
    private readonly CheckBox _visible = new() { Text = "Visible", AutoSize = true };
    private readonly CheckBox _snap = new() { Text = "Snap to edges / widgets", Checked = true, AutoSize = true };
    private readonly ComboBox _screens = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private bool _sync;
    private Rectangle? _guideX, _guideY;
    public List<HudWidget> Widgets => _widgets;
    public bool EnabledLayout { get; private set; }
    private readonly CheckBox _enabled = new() { Text = "Use advanced layout", AutoSize = true };

    public HudDesignerForm(OverlaySettings settings)
    {
        _settings = settings;
        _widgets = settings.HudWidgets?.Count > 0
            ? JsonSerializer.Deserialize<List<HudWidget>>(JsonSerializer.Serialize(settings.HudWidgets))!
            : HudWidget.Defaults();
        foreach (var widget in _widgets) widget.Visible = HudWidget.IsEnabled(widget.Id, settings);
        Text = "HippoLay | Advanced HUD Designer";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(960, 650);
        MinimumSize = new Size(700, 480);
        _canvas = new Canvas(this) { Dock = DockStyle.Fill };
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(12) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.Controls.Add(_canvas, 0, 0);
        var side = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 10, Padding = new Padding(8) };
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++) side.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        side.Controls.Add(_enabled, 0, 0);
        side.Controls.Add(_screens, 0, 1);
        side.Controls.Add(_list, 0, 2);
        side.Controls.Add(_visible, 0, 3);
        var sizeRow = new FlowLayoutPanel { Dock = DockStyle.Fill };
        sizeRow.Controls.Add(new Label { Text = "Size %", AutoSize = true });
        sizeRow.Controls.Add(_scale);
        side.Controls.Add(sizeRow, 0, 4);
        var color = new Button { Text = "Widget color", Dock = DockStyle.Fill };
        color.Click += (_, _) => {
            if (Selected is not HudWidget w) return;
            using var dlg = new ColorDialog { Color = w.ColorArgb.HasValue ? Color.FromArgb(w.ColorArgb.Value) : settings.ResolveTextColor(), FullOpen = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) { w.ColorArgb = dlg.Color.ToArgb(); _canvas.Invalidate(); }
        };
        side.Controls.Add(color, 0, 5);
        var inherit = new Button { Text = "Use theme color", Dock = DockStyle.Fill };
        inherit.Click += (_, _) => { if (Selected is HudWidget w) w.ColorArgb = null; _canvas.Invalidate(); };
        side.Controls.Add(inherit, 0, 6);
        side.Controls.Add(_snap, 0, 7);
        var presets = new FlowLayoutPanel { Dock = DockStyle.Fill };
        var save = new Button { Text = "Export", AutoSize = true };
        var load = new Button { Text = "Import", AutoSize = true };
        presets.Controls.AddRange([save, load]);
        side.Controls.Add(presets, 0, 8);
        save.Click += (_, _) => Export();
        load.Click += (_, _) => Import();
        var reset = new Button { Text = "Reset layout", Dock = DockStyle.Fill };
        reset.Click += (_, _) => { _widgets.Clear(); _widgets.AddRange(HudWidget.Defaults()); RefreshList(); };
        side.Controls.Add(reset, 0, 9);
        root.Controls.Add(side, 1, 0);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var ok = new Button { Text = "Apply", DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) => EnabledLayout = _enabled.Checked;
        footer.Controls.AddRange([ok, cancel]);
        root.Controls.Add(footer, 0, 1);
        root.SetColumnSpan(footer, 2);
        Controls.Add(root);
        AcceptButton = ok;
        CancelButton = cancel;
        _enabled.Checked = settings.AdvancedHudEnabled || settings.HudWidgets?.Count == 0;
        foreach (var screen in Screen.AllScreens) _screens.Items.Add(screen.DeviceName + "  " + screen.Bounds.Width + " × " + screen.Bounds.Height);
        _screens.SelectedIndex = Math.Max(0, Array.FindIndex(Screen.AllScreens, s => s.Primary));
        _screens.SelectedIndexChanged += (_, _) => _canvas.Invalidate();
        _list.SelectedIndexChanged += (_, _) => SyncSelection();
        _visible.CheckedChanged += (_, _) => { if (!_sync && Selected is HudWidget w) { w.Visible = _visible.Checked; _canvas.Invalidate(); } };
        _scale.ValueChanged += (_, _) => { if (!_sync && Selected is HudWidget w) { w.Scale = (float)_scale.Value / 100; _canvas.Invalidate(); } };
        RefreshList();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_canvas.Focused && Selected is HudWidget widget)
        {
            Keys key = keyData & Keys.KeyCode;
            int dx = key == Keys.Left ? -1 : key == Keys.Right ? 1 : 0;
            int dy = key == Keys.Up ? -1 : key == Keys.Down ? 1 : 0;
            if (dx != 0 || dy != 0)
            {
                var screens = Screen.AllScreens;
                var bounds = HudPlacementGeometry.GetViewport(
                    screens[Math.Clamp(_screens.SelectedIndex, 0, screens.Length - 1)].Bounds,
                    _settings.CenterHudOnUltrawide);
                int step = (keyData & Keys.Shift) != 0 ? 10 : 1;
                widget.X = Math.Clamp(widget.X + dx * step / (float)Math.Max(1, bounds.Width), 0, 1);
                widget.Y = Math.Clamp(widget.Y + dy * step / (float)Math.Max(1, bounds.Height), 0, 1);
                _canvas.Invalidate();
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private HudWidget? Selected => _list.SelectedIndex >= 0 && _list.SelectedIndex < _widgets.Count ? _widgets[_list.SelectedIndex] : null;
    private void RefreshList()
    {
        _list.Items.Clear();
        foreach (var w in _widgets) _list.Items.Add(w.Id);
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
        _canvas.Invalidate();
    }
    private void SyncSelection()
    {
        _sync = true;
        if (Selected is HudWidget w) {
            _visible.Checked = w.Visible;
            _scale.Value = Math.Clamp((decimal)(float.IsFinite(w.Scale) ? w.Scale * 100 : 100), 50, 300);
        }
        _sync = false;
        _canvas.Invalidate();
    }
    private void Export()
    {
        using var dlg = new SaveFileDialog { Filter = "HUD layout (*.json)|*.json", FileName = "HippoLay-HUD.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(_widgets, new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Export failed"); }
    }
    private void Import()
    {
        using var dlg = new OpenFileDialog { Filter = "HUD layout (*.json)|*.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try {
            if (new FileInfo(dlg.FileName).Length > 65536) throw new InvalidDataException("Layout is too large.");
            var loaded = JsonSerializer.Deserialize<List<HudWidget>>(File.ReadAllText(dlg.FileName));
            if (loaded == null || loaded.Count != HudWidget.MetricIds.Length ||
                !loaded.Select(w => w.Id).Order().SequenceEqual(HudWidget.MetricIds.Order()) ||
                loaded.Any(w => !float.IsFinite(w.X) || !float.IsFinite(w.Y) || !float.IsFinite(w.Scale) || w.X < 0 || w.X > 1 || w.Y < 0 || w.Y > 1 || w.Scale < .5f || w.Scale > 3))
                throw new InvalidDataException("Invalid HUD layout.");
            _widgets.Clear(); _widgets.AddRange(loaded); RefreshList();
        } catch (Exception ex) { MessageBox.Show(this, ex.Message, "Import failed"); }
    }
    private sealed class Canvas : Control
    {
        private readonly HudDesignerForm _owner;
        private HudWidget? _drag;
        private Point _grab;
        private readonly Dictionary<HudWidget, Rectangle> _boxes = new();
        private Rectangle _area;
        public Canvas(HudDesignerForm owner) { _owner = owner; DoubleBuffered = true; BackColor = Color.FromArgb(13, 19, 28); TabStop = true; }
        private static string Sample(string id) => id switch {
            "FPS" => "FPS 144", "GPU" => "GPU 62°C  98%", "CPU" => "CPU 58°C  42%",
            "VRAM" => "VRAM 8.0/16GB", "PWR" => "PWR G:180W C:85W", "RAM" => "RAM 14.2GB (44%)",
            "PING" => "PING 24ms", "NET" => "NET 12.0 / 3.0 Mbps", "TIME" => "TIME 18:42",
            "MIC" => "MIC MUTED", "GRAPH" => "Frame time ▂▅▃▆▂", _ => "TMR 00:12.4"
        };
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var screens = Screen.AllScreens;
            var screen = HudPlacementGeometry.GetViewport(
                screens[Math.Clamp(_owner._screens.SelectedIndex, 0, screens.Length - 1)].Bounds,
                _owner._settings.CenterHudOnUltrawide);
            float ratio = Math.Min(Math.Max(1, Width - 24) / (float)screen.Width, Math.Max(1, Height - 40) / (float)screen.Height);
            _area = new Rectangle((Width - (int)(screen.Width * ratio)) / 2, (Height - (int)(screen.Height * ratio)) / 2, (int)(screen.Width * ratio), (int)(screen.Height * ratio));
            using var bg = new SolidBrush(Color.FromArgb(28, 39, 52));
            using var grid = new Pen(Color.FromArgb(43, 57, 71));
            e.Graphics.FillRectangle(bg, _area);
            for (int i = 1; i < 10; i++) {
                int x = _area.Left + _area.Width * i / 10, y = _area.Top + _area.Height * i / 10;
                e.Graphics.DrawLine(grid, x, _area.Top, x, _area.Bottom);
                e.Graphics.DrawLine(grid, _area.Left, y, _area.Right, y);
            }
            _boxes.Clear();
            foreach (var w in _owner._widgets) {
                string text = Sample(w.Id);
                float px = Math.Max(7, _owner._settings.FontSizePt * 96 / 72 * ratio * Math.Clamp(w.Scale, .5f, 3));
                using var font = new Font(FontFamily.GenericMonospace, px, FontStyle.Bold, GraphicsUnit.Pixel);
                Size sz = TextRenderer.MeasureText(text, font);
                sz.Width += 4; sz.Height += 4;
                Point pos = HudWidget.Position(w, _area.Size, sz);
                var box = new Rectangle(_area.X + pos.X, _area.Y + pos.Y, sz.Width, sz.Height);
                _boxes[w] = box;
                if (!w.Visible) continue;
                using var fill = new SolidBrush(Color.FromArgb(180, 10, 15, 22));
                using var pen = new Pen(w == _owner.Selected ? Color.Cyan : Color.FromArgb(65, 86, 105));
                e.Graphics.FillRectangle(fill, box);
                e.Graphics.DrawRectangle(pen, box);
                TextRenderer.DrawText(e.Graphics, text, font, box, w.ColorArgb.HasValue ? Color.FromArgb(w.ColorArgb.Value) : _owner._settings.ResolveTextColor(), TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
            }
            using var guide = new Pen(Color.Orange);
            if (_owner._guideX is Rectangle gx) e.Graphics.DrawLine(guide, gx.X, _area.Top, gx.X, _area.Bottom);
            if (_owner._guideY is Rectangle gy) e.Graphics.DrawLine(guide, _area.Left, gy.Y, _area.Right, gy.Y);
            TextRenderer.DrawText(e.Graphics, "Drag to move  |  Arrows 1px  |  Shift + arrows 10px", Font, new Rectangle(0, _area.Bottom + 3, Width, 22), Color.Silver, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            var hit = _owner._widgets.AsEnumerable().Reverse().FirstOrDefault(w => w.Visible && _boxes.TryGetValue(w, out var r) && r.Contains(e.Location));
            if (hit == null) return;
            _owner._list.SelectedIndex = _owner._widgets.IndexOf(hit);
            _drag = hit;
            _grab = new Point(e.X - _boxes[hit].X, e.Y - _boxes[hit].Y);
            Capture = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_drag == null || !Capture || !_boxes.TryGetValue(_drag, out var box) || _area.Width <= 0 || _area.Height <= 0) return;
            int x = Math.Clamp(e.X - _grab.X, _area.Left, Math.Max(_area.Left, _area.Right - box.Width));
            int y = Math.Clamp(e.Y - _grab.Y, _area.Top, Math.Max(_area.Top, _area.Bottom - box.Height));
            _owner._guideX = _owner._guideY = null;
            if (_owner._snap.Checked) {
                var xs = new List<int> { _area.Left, _area.Right - box.Width, _area.Left + (_area.Width - box.Width) / 2 };
                var ys = new List<int> { _area.Top, _area.Bottom - box.Height, _area.Top + (_area.Height - box.Height) / 2 };
                foreach (var pair in _boxes.Where(p => p.Key != _drag && p.Key.Visible)) { xs.Add(pair.Value.Left); ys.Add(pair.Value.Top); }
                int sx = xs.OrderBy(v => Math.Abs(v - x)).First(), sy = ys.OrderBy(v => Math.Abs(v - y)).First();
                if (Math.Abs(sx - x) <= 7) { x = sx; _owner._guideX = new Rectangle(x, 0, 0, 0); }
                if (Math.Abs(sy - y) <= 7) { y = sy; _owner._guideY = new Rectangle(0, y, 0, 0); }
            }
            _drag.X = Math.Clamp((x - _area.Left) / (float)_area.Width, 0, 1);
            _drag.Y = Math.Clamp((y - _area.Top) / (float)_area.Height, 0, 1);
            Invalidate();
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) { _drag = null; _owner._guideX = _owner._guideY = null; Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Capture = false; }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
    }
}

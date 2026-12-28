using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RithmLab;

internal sealed class KnobControl : Control
{
    private bool _dragging;
    private int _lastMouseY;
    private int _value;
    private bool _isAutomated;
    private bool _hasLiveInputValue;

    public string Caption { get; set; }
    public Func<int, string> FormatValue { get; set; } = value => value.ToString();
    public Color AccentColor { get; set; } = Color.FromArgb(198, 220, 112);
    public Color FaceColor { get; set; } = Color.FromArgb(37, 45, 37);

    public event EventHandler? ValueChanged;

    public bool IsAutomated
    {
        get => _isAutomated;
        set
        {
            if (_isAutomated == value)
                return;
            _isAutomated = value;
            Enabled = !value;
            Cursor = value ? Cursors.No : Cursors.Hand;
            Invalidate();
        }
    }

    public int Value
    {
        get => _value;
        set => SetValue(value, notify: true);
    }

    public void SetValueSilently(int value) => SetValue(value, notify: false);

    public void SetLiveInputValueSilently(int value)
    {
        _hasLiveInputValue = true;
        SetValue(value, notify: false);
        Invalidate();
    }

    public KnobControl(string caption)
    {
        Caption = caption;
        Size = new Size(54, 74);
        MinimumSize = new Size(50, 70);
        BackColor = Color.FromArgb(37, 45, 37);
        ForeColor = Color.FromArgb(151, 164, 151);
        Font = new Font("Consolas", 7.5F, FontStyle.Bold);
        Cursor = Cursors.Hand;
        TabStop = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        TextRenderer.DrawText(graphics, Caption, Font,
            new Rectangle(0, 0, Width, 14), ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        var diameter = Math.Min(38, Math.Min(Width - 10, Height - 34));
        var x = (Width - diameter) / 2;
        const int y = 15;
        var bounds = new Rectangle(x, y, diameter, diameter);
        using var face = new SolidBrush(FaceColor);
        using var border = new Pen(Color.FromArgb(79, 91, 77), 1f);
        using var track = new Pen(Color.FromArgb(67, 78, 66), 2f);
        var indicatorColor = IsAutomated ? Color.FromArgb(104, 116, 105) : AccentColor;
        using var level = new Pen(indicatorColor, 2.5f);
        using var pointer = new Pen(indicatorColor, 2f);
        graphics.FillEllipse(face, bounds);
        graphics.DrawEllipse(border, bounds);

        var arcBounds = Rectangle.Inflate(bounds, 3, 3);
        graphics.DrawArc(track, arcBounds, 135, 270);
        var fraction = _value / 127f;
        graphics.DrawArc(level, arcBounds, 135, 270 * fraction);
        var angle = (135 + 270 * fraction) * Math.PI / 180d;
        var centerX = bounds.Left + bounds.Width / 2f;
        var centerY = bounds.Top + bounds.Height / 2f;
        var radius = diameter * 0.32f;
        graphics.DrawLine(pointer, centerX, centerY,
            centerX + (float)Math.Cos(angle) * radius,
            centerY + (float)Math.Sin(angle) * radius);

        var valueText = IsAutomated && !_hasLiveInputValue ? "AUTO" : FormatValue(_value);
        TextRenderer.DrawText(graphics, valueText, Font,
            new Rectangle(0, Height - 17, Width, 15), indicatorColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis);
        if (IsAutomated && _hasLiveInputValue)
            TextRenderer.DrawText(graphics, "A", Font,
                new Rectangle(Width - 10, 0, 10, 13), indicatorColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void SetValue(int value, bool notify)
    {
        var next = Math.Clamp(value, 0, 127);
        if (_value == next)
            return;
        _value = next;
        Invalidate();
        if (notify)
            ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        Focus();
        _dragging = true;
        _lastMouseY = e.Y;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || !Capture)
            return;
        var delta = _lastMouseY - e.Y;
        if (delta == 0)
            return;
        Value += delta;
        _lastMouseY = e.Y;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left)
            return;
        _dragging = false;
        Capture = false;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Value += Math.Sign(e.Delta) * Math.Max(1, SystemInformation.MouseWheelScrollLines);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Up or Keys.Right)
            Value++;
        else if (e.KeyCode is Keys.Down or Keys.Left)
            Value--;
        else
            return;
        e.Handled = true;
    }
}

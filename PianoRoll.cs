using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace RithmLab;

internal sealed class MiniPianoRollControl : Control
{
    private readonly int _division;
    private readonly List<NotePair> _notes;
    private readonly Color _noteColor;
    private long _timelineStartTick;
    private long _timelineEndTick;
    private long? _playheadTick;
    private bool _isSelected;

    public MiniPianoRollControl(int division, int channel, IEnumerable<NotePair> notes,
        Color noteColor, long timelineStartTick, long timelineEndTick)
    {
        _division = division;
        _notes = notes.ToList();
        _noteColor = noteColor;
        _timelineStartTick = timelineStartTick;
        _timelineEndTick = Math.Max(_timelineStartTick + 1, timelineEndTick);
        DoubleBuffered = true;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Color.FromArgb(19, 24, 20);
        AccessibleName = $"Mini piano roll, canal {channel + 1}";
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;
            _isSelected = value;
            Invalidate();
        }
    }

    public void SetNotes(IEnumerable<NotePair> notes, long timelineStartTick, long timelineEndTick)
    {
        _notes.Clear();
        _notes.AddRange(notes);
        _timelineStartTick = timelineStartTick;
        _timelineEndTick = Math.Max(_timelineStartTick + 1, timelineEndTick);
        Invalidate();
    }

    public void SetPlayhead(long? tick)
    {
        if (_playheadTick == tick)
            return;
        _playheadTick = tick;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var bounds = ClientRectangle;
        if (bounds.Width < 30 || bounds.Height < 16)
            return;

        var graphics = e.Graphics;
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        graphics.Clear(BackColor);
        var timeline = bounds;
        using var gridPen = new Pen(Color.FromArgb(43, 52, 44));
        using var barPen = new Pen(Color.FromArgb(65, 77, 65));
        using var noteBrush = new SolidBrush(_noteColor);
        using var borderPen = new Pen(_isSelected ? _noteColor : Color.FromArgb(54, 65, 55),
            _isSelected ? 2f : 1f);

        var barTicks = Math.Max(1L, _division * 4L);
        var timelineTicks = Math.Max(1L, _timelineEndTick - _timelineStartTick);
        for (var offset = 0L; offset <= timelineTicks; offset += barTicks)
        {
            var x = timeline.Left + (int)(offset / (double)timelineTicks * timeline.Width);
            graphics.DrawLine(offset % (barTicks * 4) == 0 ? barPen : gridPen,
                x, timeline.Top, x, timeline.Bottom);
        }
        for (var row = 1; row < 4; row++)
            graphics.DrawLine(gridPen, timeline.Left, row * bounds.Height / 4,
                timeline.Right, row * bounds.Height / 4);

        if (_notes.Count > 0 && timeline.Width > 0)
        {
            var minPitch = Math.Max(0, _notes.Min(note => note.Pitch) - 2);
            var maxPitch = Math.Min(127, _notes.Max(note => note.Pitch) + 2);
            if (maxPitch - minPitch < 8)
            {
                minPitch = Math.Max(0, minPitch - 4);
                maxPitch = Math.Min(127, maxPitch + 4);
            }
            var pitchRange = Math.Max(1, maxPitch - minPitch + 1);
            foreach (var note in _notes)
            {
                var x = timeline.Left + (int)((note.StartTick - _timelineStartTick) /
                    (double)timelineTicks * timeline.Width);
                var width = Math.Max(2, (int)(note.Duration / (double)timelineTicks * timeline.Width));
                var row = maxPitch - note.Pitch;
                var y = (int)(row / (double)pitchRange * bounds.Height);
                var height = Math.Max(2, (int)Math.Ceiling(bounds.Height / (double)pitchRange));
                if (y < bounds.Height)
                    graphics.FillRectangle(noteBrush, x, y, Math.Max(1, Math.Min(width, timeline.Right - x)),
                        Math.Min(height, bounds.Height - y));
            }
        }
        if (_playheadTick is { } playhead && playhead >= _timelineStartTick &&
            playhead <= _timelineEndTick && timeline.Width > 0)
        {
            var x = timeline.Left + (int)((playhead - _timelineStartTick) /
                (double)timelineTicks * timeline.Width);
            using var playheadPen = new Pen(Color.FromArgb(255, 112, 99), 2f);
            graphics.DrawLine(playheadPen, x, timeline.Top, x, timeline.Bottom);
        }
        graphics.DrawRectangle(borderPen, 0, 0, bounds.Width - 1, bounds.Height - 1);
    }
}

internal sealed class PianoRollControl : UserControl
{
    internal sealed record NoteDragState(NotePair Note, long StartTick, long Duration, int Pitch);

    private sealed class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
    }

    private const int KeyboardWidth = 58;
    private const int RulerHeight = 24;
    private const int BaseNoteRowHeight = 15;
    private const int BasePixelsPerBeat = 48;
    internal const int MinimumZoomPercent = 50;
    internal const int MaximumZoomPercent = 200;
    internal const int ZoomStepPercent = 25;

    private readonly int _division;
    private readonly Color _noteColor;
    private long _timelineStartTick;
    private long? _timelineEndTick;
    private readonly BufferedPanel _canvas = new();
    private readonly VScrollBar _verticalScroll = new();
    private readonly HScrollBar _horizontalScroll = new();
    private List<NotePair> _notes = [];
    private readonly List<NotePair> _selectedNotes = [];
    private readonly HashSet<int> _inputNotes = [];
    private NotePair? _selectedNote;
    private NotePair? _draggingNote;
    private List<NoteDragState> _draggingNotes = [];
    private int? _auditionPitch;
    private bool _keyboardAuditionDrag;
    private bool _resizeNote;
    private bool _resizeFromStart;
    private bool _dragChanged;
    private bool _selectingRange;
    private bool _rangeDragged;
    private bool _pasteMode;
    private Point _dragOrigin;
    private int _rangeStartX;
    private long _rangeStartTick;
    private long _originalStart;
    private long _originalDuration;
    private int _gridSnapTicks;
    private int _zoomPercent = 100;
    private int _originalPitch;
    private long? _playheadTick;
    private (long StartTick, long EndTick)? _selectedRange;
    private List<NotePair> _recordingPreviewNotes = [];

    public event Action<long, int>? NoteCreated;
    public event Action<NotePair>? NoteRemoved;
    public event Action<NotePair>? NoteChanged;
    public event Action<NotePair?>? SelectionChanged;
    public event Action<int, bool>? NoteAudition;
    public event Action<NotePair>? NoteEditStarting;
    public event Action<(long StartTick, long EndTick)?>? RangeSelectionChanged;
    public event Action<long>? PasteRequested;

    internal (long StartTick, long EndTick)? SelectedRange => _selectedRange;
    internal IReadOnlyList<NotePair> SelectedNotes => _selectedNotes;
    internal bool IsPastePending => _pasteMode;

    internal static string[] GridOptions { get; } =
    [
        "1/4", "1/8", "1/16", "1/32", "1/64", "1/128",
        "1/8 tercina", "1/16 tercina", "1/32 tercina", "Livre (1 tick)"
    ];

    internal static int GridSnapTicks(int division, string grid) => grid switch
    {
        "1/4" => Math.Max(1, division),
        "1/8" => Math.Max(1, (int)Math.Round(division / 2d)),
        "1/16" => Math.Max(1, (int)Math.Round(division / 4d)),
        "1/32" => Math.Max(1, (int)Math.Round(division / 8d)),
        "1/64" => Math.Max(1, (int)Math.Round(division / 16d)),
        "1/128" => Math.Max(1, (int)Math.Round(division / 32d)),
        "1/8 tercina" => Math.Max(1, (int)Math.Round(division / 3d)),
        "1/16 tercina" => Math.Max(1, (int)Math.Round(division / 6d)),
        "1/32 tercina" => Math.Max(1, (int)Math.Round(division / 12d)),
        "Livre (1 tick)" => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(grid), grid, "Grade de piano roll desconhecida.")
    };

    internal static int NewNoteDurationTicks(int division, string grid) =>
        Math.Max(GridSnapTicks(division, grid), division / 4);

    internal static long SnapTickToGrid(long tick, long timelineStartTick, int snapTicks)
    {
        if (snapTicks <= 0)
            throw new ArgumentOutOfRangeException(nameof(snapTicks));
        var relativeTick = Math.Max(0, tick - timelineStartTick);
        return timelineStartTick +
            (long)Math.Round(relativeTick / (double)snapTicks) * snapTicks;
    }

    internal static bool ApplySelectedNoteMove(IReadOnlyList<NoteDragState> notes,
        long anchorStartTick, long targetAnchorStartTick, int requestedPitchDelta,
        long timelineStartTick, long? timelineEndTick)
    {
        if (notes.Count == 0)
            return false;

        var minimumDelta = notes.Max(note => timelineStartTick - note.StartTick);
        var maximumTick = Math.Min(0x0fffffffL, timelineEndTick ?? 0x0fffffffL);
        var maximumDelta = notes.Min(note =>
            maximumTick - note.Duration - note.StartTick);
        var tickDelta = Math.Clamp(
            targetAnchorStartTick - anchorStartTick, minimumDelta, maximumDelta);
        var pitchDelta = Math.Clamp(requestedPitchDelta,
            notes.Max(note => -note.Pitch), notes.Min(note => 127 - note.Pitch));

        foreach (var state in notes)
        {
            state.Note.StartTick = state.StartTick + tickDelta;
            state.Note.Pitch = state.Pitch + pitchDelta;
            MidiCodec.ApplyNote(state.Note);
        }

        return notes.Any(state =>
            state.Note.StartTick != state.StartTick || state.Note.Pitch != state.Pitch);
    }

    internal static long? BarNumberAtTick(long tick, long timelineStartTick, int division)
    {
        if (division <= 0)
            throw new ArgumentOutOfRangeException(nameof(division));
        var relativeTick = tick - timelineStartTick;
        var barTicks = (long)division * 4;
        return relativeTick >= 0 && relativeTick % barTicks == 0
            ? relativeTick / barTicks + 1
            : null;
    }

    internal int HorizontalScrollMinimum => _horizontalScroll.Minimum;
    internal int ZoomPercent => _zoomPercent;
    internal int PixelsPerBeat => Math.Max(24,
        (int)Math.Round(BasePixelsPerBeat * _zoomPercent / 100d));
    internal int NoteRowHeight => Math.Max(8,
        (int)Math.Round(BaseNoteRowHeight * _zoomPercent / 100d));
    internal NotePair? SelectedNote => _selectedNote;

    public PianoRollControl(int division, IEnumerable<NotePair> notes, Color noteColor,
        long timelineStartTick = 0, long? timelineEndTick = null)
    {
        _division = division;
        _gridSnapTicks = GridSnapTicks(division, "1/16");
        _noteColor = noteColor;
        _timelineStartTick = Math.Max(0, timelineStartTick);
        _timelineEndTick = timelineEndTick;
        _notes = notes.ToList();
        DoubleBuffered = true;
        BackColor = Color.FromArgb(22, 27, 23);
        MinimumSize = new Size(280, 180);

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = BackColor
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 18));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));

        _canvas.Dock = DockStyle.Fill;
        _canvas.BackColor = Color.FromArgb(19, 24, 20);
        _canvas.TabStop = true;
        _canvas.Paint += DrawCanvas;
        _canvas.MouseDown += CanvasMouseDown;
        _canvas.MouseMove += CanvasMouseMove;
        _canvas.MouseUp += CanvasMouseUp;
        _canvas.MouseWheel += CanvasMouseWheel;
        _canvas.MouseEnter += (_, _) => _canvas.Focus();

        _verticalScroll.Dock = DockStyle.Fill;
        _verticalScroll.Minimum = 0;
        _verticalScroll.Maximum = 127;
        _verticalScroll.LargeChange = 1;
        _verticalScroll.SmallChange = 2;
        _verticalScroll.Value = 48;
        _verticalScroll.ValueChanged += (_, _) => _canvas.Invalidate();

        _horizontalScroll.Dock = DockStyle.Fill;
        _horizontalScroll.Minimum = 0;
        _horizontalScroll.SmallChange = 4;
        _horizontalScroll.ValueChanged += (_, _) => _canvas.Invalidate();
        _canvas.Resize += (_, _) => UpdateHorizontalRange();

        grid.Controls.Add(_canvas, 0, 0);
        grid.Controls.Add(_verticalScroll, 1, 0);
        grid.Controls.Add(_horizontalScroll, 0, 1);
        grid.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = BackColor }, 1, 1);
        Controls.Add(grid);
        UpdateHorizontalRange();
    }

    public void SetNotes(IEnumerable<NotePair> notes)
    {
        _notes = notes.ToList();
        _recordingPreviewNotes.Clear();
        PruneSelectedNotes();
        UpdateHorizontalRange();
        _canvas.Invalidate();
    }

    public void SetNotes(IEnumerable<NotePair> notes, long timelineStartTick, long? timelineEndTick)
    {
        var timelineChanged = _timelineStartTick != Math.Max(0, timelineStartTick) ||
            _timelineEndTick != timelineEndTick;
        _notes = notes.ToList();
        _recordingPreviewNotes.Clear();
        _timelineStartTick = Math.Max(0, timelineStartTick);
        _timelineEndTick = timelineEndTick;
        if (timelineChanged)
        {
            SetSelectedRange(null);
            SetSelectedNotes([], null);
        }
        else
            PruneSelectedNotes();
        UpdateHorizontalRange();
        _canvas.Invalidate();
    }

    public void SetRecordingPreviewNotes(IEnumerable<NotePair> notes)
    {
        _recordingPreviewNotes = notes.ToList();
        _canvas.Invalidate();
    }

    public void SetGridResolution(string grid)
    {
        _gridSnapTicks = GridSnapTicks(_division, grid);
        _canvas.Invalidate();
    }

    public void SetZoomPercent(int zoomPercent)
    {
        var nextZoom = Math.Clamp(zoomPercent, MinimumZoomPercent, MaximumZoomPercent);
        if (_zoomPercent == nextZoom)
            return;

        var previousVisibleBeats = Math.Max(1,
            (_canvas.ClientSize.Width - KeyboardWidth) / PixelsPerBeat);
        var centerBeat = _horizontalScroll.Value + previousVisibleBeats / 2d;
        var previousVisibleRows = Math.Max(1,
            (_canvas.ClientSize.Height - RulerHeight) / NoteRowHeight + 1);
        var centerPitch = 127 - _verticalScroll.Value - (previousVisibleRows - 1) / 2d;

        _zoomPercent = nextZoom;
        UpdateHorizontalRange();

        var visibleBeats = Math.Max(1,
            (_canvas.ClientSize.Width - KeyboardWidth) / PixelsPerBeat);
        var maximumScroll = Math.Max(_horizontalScroll.Minimum,
            _horizontalScroll.Maximum - _horizontalScroll.LargeChange + 1);
        _horizontalScroll.Value = Math.Clamp(
            (int)Math.Round(centerBeat - visibleBeats / 2d),
            _horizontalScroll.Minimum, maximumScroll);

        var visibleRows = Math.Max(1,
            (_canvas.ClientSize.Height - RulerHeight) / NoteRowHeight + 1);
        var topPitch = (int)Math.Round(centerPitch + (visibleRows - 1) / 2d);
        _verticalScroll.Value = Math.Clamp(127 - topPitch, 0, 127);
        _canvas.Invalidate();
    }

    public void SetPlayhead(long? tick)
    {
        if (_playheadTick == tick)
            return;
        _playheadTick = tick;
        _canvas.Invalidate();
    }

    public void SetInputNote(int pitch, bool pressed)
    {
        if (pitch is < 0 or > 127)
            return;
        var changed = pressed ? _inputNotes.Add(pitch) : _inputNotes.Remove(pitch);
        if (changed)
            _canvas.Invalidate();
    }

    public void SetSelectedNote(NotePair? note, bool notify = true)
    {
        SetSelectedNotes(note is null ? [] : [note], note, notify);
    }

    public void SetSelectedNotes(IEnumerable<NotePair> notes, NotePair? primary,
        bool notify = true)
    {
        var selection = notes.Where(_notes.Contains).Distinct().ToList();
        _selectedNotes.Clear();
        _selectedNotes.AddRange(selection);
        _selectedNote = primary is not null && _selectedNotes.Contains(primary)
            ? primary
            : _selectedNotes.LastOrDefault();
        _canvas.Invalidate();
        if (notify)
            SelectionChanged?.Invoke(_selectedNote);
    }

    private void PruneSelectedNotes()
    {
        var oldCount = _selectedNotes.Count;
        var oldPrimary = _selectedNote;
        _selectedNotes.RemoveAll(note => !_notes.Contains(note));
        if (_selectedNote is not null && !_selectedNotes.Contains(_selectedNote))
            _selectedNote = _selectedNotes.LastOrDefault();
        if (oldCount != _selectedNotes.Count || !ReferenceEquals(oldPrimary, _selectedNote))
            SelectionChanged?.Invoke(_selectedNote);
    }

    public void BeginPaste()
    {
        _pasteMode = true;
        _canvas.Cursor = Cursors.Cross;
        _canvas.Focus();
    }

    public void CancelPaste()
    {
        if (!_pasteMode)
            return;
        _pasteMode = false;
        _canvas.Cursor = Cursors.Default;
        _canvas.Invalidate();
    }

    private void SetSelectedRange((long StartTick, long EndTick)? range)
    {
        if (range is { } selected)
        {
            var start = Math.Max(_timelineStartTick, selected.StartTick);
            var end = _timelineEndTick is { } timelineEnd
                ? Math.Min(timelineEnd, selected.EndTick)
                : selected.EndTick;
            range = end > start ? (start, end) : null;
        }
        if (_selectedRange == range)
            return;
        _selectedRange = range;
        _canvas.Invalidate();
        RangeSelectionChanged?.Invoke(range);
    }

    public void InvalidateRoll() => _canvas.Invalidate();

    private void UpdateHorizontalRange()
    {
        var visibleBeats = Math.Max(1, (_canvas.ClientSize.Width - KeyboardWidth) / PixelsPerBeat);
        var lastTick = _notes.Count == 0 ? 0 : _notes.Max(note => note.StartTick + note.Duration);
        var timelineEnd = Math.Max(lastTick, _timelineEndTick ?? lastTick);
        var extraBeats = _timelineEndTick is null ? 4 : visibleBeats;
        var totalBeats = (int)Math.Min(int.MaxValue - 1L,
            Math.Ceiling(timelineEnd / (double)_division) + extraBeats);
        _horizontalScroll.LargeChange = visibleBeats;
        var minimumValue = (int)Math.Min(int.MaxValue - visibleBeats,
            Math.Max(0, _timelineStartTick / _division));
        var maximumValue = (int)Math.Min(int.MaxValue,
            Math.Max((long)minimumValue + visibleBeats - 1, totalBeats));
        _horizontalScroll.Maximum = maximumValue;
        _horizontalScroll.Minimum = minimumValue;
        var maxValue = Math.Max(minimumValue,
            _horizontalScroll.Maximum - _horizontalScroll.LargeChange + 1);
        if (_horizontalScroll.Value < minimumValue)
            _horizontalScroll.Value = minimumValue;
        if (_horizontalScroll.Value > maxValue)
            _horizontalScroll.Value = maxValue;
        _horizontalScroll.Enabled = maximumValue > minimumValue + visibleBeats - 1;
    }

    private void DrawCanvas(object? sender, PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Color.FromArgb(19, 24, 20));
        var width = _canvas.ClientSize.Width;
        var height = _canvas.ClientSize.Height;
        var contentHeight = Math.Max(0, height - RulerHeight);
        var visibleRows = Math.Max(1, contentHeight / NoteRowHeight + 1);
        var topPitch = 127 - _verticalScroll.Value;
        var firstBeat = _horizontalScroll.Value;
        var visibleBeats = Math.Max(1, (width - KeyboardWidth) / PixelsPerBeat + 1);
        var sectionEndX = _timelineEndTick is { } endTick
            ? KeyboardWidth + (endTick / (double)_division - firstBeat) * PixelsPerBeat
            : (double?)null;

        using var whiteKey = new SolidBrush(Color.FromArgb(219, 224, 214));
        using var blackKey = new SolidBrush(Color.FromArgb(57, 64, 57));
        using var whiteKeyText = new SolidBrush(Color.FromArgb(42, 48, 42));
        using var blackKeyText = new SolidBrush(Color.FromArgb(226, 232, 224));
        using var inputKey = new SolidBrush(Color.FromArgb(185, 157, 213, 94));
        using var gridLine = new Pen(Color.FromArgb(43, 52, 44));
        using var subdivisionLine = new Pen(Color.FromArgb(32, 40, 33));
        using var barLine = new Pen(Color.FromArgb(65, 77, 65), 1.4f);
        using var rulerBrush = new SolidBrush(Color.FromArgb(31, 39, 32));
        using var axisLine = new Pen(Color.FromArgb(72, 83, 72));
        using var font = new Font("Consolas", 7.5f);

        graphics.FillRectangle(rulerBrush, KeyboardWidth, 0, Math.Max(0, width - KeyboardWidth), RulerHeight);
        if (sectionEndX is { } rulerEndX && rulerEndX <= width)
        {
            var boundaryX = Math.Clamp((int)Math.Floor(rulerEndX), KeyboardWidth, width);
            using var beyondSectionBrush = new SolidBrush(Color.FromArgb(110, 8, 11, 9));
            graphics.FillRectangle(beyondSectionBrush, boundaryX, 0,
                Math.Max(0, width - boundaryX), RulerHeight);
        }
        graphics.DrawLine(axisLine, KeyboardWidth, 0, KeyboardWidth, height);
        graphics.DrawLine(axisLine, 0, RulerHeight, width, RulerHeight);

        for (var row = 0; row < visibleRows; row++)
        {
            var pitch = topPitch - row;
            if (pitch < 0)
                break;
            var y = RulerHeight + row * NoteRowHeight;
            var isBlack = IsBlackKey(pitch);
            graphics.FillRectangle(isBlack ? blackKey : whiteKey, 0, y, KeyboardWidth - 1, NoteRowHeight);
            if (_inputNotes.Contains(pitch))
                graphics.FillRectangle(inputKey, 0, y, KeyboardWidth - 1, NoteRowHeight);
            graphics.DrawLine(gridLine, KeyboardWidth, y + NoteRowHeight, width, y + NoteRowHeight);
            if (pitch % 12 == 0)
            {
                var name = $"C{pitch / 12 - 1}";
                TextRenderer.DrawText(graphics, name, font, new Point(5, y + 1),
                    isBlack ? blackKeyText.Color : whiteKeyText.Color);
            }
        }

        var firstVisibleTick = (long)firstBeat * _division;
        var lastVisibleTick = (long)(firstBeat + visibleBeats) * _division;
        var firstGridIndex = (long)Math.Ceiling(
            (firstVisibleTick - _timelineStartTick) / (double)_gridSnapTicks);
        var firstGridTick = _timelineStartTick + firstGridIndex * _gridSnapTicks;
        for (var tick = firstGridTick; tick < lastVisibleTick; tick += _gridSnapTicks)
        {
            if (tick % _division == 0)
                continue;
            var x = KeyboardWidth + (tick / (double)_division - firstBeat) * PixelsPerBeat;
            graphics.DrawLine(subdivisionLine, (float)x, RulerHeight, (float)x, height);
        }

        for (var beat = 0; beat <= visibleBeats; beat++)
        {
            var x = KeyboardWidth + beat * PixelsPerBeat;
            var absoluteBeat = (long)firstBeat + beat;
            var barNumber = BarNumberAtTick(absoluteBeat * _division, _timelineStartTick, _division);
            var isBar = barNumber is not null;
            graphics.DrawLine(isBar ? barLine : gridLine, x, RulerHeight, x, height);
            if (barNumber is { } number)
            {
                TextRenderer.DrawText(graphics, number.ToString(CultureInfo.InvariantCulture), font,
                    new Point(x + 4, 5), MutedColor);
            }
        }

        if (_selectedRange is { } selectedRange)
        {
            var startX = KeyboardWidth +
                (selectedRange.StartTick / (double)_division - firstBeat) * PixelsPerBeat;
            var rangeEndX = KeyboardWidth +
                (selectedRange.EndTick / (double)_division - firstBeat) * PixelsPerBeat;
            var left = Math.Clamp((int)Math.Floor(startX), KeyboardWidth, width);
            var right = Math.Clamp((int)Math.Ceiling(rangeEndX), KeyboardWidth, width);
            if (right > left)
            {
                using var rangeBrush = new SolidBrush(Color.FromArgb(38, _noteColor));
                using var rangePen = new Pen(Color.FromArgb(150, _noteColor), 1.5f);
                graphics.FillRectangle(rangeBrush, left, 0, right - left, height);
                graphics.DrawLine(rangePen, left, 0, left, height);
                graphics.DrawLine(rangePen, right, 0, right, height);
            }
        }

        var clip = new Rectangle(KeyboardWidth + 1, RulerHeight + 1,
            Math.Max(0, width - KeyboardWidth - 2), Math.Max(0, height - RulerHeight - 2));
        var oldClip = graphics.Clip;
        graphics.SetClip(clip);
        foreach (var note in _notes.Concat(_recordingPreviewNotes))
        {
            var x = KeyboardWidth + (note.StartTick / (double)_division - firstBeat) * PixelsPerBeat;
            var y = RulerHeight + (topPitch - note.Pitch) * NoteRowHeight + 2;
            var noteWidth = Math.Max(4, note.Duration / (double)_division * PixelsPerBeat);
            var noteRect = new RectangleF((float)x, y, (float)noteWidth, NoteRowHeight - 4);
            if (noteRect.Right < KeyboardWidth || noteRect.Left > width)
                continue;

            var selected = _selectedNotes.Contains(note);
            var fill = Color.FromArgb(
                ReferenceEquals(note, _selectedNote) ? 255 : selected ? 235 : 208,
                _noteColor);
            using var noteBrush = new SolidBrush(fill);
            using var noteBorder = new Pen(selected ? Color.White : Darken(_noteColor), 1f);
            graphics.FillRectangle(noteBrush, noteRect);
            graphics.DrawRectangle(noteBorder, noteRect.X, noteRect.Y, noteRect.Width, noteRect.Height);
        }
        if (_playheadTick is { } playhead)
        {
            var x = KeyboardWidth + (playhead / (double)_division - firstBeat) * PixelsPerBeat;
            if (x >= KeyboardWidth && x <= width)
            {
                using var playheadPen = new Pen(Color.FromArgb(255, 112, 99), 2f);
                using var playheadBrush = new SolidBrush(Color.FromArgb(255, 112, 99));
                graphics.DrawLine(playheadPen, (float)x, RulerHeight, (float)x, height);
                graphics.FillPolygon(playheadBrush, new[]
                {
                    new Point((int)x - 5, RulerHeight),
                    new Point((int)x + 5, RulerHeight),
                    new Point((int)x, RulerHeight + 7)
                });
            }
        }
        if (sectionEndX is { } endX && endX <= width)
        {
            var boundaryX = Math.Clamp((int)Math.Round(endX), KeyboardWidth, width);
            using var beyondSectionBrush = new SolidBrush(Color.FromArgb(110, 8, 11, 9));
            graphics.FillRectangle(beyondSectionBrush, boundaryX, RulerHeight,
                Math.Max(0, width - boundaryX), Math.Max(0, height - RulerHeight));
            using var sectionEndPen = new Pen(Color.FromArgb(235, 70, 70), 2f);
            graphics.DrawLine(sectionEndPen, boundaryX, 0, boundaryX, height);
        }
        graphics.Clip = oldClip;
        oldClip.Dispose();

    }

    private static Color MutedColor => Color.FromArgb(151, 164, 151);

    private static bool IsBlackKey(int pitch) => pitch % 12 is 1 or 3 or 6 or 8 or 10;

    private static Color Darken(Color color) => Color.FromArgb(
        Math.Max(0, color.R - 45), Math.Max(0, color.G - 45), Math.Max(0, color.B - 45));

    private void CanvasMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right)
        {
            if (_pasteMode)
                return;
            if (e.Y < RulerHeight)
            {
                SetSelectedRange(null);
                return;
            }
            if (e.X >= KeyboardWidth && e.Y >= RulerHeight &&
                HitTest(e.Location) is { } note)
                NoteRemoved?.Invoke(note);
            return;
        }
        if (e.Button != MouseButtons.Left)
            return;

        if (_pasteMode)
        {
            if (e.Y >= RulerHeight && e.X >= KeyboardWidth)
            {
                var tick = TickAtX(e.X);
                CancelPaste();
                PasteRequested?.Invoke(tick);
            }
            return;
        }

        if (e.Y < RulerHeight)
        {
            if (e.X >= KeyboardWidth)
            {
                _selectingRange = true;
                _rangeDragged = false;
                _rangeStartX = e.X;
                _rangeStartTick = TickAtX(e.X);
                _canvas.Capture = true;
            }
            return;
        }

        var keyboardKey = e.X < KeyboardWidth;
        var topPitch = 127 - _verticalScroll.Value;
        int? pitch = keyboardKey
            ? PitchAtY(e.Y)
            : Math.Clamp(topPitch - (e.Y - RulerHeight) / NoteRowHeight, 0, 127);
        _keyboardAuditionDrag = keyboardKey;
        SetAuditionPitch(pitch);
        _canvas.Capture = true;
        _canvas.Invalidate();
        if (keyboardKey)
            return;

        var hit = HitTest(e.Location);
        var additiveSelection = (Control.ModifierKeys & (Keys.Control | Keys.Shift)) != 0;
        if (hit is not null && additiveSelection)
        {
            var selection = _selectedNotes.ToList();
            if (selection.Remove(hit))
                SetSelectedNotes(selection, selection.LastOrDefault());
            else
            {
                selection.Add(hit);
                SetSelectedNotes(selection, hit);
            }
            _canvas.Capture = false;
            return;
        }

        if (hit is null)
            SetSelectedNotes([], null);
        else if (_selectedNotes.Count > 1 && _selectedNotes.Contains(hit))
            SetSelectedNotes(_selectedNotes, hit);
        else
            SetSelectedNotes([hit], hit);
        _draggingNote = hit;
        _dragChanged = false;
        if (_draggingNote is null)
        {
            _draggingNotes = [];
            if (e.Clicks == 1)
                CreateNoteAt(e.Location);
            return;
        }

        NoteEditStarting?.Invoke(_draggingNote);

        _dragOrigin = e.Location;
        _originalStart = _draggingNote.StartTick;
        _originalDuration = _draggingNote.Duration;
        _originalPitch = _draggingNote.Pitch;
        var noteBounds = NoteBounds(_draggingNote);
        var nearLeftEdge = e.X <= noteBounds.Left + 8;
        var nearRightEdge = e.X >= noteBounds.Right - 8;
        _resizeNote = nearLeftEdge || nearRightEdge;
        _resizeFromStart = _resizeNote &&
            (!nearRightEdge || e.X - noteBounds.Left < noteBounds.Right - e.X);
        IEnumerable<NotePair> notesToDrag = _resizeNote ? [hit] : _selectedNotes;
        _draggingNotes = notesToDrag
            .Select(note => new NoteDragState(note, note.StartTick, note.Duration, note.Pitch))
            .ToList();
        _canvas.Cursor = _resizeNote ? Cursors.SizeWE : Cursors.SizeAll;
        _canvas.Capture = true;
        _canvas.Invalidate();
    }

    private void CanvasMouseMove(object? sender, MouseEventArgs e)
    {
        if (_keyboardAuditionDrag && _canvas.Capture)
        {
            SetAuditionPitch(e.X < KeyboardWidth ? PitchAtY(e.Y) : null);
            return;
        }

        if (_selectingRange && _canvas.Capture)
        {
            if (Math.Abs(e.X - _rangeStartX) > 4)
                _rangeDragged = true;
            if (_rangeDragged)
            {
                var endTick = TickAtX(e.X);
                SetSelectedRange((Math.Min(_rangeStartTick, endTick),
                    Math.Max(_rangeStartTick, endTick)));
            }
            return;
        }

        if (_pasteMode)
        {
            _canvas.Cursor = Cursors.Cross;
            return;
        }

        if (_draggingNote is null || !_canvas.Capture)
        {
            if (e.X < KeyboardWidth || e.Y < RulerHeight)
                _canvas.Cursor = Cursors.Default;
            else if (HitTest(e.Location) is { } hovered)
            {
                var bounds = NoteBounds(hovered);
                _canvas.Cursor = e.X <= bounds.Left + 8 || e.X >= bounds.Right - 8
                    ? Cursors.SizeWE
                    : Cursors.SizeAll;
            }
            else
                _canvas.Cursor = Cursors.Cross;
            return;
        }

        var deltaTicks = (long)Math.Round((e.X - _dragOrigin.X) / (double)PixelsPerBeat * _division);
        if (!_resizeNote && _draggingNotes.Count > 1)
        {
            MoveSelectedNotes(deltaTicks, e.Y);
            return;
        }

        if (_resizeNote)
        {
            var minimumDuration = Math.Min(_gridSnapTicks, _originalDuration);
            if (_resizeFromStart)
            {
                var endTick = _originalStart + _originalDuration;
                var maxStart = endTick - minimumDuration;
                _draggingNote.StartTick = Math.Clamp(SnapTickToGrid(
                    _originalStart + deltaTicks, _timelineStartTick, _gridSnapTicks),
                    _timelineStartTick, maxStart);
                _draggingNote.Duration = endTick - _draggingNote.StartTick;
            }
            else
            {
                var maxDuration = Math.Min(0x0fffffffL - _originalStart,
                    (_timelineEndTick ?? 0x0fffffffL) - _originalStart);
                var snappedEnd = SnapTickToGrid(
                    _originalStart + _originalDuration + deltaTicks,
                    _timelineStartTick, _gridSnapTicks);
                _draggingNote.Duration = Math.Clamp(snappedEnd - _originalStart,
                    minimumDuration, Math.Max(minimumDuration, maxDuration));
            }
        }
        else
        {
            var maxStart = Math.Min(0x0fffffffL - _originalDuration,
                (_timelineEndTick ?? 0x0fffffffL) - _originalDuration);
            _draggingNote.StartTick = Math.Clamp(SnapTickToGrid(
                _originalStart + deltaTicks, _timelineStartTick, _gridSnapTicks),
                _timelineStartTick, Math.Max(_timelineStartTick, maxStart));
            var pitchDelta = (int)Math.Round((_dragOrigin.Y - e.Y) / (double)NoteRowHeight);
            _draggingNote.Pitch = Math.Clamp(_originalPitch + pitchDelta, 0, 127);
        }
        MidiCodec.ApplyNote(_draggingNote);
        if (!_resizeNote)
            SetAuditionPitch(_draggingNote.Pitch);
        _dragChanged = _draggingNote.StartTick != _originalStart ||
            _draggingNote.Duration != _originalDuration || _draggingNote.Pitch != _originalPitch;
        _canvas.Invalidate();
    }

    private void MoveSelectedNotes(long deltaTicks, int pointerY)
    {
        var targetStart = SnapTickToGrid(
            _originalStart + deltaTicks, _timelineStartTick, _gridSnapTicks);
        var pitchDelta = (int)Math.Round((_dragOrigin.Y - pointerY) / (double)NoteRowHeight);
        _dragChanged = ApplySelectedNoteMove(_draggingNotes, _originalStart,
            targetStart, pitchDelta, _timelineStartTick, _timelineEndTick);
        if (_draggingNote is not null)
            SetAuditionPitch(_draggingNote.Pitch);
        _canvas.Invalidate();
    }

    private void CanvasMouseUp(object? sender, MouseEventArgs e)
    {
        if (_selectingRange)
        {
            _selectingRange = false;
            _canvas.Capture = false;
            _canvas.Cursor = Cursors.Default;
            if (_rangeDragged)
            {
                var endTick = TickAtX(e.X);
                SetSelectedRange((Math.Min(_rangeStartTick, endTick),
                    Math.Max(_rangeStartTick, endTick)));
            }
            else
                SetSelectedRange(null);
            _rangeDragged = false;
            _canvas.Invalidate();
            return;
        }

        _keyboardAuditionDrag = false;
        SetAuditionPitch(null);
        if (_draggingNote is null)
        {
            _canvas.Capture = false;
            _resizeNote = false;
            _draggingNotes = [];
            _canvas.Invalidate();
            return;
        }
        _canvas.Capture = false;
        if (_dragChanged)
        {
            foreach (var state in _draggingNotes)
                NoteChanged?.Invoke(state.Note);
        }
        _draggingNote = null;
        _draggingNotes = [];
        _resizeNote = false;
        _canvas.Invalidate();
    }

    private void SetAuditionPitch(int? pitch)
    {
        if (_auditionPitch == pitch)
            return;
        if (_auditionPitch is { } previousPitch)
        {
            _inputNotes.Remove(previousPitch);
            NoteAudition?.Invoke(previousPitch, false);
        }
        _auditionPitch = pitch;
        if (pitch is { } currentPitch)
        {
            _inputNotes.Add(currentPitch);
            NoteAudition?.Invoke(currentPitch, true);
        }
        _canvas.Invalidate();
    }

    private int? PitchAtY(int y)
    {
        var row = (y - RulerHeight) / NoteRowHeight;
        var pitch = 127 - _verticalScroll.Value - row;
        return y >= RulerHeight && y < _canvas.ClientSize.Height && pitch is >= 0 and <= 127
            ? pitch
            : null;
    }

    private long TickAtX(int x)
    {
        var beat = _horizontalScroll.Value + (x - KeyboardWidth) / (double)PixelsPerBeat;
        var tick = Math.Max(0, (long)Math.Round(beat * _division));
        tick = Math.Max(tick, _timelineStartTick);
        return _timelineEndTick is { } endTick ? Math.Min(tick, endTick) : tick;
    }

    private void CreateNoteAt(Point point)
    {
        var beat = _horizontalScroll.Value + (point.X - KeyboardWidth) / (double)PixelsPerBeat;
        var tick = SnapTickToGrid(Math.Max(0, (long)Math.Round(beat * _division)),
            _timelineStartTick, _gridSnapTicks);
        if (_timelineEndTick is { } endTick)
        {
            if (tick >= endTick)
                return;
        }
        tick = Math.Max(tick, _timelineStartTick);
        var topPitch = 127 - _verticalScroll.Value;
        var row = (point.Y - RulerHeight) / NoteRowHeight;
        var pitch = Math.Clamp(topPitch - row, 0, 127);
        NoteCreated?.Invoke(tick, pitch);
    }

    private void CanvasMouseWheel(object? sender, MouseEventArgs e)
    {
        var next = Math.Clamp(_verticalScroll.Value - Math.Sign(e.Delta) * 3, 0, 127);
        _verticalScroll.Value = next;
    }

    private NotePair? HitTest(Point point)
    {
        var firstBeat = _horizontalScroll.Value;
        var topPitch = 127 - _verticalScroll.Value;
        foreach (var note in _notes.OrderByDescending(item => item.StartTick))
        {
            var bounds = NoteBounds(note, firstBeat, topPitch);
            if (bounds.Contains(point))
                return note;
        }
        return null;
    }

    private Rectangle NoteBounds(NotePair note) =>
        NoteBounds(note, _horizontalScroll.Value, 127 - _verticalScroll.Value);

    private Rectangle NoteBounds(NotePair note, int firstBeat, int topPitch)
    {
        var x = KeyboardWidth + (int)Math.Round((note.StartTick / (double)_division - firstBeat) * PixelsPerBeat);
        var y = RulerHeight + (topPitch - note.Pitch) * NoteRowHeight + 2;
        var width = Math.Max(4, (int)Math.Round(note.Duration / (double)_division * PixelsPerBeat));
        return new Rectangle(x, y, width, NoteRowHeight - 4);
    }
}

using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RithmLab;

internal sealed class MidiPlayerForm : Form
{
    private sealed record TrackItem(int Index, string Name)
    {
        public override string ToString() => $"{Index + 1:00}  {Name}";
    }
    private sealed record TimbreChoice(int? Program, string Name)
    {
        public override string ToString() => Name;
    }
    private sealed record AuditionNote(
        MidiOutputDevice Device, int Channel, int Pitch, bool IsolatedChannel,
        bool CutReleaseTail);

    private static readonly Color[] TrackColors =
    [
        Color.FromArgb(201, 243, 107), Color.FromArgb(93, 197, 230), Color.FromArgb(242, 165, 104),
        Color.FromArgb(200, 140, 235), Color.FromArgb(240, 126, 151), Color.FromArgb(111, 212, 169),
        Color.FromArgb(234, 213, 106), Color.FromArgb(120, 162, 245), Color.FromArgb(222, 154, 222),
        Color.FromArgb(160, 205, 112), Color.FromArgb(236, 177, 115), Color.FromArgb(118, 209, 211),
        Color.FromArgb(230, 131, 109), Color.FromArgb(165, 164, 238), Color.FromArgb(207, 220, 125),
        Color.FromArgb(132, 186, 233)
    ];

    private MidiDocument _document;
    private readonly MidiOutputService _output;
    private readonly MidiInputService? _input;
    private readonly CheckedListBox _tracks = new();
    private readonly ComboBox _timbreTrackPicker = new();
    private readonly ComboBox _timbrePicker = new();
    private readonly ComboBox _outputPicker = new();
    private readonly NumericUpDown _bpm = new();
    private readonly NumericUpDown _speed = new();
    private readonly TrackBar _seekBar = new();
    private readonly Button _playButton = new();
    private readonly Button _pauseButton = new();
    private readonly Button _stopButton = new();
    private readonly Label _position = new();
    private readonly Label _formatInfo = new();
    private readonly Label _zoomLabel = new();
    private readonly Button _zoomOutButton = new();
    private readonly Button _zoomInButton = new();
    private MidiPlayerTimeline _timeline;
    private readonly TableLayoutPanel _content;
    private readonly ToolStripMenuItem _recentMenu = new("Recentes");
    private readonly List<string> _recentFiles;
    private readonly Action<string>? _recentFileCallback;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private bool _startedPlayback;
    private bool _resumePlaybackOnTrackChange;
    private bool _updatingSeekBar;
    private bool _seeking;
    private bool _wasPlayingWhenSeeking;
    private bool _wasPausedWhenSeeking;
    private bool _wasPausedWhileNoTracks;
    private long _seekTick;
    private long _endTick;
    private readonly double _originalOutputBpm;
    private readonly Dictionary<int, int> _trackProgramOverrides = [];
    private AuditionNote? _auditionNote;
    private bool _loadingDocument;

    public MidiPlayerForm(string filePath, MidiDocument document,
        IReadOnlyList<MidiOutputDevice> devices, MidiOutputDevice? selectedDevice,
        MidiOutputService output, MidiInputService? input = null,
        IReadOnlyList<string>? recentFiles = null, Action<string>? recentFileCallback = null)
    {
        _document = document;
        _output = output;
        _input = input;
        _recentFiles = recentFiles?.ToList() ?? [];
        _recentFileCallback = recentFileCallback;
        if (_input is not null)
            _input.NoteReceived += HandlePhysicalInputNote;
        _originalOutputBpm = output.PlaybackBpm;
        _endTick = Math.Max(1L, document.Tracks.SelectMany(track => track.Events)
            .Select(item => item.Tick).DefaultIfEmpty(1).Max());
        Text = $"Reprodutor MIDI — {Path.GetFileName(filePath)}";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(850, 560);
        Size = new Size(1100, 760);
        BackColor = Color.FromArgb(17, 21, 18);
        ForeColor = Color.FromArgb(235, 241, 234);
        Font = new Font("Segoe UI", 9F);
        _timeline = new MidiPlayerTimeline(document);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = BackColor,
            Padding = new Padding(12)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        Controls.Add(root);
        Resize += (_, _) =>
        {
            if (IsDisposed)
                return;
            root.PerformLayout();
            root.Invalidate(true);
            _timeline.Invalidate();
        };

        var menu = new MenuStrip
        {
            Dock = DockStyle.Fill,
            BackColor = BackColor,
            ForeColor = ForeColor,
            Padding = new Padding(4, 2, 0, 2)
        };
        var fileMenu = new ToolStripMenuItem("&Arquivo");
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("Abrir MIDI...", null,
            (_, _) => OpenMidiFileDialog()));
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(_recentMenu);
        menu.Items.Add(fileMenu);
        root.Controls.Add(menu, 0, 0);
        RefreshRecentMenu();

        var transport = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = BackColor
        };
        _playButton.Text = "▶ Reproduzir";
        _playButton.Width = 112;
        _playButton.Height = 30;
        _playButton.Click += (_, _) => StartPlayback();
        transport.Controls.Add(_playButton);
        _pauseButton.Text = "⏸ Pausar";
        _pauseButton.Width = 88;
        _pauseButton.Height = 30;
        _pauseButton.Enabled = false;
        _pauseButton.Click += (_, _) => TogglePause();
        transport.Controls.Add(_pauseButton);
        _stopButton.Text = "■ Parar";
        _stopButton.Width = 82;
        _stopButton.Height = 30;
        _stopButton.Enabled = false;
        _pauseButton.Enabled = false;
        _pauseButton.Text = "⏸ Pausar";
        _stopButton.Click += (_, _) => StopPlayback();
        transport.Controls.Add(_stopButton);
        transport.Controls.Add(new Label
        {
            Text = "BPM",
            AutoSize = true,
            ForeColor = Color.FromArgb(201, 243, 107),
            Margin = new Padding(14, 8, 5, 0)
        });
        _bpm.Minimum = 30;
        _bpm.Maximum = 300;
        _bpm.Value = (decimal)Math.Clamp(Math.Round(MidiCodec.TempoBpm(document) ?? 120),
            30, 300);
        _bpm.Width = 68;
        _bpm.Height = 29;
        transport.Controls.Add(_bpm);
        _bpm.ValueChanged += (_, _) => UpdatePlaybackSpeed();
        transport.Controls.Add(new Label
        {
            Text = "Velocidade %",
            AutoSize = true,
            ForeColor = Color.FromArgb(201, 243, 107),
            Margin = new Padding(10, 8, 4, 0)
        });
        _speed.Minimum = 25;
        _speed.Maximum = 200;
        _speed.Increment = 5;
        _speed.Value = 100;
        _speed.Width = 60;
        _speed.Height = 29;
        _speed.ValueChanged += (_, _) => UpdatePlaybackSpeed();
        transport.Controls.Add(_speed);
        transport.Controls.Add(new Label
        {
            Text = "Zoom",
            AutoSize = true,
            ForeColor = Color.FromArgb(201, 243, 107),
            Margin = new Padding(12, 8, 4, 0)
        });
        _zoomOutButton.Text = "−";
        _zoomOutButton.Width = 28;
        _zoomOutButton.Height = 29;
        _zoomOutButton.Click += (_, _) =>
        {
            _timeline.AdjustZoom(-0.25);
            _zoomLabel.Text = $"{_timeline.ZoomPercent}%";
        };
        transport.Controls.Add(_zoomOutButton);
        _zoomLabel.Text = "100%";
        _zoomLabel.AutoSize = true;
        _zoomLabel.TextAlign = ContentAlignment.MiddleCenter;
        _zoomLabel.Width = 46;
        _zoomLabel.Margin = new Padding(4, 8, 4, 0);
        transport.Controls.Add(_zoomLabel);
        _zoomInButton.Text = "+";
        _zoomInButton.Width = 28;
        _zoomInButton.Height = 29;
        _zoomInButton.Click += (_, _) =>
        {
            _timeline.AdjustZoom(0.25);
            _zoomLabel.Text = $"{_timeline.ZoomPercent}%";
        };
        transport.Controls.Add(_zoomInButton);
        transport.Controls.Add(new Label
        {
            Text = "Saída",
            AutoSize = true,
            ForeColor = Color.FromArgb(201, 243, 107),
            Margin = new Padding(12, 8, 4, 0)
        });
        _outputPicker.DropDownStyle = ComboBoxStyle.DropDownList;
        _outputPicker.Width = 210;
        _outputPicker.Height = 29;
        _outputPicker.BackColor = Color.FromArgb(34, 41, 35);
        _outputPicker.ForeColor = Color.FromArgb(235, 241, 234);
        foreach (var midiDevice in devices)
            _outputPicker.Items.Add(midiDevice);
        var selectedIndex = selectedDevice is null
            ? -1
            : devices.ToList().FindIndex(device => device.Id == selectedDevice.Id);
        _outputPicker.SelectedIndex = selectedIndex;
        _playButton.Enabled = _outputPicker.SelectedItem is MidiOutputDevice;
        _outputPicker.SelectedIndexChanged += (_, _) =>
            _playButton.Enabled = _outputPicker.SelectedItem is MidiOutputDevice && !_output.IsPlaying;
        transport.Controls.Add(_outputPicker);
        _formatInfo.Text = $"Formato {document.Format} · {document.Tracks.Count} faixa(s)";
        _formatInfo.AutoSize = true;
        _formatInfo.ForeColor = Color.FromArgb(151, 164, 151);
        _formatInfo.Margin = new Padding(16, 8, 0, 0);
        transport.Controls.Add(_formatInfo);
        root.Controls.Add(transport, 0, 1);

        _seekBar.Dock = DockStyle.Fill;
        _seekBar.Minimum = 0;
        _seekBar.Maximum = 1000;
        _seekBar.SmallChange = 1;
        _seekBar.LargeChange = 1;
        _seekBar.TickStyle = TickStyle.None;
        _seekBar.Margin = new Padding(3, 0, 3, 0);
        _seekBar.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
                return;
            _seeking = true;
            _wasPlayingWhenSeeking = _output.IsPlaying;
            _wasPausedWhenSeeking = _output.IsPaused;
            if (_wasPlayingWhenSeeking)
                _output.Pause();
            _seekBar.Value = SeekValueAtPointer(
                e.X, _seekBar.ClientSize.Width, _seekBar.Maximum);
        };
        _seekBar.MouseUp += (_, _) => FinishSeeking();
        _seekBar.ValueChanged += (_, _) =>
        {
            if (_updatingSeekBar)
                return;
            _seekTick = (long)Math.Round(_endTick * (_seekBar.Value / (double)_seekBar.Maximum));
            _timeline.SetPlayhead(_seekTick);
            _position.Text = $"Posição: tick {_seekTick:N0} / {_endTick:N0}";
        };
        root.Controls.Add(_seekBar, 0, 2);

        _content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = BackColor
        };
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240));
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(_content, 0, 3);

        var trackPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = Color.FromArgb(26, 32, 27),
            Padding = new Padding(6)
        };
        trackPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        trackPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        trackPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        trackPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        trackPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        trackPanel.Controls.Add(new Label
        {
            Text = "FAIXAS MIDI",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(201, 243, 107),
            Font = new Font("Consolas", 9F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);
        _tracks.Dock = DockStyle.Fill;
        _tracks.CheckOnClick = true;
        _tracks.BorderStyle = BorderStyle.None;
        _tracks.BackColor = Color.FromArgb(26, 32, 27);
        _tracks.ForeColor = Color.FromArgb(235, 241, 234);
        _tracks.ItemCheck += (_, e) =>
        {
            var selected = new HashSet<int>();
            for (var index = 0; index < _tracks.Items.Count; index++)
            {
                var isChecked = index == e.Index
                    ? e.NewValue == CheckState.Checked
                    : _tracks.GetItemChecked(index);
                if (isChecked)
                {
                    var item = (TrackItem)_tracks.Items[index]!;
                    selected.Add(item.Index);
                }
            }
            _timeline.SetSelectedTracks(selected);
            if (!_loadingDocument && IsHandleCreated && !IsDisposed)
            {
                BeginInvoke((Action)(() =>
                    UpdatePlaybackTracks(selected)));
            }
        };
        trackPanel.Controls.Add(_tracks, 0, 1);
        trackPanel.Controls.Add(new Label
        {
            Text = "TIMBRE GM POR FAIXA",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(201, 243, 107),
            Font = new Font("Consolas", 8F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 2);
        _timbreTrackPicker.Dock = DockStyle.Fill;
        _timbreTrackPicker.DropDownStyle = ComboBoxStyle.DropDownList;
        _timbreTrackPicker.BackColor = Color.FromArgb(34, 41, 35);
        _timbreTrackPicker.ForeColor = Color.FromArgb(235, 241, 234);
        _timbreTrackPicker.SelectedIndexChanged += (_, _) => SyncTrackTimbreSelection();
        trackPanel.Controls.Add(_timbreTrackPicker, 0, 3);
        _timbrePicker.Dock = DockStyle.Fill;
        _timbrePicker.DropDownStyle = ComboBoxStyle.DropDownList;
        _timbrePicker.BackColor = Color.FromArgb(34, 41, 35);
        _timbrePicker.ForeColor = Color.FromArgb(235, 241, 234);
        _timbrePicker.SelectedIndexChanged += (_, _) => ApplyTrackTimbreSelection();
        trackPanel.Controls.Add(_timbrePicker, 0, 4);
        _content.Controls.Add(trackPanel, 0, 0);

        _timeline.Dock = DockStyle.Fill;
        _timeline.NoteAuditionRequested += HandleNoteAuditionRequested;
        _content.Controls.Add(_timeline, 1, 0);

        _position.Text = "Pronto";
        _position.Dock = DockStyle.Fill;
        _position.ForeColor = Color.FromArgb(151, 164, 151);
        _position.TextAlign = ContentAlignment.MiddleLeft;
        root.Controls.Add(_position, 0, 4);

        _timer.Tick += (_, _) => UpdatePlaybackPosition();
        Deactivate += (_, _) => ReleaseAuditionNote();
        FormClosing += (_, _) =>
        {
            _timer.Stop();
            if (_input is not null)
                _input.NoteReceived -= HandlePhysicalInputNote;
            ReleaseAuditionNote();
            if (_startedPlayback)
            {
                _output.Stop();
                _output.SetChannelFilters([], []);
            }
            _output.SetPlaybackSpeed(1);
            _output.SetPlaybackBpm(_originalOutputBpm);
        };
        PopulateTrackControls();
        RefreshSelectedTracks();
    }

    private void HandlePhysicalInputNote(
        int channel, int pitch, int velocity, bool pressed, long receivedTimestamp)
    {
        if (IsDisposed || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (!IsDisposed)
                    _timeline.SetInputNote(channel, pitch, pressed);
            }));
        }
        catch (InvalidOperationException) when (IsDisposed || Disposing)
        {
        }
    }

    private void PopulateTrackControls()
    {
        _loadingDocument = true;
        _tracks.BeginUpdate();
        _tracks.Items.Clear();
        _timbreTrackPicker.BeginUpdate();
        _timbreTrackPicker.Items.Clear();
        _trackProgramOverrides.Clear();
        for (var index = 0; index < _document.Tracks.Count; index++)
        {
            var item = new TrackItem(index, MidiCodec.TrackName(_document.Tracks[index], index));
            _tracks.Items.Add(item, true);
            _timbreTrackPicker.Items.Add(item);
        }
        _tracks.EndUpdate();
        _timbreTrackPicker.EndUpdate();

        _timbrePicker.BeginUpdate();
        _timbrePicker.Items.Clear();
        _timbrePicker.Items.Add(new TimbreChoice(null, "Usar timbre do arquivo"));
        for (var program = 0; program < MainForm.GmProgramNames.Length; program++)
            _timbrePicker.Items.Add(new TimbreChoice(program,
                $"{program + 1:000} - {MainForm.GmProgramNames[program]}"));
        _timbrePicker.EndUpdate();
        _timbreTrackPicker.SelectedIndex = _timbreTrackPicker.Items.Count > 0 ? 0 : -1;
        _timbrePicker.SelectedIndex = 0;
        _loadingDocument = false;
        RefreshSelectedTracks();
    }

    private void OpenMidiFileDialog()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Abrir arquivo MIDI no reprodutor",
            Filter = "Arquivos MIDI (*.mid;*.midi)|*.mid;*.midi|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            OpenMidiFile(dialog.FileName);
    }

    private void OpenMidiFile(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var document = MidiCodec.Parse(File.ReadAllBytes(fullPath));
            if (document.Format == 2)
                throw new InvalidDataException(
                    "O reprodutor não aceita arquivos MIDI formato 2 (sequências independentes).");
            StopPlayback();
            ReleaseAuditionNote();
            _timeline.NoteAuditionRequested -= HandleNoteAuditionRequested;
            _content.Controls.Remove(_timeline);
            _timeline.Dispose();
            _document = document;
            _endTick = Math.Max(1L, document.Tracks.SelectMany(track => track.Events)
                .Select(item => item.Tick).DefaultIfEmpty(1).Max());
            _bpm.Value = (decimal)Math.Clamp(
                Math.Round(MidiCodec.TempoBpm(document) ?? 120), 30, 300);
            _timeline = new MidiPlayerTimeline(document) { Dock = DockStyle.Fill };
            _timeline.NoteAuditionRequested += HandleNoteAuditionRequested;
            _content.Controls.Add(_timeline, 1, 0);
            _zoomLabel.Text = "100%";
            Text = $"Reprodutor MIDI — {Path.GetFileName(fullPath)}";
            _formatInfo.Text = $"Formato {document.Format} · {document.Tracks.Count} faixa(s)";
            PopulateTrackControls();
            SetSeekPosition(0);
            UpdatePlaybackSpeed();
            _position.Text = $"Aberto: {Path.GetFileName(fullPath)}";
            AddRecentMidiFile(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or NotSupportedException)
        {
            MessageBox.Show(this, ex.Message, "Não foi possível abrir o MIDI",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void AddRecentMidiFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        _recentFiles.RemoveAll(item =>
            string.Equals(item, fullPath, StringComparison.OrdinalIgnoreCase));
        _recentFiles.Insert(0, fullPath);
        if (_recentFiles.Count > 5)
            _recentFiles.RemoveRange(5, _recentFiles.Count - 5);
        _recentFileCallback?.Invoke(fullPath);
        RefreshRecentMenu();
    }

    private void RefreshRecentMenu()
    {
        _recentMenu.DropDownItems.Clear();
        var midiPaths = _recentFiles.Where(path =>
                string.Equals(Path.GetExtension(path), ".mid", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetExtension(path), ".midi", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (midiPaths.Length == 0)
        {
            _recentMenu.DropDownItems.Add(new ToolStripMenuItem("Nenhum MIDI recente")
            {
                Enabled = false
            });
            return;
        }

        foreach (var path in midiPaths)
        {
            var item = new ToolStripMenuItem(
                $"{Path.GetFileName(path)} ({Path.GetDirectoryName(path)})");
            item.Click += (_, _) => OpenMidiFile(path);
            _recentMenu.DropDownItems.Add(item);
        }
    }

    private void RefreshSelectedTracks()
    {
        var selected = _tracks.CheckedItems.Cast<TrackItem>().Select(item => item.Index).ToHashSet();
        _timeline.SetSelectedTracks(selected);
    }

    private void SyncTrackTimbreSelection()
    {
        var trackIndex = (_timbreTrackPicker.SelectedItem as TrackItem)?.Index;
        var selectedProgram = trackIndex is { } index &&
            _trackProgramOverrides.TryGetValue(index, out var program)
                ? program
                : (int?)null;
        var choiceIndex = _timbrePicker.Items.Cast<TimbreChoice>()
            .ToList().FindIndex(choice => choice.Program == selectedProgram);
        _timbrePicker.SelectedIndex = choiceIndex >= 0 ? choiceIndex : 0;
    }

    private void ApplyTrackTimbreSelection()
    {
        if (_timbreTrackPicker.SelectedItem is not TrackItem track ||
            _timbrePicker.SelectedItem is not TimbreChoice choice)
            return;

        if (choice.Program is { } program)
        {
            _trackProgramOverrides[track.Index] = program;
            _position.Text = $"Timbre {choice.Name} aplicado à faixa na próxima reprodução.";
        }
        else
        {
            _trackProgramOverrides.Remove(track.Index);
            _position.Text = $"A faixa {track.Index + 1} usará o timbre do arquivo.";
        }
    }

    private bool HasConflictingTrackPrograms(IEnumerable<int> selectedTracks,
        IReadOnlyDictionary<int, int> overrides)
    {
        var channelPrograms = selectedTracks.SelectMany(trackIndex =>
            _document.Tracks[trackIndex].Events.Where(item => item.Kind == "channel")
                .Select(item => (Channel: item.Status & 0x0f,
                    Program: overrides.TryGetValue(trackIndex, out var program)
                        ? (int?)program
                        : null)));
        return channelPrograms.GroupBy(item => item.Channel)
            .Any(group => group.Select(item => item.Program).Distinct().Skip(1).Any());
    }

    private void HandleNoteAuditionRequested(int pitch, bool pressed)
    {
        if (!pressed)
        {
            ReleaseAuditionNote();
            return;
        }

        ReleaseAuditionNote();
        if (_outputPicker.SelectedItem is not MidiOutputDevice device)
        {
            _position.Text = "Selecione uma saída MIDI para ouvir as teclas.";
            return;
        }
        if (_timbreTrackPicker.SelectedItem is not TrackItem selectedTrack)
            return;

        var track = _document.Tracks[selectedTrack.Index];
        var trackChannel = FirstTrackChannel(track);
        if (trackChannel is null)
        {
            _position.Text = "A faixa selecionada não contém eventos de canal MIDI.";
            return;
        }

        var playbackActive = _output.IsPlaying;
        var (auditionChannel, isolatedChannel) = AuditionChannel(trackChannel.Value);
        var patch = _trackProgramOverrides.TryGetValue(selectedTrack.Index, out var program)
            ? (0, 0, program)
            : TrackPatchAt(track, trackChannel.Value, _seekTick);
        try
        {
            _output.SendPatch(device, auditionChannel, patch.Item1, patch.Item2, patch.Item3);
            _output.SendController(device, auditionChannel, 64, 0);
            _output.PreviewNote(device, auditionChannel, pitch, true,
                respectChannelFilters: false);
            _auditionNote = new AuditionNote(device, auditionChannel, pitch, isolatedChannel,
                isolatedChannel || !playbackActive);
            _timeline.SetAuditionNote(pitch, auditionChannel);
        }
        catch (Exception ex) when (ex is InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            _position.Text = $"Falha ao ouvir a nota: {ex.Message}";
        }
    }

    private (int Channel, bool Isolated) AuditionChannel(int preferredChannel)
    {
        if (!_output.IsPlaying)
            return (preferredChannel, false);

        var playingChannels = _tracks.CheckedItems.Cast<TrackItem>()
            .SelectMany(item => _document.Tracks[item.Index].Events)
            .Where(item => item.Kind == "channel")
            .Select(item => item.Status & 0x0f)
            .ToHashSet();
        var unusedChannel = Enumerable.Range(0, 16)
            .Where(channel => channel != 9 && !playingChannels.Contains(channel))
            .Cast<int?>()
            .FirstOrDefault();
        return unusedChannel is { } channel
            ? (channel, true)
            : (preferredChannel, false);
    }

    private void ReleaseAuditionNote()
    {
        if (_auditionNote is not { } note)
            return;

        _auditionNote = null;
        _timeline.SetAuditionNote(null, null);
        try
        {
            _output.PreviewNote(note.Device, note.Channel, note.Pitch, false,
                respectChannelFilters: false);
            if (note.IsolatedChannel || !_output.IsPlaying)
                _output.SendController(note.Device, note.Channel, 64, 0);
            if (note.CutReleaseTail)
            {
                _output.SendController(note.Device, note.Channel, 64, 0);
                _output.SendController(note.Device, note.Channel, 123, 0);
                _output.SendController(note.Device, note.Channel, 120, 0);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            _position.Text = $"Falha ao encerrar a nota: {ex.Message}";
        }
    }

    private int? FirstTrackChannel(MidiTrack track) =>
        track.Notes.Select(note => (int?)note.Channel).FirstOrDefault() ??
        track.Events.Where(item => item.Kind == "channel")
            .Select(item => (int?)(item.Status & 0x0f)).FirstOrDefault();

    private static (int BankMsb, int BankLsb, int Program) TrackPatchAt(
        MidiTrack track, int channel, long tick)
    {
        var bankMsb = 0;
        var bankLsb = 0;
        var program = 0;
        foreach (var midiEvent in track.Events.Where(item => item.Kind == "channel" &&
                     (item.Status & 0x0f) == channel && item.Tick <= tick)
                 .OrderBy(item => item.Tick).ThenBy(item => item.Order))
        {
            var command = midiEvent.Status & 0xf0;
            if (command == 0xb0 && midiEvent.Data.Length >= 2)
            {
                if (midiEvent.Data[0] == 0)
                    bankMsb = midiEvent.Data[1];
                else if (midiEvent.Data[0] == 32)
                    bankLsb = midiEvent.Data[1];
            }
            else if (command == 0xc0 && midiEvent.Data.Length > 0)
            {
                program = midiEvent.Data[0];
            }
        }
        return (bankMsb, bankLsb, program);
    }

    public static void RunSelfTest()
    {
        var track = new MidiTrack
        {
            Index = 0,
            Events =
            [
                new MidiEvent { Tick = 0, Order = 0, Kind = "channel", Status = 0x90, Data = [60, 100] },
                new MidiEvent { Tick = 480, Order = 1, Kind = "channel", Status = 0x80, Data = [60, 0] }
            ],
            Notes =
            [
                new NotePair
                {
                    Start = new MidiEvent { Tick = 0, Order = 0, Kind = "channel", Status = 0x90, Data = [60, 100] },
                    End = new MidiEvent { Tick = 480, Order = 1, Kind = "channel", Status = 0x80, Data = [60, 0] },
                    Channel = 0,
                    TrackIndex = 0,
                    Pitch = 60,
                    Velocity = 100,
                    StartTick = 0,
                    Duration = 480
                }
            ]
        };
        var document = new MidiDocument
        {
            Format = 0,
            Division = 480,
            Tracks = [track]
        };

        var recentMidiPath = Path.Combine(Path.GetTempPath(),
            $"rithmlab-midi-player-{Guid.NewGuid():N}.mid");
        try
        {
            File.WriteAllBytes(recentMidiPath, MidiCodec.Serialize(document));
            string? callbackPath = null;
            using var output = new MidiOutputService();
            using var form = new MidiPlayerForm("teste.mid", document, [], null, output,
                recentFiles: [recentMidiPath], recentFileCallback: path => callbackPath = path);
            form.Show();
            Application.DoEvents();
            if (!form.IsHandleCreated)
                throw new InvalidOperationException("A janela do reprodutor MIDI não criou seu identificador.");
            if (form._timbrePicker.Items.Count != MainForm.GmProgramNames.Length + 1)
                throw new InvalidOperationException("A lista de timbres GM por faixa está incompleta.");
            if (form._recentMenu.DropDownItems.Count != 1)
                throw new InvalidOperationException("O menu não exibiu o MIDI recente.");
            var previousTimeline = form._timeline;
            form._recentMenu.DropDownItems[0].PerformClick();
            Application.DoEvents();
            if (ReferenceEquals(previousTimeline, form._timeline) ||
                !string.Equals(callbackPath, Path.GetFullPath(recentMidiPath),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Abrir um MIDI recente não atualizou o player e a lista.");
            form._timeline.SetInputNote(0, 64, true);
            if (!form._timeline.IsInputNotePressed(0, 64))
                throw new InvalidOperationException("O teclado virtual não destacou a nota MIDI física.");
            form._timeline.SetInputNote(0, 64, false);
            if (form._timeline.IsInputNotePressed(0, 64))
                throw new InvalidOperationException("O teclado virtual não apagou a nota MIDI física.");
            form._seekBar.Value = form._seekBar.Maximum / 2;
            if (form._seekTick != 240)
                throw new InvalidOperationException("A busca do reprodutor MIDI calculou uma posição incorreta.");
            if (SeekValueAtPointer(0, 101, 1000) != 0 ||
                SeekValueAtPointer(50, 101, 1000) != 500 ||
                SeekValueAtPointer(100, 101, 1000) != 1000)
                throw new InvalidOperationException("O clique na barra de tempo não selecionou a posição clicada.");
            form._speed.Value = 200;
            if (Math.Abs(form._timeline.PlaybackBpm - 240) > 0.01 ||
                Math.Abs(output.PlaybackSpeed - 2) > 0.001)
                throw new InvalidOperationException("A velocidade máxima relativa não foi aplicada corretamente.");
            form._speed.Value = 125;
            if (Math.Abs(form._timeline.PlaybackBpm - 150) > 0.01)
                throw new InvalidOperationException("A velocidade do reprodutor MIDI não atualizou o BPM efetivo.");
            form.Close();
            if (Math.Abs(output.PlaybackSpeed - 1) > 0.001)
                throw new InvalidOperationException("O player não restaurou a velocidade do editor ao fechar.");
        }
        finally
        {
            if (File.Exists(recentMidiPath))
                File.Delete(recentMidiPath);
        }
    }

    private void StartPlayback()
    {
        if (_outputPicker.SelectedItem is not MidiOutputDevice device)
        {
            _position.Text = "Selecione uma saída MIDI para reproduzir.";
            return;
        }
        var selectedTracks = _tracks.CheckedItems.Cast<TrackItem>().Select(item => item.Index).ToArray();
        if (selectedTracks.Length == 0)
        {
            MessageBox.Show(this, "Marque ao menos uma faixa para reproduzir.", "Reprodutor MIDI",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var selectedChannels = _document.Tracks.Where(track => selectedTracks.Contains(track.Index))
            .SelectMany(track => track.Events)
            .Where(item => item.Kind == "channel" && (item.Status & 0xf0) is >= 0x80 and <= 0xe0)
            .Select(item => item.Status & 0x0f)
            .Distinct()
            .ToArray();
        if (selectedChannels.Length == 0)
        {
            MessageBox.Show(this, "As faixas selecionadas não contêm eventos de canal MIDI.",
                "Reprodutor MIDI", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var selectedEndTick = _document.Tracks.Where(track => selectedTracks.Contains(track.Index))
            .SelectMany(track => track.Events).Select(item => item.Tick).DefaultIfEmpty(0).Max();
        if (_seekTick >= selectedEndTick)
            SetSeekPosition(0);
        var programOverrides = _trackProgramOverrides.Where(pair =>
                selectedTracks.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        if (HasConflictingTrackPrograms(selectedTracks, programOverrides))
        {
            MessageBox.Show(this,
                "As faixas selecionadas compartilham um canal MIDI e precisam usar o mesmo timbre.",
                "Timbres incompatíveis", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            ReleaseAuditionNote();
            UpdatePlaybackSpeed();
            _output.Play(_document, device, selectedChannels, [], trackIndices: selectedTracks,
                loop: false, startTickOverride: _seekTick,
                trackProgramOverrides: programOverrides);
            _startedPlayback = true;
            _resumePlaybackOnTrackChange = true;
            _playButton.Enabled = false;
            _outputPicker.Enabled = false;
            _tracks.Enabled = true;
            _bpm.Enabled = false;
            _speed.Enabled = true;
            _pauseButton.Enabled = true;
            _pauseButton.Text = "⏸ Pausar";
            _stopButton.Enabled = true;
            _timer.Start();
            _position.Text = "Reproduzindo...";
        }
        catch (Exception ex) when (ex is InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            _resumePlaybackOnTrackChange = false;
            _position.Text = $"Falha ao iniciar: {ex.Message}";
            MessageBox.Show(this, ex.Message, "Falha na reprodução MIDI",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void StopPlayback()
    {
        _timer.Stop();
        _output.Stop();
        _startedPlayback = false;
        _resumePlaybackOnTrackChange = false;
        _wasPausedWhileNoTracks = false;
        SetSeekPosition(0);
        _playButton.Enabled = true;
        _outputPicker.Enabled = true;
        _tracks.Enabled = true;
        _bpm.Enabled = true;
        _speed.Enabled = true;
        _pauseButton.Enabled = false;
        _pauseButton.Text = "⏸ Pausar";
        _stopButton.Enabled = false;
        _position.Text = "Reprodução interrompida";
    }

    private void UpdatePlaybackTracks(HashSet<int> selectedTracks)
    {
        if (!_resumePlaybackOnTrackChange || IsDisposed)
            return;

        if (!_output.IsPlaying && !_startedPlayback && selectedTracks.Count == 0)
            return;

        var wasPaused = _output.IsPaused || _wasPausedWhileNoTracks;
        var currentTick = _output.IsPlaying ? _output.CurrentTick : _seekTick;
        if (_output.IsPlaying)
        {
            _output.Stop();
            _startedPlayback = false;
            _timer.Stop();
        }

        SetSeekPosition(currentTick);
        if (selectedTracks.Count == 0)
        {
            _wasPausedWhileNoTracks = wasPaused;
            _position.Text = "Marque uma faixa para continuar a reprodução.";
            _playButton.Enabled = _outputPicker.SelectedItem is MidiOutputDevice;
            _stopButton.Enabled = true;
            _pauseButton.Enabled = false;
            _pauseButton.Text = "⏸ Pausar";
            _outputPicker.Enabled = true;
            _tracks.Enabled = true;
            return;
        }

        StartPlayback();
        if (wasPaused && _output.IsPlaying)
            TogglePause();
        _wasPausedWhileNoTracks = false;
    }

    private void UpdatePlaybackPosition()
    {
        if (_seeking)
            return;
        if (_output.IsPlaying)
        {
            var tick = _output.CurrentTick;
            SetSeekPosition(tick);
            _position.Text = $"Tick {tick:N0}";
            return;
        }

        _timer.Stop();
        if (_startedPlayback)
            SetSeekPosition(_endTick);
        _startedPlayback = false;
        _resumePlaybackOnTrackChange = false;
        _playButton.Enabled = true;
        _outputPicker.Enabled = true;
        _tracks.Enabled = true;
        _bpm.Enabled = true;
        _speed.Enabled = true;
        _pauseButton.Enabled = false;
        _pauseButton.Text = "⏸ Pausar";
        _stopButton.Enabled = false;
        _position.Text = _output.LastError is { Length: > 0 } error
            ? $"Erro: {error}"
            : "Reprodução finalizada";
    }

    private void UpdatePlaybackSpeed()
    {
        var speed = (double)_speed.Value / 100d;
        var effectiveBpm = (double)_bpm.Value * speed;
        _timeline.SetPlaybackBpm(effectiveBpm);
        _output.SetPlaybackBpm((double)_bpm.Value);
        _output.SetPlaybackSpeed(speed);
    }

    private void SetSeekPosition(long tick)
    {
        _seekTick = Math.Clamp(tick, 0, _endTick);
        _timeline.SetPlayhead(_seekTick);
        _updatingSeekBar = true;
        _seekBar.Value = (int)Math.Clamp(
            Math.Round(_seekTick / (double)_endTick * _seekBar.Maximum),
            _seekBar.Minimum, _seekBar.Maximum);
        _updatingSeekBar = false;
    }

    private void FinishSeeking()
    {
        if (!_seeking)
            return;
        _seeking = false;
        if (_wasPlayingWhenSeeking)
        {
            _output.Stop();
            _startedPlayback = false;
            StartPlayback();
            if (_wasPausedWhenSeeking && _output.IsPlaying)
                TogglePause();
        }
    }

    private void TogglePause()
    {
        if (_output.IsPaused)
        {
            if (_output.Resume())
                _pauseButton.Text = "⏸ Pausar";
            return;
        }
        if (_output.Pause())
            _pauseButton.Text = "▶ Retomar";
    }

    private static int SeekValueAtPointer(int x, int width, int maximum)
    {
        var seekWidth = Math.Max(1, width - 1);
        return (int)Math.Clamp(Math.Round(
            Math.Clamp(x / (double)seekWidth, 0, 1) * maximum), 0, maximum);
    }
}

internal sealed class MidiPlayerTimeline : Control
{
    private const int LowestPitch = 21;
    private const int HighestPitch = 108;
    private static readonly Color[] ChannelColors =
    [
        Color.FromArgb(201, 243, 107), Color.FromArgb(93, 197, 230), Color.FromArgb(242, 165, 104),
        Color.FromArgb(200, 140, 235), Color.FromArgb(240, 126, 151), Color.FromArgb(111, 212, 169),
        Color.FromArgb(234, 213, 106), Color.FromArgb(120, 162, 245), Color.FromArgb(222, 154, 222),
        Color.FromArgb(160, 205, 112), Color.FromArgb(236, 177, 115), Color.FromArgb(118, 209, 211),
        Color.FromArgb(230, 131, 109), Color.FromArgb(165, 164, 238), Color.FromArgb(207, 220, 125),
        Color.FromArgb(132, 186, 233)
    ];

    private readonly MidiDocument _document;
    private HashSet<int> _selectedTracks = [];
    private long? _playheadTick;
    private double _zoom = 1.0;
    private double _playbackBpm = 120;
    private int _division = 480;
    private int? _auditionPitch;
    private int? _auditionChannel;
    private int? _pointerPitch;
    private readonly HashSet<(int Channel, int Pitch)> _inputNotes = [];

    public event Action<int, bool>? NoteAuditionRequested;

    public MidiPlayerTimeline(MidiDocument document)
    {
        _document = document;
        _division = document.Division;
        _playbackBpm = MidiCodec.TempoBpm(document) ?? 120;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(19, 24, 20);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        MouseDown += HandleMouseDown;
        MouseMove += HandleMouseMove;
        MouseUp += HandleMouseUp;
        MouseCaptureChanged += (_, _) =>
        {
            if (!Capture)
                SetPointerPitch(null);
        };
    }

    public int ZoomPercent => (int)Math.Round(_zoom * 100);
    public double PlaybackBpm => _playbackBpm;

    public void AdjustZoom(double amount)
    {
        _zoom = Math.Clamp(Math.Round(_zoom + amount, 2), 0.5, 2.5);
        Invalidate();
    }

    public void SetAuditionNote(int? pitch, int? channel)
    {
        _auditionPitch = pitch;
        _auditionChannel = channel;
        Invalidate();
    }

    public void SetInputNote(int channel, int pitch, bool pressed)
    {
        if (channel is < 0 or > 15 || pitch is < LowestPitch or > HighestPitch)
            return;
        if (pressed)
            _inputNotes.Add((channel, pitch));
        else
            _inputNotes.Remove((channel, pitch));
        Invalidate();
    }

    public bool IsInputNotePressed(int channel, int pitch) =>
        _inputNotes.Contains((channel, pitch));

    private void HandleMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || PitchAtKeyboard(e.Location) is not { } pitch)
            return;
        Capture = true;
        SetPointerPitch(pitch);
    }

    private void HandleMouseMove(object? sender, MouseEventArgs e)
    {
        if (!Capture || (Control.MouseButtons & MouseButtons.Left) == 0)
            return;
        SetPointerPitch(PitchAtKeyboard(e.Location));
    }

    private void HandleMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;
        SetPointerPitch(null);
        Capture = false;
    }

    private void SetPointerPitch(int? pitch)
    {
        if (_pointerPitch == pitch)
            return;
        if (_pointerPitch is { } previousPitch)
            NoteAuditionRequested?.Invoke(previousPitch, false);
        _pointerPitch = pitch;
        if (pitch is { } currentPitch)
            NoteAuditionRequested?.Invoke(currentPitch, true);
    }

    private int? PitchAtKeyboard(Point location)
    {
        const int keyboardHeight = 90;
        var keyboardTop = Height - keyboardHeight;
        if (Width < 1 || location.Y < keyboardTop || location.Y >= Height ||
            location.X < 0 || location.X >= Width)
            return null;

        var whitePitches = Enumerable.Range(LowestPitch, HighestPitch - LowestPitch + 1)
            .Where(IsWhiteKey).ToArray();
        var whiteWidth = Width / (double)whitePitches.Length;
        if (location.Y < keyboardTop + 52)
        {
            for (var pitch = LowestPitch; pitch <= HighestPitch; pitch++)
            {
                if (IsWhiteKey(pitch))
                    continue;
                var previousWhite = pitch - 1;
                while (!IsWhiteKey(previousWhite))
                    previousWhite--;
                var x = (int)Math.Round((Array.IndexOf(whitePitches, previousWhite) + 0.70) * whiteWidth);
                var keyWidth = (int)Math.Round(whiteWidth * 0.60);
                if (location.X >= x && location.X < x + keyWidth)
                    return pitch;
            }
        }

        var whiteIndex = Math.Clamp((int)(location.X / whiteWidth), 0, whitePitches.Length - 1);
        return whitePitches[whiteIndex];
    }

    public void SetPlaybackBpm(double bpm)
    {
        _playbackBpm = Math.Clamp(bpm, 7.5, 600);
        Invalidate();
    }

    public void SetSelectedTracks(HashSet<int> selectedTracks)
    {
        _selectedTracks = selectedTracks;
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
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(BackColor);
        var bounds = ClientRectangle;
        if (bounds.Width < 100 || bounds.Height < 100)
            return;

        const int keyboardHeight = 90;
        var keyboardTop = bounds.Height - keyboardHeight;
        var whitePitches = Enumerable.Range(LowestPitch, HighestPitch - LowestPitch + 1)
            .Where(IsWhiteKey)
            .ToArray();
        var whiteIndex = whitePitches.Select((pitch, index) => (pitch, index))
            .ToDictionary(item => item.pitch, item => item.index);
        var whiteWidth = bounds.Width / (double)whitePitches.Length;
        var pixelsPerSecond = 100d * _zoom;
        var pixelsPerTick = pixelsPerSecond * 60d / (_division * _playbackBpm);
        var playhead = _playheadTick ?? 0;
        var visibleTicks = (long)Math.Max(_division, keyboardTop / pixelsPerTick);

        using var gridPen = new Pen(Color.FromArgb(43, 52, 44));
        gridPen.DashStyle = DashStyle.Dash;
        var firstGridTick = playhead / _division * _division;
        for (var tick = firstGridTick; tick <= playhead + visibleTicks; tick += _division)
        {
            var y = keyboardTop - (tick - playhead) * pixelsPerTick;
            if (y >= 0 && y <= keyboardTop)
                graphics.DrawLine(gridPen, 0, (float)y, bounds.Width, (float)y);
        }

        var activeKeys = new Dictionary<int, int>();
        foreach (var track in _document.Tracks.Where(track => _selectedTracks.Contains(track.Index)))
        {
            foreach (var note in track.Notes)
            {
                if (note.Pitch < LowestPitch || note.Pitch > HighestPitch)
                    continue;

                if (note.StartTick <= playhead && note.StartTick + note.Duration >= playhead)
                    activeKeys[note.Pitch] = note.Channel;

                if (note.StartTick + note.Duration < playhead ||
                    note.StartTick > playhead + visibleTicks)
                    continue;

                var startY = keyboardTop - (note.StartTick - playhead) * pixelsPerTick;
                var endY = keyboardTop - (note.StartTick + note.Duration - playhead) * pixelsPerTick;
                var top = (int)Math.Floor(Math.Min(startY, endY));
                var bottom = (int)Math.Ceiling(Math.Max(startY, endY));
                top = Math.Max(-20, top);
                bottom = Math.Min(keyboardTop + 20, bottom);
                if (bottom - top < 2)
                    continue;

                double x;
                double width;
                if (IsWhiteKey(note.Pitch))
                {
                    x = whiteIndex[note.Pitch] * whiteWidth + whiteWidth * 0.12;
                    width = whiteWidth * 0.76;
                }
                else
                {
                    var previousWhite = note.Pitch - 1;
                    while (!IsWhiteKey(previousWhite))
                        previousWhite--;
                    x = (whiteIndex[previousWhite] + 0.72) * whiteWidth;
                    width = whiteWidth * 0.56;
                }

                using var brush = new SolidBrush(ChannelColors[note.Channel % ChannelColors.Length]);
                using var borderPen = new Pen(Color.Black, 1f);
                graphics.FillRoundedRectangle(brush, (int)x, top,
                    Math.Max(2, (int)width), bottom - top, 7);
                graphics.DrawRoundedRectangle(borderPen, (int)x, top,
                    Math.Max(2, (int)width), bottom - top, 7);
            }
        }

        foreach (var (channel, pitch) in _inputNotes)
            activeKeys[pitch] = channel;
        if (_auditionPitch is { } auditionPitch && _auditionChannel is { } auditionChannel)
            activeKeys[auditionPitch] = auditionChannel;

        using var whiteKeyBrush = new SolidBrush(Color.FromArgb(243, 244, 246));
        using var blackKeyBrush = new SolidBrush(Color.FromArgb(36, 40, 51));
        using var keyLinePen = new Pen(Color.FromArgb(107, 114, 128));
        using var labelBrush = new SolidBrush(Color.FromArgb(32, 35, 43));
        using var labelFont = new Font("Consolas", 8F);

        foreach (var pitch in whitePitches)
        {
            var x = (int)Math.Round(whiteIndex[pitch] * whiteWidth);
            var right = (int)Math.Round((whiteIndex[pitch] + 1) * whiteWidth);
            Color keyColor = Color.FromArgb(243, 244, 246);
            if (activeKeys.TryGetValue(pitch, out var activeChannel))
                keyColor = ChannelColors[activeChannel % ChannelColors.Length];
            using var keyBrush = new SolidBrush(keyColor);
            graphics.FillRectangle(keyBrush, x, keyboardTop, right - x - 1, keyboardHeight);
            graphics.DrawRectangle(keyLinePen, x, keyboardTop, right - x - 1, keyboardHeight - 1);
            if (pitch % 12 == 0)
                graphics.DrawString($"C{pitch / 12 - 1}", labelFont, labelBrush,
                    x + 3, bounds.Height - 14);
        }

        for (var pitch = LowestPitch; pitch <= HighestPitch; pitch++)
        {
            if (IsWhiteKey(pitch))
                continue;
            var previousWhite = pitch - 1;
            while (!IsWhiteKey(previousWhite))
                previousWhite--;
            var x = (int)Math.Round((whiteIndex[previousWhite] + 0.70) * whiteWidth);
            var width = (int)Math.Round(whiteWidth * 0.60);
            Color keyColor = Color.FromArgb(36, 40, 51);
            if (activeKeys.TryGetValue(pitch, out var activeChannel))
                keyColor = ChannelColors[activeChannel % ChannelColors.Length];
            using var keyBrush = new SolidBrush(keyColor);
            graphics.FillRectangle(keyBrush, x, keyboardTop, width, 52);
            graphics.DrawRectangle(keyLinePen, x, keyboardTop, width - 1, 51);
        }

        using var playheadPen = new Pen(Color.FromArgb(255, 91, 82), 2f);
        graphics.DrawLine(playheadPen, 0, keyboardTop, bounds.Width, keyboardTop);
    }

    private static bool IsWhiteKey(int pitch) =>
        pitch % 12 is 0 or 2 or 4 or 5 or 7 or 9 or 11;
}

internal static class MidiPlayerGraphicsExtensions
{
    public static void FillRoundedRectangle(this Graphics graphics, Brush brush,
        int x, int y, int width, int height, int radius)
    {
        if (width <= 0 || height <= 0)
            return;
        using var path = RoundedRectanglePath(x, y, width, height, radius);
        graphics.FillPath(brush, path);
    }

    public static void DrawRoundedRectangle(this Graphics graphics, Pen pen,
        int x, int y, int width, int height, int radius)
    {
        if (width <= 0 || height <= 0)
            return;
        using var path = RoundedRectanglePath(x, y, width, height, radius);
        graphics.DrawPath(pen, path);
    }

    private static GraphicsPath RoundedRectanglePath(
        int x, int y, int width, int height, int radius)
    {
        var path = new GraphicsPath();
        radius = Math.Min(radius, Math.Min(width, height) / 2);
        if (radius <= 0)
        {
            path.AddRectangle(new Rectangle(x, y, width, height));
            return path;
        }

        var diameter = radius * 2;
        path.AddArc(x, y, diameter, diameter, 180, 90);
        path.AddArc(x + width - diameter, y, diameter, diameter, 270, 90);
        path.AddArc(x + width - diameter, y + height - diameter, diameter, diameter, 0, 90);
        path.AddArc(x, y + height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}

using System.Runtime.InteropServices;
using System.Text;

namespace RithmLab;

internal sealed record MidiOutputDevice(uint Id, string Name)
{
    public override string ToString() => Name;
}

internal sealed class MidiOutputService : IDisposable
{
    private readonly object _outputLock = new();
    private readonly AutoResetEvent _stopSignal = new(false);
    private readonly ManualResetEventSlim _resumePlaybackSignal = new(true);
    private Thread? _worker;
    private IntPtr _outputHandle;
    private uint _openedDeviceId;
    private volatile bool _stopRequested;
    private volatile bool _isPlaying;
    private volatile bool _isPaused;
    private ChannelFilter _channelFilter = new([], []);
    private PlaybackClock? _playbackClock;
    private AcmpChord? _acmpChord;
    private double _playbackBpm = 120;
    private double _playbackSpeed = 1;
    private long _currentTick;

    public bool IsPlaying => _isPlaying;
    public bool IsPaused => _isPaused;
    public double PlaybackBpm => Volatile.Read(ref _playbackBpm);
    public double PlaybackSpeed => Volatile.Read(ref _playbackSpeed);
    public long CurrentTick => Interlocked.Read(ref _currentTick);
    public string? LastError { get; private set; }
    public bool IsChannelAudible(int channel) =>
        channel is >= 0 and <= 15 && Volatile.Read(ref _channelFilter).Allows(channel);

    public void SetPlaybackBpm(double bpm)
    {
        if (!double.IsFinite(bpm) || bpm is < 30 or > 300)
            throw new ArgumentOutOfRangeException(nameof(bpm), "O BPM deve ficar entre 30 e 300.");
        Volatile.Write(ref _playbackBpm, bpm);
        Volatile.Read(ref _playbackClock)?.SetBpm(bpm * Volatile.Read(ref _playbackSpeed));
        _stopSignal.Set();
    }

    public void SetPlaybackSpeed(double speed)
    {
        if (!double.IsFinite(speed) || speed is < 0.25 or > 2)
            throw new ArgumentOutOfRangeException(nameof(speed), "A velocidade deve ficar entre 25% e 200%.");
        Volatile.Write(ref _playbackSpeed, speed);
        Volatile.Read(ref _playbackClock)?.SetBpm(Volatile.Read(ref _playbackBpm) * speed);
        _stopSignal.Set();
    }

    public void SetAcmpChord(AcmpChord? chord)
    {
        var previous = Interlocked.Exchange(ref _acmpChord, chord);
        if (!Equals(previous, chord))
            _stopSignal.Set();
    }

    public static List<MidiOutputDevice> EnumerateDevices()
    {
        var devices = new List<MidiOutputDevice>();
        var count = midiOutGetNumDevs();
        for (uint id = 0; id < count; id++)
        {
            var result = midiOutGetDevCaps(new UIntPtr(id), out var caps, (uint)Marshal.SizeOf<MidiOutCaps>());
            if (result == 0)
                devices.Add(new MidiOutputDevice(id, caps.ProductName.TrimEnd('\0')));
        }
        return devices;
    }

    public void PreviewNote(MidiOutputDevice device, int channel, int pitch, bool pressed,
        int velocity = 100, bool respectChannelFilters = true)
    {
        if (channel is < 0 or > 15 || pitch is < 0 or > 127 || velocity is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(pitch), "Parâmetros da nota MIDI inválidos.");
        if (pressed && respectChannelFilters && !Volatile.Read(ref _channelFilter).Allows(channel))
            return;

        lock (_outputLock)
        {
            EnsureOutputOpen(device);
            var status = (uint)(pressed ? 0x90 : 0x80) | (uint)channel;
            var message = status | (uint)pitch << 8 | (uint)(pressed ? velocity : 0) << 16;
            CheckResult(midiOutShortMsg(_outputHandle, message));
        }
    }

    public void SendController(MidiOutputDevice device, int channel, int controller, int value)
    {
        if (channel is < 0 or > 15 || controller is < 0 or > 127 || value is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(value), "Parâmetros do controlador MIDI inválidos.");

        lock (_outputLock)
        {
            EnsureOutputOpen(device);
            var message = PackControllerMessage(channel, controller, value);
            CheckResult(midiOutShortMsg(_outputHandle, message));
        }
    }

    public void SendPatch(MidiOutputDevice device, int channel, int bankMsb, int bankLsb,
        int program)
    {
        var messages = BuildPatchMessages(channel, bankMsb, bankLsb, program);
        lock (_outputLock)
        {
            EnsureOutputOpen(device);
            foreach (var message in messages)
                CheckResult(midiOutShortMsg(_outputHandle, message));
        }
    }

    private static uint PackControllerMessage(int channel, int controller, int value) =>
        0xB0u | (uint)channel | (uint)controller << 8 | (uint)value << 16;

    private static uint[] BuildPatchMessages(int channel, int bankMsb, int bankLsb, int program)
    {
        if (channel is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(channel));
        if (bankMsb is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(bankMsb));
        if (bankLsb is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(bankLsb));
        if (program is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(program));

        return
        [
            PackControllerMessage(channel, 0, bankMsb),
            PackControllerMessage(channel, 32, bankLsb),
            (uint)(0xc0 | channel) | (uint)program << 8
        ];
    }

    private static uint PackNoteOffMessage(int channel, int pitch) =>
        0x80u | (uint)channel | (uint)pitch << 8;

    private static List<uint> BuildNoteCleanupMessages(
        IEnumerable<KeyValuePair<NotePair, int>> activeNotes, IEnumerable<int> resetChannels)
    {
        var notes = activeNotes.ToList();
        var channels = resetChannels.Concat(notes.Select(item => item.Key.Channel))
            .Distinct().Order().ToList();
        var messages = notes
            .Select(item => PackNoteOffMessage(item.Key.Channel, item.Value))
            .ToList();
        foreach (var channel in channels)
        {
            messages.Add(PackControllerMessage(channel, 64, 0));
            messages.Add(PackControllerMessage(channel, 120, 0));
            messages.Add(PackControllerMessage(channel, 123, 0));
        }
        return messages;
    }

    public void Play(MidiDocument document, MidiOutputDevice device,
        IEnumerable<int> soloChannels, IEnumerable<int> mutedChannels, StyleSection? section = null,
        IReadOnlyList<CasmRule>? casmRules = null,
        IReadOnlyCollection<int>? trackIndices = null, bool loop = true,
        long? startTickOverride = null,
        IReadOnlyDictionary<int, int>? trackProgramOverrides = null)
    {
        if (document.Format == 2)
            throw new InvalidOperationException("MIDI formato 2 contém sequências independentes; este player reproduz arquivos sincronizados (formato 0 ou 1).");
        var playbackBpm = Volatile.Read(ref _playbackBpm);
        if (!double.IsFinite(playbackBpm) || playbackBpm is < 30 or > 300)
            throw new InvalidOperationException("O BPM de reprodução deve ficar entre 30 e 300.");
        var playbackSpeed = Volatile.Read(ref _playbackSpeed);

        var selectedTracks = trackIndices?.ToHashSet();
        if (selectedTracks is { Count: 0 })
            throw new InvalidOperationException("Selecione ao menos uma faixa MIDI para reproduzir.");
        if (selectedTracks is not null &&
            selectedTracks.Any(index => index < 0 || index >= document.Tracks.Count))
            throw new ArgumentOutOfRangeException(nameof(trackIndices));

        var allEvents = FilterScheduleByTracks(BuildSchedule(document), selectedTracks);
        allEvents = ApplyTrackProgramOverrides(allEvents, document, trackProgramOverrides);
        var sectionStartTick = section?.StartTick ?? 0;
        var selectedEndTick = selectedTracks is null
            ? PlaybackEndTick(document)
            : document.Tracks.Where(track => selectedTracks.Contains(track.Index))
                .SelectMany(track => track.Events).Select(item => item.Tick).DefaultIfEmpty(0).Max();
        var endTick = section?.EndTick ?? selectedEndTick;
        var startTick = Math.Clamp(startTickOverride ?? sectionStartTick, sectionStartTick, endTick);
        if (endTick <= startTick)
            throw new InvalidOperationException("A seção selecionada não contém uma duração MIDI válida.");
        var startMicroseconds = MicrosecondsAtTick(document, startTick);
        var events = SelectEvents(allEvents, startTick, endTick, startMicroseconds,
            endExclusive: section is not null, restoreVoiceState: section is not null || startTick > 0);
        if (events.Count == 0)
            throw new InvalidOperationException("A seção selecionada não contém eventos MIDI para reproduzir.");
        var notePairs = BuildNotePairIndex(document);
        var rulesByChannel = (casmRules ?? [])
            .GroupBy(rule => rule.SourceChannel)
            .ToDictionary(group => group.Key, group => group.First());

        Stop();
        if (_worker?.IsAlive == true)
            throw new InvalidOperationException("A reprodução anterior ainda está encerrando. Tente novamente.");

        lock (_outputLock)
        {
            EnsureOutputOpen(device);
        }

        LastError = null;
        SetChannelFilters(soloChannels, mutedChannels);
        _stopRequested = false;
        _isPaused = false;
        _resumePlaybackSignal.Set();
        _stopSignal.Reset();
        var clock = new PlaybackClock(startTick, playbackBpm * playbackSpeed, document.Division);
        Volatile.Write(ref _playbackClock, clock);
        Interlocked.Exchange(ref _currentTick, startTick);
        _isPlaying = true;
        _worker = new Thread(() => PlayWorker(events, startTick, endTick,
            clock, notePairs, rulesByChannel, loop))
        {
            IsBackground = true,
            Name = "Rithm Lab MIDI playback"
        };
        _worker.Start();
    }

    private void EnsureOutputOpen(MidiOutputDevice device)
    {
        if (_outputHandle != IntPtr.Zero && _openedDeviceId != device.Id)
        {
            midiOutReset(_outputHandle);
            CheckResult(midiOutClose(_outputHandle));
            _outputHandle = IntPtr.Zero;
        }

        if (_outputHandle != IntPtr.Zero)
            return;
        CheckResult(midiOutOpen(out _outputHandle, device.Id, IntPtr.Zero, IntPtr.Zero, 0));
        _openedDeviceId = device.Id;
    }

    public void SetChannelFilters(IEnumerable<int> soloChannels, IEnumerable<int> mutedChannels)
    {
        var filter = new ChannelFilter(soloChannels.ToHashSet(), mutedChannels.ToHashSet());
        var previousFilter = Volatile.Read(ref _channelFilter);
        Volatile.Write(ref _channelFilter, filter);
        if (!_isPlaying ||
            (previousFilter.Solo.SetEquals(filter.Solo) && previousFilter.Muted.SetEquals(filter.Muted)))
            return;

        var channelsToRelease = Enumerable.Range(0, 16)
            .Where(channel => previousFilter.Allows(channel) && !filter.Allows(channel));
        SendNoteCleanupMessages([], channelsToRelease);
    }

    public void Stop()
    {
        _stopRequested = true;
        _isPaused = false;
        _resumePlaybackSignal.Set();
        _stopSignal.Set();
        lock (_outputLock)
        {
            if (_outputHandle != IntPtr.Zero)
            {
                SendMessages(BuildNoteCleanupMessages([], Enumerable.Range(0, 16)));
                var result = midiOutReset(_outputHandle);
                if (result != 0)
                    LastError ??= GetErrorText(result);
            }
        }

        var worker = _worker;
        if (worker is not null && worker != Thread.CurrentThread && worker.IsAlive)
            worker.Join(1500);
        if (worker?.IsAlive != true)
        {
            _isPlaying = false;
            lock (_outputLock)
            {
                if (_outputHandle != IntPtr.Zero)
                {
                    midiOutReset(_outputHandle);
                    midiOutClose(_outputHandle);
                    _outputHandle = IntPtr.Zero;
                }
            }
        }
    }

    public bool Pause()
    {
        if (!_isPlaying || _isPaused)
            return false;

        _isPaused = true;
        Volatile.Read(ref _playbackClock)?.SetPaused(true);
        _resumePlaybackSignal.Reset();
        _stopSignal.Set();
        return true;
    }

    public bool Resume()
    {
        if (!_isPlaying || !_isPaused)
            return false;

        _isPaused = false;
        Volatile.Read(ref _playbackClock)?.SetPaused(false);
        _resumePlaybackSignal.Set();
        _stopSignal.Set();
        return true;
    }

    public static void RunSelfTest(MidiDocument document)
    {
        var playbackClock = new PlaybackClock(0, 120, 480);
        playbackClock.SetPaused(true);
        var pausedTick = playbackClock.PositionTick;
        Thread.Sleep(15);
        if (playbackClock.PositionTick != pausedTick)
            throw new InvalidOperationException("Autoteste falhou: relógio avança durante pausa.");
        playbackClock.SetPaused(false);
        Thread.Sleep(15);
        if (playbackClock.PositionTick <= pausedTick)
            throw new InvalidOperationException("Autoteste falhou: relógio não retoma após pausa.");

        if (PackControllerMessage(7, 7, 127) != 0x7F07B7)
            throw new InvalidOperationException("Autoteste de reprodução falhou: envio de CC7 acima de 100.");
        if (!BuildPatchMessages(9, 62, 1, 30)
                .SequenceEqual(new uint[] { 0x003E00B9, 0x000120B9, 0x00001EC9 }))
            throw new InvalidOperationException("Autoteste de reprodução falhou: envio de banco e timbre.");
        var cleanupNote = new NotePair
        {
            Start = new MidiEvent(),
            End = new MidiEvent(),
            Channel = 3,
            Pitch = 60,
            Velocity = 90,
            StartTick = 0,
            Duration = 10
        };
        var cleanupMessages = BuildNoteCleanupMessages(
            new Dictionary<NotePair, int> { [cleanupNote] = 64 }, [3, 4]);
        if (!cleanupMessages.SequenceEqual(new uint[]
            {
                0x4083, 0x0040b3, 0x0078b3, 0x007bb3,
                0x0040b4, 0x0078b4, 0x007bb4
            }))
            throw new InvalidOperationException("Autoteste de reprodução falhou: liberação de notas ativas.");

        var noteOn = new MidiEvent { Tick = 0, Kind = "channel", Status = 0x99, Data = [60, 100] };
        var noteOff = new MidiEvent { Tick = 96, Kind = "channel", Status = 0x89, Data = [60, 0] };
        var notePair = new NotePair
        {
            Start = noteOn,
            End = noteOff,
            Channel = 9,
            Pitch = 60,
            Velocity = 100,
            StartTick = 0,
            Duration = 96
        };
        var noteIndex = new Dictionary<MidiEvent, NotePair>
        {
            [noteOn] = notePair,
            [noteOff] = notePair
        };
        var casmRule = new CasmRule(9, 0, 0, 60, 72,
        [
            new CasmZone(0, 2, 11, 0, 127),
            new CasmZone(0, 2, 11, 0, 127),
            new CasmZone(0, 2, 11, 0, 127)
        ]);
        var mappedNotePitches = new Dictionary<NotePair, int>();
        var rulesByChannel = new Dictionary<int, CasmRule> { [9] = casmRule };
        var mappedOn = PackPlaybackMessage(noteOn, noteIndex, mappedNotePitches,
            rulesByChannel, new AcmpChord(0, 0));
        var activeRemap = GetActiveNoteRemaps(mappedNotePitches, rulesByChannel,
            new AcmpChord(7, 0)).Single();
        mappedNotePitches[notePair] = activeRemap.NewPitch;
        var mappedOff = PackPlaybackMessage(noteOff, noteIndex, mappedNotePitches,
            rulesByChannel, new AcmpChord(7, 0));
        if (((mappedOn >> 8) & 0x7f) != 60 ||
            activeRemap.PreviousPitch != 60 || activeRemap.NewPitch != 67 ||
            ((mappedOff >> 8) & 0x7f) != 67)
            throw new InvalidOperationException("Autoteste falhou: transposição imediata CASM de nota ativa.");

        var schedule = BuildSchedule(document);
        var eventAt96 = schedule.FirstOrDefault(item => item.Event.Tick == 96);
        if (eventAt96 is null || Math.Abs(eventAt96.Microseconds - 100_000) > 0.1)
            throw new InvalidOperationException("Autoteste de reprodução falhou: conversão de tempo MIDI.");
        if (Math.Abs(MicrosecondsAtTick(document, 96) - eventAt96.Microseconds) > 0.1)
            throw new InvalidOperationException("Autoteste de reprodução falhou: cálculo do início de seção.");
        var endMarkerDocument = new MidiDocument
        {
            Format = 0,
            Division = 480,
            Tracks =
            [
                new MidiTrack
                {
                    Index = 0,
                    Events = [new MidiEvent { Tick = 240, Kind = "meta", MetaType = 0x2f, Data = [] }],
                    Notes = []
                }
            ]
        };
        if (PlaybackEndTick(endMarkerDocument) != 240)
            throw new InvalidOperationException("Autoteste de reprodução falhou: fim do arquivo considera eventos meta.");
        var sectionEvents = SelectEvents(schedule, 48, 96, MicrosecondsAtTick(document, 48),
            endExclusive: true);
        if (sectionEvents.Count == 0 || sectionEvents.Any(item => item.Event.Tick < 48 || item.Event.Tick >= 96) ||
            Math.Abs(sectionEvents[0].Microseconds) > 0.1)
            throw new InvalidOperationException("Autoteste de reprodução falhou: isolamento e reinício de seção.");
        var twoTrackSchedule = new List<ScheduledMidiEvent>
        {
            new(0, new MidiEvent { Tick = 0, Kind = "channel", Status = 0x90, Data = [60, 90] }, 0),
            new(1, new MidiEvent { Tick = 10, Kind = "channel", Status = 0x91, Data = [64, 90] }, 0)
        };
        if (!FilterScheduleByTracks(twoTrackSchedule, new HashSet<int> { 1 })
                .Select(item => item.TrackIndex).SequenceEqual([1]))
            throw new InvalidOperationException("Autoteste falhou: seleção de faixas do reprodutor MIDI.");

        var patchTrack = new MidiTrack
        {
            Index = 0,
            Events =
            [
                new MidiEvent { Tick = 0, Order = 0, Kind = "channel", Status = 0xb9, Data = [0, 62] },
                new MidiEvent { Tick = 1, Order = 1, Kind = "channel", Status = 0xb9, Data = [32, 1] },
                new MidiEvent { Tick = 2, Order = 2, Kind = "channel", Status = 0xc9, Data = [30] },
                new MidiEvent { Tick = 50, Order = 3, Kind = "channel", Status = 0x99, Data = [60, 100] }
            ],
            Notes = []
        };
        var patchDocument = new MidiDocument { Format = 0, Division = 480, Tracks = [patchTrack] };
        var patchSchedule = BuildSchedule(patchDocument);
        var patchEvents = SelectEvents(patchSchedule, 48, 96,
            MicrosecondsAtTick(patchDocument, 48), endExclusive: true, restoreVoiceState: true);
        if (patchEvents.Count != 4 ||
            !patchEvents.Take(3).Select(item => item.Event.Status & 0xf0)
                .SequenceEqual(new[] { 0xb0, 0xb0, 0xc0 }) ||
            !patchEvents.Take(3).All(item => (item.Event.Status & 0x0f) == 9 &&
                item.Event.Tick == 48 && Math.Abs(item.Microseconds) < 0.1 &&
                IsVoiceSelectionEvent(item.Event)) ||
            IsVoiceSelectionEvent(patchEvents[3].Event) ||
            !patchEvents[0].Event.Data.SequenceEqual(new byte[] { 0, 62 }) ||
            !patchEvents[1].Event.Data.SequenceEqual(new byte[] { 32, 1 }) ||
            !patchEvents[2].Event.Data.SequenceEqual(new byte[] { 30 }))
            throw new InvalidOperationException("Autoteste de reprodução falhou: restauração de banco e timbre.");
        var overriddenSchedule = ApplyTrackProgramOverrides(patchSchedule, patchDocument,
            new Dictionary<int, int> { [0] = 41 });
        var overriddenPrograms = overriddenSchedule.Where(item =>
            item.TrackIndex == 0 && (item.Event.Status & 0xf0) == 0xc0).ToArray();
        var overriddenBanks = overriddenSchedule.Where(item =>
            item.TrackIndex == 0 && (item.Event.Status & 0xf0) == 0xb0 &&
            item.Event.Data.Length > 0 && item.Event.Data[0] is 0 or 32);
        var seekOverride = SelectEvents(overriddenSchedule, 48, 96,
            MicrosecondsAtTick(patchDocument, 48), endExclusive: true, restoreVoiceState: true);
        if (overriddenPrograms.Length != 1 ||
            overriddenPrograms[0].Event.Data[0] != 41 ||
            overriddenBanks.Count() != 2 ||
            overriddenBanks.Any(item => item.Event.Data[1] != 0) ||
            seekOverride.FirstOrDefault(item => (item.Event.Status & 0xf0) == 0xc0)
                ?.Event.Data[0] != 41)
            throw new InvalidOperationException("Autoteste falhou: timbre GM por faixa, incluindo busca.");
    }

    private static List<ScheduledMidiEvent> SelectEvents(List<ScheduledMidiEvent> schedule,
        long startTick, long endTick, double startMicroseconds, bool endExclusive,
        bool restoreVoiceState = false)
    {
        var events = schedule.Where(item => item.Event.Tick >= startTick &&
                (!endExclusive || item.Event.Tick < endTick))
            .ToList();
        foreach (var item in events)
            item.Microseconds -= startMicroseconds;
        if (restoreVoiceState && startTick > 0)
            events.InsertRange(0, BuildVoiceState(schedule, startTick));
        return events;
    }

    private static List<ScheduledMidiEvent> FilterScheduleByTracks(
        IEnumerable<ScheduledMidiEvent> schedule, IReadOnlySet<int>? selectedTracks) =>
        schedule.Where(item => selectedTracks is null || selectedTracks.Contains(item.TrackIndex))
            .ToList();

    private static List<ScheduledMidiEvent> ApplyTrackProgramOverrides(
        List<ScheduledMidiEvent> schedule, MidiDocument document,
        IReadOnlyDictionary<int, int>? overrides)
    {
        if (overrides is not { Count: > 0 })
            return schedule;

        var activeOverrides = overrides.Where(pair =>
            pair.Key >= 0 && pair.Key < document.Tracks.Count)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        if (activeOverrides.Count == 0)
            return schedule;

        var result = schedule.Where(item =>
        {
            if (!activeOverrides.ContainsKey(item.TrackIndex))
                return true;

            var midiEvent = item.Event;
            var command = midiEvent.Status & 0xf0;
            return command != 0xc0 &&
                !(command == 0xb0 && midiEvent.Data.Length > 0 &&
                  midiEvent.Data[0] is 0 or 32);
        }).ToList();

        foreach (var (trackIndex, program) in activeOverrides)
        {
            if (program is < 0 or > 127)
                throw new ArgumentOutOfRangeException(nameof(overrides),
                    "O programa GM deve ficar entre 0 e 127.");
            var track = document.Tracks[trackIndex];
            var channels = track.Events.Where(item => item.Kind == "channel")
                .Select(item => item.Status & 0x0f).Distinct();
            foreach (var channel in channels)
            {
                var resetMsb = new MidiEvent
                {
                    Tick = 0,
                    Order = int.MinValue + trackIndex * 3,
                    Kind = "channel",
                    Status = 0xb0 | channel,
                    Data = [0, 0]
                };
                var resetLsb = new MidiEvent
                {
                    Tick = 0,
                    Order = int.MinValue + trackIndex * 3 + 1,
                    Kind = "channel",
                    Status = 0xb0 | channel,
                    Data = [32, 0]
                };
                var programChange = new MidiEvent
                {
                    Tick = 0,
                    Order = int.MinValue + trackIndex * 3 + 2,
                    Kind = "channel",
                    Status = 0xc0 | channel,
                    Data = [(byte)program]
                };
                result.Add(new ScheduledMidiEvent(trackIndex, resetMsb, 0));
                result.Add(new ScheduledMidiEvent(trackIndex, resetLsb, 0));
                result.Add(new ScheduledMidiEvent(trackIndex, programChange, 0));
            }
        }

        return result.OrderBy(item => item.Event.Tick)
            .ThenBy(item => item.TrackIndex)
            .ThenBy(item => item.Event.Order)
            .ToList();
    }

    private static List<ScheduledMidiEvent> BuildVoiceState(
        List<ScheduledMidiEvent> schedule, long startTick)
    {
        var bankMsb = new ScheduledMidiEvent?[16];
        var bankLsb = new ScheduledMidiEvent?[16];
        var programs = new ScheduledMidiEvent?[16];
        foreach (var item in schedule)
        {
            if (item.Event.Tick >= startTick)
                break;
            var midiEvent = item.Event;
            var command = midiEvent.Status & 0xf0;
            var channel = midiEvent.Status & 0x0f;
            if (command == 0xb0 && midiEvent.Data.Length >= 2)
            {
                if (midiEvent.Data[0] == 0)
                    bankMsb[channel] = item;
                else if (midiEvent.Data[0] == 32)
                    bankLsb[channel] = item;
            }
            else if (command == 0xc0 && midiEvent.Data.Length >= 1)
            {
                programs[channel] = item;
            }
        }

        var stateEvents = new List<ScheduledMidiEvent>();
        for (var channel = 0; channel < 16; channel++)
        {
            Add(bankMsb[channel]);
            Add(bankLsb[channel]);
            Add(programs[channel]);
        }
        return stateEvents;

        void Add(ScheduledMidiEvent? source)
        {
            if (source is null)
                return;
            var original = source.Event;
            stateEvents.Add(new ScheduledMidiEvent(source.TrackIndex, new MidiEvent
            {
                Tick = startTick,
                Order = stateEvents.Count,
                Kind = original.Kind,
                Status = original.Status,
                Data = original.Data.ToArray()
            }, 0));
        }
    }

    private static List<ScheduledMidiEvent> BuildSchedule(MidiDocument document)
    {
        var channelEvents = document.Tracks
            .SelectMany(track => track.Events
                .Where(midiEvent => midiEvent.Kind == "channel")
                .Select(midiEvent => new ScheduledMidiEvent(track.Index, midiEvent, 0)))
            .OrderBy(item => item.Event.Tick)
            .ThenBy(item => item.TrackIndex)
            .ThenBy(item => item.Event.Order)
            .ToList();

        var tempos = document.Tracks
            .SelectMany(track => track.Events
                .Where(midiEvent => midiEvent.Kind == "meta" && midiEvent.MetaType == 0x51 && midiEvent.Data.Length == 3)
                .Select(midiEvent => new TempoChange(track.Index, midiEvent)))
            .OrderBy(item => item.Event.Tick)
            .ThenBy(item => item.TrackIndex)
            .ThenBy(item => item.Event.Order)
            .ToList();

        var tempoIndex = 0;
        long lastTick = 0;
        double elapsedMicroseconds = 0;
        var microsecondsPerQuarter = 500_000;

        foreach (var item in channelEvents)
        {
            while (tempoIndex < tempos.Count && tempos[tempoIndex].Event.Tick <= item.Event.Tick)
            {
                var change = tempos[tempoIndex++].Event;
                elapsedMicroseconds += (change.Tick - lastTick) * (double)microsecondsPerQuarter / document.Division;
                lastTick = change.Tick;
                microsecondsPerQuarter = (change.Data[0] << 16) | (change.Data[1] << 8) | change.Data[2];
                if (microsecondsPerQuarter == 0)
                    microsecondsPerQuarter = 500_000;
            }

            elapsedMicroseconds += (item.Event.Tick - lastTick) * (double)microsecondsPerQuarter / document.Division;
            lastTick = item.Event.Tick;
            item.Microseconds = elapsedMicroseconds;
        }

        return channelEvents;
    }

    private static double MicrosecondsAtTick(MidiDocument document, long tick)
    {
        var tempos = document.Tracks
            .SelectMany(track => track.Events
                .Where(midiEvent => midiEvent.Kind == "meta" && midiEvent.MetaType == 0x51 &&
                    midiEvent.Data.Length == 3)
                .Select(midiEvent => new TempoChange(track.Index, midiEvent)))
            .Where(change => change.Event.Tick <= tick)
            .OrderBy(change => change.Event.Tick)
            .ThenBy(change => change.TrackIndex)
            .ThenBy(change => change.Event.Order);
        var elapsedMicroseconds = 0d;
        long lastTick = 0;
        var microsecondsPerQuarter = 500_000;
        foreach (var change in tempos)
        {
            elapsedMicroseconds += (change.Event.Tick - lastTick) *
                (double)microsecondsPerQuarter / document.Division;
            lastTick = change.Event.Tick;
            microsecondsPerQuarter = (change.Event.Data[0] << 16) |
                (change.Event.Data[1] << 8) | change.Event.Data[2];
            if (microsecondsPerQuarter == 0)
                microsecondsPerQuarter = 500_000;
        }
        elapsedMicroseconds += (tick - lastTick) * (double)microsecondsPerQuarter / document.Division;
        return elapsedMicroseconds;
    }

    private static Dictionary<MidiEvent, NotePair> BuildNotePairIndex(MidiDocument document)
    {
        var index = new Dictionary<MidiEvent, NotePair>();
        foreach (var note in document.Tracks.SelectMany(track => track.Notes))
        {
            index[note.Start] = note;
            index[note.End] = note;
        }

        return index;
    }

    private void PlayWorker(List<ScheduledMidiEvent> events, long startTick, long endTick,
        PlaybackClock clock, IReadOnlyDictionary<MidiEvent, NotePair> notePairs,
        IReadOnlyDictionary<int, CasmRule> rulesByChannel, bool loop)
    {
        var mappedNotes = new Dictionary<NotePair, int>();
        var activeChord = Volatile.Read(ref _acmpChord);
        try
        {
            while (!_stopRequested && LastError is null)
            {
                clock.SetPosition(startTick);
                Interlocked.Exchange(ref _currentTick, startTick);
                foreach (var item in events)
                {
                    if (_stopRequested)
                        break;
                    if (!WaitWhilePaused(mappedNotes))
                        break;

                    while (!_stopRequested && LastError is null)
                    {
                        if (!WaitWhilePaused(mappedNotes))
                            break;
                        ApplyPendingAcmpChord(ref activeChord, mappedNotes, rulesByChannel);
                        if (_stopRequested || LastError is not null)
                            break;
                        var currentTick = clock.PositionTick;
                        Interlocked.Exchange(ref _currentTick, (long)currentTick);
                        if (currentTick >= item.Event.Tick)
                            break;
                        _stopSignal.WaitOne(clock.DelayUntil(item.Event.Tick));
                    }
                    if (_stopRequested || LastError is not null)
                        break;

                    Interlocked.Exchange(ref _currentTick, item.Event.Tick);
                    var midiEvent = item.Event;
                    var channel = midiEvent.Status & 0x0f;
                    var isVoiceSelection = IsVoiceSelectionEvent(midiEvent);
                    if (!Volatile.Read(ref _channelFilter).Allows(channel) && !isVoiceSelection)
                        continue;
                    var packedMessage = PackPlaybackMessage(midiEvent, notePairs, mappedNotes,
                        rulesByChannel, Volatile.Read(ref _acmpChord));
                    lock (_outputLock)
                    {
                        if (_stopRequested || _outputHandle == IntPtr.Zero)
                            break;
                        if (!Volatile.Read(ref _channelFilter).Allows(channel) && !isVoiceSelection)
                            continue;
                        var result = midiOutShortMsg(_outputHandle, packedMessage);
                        if (result != 0)
                        {
                            LastError = GetErrorText(result);
                            break;
                        }
                    }
                    if (LastError is not null)
                        break;
                }

                if (_stopRequested || LastError is not null)
                    break;

                while (!_stopRequested && LastError is null && clock.PositionTick < endTick)
                {
                    if (!WaitWhilePaused(mappedNotes))
                        break;
                    ApplyPendingAcmpChord(ref activeChord, mappedNotes, rulesByChannel);
                    if (_stopRequested || LastError is not null)
                        break;
                    Interlocked.Exchange(ref _currentTick, (long)clock.PositionTick);
                    _stopSignal.WaitOne(clock.DelayUntil(endTick));
                }
                if (_stopRequested || LastError is not null)
                    break;

                Interlocked.Exchange(ref _currentTick, endTick);
                SendAllNotesOff(mappedNotes);
                mappedNotes.Clear();
                activeChord = Volatile.Read(ref _acmpChord);
                if (!loop)
                    break;
            }
        }
        finally
        {
            _isPaused = false;
            _resumePlaybackSignal.Set();
            Volatile.Write(ref _playbackClock, null);
            SendNoteCleanupMessages(mappedNotes, Enumerable.Range(0, 16));
            mappedNotes.Clear();
            lock (_outputLock)
            {
                if (_outputHandle != IntPtr.Zero)
                {
                    var result = midiOutReset(_outputHandle);
                    if (result != 0)
                        LastError ??= GetErrorText(result);
                }
            }
            _isPlaying = false;
        }
    }

    private bool WaitWhilePaused(Dictionary<NotePair, int> mappedNotes)
    {
        if (!_isPaused)
            return !_stopRequested;

        lock (_outputLock)
        {
            if (_outputHandle != IntPtr.Zero)
            {
                var activeChannels = mappedNotes.Keys.Select(note => note.Channel).Distinct().ToArray();
                foreach (var (note, pitch) in mappedNotes)
                    CheckWorkerResult(midiOutShortMsg(_outputHandle,
                        PackNoteOffMessage(note.Channel, pitch)));
                foreach (var channel in activeChannels)
                    CheckWorkerResult(midiOutShortMsg(_outputHandle,
                        PackControllerMessage(channel, 64, 0)));
            }
        }

        while (_isPaused && !_stopRequested && LastError is null)
            _resumePlaybackSignal.Wait(20);

        if (_stopRequested || LastError is not null)
            return false;

        lock (_outputLock)
        {
            if (_outputHandle == IntPtr.Zero)
                return false;
            foreach (var (note, pitch) in mappedNotes)
            {
                if (!Volatile.Read(ref _channelFilter).Allows(note.Channel))
                    continue;
                var message = 0x90u | (uint)note.Channel | (uint)pitch << 8 |
                    (uint)note.Velocity << 16;
                CheckWorkerResult(midiOutShortMsg(_outputHandle, message));
            }
        }
        return true;
    }

    private void CheckWorkerResult(uint result)
    {
        if (result != 0)
            LastError = GetErrorText(result);
    }

    private void ApplyPendingAcmpChord(ref AcmpChord? activeChord,
        Dictionary<NotePair, int> mappedNotes,
        IReadOnlyDictionary<int, CasmRule> rulesByChannel)
    {
        var nextChord = Volatile.Read(ref _acmpChord);
        if (Equals(activeChord, nextChord))
            return;

        foreach (var remap in GetActiveNoteRemaps(mappedNotes, rulesByChannel, nextChord))
        {
            if (_stopRequested)
                return;
            var channel = remap.Note.Channel;
            if (!Volatile.Read(ref _channelFilter).Allows(channel))
                continue;

            var noteOff = 0x80u | (uint)channel | (uint)remap.PreviousPitch << 8;
            var noteOn = 0x90u | (uint)channel | (uint)remap.NewPitch << 8 |
                (uint)remap.Note.Velocity << 16;
            lock (_outputLock)
            {
                if (_stopRequested || _outputHandle == IntPtr.Zero)
                    return;
                var result = midiOutShortMsg(_outputHandle, noteOff);
                if (result == 0)
                    result = midiOutShortMsg(_outputHandle, noteOn);
                if (result != 0)
                {
                    LastError = GetErrorText(result);
                    return;
                }
            }
            mappedNotes[remap.Note] = remap.NewPitch;
        }

        activeChord = nextChord;
    }

    private static List<ActiveNoteRemap> GetActiveNoteRemaps(
        IReadOnlyDictionary<NotePair, int> activeNotes,
        IReadOnlyDictionary<int, CasmRule> rulesByChannel,
        AcmpChord? chord)
    {
        if (chord is null)
            return [];

        var remaps = new List<ActiveNoteRemap>();
        foreach (var (note, previousPitch) in activeNotes)
        {
            if (!rulesByChannel.TryGetValue(note.Channel, out var rule))
                continue;
            var nextPitch = MidiCodec.MapCasmPitch(note.Pitch, rule, chord);
            if (nextPitch != previousPitch)
                remaps.Add(new ActiveNoteRemap(note, previousPitch, nextPitch));
        }
        return remaps;
    }

    private static uint PackPlaybackMessage(MidiEvent midiEvent,
        IReadOnlyDictionary<MidiEvent, NotePair> notePairs,
        Dictionary<NotePair, int> mappedNotes,
        IReadOnlyDictionary<int, CasmRule> rulesByChannel,
        AcmpChord? chord)
    {
        var pitch = -1;
        if ((midiEvent.Status & 0xf0) is 0x80 or 0x90 &&
            midiEvent.Data.Length >= 2 &&
            notePairs.TryGetValue(midiEvent, out var note))
        {
            var isNoteOn = (midiEvent.Status & 0xf0) == 0x90 && midiEvent.Data[1] > 0;
            if (isNoteOn)
            {
                pitch = note.Pitch;
                if (chord is not null && rulesByChannel.TryGetValue(note.Channel, out var rule))
                    pitch = MidiCodec.MapCasmPitch(note.Pitch, rule, chord);
                mappedNotes[note] = pitch;
            }
            else if (!mappedNotes.Remove(note, out pitch))
            {
                pitch = note.Pitch;
            }
        }

        return (uint)midiEvent.Status |
            (uint)(pitch >= 0 ? pitch : midiEvent.Data[0]) << 8 |
            (midiEvent.Data.Length > 1 ? (uint)midiEvent.Data[1] << 16 : 0);
    }

    private void SendAllNotesOff(IReadOnlyDictionary<NotePair, int> activeNotes)
    {
        var filter = Volatile.Read(ref _channelFilter);
        var allowedChannels = Enumerable.Range(0, 16).Where(filter.Allows);
        SendNoteCleanupMessages(activeNotes, allowedChannels);
    }

    private void SendNoteCleanupMessages(
        IEnumerable<KeyValuePair<NotePair, int>> activeNotes, IEnumerable<int> resetChannels)
    {
        var messages = BuildNoteCleanupMessages(activeNotes, resetChannels);
        lock (_outputLock)
        {
            if (_outputHandle != IntPtr.Zero)
                SendMessages(messages);
        }
    }

    private void SendMessages(IEnumerable<uint> messages)
    {
        foreach (var message in messages)
        {
            if (_outputHandle == IntPtr.Zero)
                return;
            var result = midiOutShortMsg(_outputHandle, message);
            if (result != 0)
                LastError ??= GetErrorText(result);
        }
    }

    private static long PlaybackEndTick(MidiDocument document) =>
        document.Tracks.SelectMany(track => track.Events)
            .Select(midiEvent => midiEvent.Tick)
            .DefaultIfEmpty(0)
            .Max();

    private static bool IsVoiceSelectionEvent(MidiEvent midiEvent)
    {
        var command = midiEvent.Status & 0xf0;
        return command == 0xc0 ||
            command == 0xb0 && midiEvent.Data.Length >= 2 && midiEvent.Data[0] is 0 or 32;
    }

    private sealed class PlaybackClock(long startTick, double bpm, int division)
    {
        private readonly object _sync = new();
        private double _positionTick = startTick;
        private double _bpm = bpm;
        private long _lastTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        private bool _paused;

        public double PositionTick
        {
            get
            {
                lock (_sync)
                {
                    Advance();
                    return _positionTick;
                }
            }
        }

        public void SetBpm(double bpm)
        {
            lock (_sync)
            {
                Advance();
                _bpm = bpm;
            }
        }

        public void SetPaused(bool paused)
        {
            lock (_sync)
            {
                if (_paused == paused)
                    return;
                if (paused)
                    Advance();
                _paused = paused;
                _lastTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            }
        }

        public void SetPosition(long tick)
        {
            lock (_sync)
            {
                _positionTick = tick;
                _lastTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            }
        }

        public int DelayUntil(long tick)
        {
            lock (_sync)
            {
                Advance();
                if (_positionTick >= tick)
                    return 1;
                var milliseconds = (tick - _positionTick) * 60_000d / (_bpm * division);
                return (int)Math.Clamp(Math.Ceiling(milliseconds), 1, 20);
            }
        }

        private void Advance()
        {
            if (_paused)
                return;
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var elapsedSeconds = (now - _lastTimestamp) /
                (double)System.Diagnostics.Stopwatch.Frequency;
            _positionTick += elapsedSeconds * _bpm * division / 60d;
            _lastTimestamp = now;
        }
    }

    private static string GetErrorText(uint result)
    {
        var message = new StringBuilder(256);
        if (midiOutGetErrorText(result, message, (uint)message.Capacity) == 0 && message.Length > 0)
            return message.ToString();
        return $"Erro MIDI do Windows ({result}).";
    }

    private static void CheckResult(uint result)
    {
        if (result != 0)
            throw new InvalidOperationException(GetErrorText(result));
    }

    public void Dispose()
    {
        Stop();
        lock (_outputLock)
        {
            if (_outputHandle != IntPtr.Zero)
            {
                midiOutReset(_outputHandle);
                midiOutClose(_outputHandle);
                _outputHandle = IntPtr.Zero;
            }
        }
        _stopSignal.Dispose();
        _resumePlaybackSignal.Dispose();
    }

    private sealed class ScheduledMidiEvent(int trackIndex, MidiEvent midiEvent, double microseconds)
    {
        public int TrackIndex { get; } = trackIndex;
        public MidiEvent Event { get; } = midiEvent;
        public double Microseconds { get; set; } = microseconds;
    }

    private sealed record ActiveNoteRemap(NotePair Note, int PreviousPitch, int NewPitch);

    private sealed class TempoChange(int trackIndex, MidiEvent midiEvent)
    {
        public int TrackIndex { get; } = trackIndex;
        public MidiEvent Event { get; } = midiEvent;
    }

    private sealed record ChannelFilter(HashSet<int> Solo, HashSet<int> Muted)
    {
        public bool Allows(int channel) =>
            !Muted.Contains(channel) && (Solo.Count == 0 || Solo.Contains(channel));
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MidiOutCaps
    {
        public ushort ManufacturerId;
        public ushort ProductId;
        public uint DriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ProductName;
        public ushort Technology;
        public ushort Voices;
        public ushort Notes;
        public ushort ChannelMask;
        public uint Support;
    }

    [DllImport("winmm.dll", EntryPoint = "midiOutGetNumDevs")]
    private static extern uint midiOutGetNumDevs();

    [DllImport("winmm.dll", EntryPoint = "midiOutGetDevCapsW", CharSet = CharSet.Unicode)]
    private static extern uint midiOutGetDevCaps(UIntPtr deviceId, out MidiOutCaps caps, uint size);

    [DllImport("winmm.dll", EntryPoint = "midiOutOpen")]
    private static extern uint midiOutOpen(out IntPtr handle, uint deviceId, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll", EntryPoint = "midiOutShortMsg")]
    private static extern uint midiOutShortMsg(IntPtr handle, uint message);

    [DllImport("winmm.dll", EntryPoint = "midiOutReset")]
    private static extern uint midiOutReset(IntPtr handle);

    [DllImport("winmm.dll", EntryPoint = "midiOutClose")]
    private static extern uint midiOutClose(IntPtr handle);

    [DllImport("winmm.dll", EntryPoint = "midiOutGetErrorTextW", CharSet = CharSet.Unicode)]
    private static extern uint midiOutGetErrorText(uint error, StringBuilder message, uint size);
}

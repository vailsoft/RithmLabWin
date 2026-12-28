using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace RithmLab;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
        {
            MidiCodec.RunSelfTest();
            IncomingPatchTracker.RunSelfTest();
            AudioMeterMath.RunSelfTest();
            MainForm.RunBpmWheelSelfTest();
            MainForm.RunMidiConnectionIndicatorSelfTest();
            return;
        }
        if (args.Contains("--midi-player-self-test", StringComparer.OrdinalIgnoreCase))
        {
            ApplicationConfiguration.Initialize();
            MidiPlayerForm.RunSelfTest();
            return;
        }

        ApplicationConfiguration.Initialize();
        var initialPath = args.FirstOrDefault(argument => !argument.StartsWith("--", StringComparison.Ordinal));
        Application.Run(new MainForm(initialPath));
    }
}

internal sealed class MidiEvent
{
    public long Tick { get; set; }
    public int Order { get; set; }
    public string Kind { get; init; } = "";
    public int Status { get; init; }
    public int MetaType { get; init; }
    public byte[] Data { get; set; } = [];
}

internal sealed class NotePair
{
    public required MidiEvent Start { get; init; }
    public required MidiEvent End { get; init; }
    public int Channel { get; init; }
    public int TrackIndex { get; init; }
    public int Pitch { get; set; }
    public int Velocity { get; set; }
    public long StartTick { get; set; }
    public long Duration { get; set; }
}

internal sealed class MidiTrack
{
    public int Index { get; init; }
    public required List<MidiEvent> Events { get; init; }
    public required List<NotePair> Notes { get; set; }
}

internal sealed class MidiDocument
{
    public int Format { get; init; }
    public int Division { get; init; }
    public required List<MidiTrack> Tracks { get; init; }
    public byte[] TrailingData { get; init; } = [];
}

internal sealed record AcmpChord(int Root, int ChordType);

internal sealed record CasmZone(int Ntr, int NttByte, int HighKey, int NoteLow, int NoteHigh)
{
    public int Ntt => NttByte & 0x7f;
    public bool IsBass => (NttByte & 0x80) != 0;
}

internal sealed record CasmRule(int SourceChannel, int SourceRoot, int SourceChordType,
    int LowMiddle, int HighMiddle, IReadOnlyList<CasmZone> Zones)
{
    public CasmZone ZoneFor(int pitch) =>
        pitch < LowMiddle ? Zones[0] : pitch > HighMiddle ? Zones[2] : Zones[1];
}

internal sealed record NoteCopy(int Pitch, long RelativeStart, long Duration, int Velocity);
internal sealed record RecordedNote(int Pitch, int Velocity, long StartTick, long Duration);
internal sealed record NoteDuplicationPlan(IReadOnlyList<NoteCopy> Notes, int Clipped, int Skipped);

internal sealed class ChannelInfo(int number)
{
    public int Number { get; } = number;
    public string Name { get; set; } = "";
    public int Volume { get; set; } = 100;
    public int Pan { get; set; } = 64;
    public int Reverb { get; set; } = 40;
    public int Dsp { get; set; }
    public HashSet<int> AutomatedControllers { get; } = [];
    public bool IsSolo { get; set; }
    public bool IsMuted { get; set; }
    public List<NotePair> Notes { get; } = [];
    public HashSet<int> TrackIndices { get; } = [];
    public HashSet<string> TrackNames { get; } = [];
}

internal sealed class StyleSection(string key, string group, string name)
{
    public string Key { get; } = key;
    public string Group { get; } = group;
    public string Name { get; } = name;
    public long StartTick { get; set; }
    public long EndTick { get; set; }
    public bool IsAvailable { get; set; }
}

internal static class MidiCodec
{
    private const int MaxFileBytes = 128 * 1024 * 1024;
    private const int MaxTrackBytes = 64 * 1024 * 1024;
    private static readonly string[] PitchClassNames =
        ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
    private static readonly string[] AcmpChordSuffixes =
    [
        "", "6", "maj7", "maj7#11", "maj9", "maj7(9)", "maj6(9)", "aug",
        "m", "m6", "m7", "m7b5", "m9", "m7(9)", "m7(11)", "mMaj7", "mMaj7(9)",
        "dim", "dim7", "7", "7sus4", "7b5", "7(9)", "7#11", "7(13)", "7b9",
        "7b13", "7#9", "maj7aug", "7aug", "1+8", "1+5", "sus4", "1+2+5"
    ];
    private static readonly int[][] CasmChordIntervals =
    [
        [0, 4, 7], [0, 4, 7, 9], [0, 4, 7, 11], [0, 4, 6, 7, 11],
        [0, 2, 4, 7, 11], [0, 2, 4, 7, 11], [0, 2, 4, 7, 9], [0, 4, 8],
        [0, 3, 7], [0, 3, 7, 9], [0, 3, 7, 10], [0, 3, 6, 10],
        [0, 2, 3, 7, 10], [0, 2, 3, 7, 10], [0, 3, 5, 7, 10],
        [0, 3, 7, 11], [0, 2, 3, 7, 11], [0, 3, 6], [0, 3, 6, 9],
        [0, 4, 7, 10], [0, 5, 7, 10], [0, 4, 6, 10], [0, 2, 4, 7, 10],
        [0, 4, 6, 7, 10], [0, 4, 7, 9, 10], [0, 1, 4, 7, 10],
        [0, 4, 7, 8, 10], [0, 3, 4, 7, 10], [0, 4, 8, 11],
        [0, 4, 8, 10], [0], [0, 7], [0, 5, 7], [0, 2, 7]
    ];
    private static readonly Dictionary<int, int[]> CasmScales = new()
    {
        [3] = [0, 2, 3, 5, 7, 9, 11],
        [4] = [0, 2, 3, 5, 7, 9, 11],
        [5] = [0, 2, 3, 5, 7, 8, 11],
        [6] = [0, 2, 3, 5, 7, 8, 11],
        [7] = [0, 2, 3, 5, 7, 8, 10],
        [8] = [0, 2, 3, 5, 7, 8, 10],
        [9] = [0, 2, 3, 5, 7, 9, 10],
        [10] = [0, 2, 3, 5, 7, 9, 10]
    };

    public static MidiDocument CreateNewStyle(int bpm) =>
        CreateNewStyle(bpm, 4, 4);

    public static MidiDocument CreateNewStyle(int bpm, int numerator, int denominator)
    {
        if (bpm is < 30 or > 300)
            throw new ArgumentOutOfRangeException(nameof(bpm), "O BPM deve ficar entre 30 e 300.");
        if (numerator is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(numerator),
                "O numerador do compasso deve ficar entre 1 e 32.");
        if (!IsValidMidiDenominator(denominator))
            throw new ArgumentOutOfRangeException(nameof(denominator),
                "Use um denominador MIDI válido: 1, 2, 4, 8, 16 ou 32.");

        const int division = 1920;
        var denominatorPower = MidiDenominatorPower(denominator);
        var barTicks = (long)division * numerator * 4 / (1L << denominatorPower);
        var events = new List<MidiEvent>();
        var order = 0;

        events.Add(new MidiEvent
        {
            Tick = 0,
            Order = order++,
            Kind = "meta",
            MetaType = 0x03,
            Data = Encoding.Latin1.GetBytes("Novo ritmo")
        });
        events.Add(new MidiEvent
        {
            Tick = 0,
            Order = order++,
            Kind = "meta",
            MetaType = 0x06,
            Data = Encoding.Latin1.GetBytes("SFF2")
        });
        events.Add(new MidiEvent
        {
            Tick = 0,
            Order = order++,
            Kind = "meta",
            MetaType = 0x58,
            Data =
            [
                (byte)numerator,
                (byte)MidiDenominatorPower(denominator),
                24,
                8
            ]
        });
        var microsecondsPerQuarter = (int)Math.Round(60_000_000d / bpm);
        events.Add(new MidiEvent
        {
            Tick = 0,
            Order = order++,
            Kind = "meta",
            MetaType = 0x51,
            Data =
            [
                (byte)((microsecondsPerQuarter >> 16) & 0xff),
                (byte)((microsecondsPerQuarter >> 8) & 0xff),
                (byte)(microsecondsPerQuarter & 0xff)
            ]
        });

        foreach (var channel in Enumerable.Range(8, 8))
        {
            events.Add(new MidiEvent
            {
                Tick = 0,
                Order = order++,
                Kind = "channel",
                Status = 0xb0 | channel,
                Data = [0, 0]
            });
            events.Add(new MidiEvent
            {
                Tick = 0,
                Order = order++,
                Kind = "channel",
                Status = 0xb0 | channel,
                Data = [32, 0]
            });
            events.Add(new MidiEvent
            {
                Tick = 0,
                Order = order++,
                Kind = "channel",
                Status = 0xc0 | channel,
                Data = [0]
            });
            events.Add(new MidiEvent
            {
                Tick = 0,
                Order = order++,
                Kind = "channel",
                Status = 0xb0 | channel,
                Data = [7, 100]
            });
        }

        events.Add(new MidiEvent
        {
            Tick = barTicks,
            Order = order++,
            Kind = "meta",
            MetaType = 0x2f,
            Data = []
        });

        var track = new MidiTrack
        {
            Index = 0,
            Events = events,
            Notes = []
        };
        track.Notes = PairNotes(track);

        return new MidiDocument
        {
            Format = 0,
            Division = division,
            Tracks = [track],
            TrailingData = []
        };
    }

    public static MidiDocument Parse(byte[] bytes)
    {
        if (bytes.Length > MaxFileBytes)
            throw new InvalidDataException("O arquivo excede o limite de 128 MB.");
        if (bytes.Length < 14 || ReadAscii(bytes, 0, 4) != "MThd")
            throw new InvalidDataException("O arquivo não contém um cabeçalho MIDI padrão (MThd).");

        var headerLength = ReadUInt32(bytes, 4);
        if (headerLength < 6 || headerLength > bytes.Length - 8)
            throw new InvalidDataException("Cabeçalho MIDI inválido.");

        var format = ReadUInt16(bytes, 8);
        var trackCount = ReadUInt16(bytes, 10);
        var division = ReadUInt16(bytes, 12);
        if (format > 2 || trackCount == 0)
            throw new InvalidDataException("Formato ou quantidade de faixas MIDI inválidos.");
        if ((division & 0x8000) != 0 || division == 0)
            throw new InvalidDataException("A edição requer arquivos MIDI com resolução PPQN, não SMPTE.");

        var offset = checked(8 + (int)headerLength);
        var tracks = new List<MidiTrack>(trackCount);
        for (var index = 0; index < trackCount; index++)
        {
            if (offset > bytes.Length - 8 || ReadAscii(bytes, offset, 4) != "MTrk")
                throw new InvalidDataException("Não foi possível localizar uma faixa MIDI completa.");

            var length = ReadUInt32(bytes, offset + 4);
            offset += 8;
            if (length > MaxTrackBytes || length > bytes.Length - offset)
                throw new InvalidDataException("Uma faixa excede o tamanho permitido ou está incompleta.");

            tracks.Add(ParseTrack(bytes.AsSpan(offset, (int)length).ToArray(), index));
            offset += (int)length;
        }

        return new MidiDocument
        {
            Format = format,
            Division = division,
            Tracks = tracks,
            TrailingData = bytes.AsSpan(offset).ToArray()
        };
    }

    private static MidiTrack ParseTrack(byte[] bytes, int trackIndex)
    {
        var events = new List<MidiEvent>();
        var cursor = new Cursor(bytes);
        long tick = 0;
        var runningStatus = -1;
        var order = 0;

        while (!cursor.End)
        {
            tick = checked(tick + cursor.ReadVlq());
            if (cursor.End)
                throw new InvalidDataException("O arquivo terminou antes de um evento MIDI.");

            var status = cursor.ReadByte();
            if (status < 0x80)
            {
                if (runningStatus < 0)
                    throw new InvalidDataException("Evento MIDI sem status ou running status válido.");
                cursor.Position--;
                status = runningStatus;
            }

            if (status == 0xff)
            {
                runningStatus = -1;
                var type = cursor.ReadByte();
                var length = cursor.ReadVlq();
                events.Add(new MidiEvent
                {
                    Tick = tick,
                    Order = order++,
                    Kind = "meta",
                    MetaType = type,
                    Data = cursor.ReadBytes(length)
                });
                continue;
            }

            if (status is 0xf0 or 0xf7)
            {
                runningStatus = -1;
                var length = cursor.ReadVlq();
                events.Add(new MidiEvent
                {
                    Tick = tick,
                    Order = order++,
                    Kind = "sysex",
                    Status = status,
                    Data = cursor.ReadBytes(length)
                });
                continue;
            }

            if (status is < 0x80 or > 0xef)
                throw new InvalidDataException("A faixa contém um evento de sistema MIDI não suportado.");

            runningStatus = status;
            var command = status & 0xf0;
            var dataLength = command is 0xc0 or 0xd0 ? 1 : 2;
            events.Add(new MidiEvent
            {
                Tick = tick,
                Order = order++,
                Kind = "channel",
                Status = status,
                Data = cursor.ReadBytes(dataLength)
            });
        }

        var track = new MidiTrack { Index = trackIndex, Events = events, Notes = [] };
        track.Notes = PairNotes(track);
        return track;
    }

    private static List<NotePair> PairNotes(MidiTrack track)
    {
        var openNotes = new Dictionary<(int Channel, int Pitch), Queue<MidiEvent>>();
        var notes = new List<NotePair>();
        foreach (var midiEvent in track.Events)
        {
            if (midiEvent.Kind != "channel")
                continue;

            var command = midiEvent.Status & 0xf0;
            if (command is not (0x80 or 0x90) || midiEvent.Data.Length < 2)
                continue;

            var pitch = midiEvent.Data[0];
            var velocity = midiEvent.Data[1];
            var key = (midiEvent.Status & 0x0f, pitch);
            var isNoteOn = command == 0x90 && velocity > 0;
            if (isNoteOn)
            {
                if (!openNotes.TryGetValue(key, out var queue))
                    openNotes[key] = queue = new Queue<MidiEvent>();
                queue.Enqueue(midiEvent);
                continue;
            }

            if (!openNotes.TryGetValue(key, out var open) || open.Count == 0)
                continue;

            var start = open.Dequeue();
            notes.Add(new NotePair
            {
                Start = start,
                End = midiEvent,
                Channel = key.Item1,
                TrackIndex = track.Index,
                Pitch = start.Data[0],
                Velocity = start.Data[1],
                StartTick = start.Tick,
                Duration = Math.Max(1, midiEvent.Tick - start.Tick)
            });
        }

        return notes.OrderBy(note => note.StartTick).ThenBy(note => note.Start.Order).ToList();
    }

    public static List<NotePair> PairNotesForTrack(MidiTrack track) => PairNotes(track);

    public static bool IsStyleMarkerForSection(byte[] data, string sectionKey) =>
        MapStyleMarker(DecodeText(data))?.SectionKey == sectionKey;

    public static List<StyleSection> BuildSections(MidiDocument document)
    {
        var sections = new List<StyleSection>
        {
            new("I1", "INTRO", "INTRO 1"), new("I2", "INTRO", "INTRO 2"), new("I3", "INTRO", "INTRO 3"),
            new("MA", "MAIN", "MAIN A"), new("MB", "MAIN", "MAIN B"),
            new("MC", "MAIN", "MAIN C"), new("MD", "MAIN", "MAIN D"),
            new("FA", "FILL IN", "FILL A"), new("FB", "FILL IN", "FILL B"),
            new("FC", "FILL IN", "FILL C"), new("FD", "FILL IN", "FILL D"),
            new("BR", "BREAK", "BREAK"),
            new("E1", "ENDING", "ENDING 1"), new("E2", "ENDING", "ENDING 2"),
            new("E3", "ENDING", "ENDING 3")
        };
        var markers = new List<(long Tick, int TrackIndex, int Order, string Key, string? SectionKey, int SectionPriority)>();
        foreach (var track in document.Tracks)
        {
            foreach (var midiEvent in track.Events.Where(item =>
                         item.Kind == "meta" && item.MetaType == 0x06))
            {
                var marker = MapStyleMarker(DecodeText(midiEvent.Data));
                if (marker is { } mappedMarker)
                    markers.Add((midiEvent.Tick, track.Index, midiEvent.Order,
                        mappedMarker.MarkerKey, mappedMarker.SectionKey, mappedMarker.SectionPriority));
            }
        }

        markers = markers
            .GroupBy(marker => (marker.Tick, marker.Key))
            .Select(group => group.OrderByDescending(marker => marker.SectionPriority)
                .ThenBy(marker => marker.TrackIndex).ThenBy(marker => marker.Order).First())
            .OrderBy(marker => marker.Tick)
            .ThenBy(marker => marker.TrackIndex)
            .ThenBy(marker => marker.Order)
            .ToList();
        var fileEnd = document.Tracks.SelectMany(track => track.Events)
            .Select(item => item.Tick).DefaultIfEmpty(0).Max();
        foreach (var section in sections)
        {
            var startMarker = markers
                .Where(marker => marker.SectionKey == section.Key)
                .OrderByDescending(marker => marker.SectionPriority)
                .ThenBy(marker => marker.Tick)
                .ThenBy(marker => marker.TrackIndex)
                .ThenBy(marker => marker.Order)
                .FirstOrDefault();
            if (startMarker.SectionKey is null)
                continue;
            section.StartTick = startMarker.Tick;
            section.EndTick = markers
                .Where(marker => marker.Tick > section.StartTick && marker.Key != startMarker.Key)
                .Select(marker => marker.Tick)
                .DefaultIfEmpty(fileEnd)
                .Min();
            if (section.EndTick <= section.StartTick)
                section.EndTick = section.StartTick + 1;
            section.IsAvailable = true;
        }

        var breakSection = sections.Single(section => section.Key == "BR");
        var fillBSection = sections.Single(section => section.Key == "FB");
        if (!breakSection.IsAvailable && fillBSection.IsAvailable)
        {
            breakSection.StartTick = fillBSection.StartTick;
            breakSection.EndTick = fillBSection.EndTick;
            breakSection.IsAvailable = true;
        }
        return sections;
    }

    private static bool IsValidMidiDenominator(int denominator) =>
        denominator is 1 or 2 or 4 or 8 or 16 or 32;

    private static int MidiDenominatorPower(int denominator)
    {
        if (!IsValidMidiDenominator(denominator))
            throw new ArgumentOutOfRangeException(nameof(denominator));
        return denominator switch
        {
            1 => 0,
            2 => 1,
            4 => 2,
            8 => 3,
            16 => 4,
            32 => 5,
            _ => throw new ArgumentOutOfRangeException(nameof(denominator))
        };
    }

    public static void SetTimeSignature(MidiDocument document, int numerator, int denominator)
    {
        if (numerator is < 1 or > 32)
            throw new ArgumentOutOfRangeException(nameof(numerator),
                "O numerador do compasso deve ficar entre 1 e 32.");
        if (!IsValidMidiDenominator(denominator))
            throw new ArgumentOutOfRangeException(nameof(denominator),
                "Use um denominador MIDI válido: 1, 2, 4, 8, 16 ou 32.");
        if (document.Tracks.Count == 0)
            throw new InvalidOperationException("O documento MIDI não possui faixas.");

        var track = document.Tracks[0];
        track.Events.RemoveAll(item =>
            item.Tick == 0 && item.Kind == "meta" && item.MetaType == 0x58);
        var order = track.Events.Count == 0 ? 0 : track.Events.Max(item => item.Order) + 1;
        track.Events.Add(new MidiEvent
        {
            Tick = 0,
            Order = order,
            Kind = "meta",
            MetaType = 0x58,
            Data =
            [
                (byte)numerator,
                (byte)MidiDenominatorPower(denominator),
                24,
                8
            ]
        });
        track.Events.Sort((left, right) =>
        {
            var tickOrder = left.Tick.CompareTo(right.Tick);
            return tickOrder != 0 ? tickOrder : left.Order.CompareTo(right.Order);
        });
    }

    public static long BarTicks(MidiDocument document)
    {
        var timeSignature = document.Tracks
            .SelectMany(track => track.Events.Select(midiEvent => (track.Index, Event: midiEvent)))
            .Where(item => item.Event.Kind == "meta" && item.Event.MetaType == 0x58 &&
                item.Event.Data.Length >= 2)
            .OrderBy(item => item.Event.Tick)
            .ThenBy(item => item.Index)
            .ThenBy(item => item.Event.Order)
            .Select(item => item.Event)
            .FirstOrDefault();
        var numerator = timeSignature?.Data[0] ?? 4;
        var denominatorPower = timeSignature?.Data[1] ?? 2;
        if (numerator == 0 || denominatorPower > 30)
            throw new InvalidDataException("A fórmula de compasso MIDI não permite calcular a duração do compasso.");

        var ticks = (long)document.Division * numerator * 4 / (1L << denominatorPower);
        if (ticks <= 0)
            throw new InvalidDataException("A duração do compasso MIDI é inválida.");
        return ticks;
    }

    public static string FormatPosition(MidiDocument? document, long tick,
        long sectionStartTick = 0)
    {
        if (document is null)
            return "001.01.0000";

        var timeSignature = document.Tracks
            .SelectMany(track => track.Events.Select(midiEvent => (track.Index, Event: midiEvent)))
            .Where(item => item.Event.Kind == "meta" && item.Event.MetaType == 0x58 &&
                item.Event.Data.Length >= 2)
            .OrderBy(item => item.Event.Tick)
            .ThenBy(item => item.Index)
            .ThenBy(item => item.Event.Order)
            .Select(item => item.Event)
            .FirstOrDefault();
        var beatsPerBar = timeSignature?.Data[0] ?? 4;
        var denominatorPower = timeSignature?.Data[1] ?? 2;
        if (beatsPerBar == 0 || denominatorPower > 30)
            throw new InvalidDataException("A fórmula de compasso MIDI não permite exibir a posição.");

        var beatTicks = Math.Max(1L,
            (long)document.Division * 4 / (1L << denominatorPower));
        var relativeTick = Math.Max(0, tick - Math.Max(0, sectionStartTick));
        var barTicks = BarTicks(document);
        var bar = Math.DivRem(relativeTick, barTicks, out var tickInBar);
        var beat = Math.Min(beatsPerBar - 1, (int)(tickInBar / beatTicks));
        var tickInBeat = tickInBar - beat * beatTicks;
        return string.Format(CultureInfo.InvariantCulture, "{0:000}.{1:00}.{2:0000}",
            bar + 1, beat + 1, tickInBeat);
    }

    public static void ResizeSection(MidiDocument document, string sectionKey, int deltaBars)
    {
        if (deltaBars == 0)
            return;

        var section = BuildSections(document).SingleOrDefault(item =>
            item.Key == sectionKey && item.IsAvailable);
        if (section is null)
            throw new InvalidOperationException("A seção selecionada não está disponível.");

        var delta = checked(deltaBars * BarTicks(document));
        if (section.EndTick - section.StartTick + delta < BarTicks(document))
            throw new InvalidOperationException("A seção precisa ter pelo menos um compasso.");

        if (delta > 0)
        {
            var noteOffsAtBoundary = document.Tracks.SelectMany(track => track.Notes)
                .Where(note => note.StartTick < section.EndTick)
                .Select(note => note.End)
                .ToHashSet();
            foreach (var midiEvent in document.Tracks.SelectMany(track => track.Events))
            {
                if (midiEvent.Tick > section.EndTick ||
                    midiEvent.Tick == section.EndTick && !noteOffsAtBoundary.Contains(midiEvent))
                    midiEvent.Tick = checked(midiEvent.Tick + delta);
            }
        }
        else
        {
            var cutoff = checked(section.EndTick + delta);
            var removedNoteEvents = new HashSet<MidiEvent>();
            var preservedNoteOffs = new HashSet<MidiEvent>();
            foreach (var note in document.Tracks.SelectMany(track => track.Notes))
            {
                if (cutoff <= note.StartTick && note.StartTick < section.EndTick)
                {
                    removedNoteEvents.Add(note.Start);
                    removedNoteEvents.Add(note.End);
                }
                else if (note.StartTick < cutoff && cutoff <= note.End.Tick)
                {
                    note.End.Tick = cutoff;
                    preservedNoteOffs.Add(note.End);
                }
            }

            foreach (var track in document.Tracks)
            {
                track.Events.RemoveAll(midiEvent =>
                    removedNoteEvents.Contains(midiEvent) ||
                    midiEvent.Tick >= cutoff && midiEvent.Tick < section.EndTick &&
                    !preservedNoteOffs.Contains(midiEvent));
                foreach (var midiEvent in track.Events)
                {
                    if (midiEvent.Tick >= section.EndTick)
                        midiEvent.Tick = checked(midiEvent.Tick + delta);
                }
            }
        }

        foreach (var track in document.Tracks)
        {
            track.Events.Sort((left, right) =>
            {
                var tickOrder = left.Tick.CompareTo(right.Tick);
                return tickOrder != 0 ? tickOrder : left.Order.CompareTo(right.Order);
            });
            track.Notes = PairNotes(track);
        }
    }

    public static void ReorderSections(MidiDocument document, IReadOnlyList<string> orderedKeys)
    {
        var sections = BuildSections(document).Where(section => section.IsAvailable)
            .OrderBy(section => section.StartTick).ToList();
        if (sections.Count < 2)
            throw new InvalidOperationException("São necessárias pelo menos duas seções disponíveis.");

        var currentKeys = sections.Select(section => section.Key).ToList();
        var sectionKeys = currentKeys.ToHashSet(StringComparer.Ordinal);
        if (orderedKeys.Count != sections.Count || !sectionKeys.SetEquals(orderedKeys))
            throw new InvalidOperationException("A ordem fornecida não corresponde às seções disponíveis.");
        if (currentKeys.SequenceEqual(orderedKeys, StringComparer.Ordinal))
            return;

        for (var index = 0; index < sections.Count - 1; index++)
        {
            if (sections[index].EndTick != sections[index + 1].StartTick)
                throw new InvalidOperationException(
                    "As seções disponíveis não formam blocos contíguos e não podem ser reorganizadas com segurança.");
        }

        var sectionsByKey = sections.ToDictionary(section => section.Key, StringComparer.Ordinal);
        var destinationStarts = new Dictionary<string, long>(StringComparer.Ordinal);
        var nextStart = sections[0].StartTick;
        foreach (var key in orderedKeys)
        {
            destinationStarts.Add(key, nextStart);
            nextStart = checked(nextStart +
                sectionsByKey[key].EndTick - sectionsByKey[key].StartTick);
        }

        StyleSection? SectionAt(long tick) =>
            sections.FirstOrDefault(section => section.StartTick <= tick && tick < section.EndTick);

        foreach (var track in document.Tracks)
        {
            var noteEvents = track.Notes.SelectMany(note => new[] { note.Start, note.End })
                .ToHashSet();
            foreach (var note in track.Notes)
            {
                if (SectionAt(note.StartTick) is not { } sourceSection)
                    continue;
                var delta = destinationStarts[sourceSection.Key] - sourceSection.StartTick;
                var newStart = checked(note.StartTick + delta);
                _ = checked(newStart + note.Duration);
            }

            foreach (var midiEvent in track.Events)
            {
                if (noteEvents.Contains(midiEvent) ||
                    SectionAt(midiEvent.Tick) is not { } sourceSection)
                    continue;
                _ = checked(midiEvent.Tick +
                    destinationStarts[sourceSection.Key] - sourceSection.StartTick);
            }
        }

        foreach (var track in document.Tracks)
        {
            var noteEvents = new HashSet<MidiEvent>();
            foreach (var note in track.Notes)
            {
                noteEvents.Add(note.Start);
                noteEvents.Add(note.End);
                if (SectionAt(note.StartTick) is not { } sourceSection)
                    continue;

                var delta = destinationStarts[sourceSection.Key] - sourceSection.StartTick;
                note.StartTick = checked(note.StartTick + delta);
                ApplyNote(note);
            }

            foreach (var midiEvent in track.Events)
            {
                if (noteEvents.Contains(midiEvent) ||
                    SectionAt(midiEvent.Tick) is not { } sourceSection)
                    continue;

                midiEvent.Tick = checked(midiEvent.Tick +
                    destinationStarts[sourceSection.Key] - sourceSection.StartTick);
            }

            track.Events.Sort((left, right) =>
            {
                var tickOrder = left.Tick.CompareTo(right.Tick);
                return tickOrder != 0 ? tickOrder : left.Order.CompareTo(right.Order);
            });
            track.Notes = PairNotes(track);
        }
    }

    private static (string MarkerKey, string? SectionKey, int SectionPriority)? MapStyleMarker(string marker)
    {
        static (string MarkerKey, string? SectionKey, int SectionPriority) Section(string key, int priority = 0) =>
            (key, key, priority);

        var normalized = new string(marker.Trim().Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (normalized.StartsWith('S'))
            normalized = normalized[1..];
        if (normalized.StartsWith("INTRO", StringComparison.Ordinal))
            normalized = "INT" + normalized[5..];

        if (normalized.StartsWith("INT", StringComparison.Ordinal))
        {
            var suffix = normalized.Length > 3 ? normalized[3..] : "1";
            return suffix switch
            {
                "1" or "" => Section("I1"),
                "2" => Section("I2"),
                "3" => Section("I3"),
                "A" => Section("I1", 1),
                "B" => Section("I2", 1),
                "C" => Section("I3", 1),
                _ => null
            };
        }
        if (normalized.StartsWith("MAIN", StringComparison.Ordinal) && normalized.Length > 4)
        {
            var key = normalized[4] switch { 'A' => "MA", 'B' => "MB", 'C' => "MC", 'D' => "MD", _ => null };
            return key is null ? null : Section(key);
        }
        if (normalized.StartsWith("FILL", StringComparison.Ordinal) && normalized.Length > 4)
        {
            var suffix = normalized[4..];
            if (suffix.StartsWith("IN", StringComparison.Ordinal))
                suffix = suffix[2..];
            if (suffix == "BREAK")
                return Section("BR", 2);
            if (suffix == "BA")
                return Section("BR", 1);
            var fillKey = suffix.Length > 0
                ? suffix[0] switch { 'A' => "FA", 'B' => "FB", 'C' => "FC", 'D' => "FD", _ => null }
                : null;
            if (suffix.Length == 1 && fillKey is not null)
                return Section(fillKey);
            if (suffix.Length == 2 && suffix[0] is >= 'A' and <= 'D' &&
                suffix[1] is >= 'A' and <= 'D')
                return suffix[0] == suffix[1] && fillKey is not null
                    ? Section(fillKey)
                    : ($"FILL{suffix}", null, 0);
            return null;
        }
        if (normalized.StartsWith("BREAK", StringComparison.Ordinal))
            return Section("BR", 3);
        if (normalized.StartsWith("ENDING", StringComparison.Ordinal) && normalized.Length > 6)
        {
            var key = normalized[6] switch
            {
                '1' or 'A' => "E1",
                '2' or 'B' => "E2",
                '3' or 'C' => "E3",
                _ => null
            };
            return key is null ? null : Section(key);
        }
        return null;
    }

    public static List<ChannelInfo> BuildChannels(MidiDocument document, StyleSection? section = null)
    {
        var channels = new SortedDictionary<int, ChannelInfo>();
        bool IsInSection(long tick) =>
            section is null || !section.IsAvailable ||
            (tick >= section.StartTick && tick < section.EndTick);
        foreach (var track in document.Tracks)
        {
            var trackName = GetTrackName(track);
            foreach (var midiEvent in track.Events)
            {
                if (midiEvent.Kind != "channel" || !IsInSection(midiEvent.Tick))
                    continue;
                var channelNumber = midiEvent.Status & 0x0f;
                if (!channels.TryGetValue(channelNumber, out var channel))
                    channels[channelNumber] = channel = new ChannelInfo(channelNumber);
                channel.TrackIndices.Add(track.Index);
                if (!string.IsNullOrWhiteSpace(trackName))
                    channel.TrackNames.Add(trackName);
            }

            foreach (var note in track.Notes.Where(note =>
                         section is null || !section.IsAvailable ||
                         (note.StartTick >= section.StartTick && note.StartTick + note.Duration <= section.EndTick)))
            {
                if (!channels.TryGetValue(note.Channel, out var channel))
                    channels[note.Channel] = channel = new ChannelInfo(note.Channel);
                channel.Notes.Add(note);
                channel.TrackIndices.Add(track.Index);
                if (!string.IsNullOrWhiteSpace(trackName))
                    channel.TrackNames.Add(trackName);
            }
        }

        foreach (var channel in channels.Values)
        {
            var names = channel.TrackNames.OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).Take(2).ToList();
            channel.Name = StylePartName(channel.Number) ??
                (names.Count == 0
                    ? $"Canal {channel.Number + 1:00}"
                    : string.Join(" / ", names) + (channel.TrackNames.Count > names.Count ? " +..." : ""));
            channel.Volume = ReadController(document, channel.Number, 7, 100, section);
            channel.Pan = ReadController(document, channel.Number, 10, 64, section);
            channel.Reverb = ReadController(document, channel.Number, 91, 40, section);
            channel.Dsp = ReadController(document, channel.Number, 94, 0, section);
            foreach (var controller in new[] { 7, 10, 91, 94 })
            {
                if (CountControllerEvents(document, channel.Number, controller, section) > 1)
                    channel.AutomatedControllers.Add(controller);
            }
        }

        return channels.Values.ToList();
    }

    public static (int BankMsb, int BankLsb, int Program)? GetPatchAtSection(
        MidiDocument document, StyleSection section, int channel)
    {
        if (!section.IsAvailable || channel is < 0 or > 15)
            return null;

        var bankMsb = 0;
        var bankLsb = 0;
        int? program = null;
        var events = document.Tracks
            .SelectMany(track => track.Events.Select(midiEvent => (track.Index, Event: midiEvent)))
            .Where(item => item.Event.Tick <= section.StartTick &&
                item.Event.Kind == "channel" && (item.Event.Status & 0x0f) == channel)
            .OrderBy(item => item.Event.Tick)
            .ThenBy(item => item.Index)
            .ThenBy(item => item.Event.Order);
        foreach (var item in events)
        {
            var midiEvent = item.Event;
            var command = midiEvent.Status & 0xf0;
            if (command == 0xb0 && midiEvent.Data.Length >= 2)
            {
                if (midiEvent.Data[0] == 0)
                    bankMsb = midiEvent.Data[1];
                else if (midiEvent.Data[0] == 32)
                    bankLsb = midiEvent.Data[1];
            }
            else if (command == 0xc0 && midiEvent.Data.Length >= 1)
            {
                program = midiEvent.Data[0];
            }
        }

        return program is { } selectedProgram
            ? (bankMsb, bankLsb, selectedProgram)
            : null;
    }

    public static void SetPatchAtSection(MidiDocument document, StyleSection section, int channel,
        int bankMsb, int bankLsb, int program)
    {
        if (!section.IsAvailable)
            throw new InvalidOperationException("A seção selecionada não está disponível.");
        if (channel is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(channel));
        if (bankMsb is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(bankMsb));
        if (bankLsb is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(bankLsb));
        if (program is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(program));
        if (document.Tracks.Count == 0)
            throw new InvalidOperationException("O documento não contém faixas MIDI.");

        var targetTrack = document.Tracks
            .Where(track => track.Events.Any(midiEvent => midiEvent.Kind == "channel" &&
                (midiEvent.Status & 0x0f) == channel))
            .OrderBy(track => track.Index)
            .FirstOrDefault() ?? document.Tracks.OrderBy(track => track.Index).First();

        foreach (var track in document.Tracks)
        {
            track.Events.RemoveAll(midiEvent =>
            {
                if (midiEvent.Tick != section.StartTick || midiEvent.Kind != "channel" ||
                    (midiEvent.Status & 0x0f) != channel)
                    return false;
                var command = midiEvent.Status & 0xf0;
                return command == 0xc0 ||
                    command == 0xb0 && midiEvent.Data.Length >= 1 &&
                    midiEvent.Data[0] is 0 or 32;
            });
        }

        var sameTickEvents = targetTrack.Events.Where(midiEvent =>
            midiEvent.Tick == section.StartTick).ToList();
        var firstNoteOrder = sameTickEvents
            .Where(midiEvent => midiEvent.Kind == "channel" &&
                (midiEvent.Status & 0xf0) == 0x90 && midiEvent.Data.Length >= 2 &&
                midiEvent.Data[1] > 0)
            .Select(midiEvent => (int?)midiEvent.Order)
            .Min();
        var firstOrder = firstNoteOrder ?? sameTickEvents
            .Select(midiEvent => (int?)midiEvent.Order)
            .Min() ?? 0;
        var order = firstOrder - 3;
        var status = 0xb0 | channel;
        targetTrack.Events.Add(new MidiEvent
        {
            Tick = section.StartTick,
            Order = order,
            Kind = "channel",
            Status = status,
            Data = [0, (byte)bankMsb]
        });
        targetTrack.Events.Add(new MidiEvent
        {
            Tick = section.StartTick,
            Order = order + 1,
            Kind = "channel",
            Status = status,
            Data = [32, (byte)bankLsb]
        });
        targetTrack.Events.Add(new MidiEvent
        {
            Tick = section.StartTick,
            Order = order + 2,
            Kind = "channel",
            Status = 0xc0 | channel,
            Data = [(byte)program]
        });
    }

    private static string? StylePartName(int channel) => channel switch
    {
        8 => "Rhythm 1",
        9 => "Rhythm 2",
        10 => "Bass",
        11 => "Chord 1",
        12 => "Chord 2",
        13 => "Pad",
        14 => "Phrase 1",
        15 => "Phrase 2",
        _ => null
    };

    private static int ReadController(MidiDocument document, int channel, int controller, int fallback,
        StyleSection? section = null)
    {
        return ControllerEvents(document, channel, controller, section)
            .FirstOrDefault()?.Data[1] ?? fallback;
    }

    private static int CountControllerEvents(MidiDocument document, int channel, int controller,
        StyleSection? section) =>
        ControllerEvents(document, channel, controller, section).Count();

    private static IEnumerable<MidiEvent> ControllerEvents(MidiDocument document, int channel,
        int controller, StyleSection? section)
    {
        return document.Tracks.SelectMany(track => track.Events)
            .Where(midiEvent => midiEvent.Kind == "channel" &&
                (midiEvent.Status & 0xf0) == 0xb0 &&
                (midiEvent.Status & 0x0f) == channel &&
                midiEvent.Data.Length >= 2 && midiEvent.Data[0] == controller &&
                (section is null || !section.IsAvailable ||
                 midiEvent.Tick >= section.StartTick && midiEvent.Tick < section.EndTick))
            .OrderBy(midiEvent => midiEvent.Tick)
            .ThenBy(midiEvent => midiEvent.Order);
    }

    public static void SetControllerAtStart(MidiDocument document, ChannelInfo channel, int controller, int value,
        long tick = 0)
    {
        if (value is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(value));
        var startEvents = document.Tracks.SelectMany(track => track.Events)
            .Where(midiEvent => midiEvent.Kind == "channel" &&
                (midiEvent.Status & 0xf0) == 0xb0 &&
                (midiEvent.Status & 0x0f) == channel.Number &&
                midiEvent.Data.Length >= 2 &&
                midiEvent.Data[0] == controller &&
                midiEvent.Tick == tick)
            .OrderBy(midiEvent => midiEvent.Order)
            .ToList();

        if (startEvents.Count > 0)
        {
            startEvents[0].Data[1] = (byte)value;
        }
        else
        {
            InsertController(document, channel.Number, controller, value, tick, null, null);
        }

        SetChannelControllerValue(channel, controller, value);
    }

    public static void SetControllerForScope(MidiDocument document, ChannelInfo channel, int controller,
        int value, StyleSection? currentSection, IReadOnlyList<StyleSection> sections, bool applyToAll)
    {
        if (value is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(value));

        List<StyleSection> targets;
        if (applyToAll)
            targets = sections.Where(section => section.IsAvailable).ToList();
        else
            targets = currentSection is null ? [] : [currentSection];

        if (currentSection is not null && targets.All(section => section.Key != currentSection.Key))
            targets.Add(currentSection);

        if (targets.Count == 0)
        {
            SetControllerAtStart(document, channel, controller, value);
            return;
        }

        var updatedCurrentSection = false;
        foreach (var section in targets)
        {
            if (CountControllerEvents(document, channel.Number, controller, section) > 1)
                continue;
            if (section.Key != currentSection?.Key && !HasChannelActivity(document, channel.Number, section))
                continue;

            SetControllerInSection(document, channel, controller, value, section);
            updatedCurrentSection |= section.Key == currentSection?.Key;
        }

        if (updatedCurrentSection || applyToAll && currentSection is null)
            SetChannelControllerValue(channel, controller, value);
    }

    public static int ControllerValueFromMidi(int controller, int value)
    {
        if (controller != 7)
            return value;
        return Math.Min(127, (value * 127 + 50) / 100);
    }

    private static bool HasChannelActivity(MidiDocument document, int channel, StyleSection section)
    {
        return document.Tracks.Any(track =>
            track.Notes.Any(note => note.Channel == channel &&
                note.StartTick >= section.StartTick && note.StartTick < section.EndTick) ||
            track.Events.Any(midiEvent => midiEvent.Kind == "channel" &&
                (midiEvent.Status & 0xf0) == 0xb0 &&
                (midiEvent.Status & 0x0f) == channel &&
                midiEvent.Data.Length >= 2 && midiEvent.Data[0] == 7 &&
                midiEvent.Tick >= section.StartTick && midiEvent.Tick < section.EndTick));
    }

    private static void SetControllerInSection(MidiDocument document, ChannelInfo channel,
        int controller, int value, StyleSection section)
    {
        var existing = ControllerEvents(document, channel.Number, controller, section).FirstOrDefault();
        if (existing is not null)
        {
            existing.Data[1] = (byte)value;
            return;
        }

        var trackIndex = document.Tracks.FindIndex(track =>
            track.Notes.Any(note => note.Channel == channel.Number &&
                note.StartTick >= section.StartTick && note.StartTick < section.EndTick));
        if (trackIndex < 0)
            trackIndex = channel.TrackIndices.Count > 0 ? channel.TrackIndices.Min() : 0;
        InsertController(document, channel.Number, controller, value, section.StartTick,
            document.Tracks[trackIndex], section);
    }

    private static void InsertController(MidiDocument document, int channel, int controller, int value,
        long tick, MidiTrack? targetTrack, StyleSection? section)
    {
        var track = targetTrack ?? document.Tracks[0];
        var marker = section is null
            ? null
            : track.Events.Where(item => item.Kind == "meta" && item.MetaType == 0x06 &&
                    item.Tick == tick)
                .OrderBy(item => item.Order)
                .FirstOrDefault();
        var order = marker is null ? 0 : marker.Order + 1;
        foreach (var midiEvent in track.Events.Where(item => item.Tick == tick && item.Order >= order))
            midiEvent.Order++;
        track.Events.Add(new MidiEvent
        {
            Tick = tick,
            Order = order,
            Kind = "channel",
            Status = 0xb0 | channel,
            Data = [(byte)controller, (byte)value]
        });
    }

    private static void SetChannelControllerValue(ChannelInfo channel, int controller, int value)
    {
        switch (controller)
        {
            case 7:
                channel.Volume = value;
                break;
            case 10:
                channel.Pan = value;
                break;
            case 91:
                channel.Reverb = value;
                break;
            case 94:
                channel.Dsp = value;
                break;
        }
    }

    public static string TrackName(MidiTrack track, int index)
    {
        return GetTrackName(track) ?? $"Faixa {index + 1}";
    }

    private static string? GetTrackName(MidiTrack track)
    {
        var nameEvent = track.Events.FirstOrDefault(e => e.Kind == "meta" && e.MetaType == 0x03);
        var name = nameEvent is null ? "" : DecodeText(nameEvent.Data).Trim();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public static double? TempoBpm(MidiDocument document)
    {
        var tempo = document.Tracks.SelectMany(track => track.Events)
            .FirstOrDefault(e => e.Kind == "meta" && e.MetaType == 0x51 && e.Data.Length == 3);
        if (tempo is null)
            return null;

        var microseconds = (tempo.Data[0] << 16) | (tempo.Data[1] << 8) | tempo.Data[2];
        return microseconds == 0 ? null : 60_000_000d / microseconds;
    }

    public static List<CasmRule> CasmRules(MidiDocument document, StyleSection? section)
    {
        if (section is null || !section.IsAvailable || document.TrailingData.Length == 0)
            return [];

        var targetSection = NormalizeSectionName(section.Name);
        var rules = new List<CasmRule>();
        foreach (var (tag, body) in ReadChunks(document.TrailingData, "dados após as faixas MIDI"))
        {
            if (tag != "CASM")
                continue;

            foreach (var (entryTag, cseg) in ReadChunks(body, "chunk CASM"))
            {
                if (entryTag != "CSEG")
                    continue;

                var subchunks = ReadChunks(cseg, "chunk CASM CSEG");
                var sectionData = subchunks
                    .FirstOrDefault(chunk => chunk.Tag == "Sdec").Body;
                if (sectionData is null)
                    continue;
                var sectionNames = Encoding.Latin1.GetString(sectionData)
                    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                var matchesSection = sectionNames.Any(sectionName =>
                    NormalizeSectionName(sectionName) == targetSection ||
                    MapStyleMarker(sectionName)?.SectionKey == section.Key);
                if (!matchesSection)
                    continue;

                foreach (var (_, payload) in subchunks.Where(chunk => chunk.Tag == "Ctb2"))
                {
                    if (payload.Length < 47)
                        throw new InvalidDataException("Uma regra Yamaha CASM Ctb2 está truncada.");
                    if (payload[0] > 15)
                        throw new InvalidDataException("Uma regra Yamaha CASM aponta para um canal inválido.");

                    var zones = new CasmZone[3];
                    for (var index = 0; index < zones.Length; index++)
                    {
                        var offset = 22 + index * 6;
                        zones[index] = new CasmZone(
                            payload[offset], payload[offset + 1], payload[offset + 2],
                            payload[offset + 3], payload[offset + 4]);
                    }

                    rules.Add(new CasmRule(payload[0], payload[18] % 12, payload[19],
                        payload[20], payload[21], zones));
                }
            }
        }

        return rules;
    }

    public static (MidiDocument Document, int Segments, int Rules) ApplyCasmTemplate(
        MidiDocument document, MidiDocument template) =>
        ApplyCasmReference(document, template.TrailingData);

    public static (MidiDocument Document, int Segments, int Rules) ApplyCasmReference(
        MidiDocument document, byte[] referenceData)
    {
        var casmChunks = new List<byte[]>();
        var segmentCount = 0;
        var ruleCount = 0;
        foreach (var (tag, body) in ReadChunks(referenceData, "arquivo de referência CASM"))
        {
            if (tag != "CASM")
                continue;

            foreach (var (entryTag, cseg) in ReadChunks(body, "chunk CASM da referência"))
            {
                if (entryTag != "CSEG")
                    continue;

                var subchunks = ReadChunks(cseg, "chunk CASM CSEG da referência");
                var sectionData = subchunks.FirstOrDefault(chunk => chunk.Tag == "Sdec").Body;
                var rules = subchunks.Where(chunk => chunk.Tag == "Ctb2").ToList();
                foreach (var (_, payload) in rules)
                {
                    if (payload.Length < 47)
                        throw new InvalidDataException("Uma regra Yamaha CASM Ctb2 está truncada.");
                    if (payload[0] > 15)
                        throw new InvalidDataException("Uma regra Yamaha CASM aponta para um canal inválido.");
                }

                if (sectionData is null || rules.Count == 0)
                    continue;

                var sectionNames = Encoding.Latin1.GetString(sectionData)
                    .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (!sectionNames.Any(sectionName => MapStyleMarker(sectionName)?.SectionKey is not null))
                    continue;

                segmentCount++;
                ruleCount += rules.Count;
            }

            casmChunks.Add(SerializeChunk("CASM", body));
        }

        if (ruleCount == 0)
            throw new InvalidDataException("O estilo selecionado não contém regras CASM Ctb2 utilizáveis.");

        return (new MidiDocument
        {
            Format = document.Format,
            Division = document.Division,
            Tracks = document.Tracks,
            TrailingData = casmChunks.SelectMany(chunk => chunk).ToArray()
        }, segmentCount, ruleCount);
    }

    public static bool TryParseAcmpSysEx(ReadOnlySpan<byte> message,
        out AcmpChord? chord, out bool cancelled)
    {
        chord = null;
        cancelled = false;
        if (message.Length != 9 || message[0] != 0xf0 || message[1] != 0x43 ||
            message[2] != 0x7e || message[3] != 0x02 || message[8] != 0xf7)
            return false;

        var chordType = message[5];
        if (chordType == 0x22)
        {
            cancelled = true;
            return true;
        }
        if (chordType > 0x21)
            return false;

        ReadOnlySpan<int> rootCodes = [0, 0, 2, 4, 5, 7, 9, 11];
        ReadOnlySpan<int> accidentalOffsets = [-3, -2, -1, 0, 1, 2, 3];
        var rootCode = message[4];
        var naturalIndex = rootCode & 0x0f;
        var accidentalIndex = rootCode >> 4;
        if (naturalIndex is < 1 or > 7 || accidentalIndex > 6)
            return false;

        var root = (rootCodes[naturalIndex] + accidentalOffsets[accidentalIndex] + 12) % 12;
        chord = new AcmpChord(root, chordType);
        return true;
    }

    public static string AcmpChordLabel(AcmpChord chord) =>
        $"{PitchClassNames[chord.Root % 12]}{AcmpChordSuffixes[chord.ChordType]}";

    public static int MapCasmPitch(int pitch, CasmRule rule, AcmpChord chord)
    {
        var zone = rule.ZoneFor(pitch);
        if (zone.NoteLow > zone.NoteHigh || pitch < zone.NoteLow || pitch > zone.NoteHigh ||
            rule.SourceChordType >= CasmChordIntervals.Length)
            return pitch;
        if (zone.Ntr is < 0 or > 2 || zone.Ntt == 0 ||
            chord.ChordType >= CasmChordIntervals.Length)
            return pitch;

        var sourceIntervals = CasmChordIntervals[rule.SourceChordType];
        var targetIntervals = CasmChordIntervals[chord.ChordType];
        var relative = ((pitch - rule.SourceRoot) % 12 + 12) % 12;
        int sourceNote;
        int targetNote;
        if (zone.Ntt == 2 || zone.IsBass)
        {
            sourceNote = NearestInterval(relative, sourceIntervals);
            targetNote = NearestInterval(sourceNote, targetIntervals);
        }
        else if (zone.Ntt == 1 || CasmScales.TryGetValue(zone.Ntt, out _))
        {
            int[] sourceScale;
            int[] targetScale;
            if (CasmScales.TryGetValue(zone.Ntt, out var definedSourceScale))
            {
                sourceScale = definedSourceScale;
                targetScale = IsMinor(targetIntervals)
                    ? [0, 2, 3, 5, 7, 8, 10]
                    : [0, 2, 4, 5, 7, 9, 11];
            }
            else
            {
                sourceScale = IsMinor(sourceIntervals)
                    ? [0, 2, 3, 5, 7, 8, 10]
                    : [0, 2, 4, 5, 7, 9, 11];
                targetScale = IsMinor(targetIntervals)
                    ? [0, 2, 3, 5, 7, 8, 10]
                    : [0, 2, 4, 5, 7, 9, 11];
            }

            sourceNote = NearestInterval(relative, sourceScale);
            var degree = Array.IndexOf(sourceScale, sourceNote);
            targetNote = targetScale[Math.Min(degree, targetScale.Length - 1)];
            if (!targetIntervals.Contains(targetNote))
                targetNote = NearestInterval(targetNote, targetIntervals);
        }
        else
        {
            return pitch;
        }

        var intervalShift = SignedInterval(targetNote - sourceNote);
        int shift;
        if (zone.Ntr == 0)
        {
            var rootShift = (chord.Root - rule.SourceRoot + 12) % 12;
            if (rootShift > zone.HighKey)
                rootShift -= 12;
            shift = rootShift + intervalShift;
        }
        else
        {
            shift = SignedInterval(chord.Root - rule.SourceRoot + targetNote - sourceNote);
        }

        var result = pitch + shift;
        while (result < zone.NoteLow && result + 12 <= zone.NoteHigh)
            result += 12;
        while (result > zone.NoteHigh && result - 12 >= zone.NoteLow)
            result -= 12;
        return result >= zone.NoteLow && result <= zone.NoteHigh ? result : pitch;
    }

    private static int NearestInterval(int note, IReadOnlyList<int> intervals) =>
        intervals.MinBy(interval => Math.Min((note - interval + 12) % 12,
            (interval - note + 12) % 12));

    private static int SignedInterval(int semitones) =>
        ((semitones + 6) % 12 + 12) % 12 - 6;

    private static bool IsMinor(IReadOnlyCollection<int> intervals) =>
        intervals.Contains(3) && !intervals.Contains(4);

    private static string NormalizeSectionName(string name) =>
        new(name.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static List<(string Tag, byte[] Body)> ReadChunks(byte[] data, string context)
    {
        var chunks = new List<(string Tag, byte[] Body)>();
        var offset = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < 8)
                throw new InvalidDataException($"Cabeçalho de chunk incompleto em {context}.");
            var tag = ReadAscii(data, offset, 4);
            var length = ReadUInt32(data, offset + 4);
            offset += 8;
            if (length > data.Length - offset)
                throw new InvalidDataException($"Chunk {tag} truncado em {context}.");
            chunks.Add((tag, data.AsSpan(offset, (int)length).ToArray()));
            offset += (int)length;
        }

        return chunks;
    }

    private static byte[] SerializeChunk(string tag, byte[] body)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes(tag));
        WriteUInt32(writer, (uint)body.Length);
        writer.Write(body);
        return output.ToArray();
    }

    public static byte[] Serialize(MidiDocument document)
    {
        if (document.Tracks.Count is 0 or > ushort.MaxValue)
            throw new InvalidDataException("A quantidade de faixas não é válida para MIDI padrão.");

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("MThd"));
        WriteUInt32(writer, 6);
        WriteUInt16(writer, document.Format);
        WriteUInt16(writer, document.Tracks.Count);
        WriteUInt16(writer, document.Division);

        foreach (var track in document.Tracks)
        {
            var trackBytes = SerializeTrack(track);
            writer.Write(Encoding.ASCII.GetBytes("MTrk"));
            WriteUInt32(writer, (uint)trackBytes.Length);
            writer.Write(trackBytes);
        }

        writer.Write(document.TrailingData);
        return output.ToArray();
    }

    private static byte[] SerializeTrack(MidiTrack track)
    {
        var endEvents = track.Events.Where(e => e.Kind == "meta" && e.MetaType == 0x2f).ToList();
        var events = track.Events.Where(e => !(e.Kind == "meta" && e.MetaType == 0x2f)).ToList();
        var lastTick = events.Count == 0 ? 0 : events.Max(e => e.Tick);
        var end = endEvents.FirstOrDefault() ?? new MidiEvent
        {
            Kind = "meta",
            MetaType = 0x2f,
            Data = []
        };
        end.Tick = Math.Max(lastTick, endEvents.Count == 0 ? 0 : endEvents.Max(e => e.Tick));
        events.Add(end);

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        long previousTick = 0;
        foreach (var midiEvent in events.OrderBy(e => e.Tick).ThenBy(e =>
                     e.Kind == "meta" && e.MetaType == 0x2f ? int.MaxValue : e.Order))
        {
            var currentTick = Math.Max(previousTick, midiEvent.Tick);
            WriteVlq(writer, currentTick - previousTick);
            previousTick = currentTick;

            switch (midiEvent.Kind)
            {
                case "channel":
                    writer.Write((byte)midiEvent.Status);
                    writer.Write(midiEvent.Data);
                    break;
                case "meta":
                    writer.Write((byte)0xff);
                    writer.Write((byte)midiEvent.MetaType);
                    WriteVlq(writer, midiEvent.Data.Length);
                    writer.Write(midiEvent.Data);
                    break;
                case "sysex":
                    writer.Write((byte)midiEvent.Status);
                    WriteVlq(writer, midiEvent.Data.Length);
                    writer.Write(midiEvent.Data);
                    break;
                default:
                    throw new InvalidDataException($"Tipo de evento desconhecido: {midiEvent.Kind}");
            }
        }

        if (output.Length > MaxTrackBytes)
            throw new InvalidDataException("Uma faixa excede o limite de 64 MB.");
        return output.ToArray();
    }

    private static void WriteVlq(BinaryWriter writer, long value)
    {
        if (value is < 0 or > 0x0fffffff)
            throw new InvalidDataException("O tempo de um evento excede o limite do formato MIDI.");

        Span<byte> bytes = stackalloc byte[4];
        var count = 1;
        bytes[3] = (byte)(value & 0x7f);
        while ((value >>= 7) > 0)
            bytes[3 - count++] = (byte)((value & 0x7f) | 0x80);
        writer.Write(bytes[(4 - count)..]);
    }

    private static void WriteUInt16(BinaryWriter writer, int value)
    {
        writer.Write((byte)((value >> 8) & 0xff));
        writer.Write((byte)(value & 0xff));
    }

    private static void WriteUInt32(BinaryWriter writer, uint value)
    {
        writer.Write((byte)((value >> 24) & 0xff));
        writer.Write((byte)((value >> 16) & 0xff));
        writer.Write((byte)((value >> 8) & 0xff));
        writer.Write((byte)(value & 0xff));
    }

    private static int ReadUInt16(byte[] bytes, int offset) => (bytes[offset] << 8) | bytes[offset + 1];

    private static uint ReadUInt32(byte[] bytes, int offset) =>
        ((uint)bytes[offset] << 24) | ((uint)bytes[offset + 1] << 16) |
        ((uint)bytes[offset + 2] << 8) | bytes[offset + 3];

    private static string ReadAscii(byte[] bytes, int offset, int length) =>
        Encoding.ASCII.GetString(bytes, offset, length);

    private static string DecodeText(byte[] bytes) => Encoding.UTF8.GetString(bytes).Replace("\0", "");

    public static void RunSelfTest()
    {
        byte[] source =
        [
            0x4d, 0x54, 0x68, 0x64, 0, 0, 0, 6, 0, 0, 0, 1, 1, 0xe0,
            0x4d, 0x54, 0x72, 0x6b, 0, 0, 0, 39,
            0, 0xff, 3, 5, 82, 105, 116, 109, 111,
            0, 0xff, 0x51, 3, 7, 0xa1, 0x20,
            0, 0x90, 60, 100,
            0, 62, 110,
            0x60, 0x80, 60, 0,
            0, 62, 0,
            0, 0xf0, 2, 0x7d, 1,
            0, 0xff, 0x2f, 0
        ];

        var document = Parse(source);
        var track = document.Tracks[0];
        Assert(track.Notes.Count == 2, "pares de notas e running status");
        Assert(track.Notes[0].Duration == 96, "duração inicial");
        Assert(Math.Round(TempoBpm(document) ?? 0) == 120, "leitura do tempo");
        var quantizeNote = new NotePair
        {
            Start = new MidiEvent { Kind = "channel", Status = 0x90, Data = [61, 100] },
            End = new MidiEvent { Kind = "channel", Status = 0x80, Data = [61, 0] },
            Channel = 0,
            Pitch = 61,
            Velocity = 100,
            StartTick = 500,
            Duration = 240
        };
        Assert(QuantizeNotes([quantizeNote], 0, 1920, 480, 100, true) == 1 &&
            quantizeNote.StartTick == 480 &&
            quantizeNote.Duration == 480,
            "quantize alinha início e duração à grade");
        var newStyle = CreateNewStyle(120);
        Assert(newStyle.Division == 1920 &&
            newStyle.Tracks.Count == 1 &&
            Math.Round(TempoBpm(newStyle) ?? 0) == 120 &&
            BuildChannels(newStyle).Count == 8 &&
            BuildSections(newStyle).All(section => !section.IsAvailable) &&
            newStyle.Tracks[0].Events.Any(item =>
                item.Kind == "meta" && item.MetaType == 0x06 &&
                DecodeText(item.Data) == "SFF2"),
            "criação de ritmo vazio compatível SFF2, com canais Yamaha e sem seções");
        var threeFour = CreateNewStyle(120, 3, 4);
        Assert(BarTicks(threeFour) == 5760 &&
            Serialize(threeFour).Length > 0,
            "criação em 3/4 com tempo válido");
        var sixEight = CreateNewStyle(120, 6, 8);
        Assert(BarTicks(sixEight) == 5760 &&
            sixEight.Tracks[0].Events.Any(item =>
                item.Kind == "meta" && item.MetaType == 0x58 &&
                item.Data.SequenceEqual(new byte[] { 6, 3, 24, 8 })),
            "criação personalizada composta em 6/8");
        Assert(MainForm.PlayPauseGlyph(false, false) == "▶" &&
            MainForm.PlayPauseGlyph(true, false) == "Ⅱ" &&
            MainForm.PlayPauseGlyph(true, true) == "▶",
            "ícone do controle principal alterna entre reproduzir, pausar e retomar");
        var beatSegments = MainForm.CalculatePlaybackBeatSegments(
            new Rectangle(0, 0, 177, 6), 4);
        var beatGaps = beatSegments.Skip(1)
            .Select((segment, index) => segment.Left - beatSegments[index].Right);
        Assert(beatSegments.Length == 4 &&
            beatSegments.Select(segment => segment.Width).Distinct().Count() == 1 &&
            beatSegments.Select(segment => segment.Height).Distinct().Count() == 1 &&
            beatGaps.Distinct().Count() == 1,
            "blocos e intervalos do indicador de tempo têm dimensões uniformes");
        var widerBeatSegments = MainForm.CalculatePlaybackBeatSegments(
            new Rectangle(0, 0, 182, 6), 4);
        Assert(widerBeatSegments.Select(segment => segment.Width).Distinct().Count() == 1 &&
            widerBeatSegments.Select(segment => segment.Height).Distinct().Count() == 1 &&
            widerBeatSegments.Skip(1)
                .Select((segment, index) =>
                    segment.Left - widerBeatSegments[index].Right)
                .Distinct().Count() == 1,
            "larguras não divisíveis mantêm blocos e intervalos uniformes");
        var positionPanelBeatSegments = MainForm.CalculatePlaybackBeatSegments(
            new Rectangle(0, 0, 208, 8), 4);
        Assert(positionPanelBeatSegments.All(segment => segment.Width == 49) &&
            positionPanelBeatSegments[0].Left == 0 &&
            positionPanelBeatSegments[^1].Right == 208,
            "largura do painel do contador acomoda os quatro tempos sem cortar o último bloco");
        Assert(MainForm.PlaybackBeatKey("001.01.0000") ==
            MainForm.PlaybackBeatKey("001.01.0030") &&
            MainForm.PlaybackBeatKey("001.01.0030") !=
            MainForm.PlaybackBeatKey("001.02.0000"),
            "chave do metrônomo permanece estável dentro do tempo");
        var accentedTickWave = MainForm.CreateMetronomeClickWave(true);
        var regularTickWave = MainForm.CreateMetronomeClickWave(false);
        var accentedTickPeak = Enumerable.Range(0, (accentedTickWave.Length - 44) / 2)
            .Max(index => Math.Abs((int)BitConverter.ToInt16(accentedTickWave, 44 + index * 2)));
        var regularTickPeak = Enumerable.Range(0, (regularTickWave.Length - 44) / 2)
            .Max(index => Math.Abs((int)BitConverter.ToInt16(regularTickWave, 44 + index * 2)));
        Assert(Encoding.ASCII.GetString(accentedTickWave, 0, 4) == "RIFF" &&
            Encoding.ASCII.GetString(accentedTickWave, 8, 4) == "WAVE" &&
            accentedTickWave.Length > 44 &&
            !accentedTickWave.SequenceEqual(regularTickWave) &&
            accentedTickPeak > regularTickPeak,
            "cliques de metrônomo sintetizados têm formato WAV e o primeiro tempo é mais alto");
        Assert(FormatPosition(null, 0) == "001.01.0000" &&
            FormatPosition(document, 0) == "001.01.0000" &&
            FormatPosition(document, 480) == "001.02.0000" &&
            FormatPosition(document, 1920) == "002.01.0000" &&
            FormatPosition(document, 1480, 1000) == "001.02.0000",
            "formatação da posição e reinício no início da seção");
        Assert(PianoRollControl.BarNumberAtTick(8 * 480L, 8 * 480L, 480) == 1 &&
            PianoRollControl.BarNumberAtTick(8 * 480L + 1920, 8 * 480L, 480) == 2 &&
            PianoRollControl.BarNumberAtTick(8 * 480L + 480, 8 * 480L, 480) is null,
            "numeração dos compassos reinicia na seção selecionada");
        Assert(PianoRollControl.GridOptions.SequenceEqual(new[]
            {
                "1/4", "1/8", "1/16", "1/32", "1/64", "1/128",
                "1/8 tercina", "1/16 tercina", "1/32 tercina", "Livre (1 tick)"
            }) &&
            PianoRollControl.GridOptions.Select(grid =>
                PianoRollControl.GridSnapTicks(480, grid)).SequenceEqual(
                new[] { 480, 240, 120, 60, 30, 15, 160, 80, 40, 1 }),
            "resoluções de grade simples, tercina e livre");
        Assert(PianoRollControl.SnapTickToGrid(1070, 1000, 120) == 1120 &&
            PianoRollControl.NewNoteDurationTicks(480, "1/4") == 480 &&
            PianoRollControl.NewNoteDurationTicks(480, "1/32") == 120,
            "snap relativo ao início da seção e duração inicial conforme a grade");
        using var sectionRoll = new PianoRollControl(480, [], Color.FromArgb(201, 243, 107),
            8 * 480L, 12 * 480L);
        Assert(sectionRoll.HorizontalScrollMinimum == 8,
            "rolagem horizontal começa no início da seção");
        sectionRoll.SetZoomPercent(150);
        Assert(sectionRoll.ZoomPercent == 150 && sectionRoll.PixelsPerBeat == 72 &&
            sectionRoll.NoteRowHeight == 22 &&
            sectionRoll.HorizontalScrollMinimum == 8,
            "zoom amplia as grades horizontal e vertical sem deslocar o início da seção");
        sectionRoll.SetZoomPercent(50);
        Assert(sectionRoll.ZoomPercent == 50 && sectionRoll.PixelsPerBeat == 24 &&
            sectionRoll.NoteRowHeight == 8,
            "zoom reduz as grades horizontal e vertical");

        var edited = track.Notes[0];
        edited.StartTick = 12;
        edited.Pitch = 61;
        edited.Velocity = 73;
        edited.Duration = 120;
        ApplyNote(edited);

        var roundTrip = Parse(Serialize(document));
        var result = roundTrip.Tracks[0];
        Assert(TrackName(result, 0) == "Ritmo", "nome da faixa");
        Assert(result.Notes.Count == 2, "notas após salvar e reabrir");
        var editedResult = result.Notes.Single(note => note.Pitch == 61);
        var untouchedResult = result.Notes.Single(note => note.Pitch == 62);
        Assert(editedResult.StartTick == 12 && editedResult.Velocity == 73 &&
            editedResult.Duration == 120, "edição da primeira nota");
        Assert(SetNoteVelocity([edited], 81) == 1 && edited.Start.Data[1] == 81 &&
            SetNoteVelocity([edited], 81) == 0,
            "ajuste de velocity atualiza o evento MIDI e ignora valores sem alteração");
        Assert(untouchedResult.Duration == 96, "segunda nota intacta");
        Assert(result.Events.Any(e => e.Kind == "sysex" && e.Data.SequenceEqual(new byte[] { 0x7d, 1 })),
            "preservação de SysEx");
        var acmpMessage = new byte[] { 0xf0, 0x43, 0x7e, 0x02, 0x31, 0x00, 0x31, 0x00, 0xf7 };
        Assert(TryParseAcmpSysEx(acmpMessage, out var acmpChord, out var acmpCancelled) &&
            !acmpCancelled && acmpChord is { Root: 0, ChordType: 0 } &&
            AcmpChordLabel(acmpChord) == "C",
            "leitura e exibição do acorde ACMP Yamaha");
        var cancelMessage = acmpMessage.ToArray();
        cancelMessage[5] = 0x22;
        Assert(TryParseAcmpSysEx(cancelMessage, out _, out acmpCancelled) && acmpCancelled,
            "cancelamento de acorde ACMP");

        byte[] Chunk(string tag, byte[] body)
        {
            var chunk = new byte[8 + body.Length];
            Encoding.ASCII.GetBytes(tag).CopyTo(chunk, 0);
            chunk[4] = (byte)(body.Length >> 24);
            chunk[5] = (byte)(body.Length >> 16);
            chunk[6] = (byte)(body.Length >> 8);
            chunk[7] = (byte)body.Length;
            body.CopyTo(chunk, 8);
            return chunk;
        }

        var ctb2 = new byte[47];
        ctb2[0] = 9;
        ctb2[18] = 0;
        ctb2[19] = 0;
        ctb2[20] = 60;
        ctb2[21] = 72;
        foreach (var zoneOffset in new[] { 22, 28, 34 })
        {
            ctb2[zoneOffset] = 0;
            ctb2[zoneOffset + 1] = 2;
            ctb2[zoneOffset + 2] = 11;
            ctb2[zoneOffset + 3] = 0;
            ctb2[zoneOffset + 4] = 127;
        }
        var csegBody = Chunk("Sdec", Encoding.Latin1.GetBytes("Main A,Main B\0"))
            .Concat(Chunk("Ctb2", ctb2)).ToArray();
        var casmDocument = new MidiDocument
        {
            Format = document.Format,
            Division = document.Division,
            Tracks = document.Tracks,
            TrailingData = Chunk("CASM", Chunk("CSEG", csegBody))
        };
        var casmSection = new StyleSection("MA", "MAIN", "MAIN A")
        {
            StartTick = 0,
            EndTick = 132,
            IsAvailable = true
        };
        var casmRule = CasmRules(casmDocument, casmSection).Single();
        var mainBCasmRules = CasmRules(casmDocument,
            new StyleSection("MB", "MAIN", "MAIN B")
            {
                StartTick = 132,
                EndTick = 264,
                IsAvailable = true
            });
        Assert(mainBCasmRules.Count == 1 && mainBCasmRules[0].SourceChannel == 9,
            "regras CASM de CSEG compartilhado entre Main A e Main B");
        Assert(casmRule.SourceChannel == 9 &&
            MapCasmPitch(60, casmRule, new AcmpChord(7, 0)) == 67 &&
            MapCasmPitch(64, casmRule, new AcmpChord(7, 0)) == 71 &&
            MapCasmPitch(67, casmRule, new AcmpChord(7, 0)) == 74,
            "transposição de notas pela regra CASM para o acorde ACMP");
        var importedCasm = ApplyCasmTemplate(newStyle, casmDocument);
        var importedCasmRoundTrip = Parse(Serialize(importedCasm.Document));
        Assert(importedCasm.Segments == 1 && importedCasm.Rules == 1 &&
            importedCasmRoundTrip.Tracks[0].Events.Count == newStyle.Tracks[0].Events.Count &&
            CasmRules(importedCasmRoundTrip, casmSection).Count == 1 &&
            CasmRules(importedCasmRoundTrip, new StyleSection("I1", "INTRO", "Intro 1")
            {
                StartTick = 0,
                EndTick = 132,
                IsAvailable = true
            }).Count == 0,
            "importa apenas regras CASM do estilo de referência e preserva as seções-alvo");
        var storedCasmImport = ApplyCasmReference(newStyle, importedCasm.Document.TrailingData);
        Assert(storedCasmImport.Segments == 1 && storedCasmImport.Rules == 1 &&
            CasmRules(storedCasmImport.Document, casmSection).Count == 1,
            "reutiliza arquivo de referência CASM sem reabrir o estilo doador");
        var noCasmRejected = false;
        try
        {
            ApplyCasmTemplate(newStyle, CreateNewStyle(120));
        }
        catch (InvalidDataException)
        {
            noCasmRejected = true;
        }
        Assert(noCasmRejected, "rejeita estilo de referência sem regras CASM Ctb2");
        NotePair CopySourceNote(int pitch, int velocity, long start, long duration) => new()
        {
            Start = new MidiEvent { Data = [(byte)pitch, (byte)velocity] },
            End = new MidiEvent { Data = [(byte)pitch, 0] },
            Pitch = pitch,
            Velocity = velocity,
            StartTick = start,
            Duration = duration
        };
        var duplicationPlan = PlanNoteDuplication(
            [
                CopySourceNote(60, 82, 100, 40),
                CopySourceNote(64, 91, 170, 50),
                CopySourceNote(67, 75, 205, 20)
            ],
            sourceStartTick: 100, destinationLength: 100);
        var duplicationDocument = Parse(source);
        var duplicateSection = new StyleSection("DB", "MAIN", "DESTINO")
        {
            StartTick = 500,
            EndTick = 600,
            IsAvailable = true
        };
        var insertedCopies = InsertNoteCopies(
            duplicationDocument, 1, duplicateSection, duplicationPlan.Notes);
        var duplicationRoundTrip = Parse(Serialize(duplicationDocument));
        var copiedNotes = duplicationRoundTrip.Tracks.SelectMany(item => item.Notes)
            .Where(note => note.Channel == 1).OrderBy(note => note.StartTick).ToList();
        Assert(duplicationPlan.Notes.Count == 2 && duplicationPlan.Clipped == 1 &&
            duplicationPlan.Skipped == 1 && insertedCopies.Count == 2 &&
            copiedNotes.Select(note => (note.StartTick, note.Duration, note.Pitch, note.Velocity))
                .SequenceEqual(new[] { (500L, 40L, 60, 82), (570L, 30L, 64, 91) }),
            "duplicação de notas preserva dados, corta a seção e ignora inícios externos");
        var recordingDocument = Parse(source);
        var recordingSection = new StyleSection("RC", "MAIN", "GRAVAÇÃO")
        {
            StartTick = 100,
            EndTick = 200,
            IsAvailable = true
        };
        var insertedRecording = InsertRecordedNotes(recordingDocument, 0,
            recordingSection,
            [
                new RecordedNote(60, 87, 0, 40),
                new RecordedNote(64, 92, 95, 20),
                new RecordedNote(67, 75, 100, 10)
            ]);
        var recordingRoundTrip = Parse(Serialize(recordingDocument));
        var recordedNotes = recordingRoundTrip.Tracks.SelectMany(item => item.Notes)
            .Where(note => note.StartTick >= recordingSection.StartTick &&
                note.StartTick < recordingSection.EndTick)
            .OrderBy(note => note.StartTick).ToList();
        Assert(insertedRecording.Count == 2 &&
            recordedNotes.Select(note =>
                    (note.StartTick, note.Duration, note.Pitch, note.Velocity))
                .SequenceEqual(new[]
                {
                    (100L, 40L, 60, 87),
                    (195L, 5L, 64, 92)
                }),
            "gravação MIDI preserva velocity e limita notas ao fim da seção");
        var loopPlaybackEvents = MidiCodec.BuildRecordingLoopPlaybackEvents(
            [new RecordedNote(60, 87, 0, 40), new RecordedNote(64, 92, 48, 24)]);
        Assert(loopPlaybackEvents.SequenceEqual(new[]
            {
                (0L, true, 60, 87),
                (40L, false, 60, 0),
                (48L, true, 64, 92),
                (72L, false, 64, 0)
            }),
            "notas de passagens anteriores são agendadas para reprodução no loop seguinte");
        Assert(RecordingTickFromElapsed(0.5, 120, 480, 1000) == 480 &&
            RecordingTickFromElapsed(1, 120, 480, 100) == 100,
            "conversão do tempo gravado em ticks PPQN e limite da seção");
        Assert(RecordingLoopPositionFromElapsed(2.5, 120, 480, 1920) == (1L, 480L) &&
            RecordingLoopPositionFromElapsed(2, 120, 480, 1920) == (1L, 0L),
            "posição de gravação em loop reinicia no início da seção");
        var cmaj7ChordRule = new CasmRule(15, 0, 2, 0, 127,
            [new CasmZone(1, 2, 11, 0, 127), new CasmZone(1, 2, 11, 0, 127),
                new CasmZone(1, 2, 11, 0, 127)]);
        var bMinor = new AcmpChord(11, 8);
        Assert(MapCasmPitch(71, cmaj7ChordRule, bMinor) == 71 &&
            MapCasmPitch(64, cmaj7ChordRule, bMinor) == 62 &&
            MapCasmPitch(67, cmaj7ChordRule, bMinor) == 66,
            "mapeamento CASM Cmaj7 para Bm sem colapsar notas do acorde");
        var cmaj7MelodyRule = new CasmRule(10, 0, 2, 0, 127,
            [new CasmZone(0, 1, 0, 0, 127), new CasmZone(0, 1, 0, 0, 127),
                new CasmZone(0, 1, 0, 0, 127)]);
        Assert(MapCasmPitch(33, cmaj7MelodyRule, bMinor) == 30,
            "NTT Melody ajusta nota fora do acorde ao tom mais próximo");
        Assert(Parse(Serialize(casmDocument)).TrailingData.SequenceEqual(casmDocument.TrailingData),
            "preservação dos chunks CASM ao salvar");
        var end = result.Events.Single(e => e.Kind == "meta" && e.MetaType == 0x2f);
        Assert(end.Tick == 132, "marcador de fim após a última nota editada");
        var channels = BuildChannels(roundTrip);
        Assert(channels.Count == 1 && channels[0].Notes.Count == 2, "separação por canal MIDI");
        roundTrip.Tracks[0].Events.Add(new MidiEvent
        {
            Tick = 48,
            Order = 1000,
            Kind = "channel",
            Status = 0xb0,
            Data = [7, 45]
        });
        SetControllerAtStart(roundTrip, channels[0], 7, 88);
        SetControllerAtStart(roundTrip, channels[0], 10, 32);
        SetControllerAtStart(roundTrip, channels[0], 91, 75);
        SetControllerAtStart(roundTrip, channels[0], 94, 64);
        var controllerRoundTrip = Parse(Serialize(roundTrip));
        var controls = controllerRoundTrip.Tracks.SelectMany(item => item.Events)
            .Where(item => item.Kind == "channel" && (item.Status & 0xf0) == 0xb0)
            .ToList();
        Assert(controls.Single(item => item.Data[0] == 7 && item.Tick == 0).Data[1] == 88 &&
            controls.Single(item => item.Data[0] == 7 && item.Tick == 48).Data[1] == 45 &&
            controls.Single(item => item.Data[0] == 10).Data[1] == 32 &&
            controls.Single(item => item.Data[0] == 91).Data[1] == 75 &&
            controls.Single(item => item.Data[0] == 94).Data[1] == 64 &&
            BuildChannels(controllerRoundTrip).Single().Volume == 88 &&
            BuildChannels(controllerRoundTrip).Single().Dsp == 64,
            "gravação dos controladores de canal");
        Assert(ControllerValueFromMidi(7, 8) == 10 &&
            ControllerValueFromMidi(7, 12) == 15 &&
            ControllerValueFromMidi(7, 16) == 20 &&
            ControllerValueFromMidi(7, 100) == 127 &&
            ControllerValueFromMidi(10, 12) == 12,
            "conversão de volume recebido para a escala do painel SX600");
        MidiOutputService.RunSelfTest(controllerRoundTrip);
        TestMixerControllerScopes();
        TestStyleSections();
        TestSectionResize();
        TestSectionReorder();
        TestRangeCopyPaste();
        TestSectionPatch();
    }

    private static void TestSectionResize()
    {
        var threeFourDocument = new MidiDocument
        {
            Format = 0,
            Division = 480,
            Tracks = [new MidiTrack
            {
                Index = 0,
                Events =
                [
                    new MidiEvent
                    {
                        Tick = 0, Order = 0, Kind = "meta", MetaType = 0x58,
                        Data = [3, 2, 24, 8]
                    }
                ],
                Notes = []
            }]
        };
        Assert(BarTicks(threeFourDocument) == 1440,
            "duração do compasso conforme a fórmula MIDI");

        var growTrack = new MidiTrack
        {
            Index = 0,
            Events =
            [
                new MidiEvent { Tick = 0, Order = 0, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SMainA") },
                new MidiEvent { Tick = 480, Order = 1, Kind = "channel", Status = 0x99, Data = [48, 96] },
                new MidiEvent { Tick = 960, Order = 2, Kind = "channel", Status = 0x89, Data = [48, 0] },
                new MidiEvent { Tick = 1440, Order = 3, Kind = "channel", Status = 0x99, Data = [50, 96] },
                new MidiEvent { Tick = 1920, Order = 4, Kind = "channel", Status = 0x89, Data = [50, 0] },
                new MidiEvent { Tick = 1920, Order = 5, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SFillInAA") },
                new MidiEvent { Tick = 2000, Order = 6, Kind = "channel", Status = 0x99, Data = [52, 96] },
                new MidiEvent { Tick = 2200, Order = 7, Kind = "channel", Status = 0x89, Data = [52, 0] },
                new MidiEvent { Tick = 2400, Order = 8, Kind = "meta", MetaType = 0x2f, Data = [] }
            ],
            Notes = []
        };
        growTrack.Notes = PairNotes(growTrack);
        var growDocument = new MidiDocument { Format = 0, Division = 480, Tracks = [growTrack] };
        ResizeSection(growDocument, "MA", 1);
        var grownSections = BuildSections(growDocument);
        Assert(grownSections.Single(section => section.Key == "MA").EndTick == 3840 &&
            grownSections.Single(section => section.Key == "FA").StartTick == 3840,
            "aumentar compasso desloca a seção seguinte");
        Assert(growTrack.Notes.Any(note => note.Pitch == 50 && note.End.Tick == 1920) &&
            growTrack.Notes.Any(note => note.Pitch == 52 && note.StartTick == 3920),
            "aumentar compasso preserva nota no limite e desloca eventos posteriores");

        var shrinkTrack = new MidiTrack
        {
            Index = 0,
            Events =
            [
                new MidiEvent { Tick = 0, Order = 0, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SMainA") },
                new MidiEvent { Tick = 1800, Order = 1, Kind = "channel", Status = 0x99, Data = [48, 96] },
                new MidiEvent { Tick = 2300, Order = 2, Kind = "channel", Status = 0x89, Data = [48, 0] },
                new MidiEvent { Tick = 2500, Order = 3, Kind = "channel", Status = 0x99, Data = [50, 96] },
                new MidiEvent { Tick = 2800, Order = 4, Kind = "channel", Status = 0x89, Data = [50, 0] },
                new MidiEvent { Tick = 3840, Order = 5, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SFillInAA") },
                new MidiEvent { Tick = 4000, Order = 6, Kind = "channel", Status = 0x99, Data = [52, 96] },
                new MidiEvent { Tick = 4200, Order = 7, Kind = "channel", Status = 0x89, Data = [52, 0] },
                new MidiEvent { Tick = 4800, Order = 8, Kind = "meta", MetaType = 0x2f, Data = [] }
            ],
            Notes = []
        };
        shrinkTrack.Notes = PairNotes(shrinkTrack);
        var shrinkDocument = new MidiDocument { Format = 0, Division = 480, Tracks = [shrinkTrack] };
        ResizeSection(shrinkDocument, "MA", -1);
        var shrunkSections = BuildSections(shrinkDocument);
        var crossingNote = shrinkTrack.Notes.Single(note => note.Pitch == 48);
        Assert(shrunkSections.Single(section => section.Key == "MA").EndTick == 1920 &&
            shrunkSections.Single(section => section.Key == "FA").StartTick == 1920,
            "reduzir compasso define o novo limite da seção");
        Assert(crossingNote.End.Tick == 1920 && !shrinkTrack.Notes.Any(note => note.Pitch == 50) &&
            shrinkTrack.Notes.Any(note => note.Pitch == 52 && note.StartTick == 2080),
            "reduzir compasso corta nota cruzada, remove a cauda e desloca conteúdo seguinte");

        var boundaryTick = shrunkSections.Single(section => section.Key == "FA").StartTick;
        var rejected = false;
        try
        {
            ResizeSection(shrinkDocument, "MA", -1);
        }
        catch (InvalidOperationException)
        {
            rejected = true;
        }
        Assert(rejected && BuildSections(shrinkDocument).Single(section => section.Key == "FA").StartTick == boundaryTick,
            "impede reduzir seção para menos de um compasso");

        var roundTrip = Parse(Serialize(shrinkDocument));
        Assert(BuildSections(roundTrip).Select(section => (section.Key, section.StartTick, section.EndTick))
            .SequenceEqual(shrunkSections.Select(section => (section.Key, section.StartTick, section.EndTick))),
            "duração ajustada permanece após salvar e reabrir");
    }

    private static void TestSectionReorder()
    {
        var markerTrack = new MidiTrack
        {
            Index = 0,
            Events =
            [
                new MidiEvent { Tick = 0, Order = 0, Kind = "meta", MetaType = 0x51, Data = [7, 0xa1, 0x20] },
                new MidiEvent { Tick = 10, Order = 1, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SMainA") },
                new MidiEvent { Tick = 20, Order = 2, Kind = "channel", Status = 0xb0, Data = [7, 22] },
                new MidiEvent { Tick = 30, Order = 3, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SMainB") },
                new MidiEvent { Tick = 40, Order = 4, Kind = "channel", Status = 0xb0, Data = [7, 33] },
                new MidiEvent { Tick = 50, Order = 5, Kind = "meta", MetaType = 0x2f, Data = [] }
            ],
            Notes = []
        };
        var noteTrack = new MidiTrack
        {
            Index = 1,
            Events =
            [
                new MidiEvent { Tick = 12, Order = 0, Kind = "channel", Status = 0x90, Data = [60, 80] },
                new MidiEvent { Tick = 18, Order = 1, Kind = "channel", Status = 0x80, Data = [60, 0] },
                new MidiEvent { Tick = 34, Order = 2, Kind = "channel", Status = 0x90, Data = [64, 92] },
                new MidiEvent { Tick = 40, Order = 3, Kind = "channel", Status = 0x80, Data = [64, 0] },
                new MidiEvent { Tick = 50, Order = 4, Kind = "meta", MetaType = 0x2f, Data = [] }
            ],
            Notes = []
        };
        noteTrack.Notes = PairNotes(noteTrack);
        var document = new MidiDocument
        {
            Format = 1,
            Division = 480,
            Tracks = [markerTrack, noteTrack]
        };

        ReorderSections(document, ["MB", "MA"]);

        var reorderedSections = BuildSections(document).Where(section => section.IsAvailable)
            .ToDictionary(section => section.Key);
        var notes = document.Tracks.SelectMany(track => track.Notes)
            .OrderBy(note => note.Pitch).ToList();
        var controllers = markerTrack.Events.Where(item =>
            item.Kind == "channel" && (item.Status & 0xf0) == 0xb0).ToList();
        var roundTrip = Parse(Serialize(document));
        Assert(reorderedSections["MB"].StartTick == 10 && reorderedSections["MB"].EndTick == 30 &&
            reorderedSections["MA"].StartTick == 30 && reorderedSections["MA"].EndTick == 50 &&
            notes.Select(note => (note.Pitch, note.StartTick, note.Duration, note.Velocity))
                .SequenceEqual(new[] { (60, 32L, 6L, 80), (64, 14L, 6L, 92) }) &&
            controllers.Single(item => item.Data[1] == 22).Tick == 40 &&
            controllers.Single(item => item.Data[1] == 33).Tick == 20 &&
            roundTrip.Tracks[0].Events.Single(item => item.Kind == "meta" && item.MetaType == 0x51).Tick == 0 &&
            roundTrip.Tracks[1].Notes.OrderBy(note => note.Pitch)
                .Select(note => (note.Pitch, note.StartTick, note.Duration))
                .SequenceEqual(new[] { (60, 32L, 6L), (64, 14L, 6L) }),
            "reordenação move eventos e notas entre faixas preservando duração e pre-roll");
    }

    private static void TestMixerControllerScopes()
    {
        var firstSection = new StyleSection("SInt", "Intro", "Intro 1")
        {
            StartTick = 0,
            EndTick = 100,
            IsAvailable = true
        };
        var secondSection = new StyleSection("Main A", "Main", "Main A")
        {
            StartTick = 100,
            EndTick = 200,
            IsAvailable = true
        };

        MidiEvent NoteEvent(long tick, int order, int status, int pitch, int velocity) => new()
        {
            Tick = tick,
            Order = order,
            Kind = "channel",
            Status = status,
            Data = [(byte)pitch, (byte)velocity]
        };

        MidiEvent Controller(long tick, int order, int number, int value) => new()
        {
            Tick = tick,
            Order = order,
            Kind = "channel",
            Status = 0xb9,
            Data = [(byte)number, (byte)value]
        };

        var firstStart = NoteEvent(10, 4, 0x99, 36, 96);
        var firstEnd = NoteEvent(20, 5, 0x89, 36, 0);
        var secondStart = NoteEvent(110, 9, 0x99, 38, 96);
        var secondEnd = NoteEvent(120, 10, 0x89, 38, 0);
        NotePair Pair(MidiEvent start, MidiEvent end, int pitch) => new()
        {
            Start = start,
            End = end,
            Channel = 9,
            TrackIndex = 0,
            Pitch = pitch,
            Velocity = 96,
            StartTick = start.Tick,
            Duration = end.Tick - start.Tick
        };
        var firstNote = Pair(firstStart, firstEnd, 36);
        var secondNote = Pair(secondStart, secondEnd, 38);
        var track = new MidiTrack
        {
            Index = 0,
            Events =
            [
                new MidiEvent { Tick = 0, Order = 0, Kind = "meta", MetaType = 0x06, Data = "SInt"u8.ToArray() },
                Controller(5, 1, 7, 95),
                Controller(6, 2, 10, 64),
                Controller(7, 3, 91, 40),
                firstStart,
                firstEnd,
                new MidiEvent { Tick = 100, Order = 6, Kind = "meta", MetaType = 0x06, Data = "Main A"u8.ToArray() },
                Controller(105, 7, 7, 80),
                Controller(150, 8, 7, 60),
                secondStart,
                secondEnd
            ],
            Notes = [firstNote, secondNote]
        };
        var document = new MidiDocument { Format = 0, Division = 480, Tracks = [track] };
        var firstChannel = BuildChannels(document, firstSection).Single();
        var secondChannel = BuildChannels(document, secondSection).Single();
        Assert(firstChannel.Volume == 95 && !firstChannel.AutomatedControllers.Contains(7) &&
            firstChannel.Pan == 64 && firstChannel.Reverb == 40,
            "leitura dos valores iniciais de mixer por seção");
        Assert(secondChannel.Volume == 80 && secondChannel.AutomatedControllers.Contains(7),
            "detecção de automação de controlador na seção");

        SetControllerForScope(document, firstChannel, 7, 88, firstSection,
            [firstSection, secondSection], applyToAll: true);
        var firstVolume = track.Events.Single(item => item.Kind == "channel" &&
            (item.Status & 0xf0) == 0xb0 && item.Data[0] == 7 && item.Tick == 5);
        var secondValues = track.Events.Where(item => item.Kind == "channel" &&
                (item.Status & 0xf0) == 0xb0 && item.Data[0] == 7 &&
                item.Tick >= secondSection.StartTick && item.Tick < secondSection.EndTick)
            .OrderBy(item => item.Tick).Select(item => item.Data[1]).ToArray();
        Assert(firstVolume.Data[1] == 88 && firstChannel.Volume == 88 &&
            secondValues.SequenceEqual(new byte[] { 80, 60 }),
            "edição global preserva seções com automação");
        SetControllerForScope(document, firstChannel, 7, 127, firstSection,
            [firstSection, secondSection], applyToAll: false);
        Assert(firstVolume.Data[1] == 127 && firstChannel.Volume == 127,
            "volume ajustado é enviado como CC7 direto");

        var emptyMarker = new MidiEvent
        {
            Tick = 0,
            Order = 0,
            Kind = "meta",
            MetaType = 0x06,
            Data = "SInt"u8.ToArray()
        };
        var emptyStart = NoteEvent(10, 1, 0x99, 36, 96);
        var emptyEnd = NoteEvent(20, 2, 0x89, 36, 0);
        var emptyNote = Pair(emptyStart, emptyEnd, 36);
        var emptyTrack = new MidiTrack
        {
            Index = 0,
            Events = [emptyMarker, emptyStart, emptyEnd],
            Notes = [emptyNote]
        };
        var emptyDocument = new MidiDocument { Format = 0, Division = 480, Tracks = [emptyTrack] };
        var emptyChannel = BuildChannels(emptyDocument, firstSection).Single();
        Assert(emptyChannel.Volume == 100 && !emptyTrack.Events.Any(item => item.Kind == "channel" &&
            (item.Status & 0xf0) == 0xb0 && item.Data[0] == 7),
            "valores padrão do mixer não são gravados automaticamente");
        SetControllerForScope(emptyDocument, emptyChannel, 7, 77, firstSection,
            [firstSection], applyToAll: false);
        var inserted = emptyTrack.Events.Single(item => item.Kind == "channel" &&
            (item.Status & 0xf0) == 0xb0 && item.Data[0] == 7);
        Assert(inserted.Tick == firstSection.StartTick && inserted.Data[1] == 77 &&
            inserted.Order == emptyMarker.Order + 1,
            "novo controlador é inserido no início da seção após o marcador");
    }

    private static void TestRangeCopyPaste()
    {
        NotePair SourceNote(int pitch, int velocity, long start, long duration) => new()
        {
            Start = new MidiEvent { Data = [(byte)pitch, (byte)velocity] },
            End = new MidiEvent { Data = [(byte)pitch, 0] },
            Pitch = pitch,
            Velocity = velocity,
            StartTick = start,
            Duration = duration
        };

        var copied = CopyNoteRange(
        [
            SourceNote(60, 82, 80, 50),
            SourceNote(64, 91, 140, 100),
            SourceNote(67, 75, 250, 30)
        ], 100, 220);
        var destination = new StyleSection("PA", "MAIN", "PASTE")
        {
            StartTick = 500,
            EndTick = 620,
            IsAvailable = true
        };
        var plan = PlanNotePaste(copied.Append(new NoteCopy(70, 130, 10, 65)).ToArray(),
            destination, targetTick: 550, snapTicks: 30);
        var pastedNotes = new[]
        {
            SourceNote(60, 82, 560, 30),
            SourceNote(64, 91, 600, 20)
        };
        using var selectionRoll = new PianoRollControl(480, pastedNotes,
            Color.FromArgb(201, 243, 107), destination.StartTick, destination.EndTick);
        selectionRoll.SetSelectedNotes(pastedNotes, pastedNotes[1], notify: false);
        selectionRoll.SetSelectedNotes(selectionRoll.SelectedNotes, pastedNotes[1], notify: false);
        var groupNotes = new[]
        {
            SourceNote(60, 82, 520, 30),
            SourceNote(64, 91, 560, 40)
        };
        var groupMoveStates = groupNotes.Select(note =>
            new PianoRollControl.NoteDragState(
                note, note.StartTick, note.Duration, note.Pitch)).ToArray();
        var groupMoved = PianoRollControl.ApplySelectedNoteMove(
            groupMoveStates, 520, 600, 5, 500, 620);
        var rangeDeleteNotes = new[]
        {
            TrackedNote(60, 10, 20, 0),
            TrackedNote(64, 50, 10, 2)
        };
        var rangeDeleteTrack = new MidiTrack
        {
            Index = 0,
            Events = rangeDeleteNotes.SelectMany(note => new[] { note.Start, note.End })
                .Append(new MidiEvent { Tick = 100, Order = 4, Kind = "meta", MetaType = 0x2f })
                .ToList(),
            Notes = rangeDeleteNotes.ToList()
        };
        var rangeDeleteDocument = new MidiDocument
        {
            Format = 0,
            Division = 480,
            Tracks = [rangeDeleteTrack]
        };
        var rangeDeleteTargets = FindNotesIntersectingRange(rangeDeleteTrack.Notes, 15, 25);
        var deletedCount = RemoveNotePairs(rangeDeleteDocument, rangeDeleteTargets);

        Assert(copied.SequenceEqual(new[]
            {
                new NoteCopy(60, 0, 30, 82),
                new NoteCopy(64, 40, 80, 91)
            }) &&
            plan.Notes.SequenceEqual(new[]
            {
                new NoteCopy(60, 60, 30, 82),
                new NoteCopy(64, 100, 20, 91)
            }) &&
            plan.Clipped == 1 && plan.Skipped == 1,
            "cópia de trecho corta notas nas bordas e colagem respeita grade e fim da seção");
        Assert(selectionRoll.SelectedNotes.SequenceEqual(pastedNotes) &&
            ReferenceEquals(selectionRoll.SelectedNote, pastedNotes[1]),
            "notas coladas permanecem selecionadas juntas com uma nota principal");
        Assert(groupMoved && groupNotes.Select(note =>
                (note.StartTick, note.Duration, note.Pitch, note.Start.Tick, note.End.Tick))
            .SequenceEqual(new[] { (540L, 30L, 65, 540L, 570L), (580L, 40L, 69, 580L, 620L) }),
            "movimentação em grupo preserva intervalos e limita o conjunto à seção");
        Assert(deletedCount == 1 && rangeDeleteTrack.Notes.Select(note => note.Pitch)
                .SequenceEqual(new[] { 64 }) &&
            !rangeDeleteTrack.Events.Contains(rangeDeleteNotes[0].Start) &&
            !rangeDeleteTrack.Events.Contains(rangeDeleteNotes[0].End),
            "exclusão de trecho remove notas que o cruzam e preserva as externas");

        NotePair TrackedNote(int pitch, long start, long duration, int order)
        {
            var startEvent = new MidiEvent
            {
                Tick = start, Order = order, Kind = "channel", Status = 0x90,
                Data = [(byte)pitch, 90]
            };
            var endEvent = new MidiEvent
            {
                Tick = start + duration, Order = order + 1,
                Kind = "channel", Status = 0x80, Data = [(byte)pitch, 0]
            };
            return new NotePair
            {
                Start = startEvent, End = endEvent, Channel = 0, TrackIndex = 0,
                Pitch = pitch, Velocity = 90, StartTick = start, Duration = duration
            };
        }
    }

    private static void TestSectionPatch()
    {
        var targetTrack = new MidiTrack
        {
            Index = 0,
            Events =
            [
                new MidiEvent { Tick = 0, Order = 0, Kind = "channel", Status = 0xb0, Data = [0, 1] },
                new MidiEvent { Tick = 0, Order = 1, Kind = "channel", Status = 0xb0, Data = [32, 2] },
                new MidiEvent { Tick = 0, Order = 2, Kind = "channel", Status = 0xc0, Data = [3] },
                new MidiEvent { Tick = 100, Order = 0, Kind = "channel", Status = 0xb0, Data = [0, 4] },
                new MidiEvent { Tick = 100, Order = 1, Kind = "channel", Status = 0xb0, Data = [32, 5] },
                new MidiEvent { Tick = 100, Order = 2, Kind = "channel", Status = 0xc0, Data = [6] },
                new MidiEvent { Tick = 100, Order = 3, Kind = "channel", Status = 0x90, Data = [60, 90] },
                new MidiEvent { Tick = 120, Order = 4, Kind = "channel", Status = 0x80, Data = [60, 0] },
                new MidiEvent { Tick = 100, Order = 5, Kind = "channel", Status = 0xb1, Data = [0, 7] },
                new MidiEvent { Tick = 100, Order = 6, Kind = "channel", Status = 0xb1, Data = [32, 8] },
                new MidiEvent { Tick = 100, Order = 7, Kind = "channel", Status = 0xc1, Data = [9] },
                new MidiEvent { Tick = 120, Order = 8, Kind = "meta", MetaType = 0x2f }
            ],
            Notes = []
        };
        var document = new MidiDocument
        {
            Format = 0,
            Division = 480,
            Tracks = [targetTrack]
        };
        var section = new StyleSection("MA", "MAIN", "MAIN A")
        {
            StartTick = 100,
            EndTick = 200,
            IsAvailable = true
        };

        SetPatchAtSection(document, section, channel: 0, bankMsb: 10, bankLsb: 11, program: 12);
        var atStart = targetTrack.Events.Where(midiEvent => midiEvent.Tick == section.StartTick).ToList();
        var channelZeroPatch = atStart.Where(midiEvent =>
            (midiEvent.Status & 0x0f) == 0 &&
            ((midiEvent.Status & 0xf0) == 0xc0 ||
             (midiEvent.Status & 0xf0) == 0xb0 && midiEvent.Data[0] is 0 or 32)).ToList();
        var noteOn = atStart.Single(midiEvent =>
            (midiEvent.Status & 0xf0) == 0x90 && midiEvent.Data[0] == 60);
        var roundTrip = Parse(Serialize(document));
        var loadedPatch = GetPatchAtSection(roundTrip, section, 0);
        var otherChannelPatch = GetPatchAtSection(roundTrip, section, 1);
        var orderedAtStart = roundTrip.Tracks[0].Events
            .Where(midiEvent => midiEvent.Tick == section.StartTick).ToList();

        Assert(channelZeroPatch.Count == 3 &&
            channelZeroPatch.All(midiEvent => midiEvent.Order < noteOn.Order) &&
            loadedPatch == (10, 11, 12) &&
            otherChannelPatch == (7, 8, 9) &&
            orderedAtStart.FindIndex(midiEvent => midiEvent.Status == 0xc0) <
            orderedAtStart.FindIndex(midiEvent =>
                (midiEvent.Status & 0xf0) == 0x90 && midiEvent.Data[0] == 60),
            "timbre da seção substitui o patch no início, precede as notas e preserva outros canais após reabrir");
    }

    private static void TestStyleSections()
    {
        var events = new List<MidiEvent>();
        var order = 0;
        void Marker(long tick, string name) => events.Add(new MidiEvent
        {
            Tick = tick,
            Order = order++,
            Kind = "meta",
            MetaType = 0x06,
            Data = Encoding.ASCII.GetBytes(name)
        });
        Marker(0, "SMainA");
        for (var channel = 8; channel < 16; channel++)
            events.Add(new MidiEvent
            {
                Tick = 0,
                Order = order++,
                Kind = "channel",
                Status = 0xb0 | channel,
                Data = [7, 100]
            });
        events.Add(new MidiEvent
        {
            Tick = 24, Order = order++, Kind = "channel", Status = 0x9a, Data = [48, 96]
        });
        events.Add(new MidiEvent
        {
            Tick = 96, Order = order++, Kind = "channel", Status = 0x8a, Data = [48, 0]
        });
        Marker(96, "SFillInAA");
        events.Add(new MidiEvent
        {
            Tick = 120, Order = order++, Kind = "channel", Status = 0x9a, Data = [50, 96]
        });
        events.Add(new MidiEvent
        {
            Tick = 192, Order = order++, Kind = "channel", Status = 0x8a, Data = [50, 0]
        });
        events.Add(new MidiEvent
        {
            Tick = 240, Order = order, Kind = "meta", MetaType = 0x2f, Data = []
        });
        var track = new MidiTrack { Index = 0, Events = events, Notes = [] };
        track.Notes = PairNotes(track);
        var document = new MidiDocument { Format = 0, Division = 480, Tracks = [track] };
        var sections = BuildSections(document);
        var mainA = sections.Single(section => section.Key == "MA");
        var fillA = sections.Single(section => section.Key == "FA");
        Assert(mainA.IsAvailable && mainA.StartTick == 0 && mainA.EndTick == 96,
            "detecção dos limites Main A");
        Assert(fillA.IsAvailable && fillA.StartTick == 96 && fillA.EndTick == 240,
            "detecção dos limites Fill In A");
        var mainChannels = BuildChannels(document, mainA);
        var partNames = Enumerable.Range(8, 8)
            .Select(number => mainChannels.Single(channel => channel.Number == number).Name);
        Assert(partNames.SequenceEqual(new[]
            { "Rhythm 1", "Rhythm 2", "Bass", "Chord 1", "Chord 2", "Pad", "Phrase 1", "Phrase 2" }),
            "nomes das oito partes Yamaha");
        var bass = mainChannels.Single(channel => channel.Number == 10);
        Assert(bass.Name == "Bass" && bass.Notes.Count == 1 && bass.Notes[0].Pitch == 48,
            "nome Yamaha Bass no canal MIDI 11 e filtro de seção");
        var fillBass = BuildChannels(document, fillA).Single(channel => channel.Number == 10);
        Assert(fillBass.Name == "Bass" && fillBass.Notes.Count == 1 && fillBass.Notes[0].Pitch == 50,
            "conteúdo separado por seção");

        var introTrack = new MidiTrack
        {
            Index = 0,
            Events =
            [
                new MidiEvent { Tick = 0, Order = 0, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SInt") },
                new MidiEvent { Tick = 12, Order = 1, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SInt1") },
                new MidiEvent { Tick = 96, Order = 2, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SInt2") },
                new MidiEvent { Tick = 192, Order = 3, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SInt3") },
                new MidiEvent { Tick = 288, Order = 4, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SMainA") },
                new MidiEvent { Tick = 384, Order = 5, Kind = "meta", MetaType = 0x2f, Data = [] }
            ],
            Notes = []
        };
        var duplicateIntroTrack = new MidiTrack
        {
            Index = 1,
            Events =
            [
                new MidiEvent { Tick = 24, Order = 0, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SInt") }
            ],
            Notes = []
        };
        var introSections = BuildSections(new MidiDocument
        {
            Format = 1,
            Division = 480,
            Tracks = [introTrack, duplicateIntroTrack]
        });
        Assert(introSections.Single(section => section.Key == "I1") is
            { IsAvailable: true, StartTick: 0, EndTick: 96 } &&
            introSections.Single(section => section.Key == "I2") is
            { IsAvailable: true, StartTick: 96, EndTick: 192 } &&
            introSections.Single(section => section.Key == "I3") is
            { IsAvailable: true, StartTick: 192, EndTick: 288 },
            "limites Intro 1–3 com marcadores repetidos em outras faixas");

        var crossFillOnly = BuildSections(new MidiDocument
        {
            Format = 0,
            Division = 480,
            Tracks =
            [
                new MidiTrack
                {
                    Index = 0,
                    Events =
                    [
                        new MidiEvent { Tick = 0, Order = 0, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SFillInBA") },
                        new MidiEvent { Tick = 96, Order = 1, Kind = "meta", MetaType = 0x2f, Data = [] }
                    ],
                    Notes = []
                }
            ]
        });
        Assert(!crossFillOnly.Single(section => section.Key == "FA").IsAvailable &&
            !crossFillOnly.Single(section => section.Key == "FB").IsAvailable &&
            crossFillOnly.Single(section => section.Key == "BR") is
                { IsAvailable: true, StartTick: 0, EndTick: 96 },
            "Fill In BA deve ser Break, sem ser classificado como Fill A ou B");

        var fillDWithCrossMarkers = BuildSections(new MidiDocument
        {
            Format = 0,
            Division = 480,
            Tracks =
            [
                new MidiTrack
                {
                    Index = 0,
                    Events =
                    [
                        new MidiEvent { Tick = 0, Order = 0, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SFillInDD") },
                        new MidiEvent { Tick = 24, Order = 1, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SFillInDA") },
                        new MidiEvent { Tick = 48, Order = 2, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SFillInDB") },
                        new MidiEvent { Tick = 72, Order = 3, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SFillInDC") },
                        new MidiEvent { Tick = 96, Order = 4, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("SMainA") },
                        new MidiEvent { Tick = 120, Order = 5, Kind = "meta", MetaType = 0x2f, Data = [] }
                    ],
                    Notes = []
                }
            ]
        });
        Assert(fillDWithCrossMarkers.Single(section => section.Key == "FD") is
            { IsAvailable: true, StartTick: 0, EndTick: 24 },
            "Fill D deve terminar no próximo marcador Fill, mesmo quando for uma transição cruzada");

        var sx600Markers = new (long Tick, string Name)[]
        {
            (0, "SInt"), (7680, "Main A"), (391680, "Fill In AA"),
            (399360, "Fill In BB"), (407040, "Fill In CC"), (414720, "Fill In DD"),
            (422400, "Intro A"), (430080, "Intro B"), (445440, "Intro C"),
            (476160, "Ending A"), (491520, "Ending B"), (737280, "Ending C"),
            (983040, "Fill In BA")
        };
        var sx600Track = new MidiTrack
        {
            Index = 0,
            Events = sx600Markers.Select((marker, index) => new MidiEvent
            {
                Tick = marker.Tick,
                Order = index,
                Kind = "meta",
                MetaType = 0x06,
                Data = Encoding.ASCII.GetBytes(marker.Name)
            }).Append(new MidiEvent
            {
                Tick = 990720,
                Order = sx600Markers.Length,
                Kind = "meta",
                MetaType = 0x2f,
                Data = []
            }).ToList(),
            Notes = []
        };
        var sx600Sections = BuildSections(new MidiDocument
        {
            Format = 0,
            Division = 1920,
            Tracks = [sx600Track]
        });
        Assert(sx600Sections.Single(section => section.Key == "FD") is
            { IsAvailable: true, StartTick: 414720, EndTick: 422400 } &&
            sx600Sections.Single(section => section.Key == "I1") is
            { IsAvailable: true, StartTick: 422400, EndTick: 430080 } &&
            sx600Sections.Single(section => section.Key == "I2") is
            { IsAvailable: true, StartTick: 430080, EndTick: 445440 } &&
            sx600Sections.Single(section => section.Key == "I3") is
            { IsAvailable: true, StartTick: 445440, EndTick: 476160 } &&
            sx600Sections.Single(section => section.Key == "E1") is
            { IsAvailable: true, StartTick: 476160, EndTick: 491520 } &&
            sx600Sections.Single(section => section.Key == "E2") is
            { IsAvailable: true, StartTick: 491520, EndTick: 737280 } &&
            sx600Sections.Single(section => section.Key == "E3") is
            { IsAvailable: true, StartTick: 737280, EndTick: 983040 } &&
            sx600Sections.Single(section => section.Key == "FB") is
            { IsAvailable: true, StartTick: 399360, EndTick: 407040 } &&
            sx600Sections.Single(section => section.Key == "BR") is
            { IsAvailable: true, StartTick: 983040, EndTick: 990720 },
            "marcadores SX600 e mapeamento de Fill In BA para Break");

        var explicitBreak = BuildSections(new MidiDocument
        {
            Format = 0,
            Division = 480,
            Tracks =
            [
                new MidiTrack
                {
                    Index = 0,
                    Events =
                    [
                        new MidiEvent { Tick = 0, Order = 0, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("Fill In BB") },
                        new MidiEvent { Tick = 96, Order = 1, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("Break") },
                        new MidiEvent { Tick = 192, Order = 2, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("Main A") },
                        new MidiEvent { Tick = 240, Order = 3, Kind = "meta", MetaType = 0x2f, Data = [] }
                    ],
                    Notes = []
                }
            ]
        });
        Assert(explicitBreak.Single(section => section.Key == "BR") is
            { IsAvailable: true, StartTick: 96, EndTick: 192 } &&
            explicitBreak.Single(section => section.Key == "FB") is
            { IsAvailable: true, StartTick: 0, EndTick: 96 },
            "Break explícito deve ter prioridade sobre o alias Fill In BB");

        var fallbackBreak = BuildSections(new MidiDocument
        {
            Format = 0,
            Division = 480,
            Tracks =
            [
                new MidiTrack
                {
                    Index = 0,
                    Events =
                    [
                        new MidiEvent { Tick = 0, Order = 0, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("Fill In BB") },
                        new MidiEvent { Tick = 96, Order = 1, Kind = "meta", MetaType = 0x06, Data = Encoding.ASCII.GetBytes("Main A") },
                        new MidiEvent { Tick = 192, Order = 2, Kind = "meta", MetaType = 0x2f, Data = [] }
                    ],
                    Notes = []
                }
            ]
        });
        Assert(fallbackBreak.Single(section => section.Key == "BR") is
            { IsAvailable: true, StartTick: 0, EndTick: 96 },
            "Fill In BB deve continuar como último fallback se BA ou Break explícito não existir");
    }

    public static void ApplyNote(NotePair note)
    {
        note.Start.Tick = note.StartTick;
        note.End.Tick = checked(note.StartTick + note.Duration);
        note.Start.Data[0] = (byte)note.Pitch;
        note.Start.Data[1] = (byte)note.Velocity;
        note.End.Data[0] = (byte)note.Pitch;
    }

    public static int QuantizeNotes(IEnumerable<NotePair> notes, long timelineStartTick,
        long? timelineEndTick, int snapTicks, int strength, bool quantizeDuration)
    {
        if (snapTicks <= 0)
            throw new ArgumentOutOfRangeException(nameof(snapTicks));
        if (strength is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(strength));

        var changed = 0;
        foreach (var note in notes.ToArray())
        {
            var snappedStart = PianoRollControl.SnapTickToGrid(
                note.StartTick, timelineStartTick, snapTicks);
            var nextStart = strength == 100
                ? snappedStart
                : note.StartTick + (long)Math.Round((snappedStart - note.StartTick) *
                    (strength / 100d));

            var minimumStart = timelineStartTick;
            var maximumStart = timelineEndTick is { } end
                ? Math.Max(minimumStart, end - 1)
                : 0x0fffffffL;
            nextStart = Math.Clamp(nextStart, minimumStart, maximumStart);

            var nextDuration = note.Duration;
            if (quantizeDuration)
            {
                var endTick = checked(nextStart + note.Duration);
                var snappedEnd = PianoRollControl.SnapTickToGrid(
                    endTick, timelineStartTick, snapTicks);
                var nextEnd = strength == 100
                    ? snappedEnd
                    : endTick + (long)Math.Round((snappedEnd - endTick) * (strength / 100d));
                var sectionEnd = timelineEndTick ?? 0x0fffffffL;
                nextEnd = Math.Clamp(nextEnd, nextStart + 1, sectionEnd);
                nextDuration = nextEnd - nextStart;
            }

            if (nextStart == note.StartTick && nextDuration == note.Duration)
                continue;
            note.StartTick = nextStart;
            note.Duration = nextDuration;
            ApplyNote(note);
            changed++;
        }
        return changed;
    }

    public static int SetNoteVelocity(IEnumerable<NotePair> notes, int velocity)
    {
        if (velocity is < 1 or > 127)
            throw new ArgumentOutOfRangeException(nameof(velocity),
                "A velocity MIDI deve ficar entre 1 e 127.");

        var changed = 0;
        foreach (var note in notes)
        {
            if (note.Velocity == velocity)
                continue;
            note.Velocity = velocity;
            ApplyNote(note);
            changed++;
        }
        return changed;
    }

    public static NoteDuplicationPlan PlanNoteDuplication(IEnumerable<NotePair> sourceNotes,
        long sourceStartTick, long destinationLength)
    {
        if (destinationLength <= 0)
            throw new ArgumentOutOfRangeException(nameof(destinationLength));

        var copies = new List<NoteCopy>();
        var clipped = 0;
        var skipped = 0;
        foreach (var note in sourceNotes)
        {
            var relativeStart = note.StartTick - sourceStartTick;
            if (relativeStart < 0 || relativeStart >= destinationLength)
            {
                skipped++;
                continue;
            }

            var end = checked(relativeStart + note.Duration);
            if (end > destinationLength)
            {
                end = destinationLength;
                clipped++;
            }
            if (end <= relativeStart)
            {
                skipped++;
                continue;
            }

            copies.Add(new NoteCopy(note.Pitch, relativeStart, end - relativeStart, note.Velocity));
        }

        return new NoteDuplicationPlan(copies, clipped, skipped);
    }

    public static IReadOnlyList<NoteCopy> CopyNoteRange(IEnumerable<NotePair> sourceNotes,
        long rangeStartTick, long rangeEndTick)
    {
        if (rangeEndTick <= rangeStartTick)
            return [];

        return sourceNotes
            .Select(note =>
            {
                var start = Math.Max(note.StartTick, rangeStartTick);
                var end = Math.Min(checked(note.StartTick + note.Duration), rangeEndTick);
                return end > start
                    ? new NoteCopy(note.Pitch, start - rangeStartTick, end - start, note.Velocity)
                    : null;
            })
            .Where(copy => copy is not null)
            .Select(copy => copy!)
            .ToArray();
    }

    public static NoteDuplicationPlan PlanNotePaste(IReadOnlyList<NoteCopy> copies,
        StyleSection destinationSection, long targetTick, int snapTicks)
    {
        if (!destinationSection.IsAvailable ||
            destinationSection.EndTick <= destinationSection.StartTick)
            throw new ArgumentException("A seção de destino não está disponível.", nameof(destinationSection));
        if (snapTicks <= 0)
            throw new ArgumentOutOfRangeException(nameof(snapTicks));

        var sectionLength = destinationSection.EndTick - destinationSection.StartTick;
        var snappedTick = PianoRollControl.SnapTickToGrid(
            targetTick, destinationSection.StartTick, snapTicks);
        var pasteOffset = Math.Clamp(snappedTick - destinationSection.StartTick, 0, sectionLength);
        var plannedCopies = new List<NoteCopy>();
        var clipped = 0;
        var skipped = 0;
        foreach (var copy in copies)
        {
            var start = checked(pasteOffset + copy.RelativeStart);
            if (start >= sectionLength)
            {
                skipped++;
                continue;
            }

            var end = checked(start + copy.Duration);
            if (end > sectionLength)
            {
                end = sectionLength;
                clipped++;
            }
            if (end <= start)
            {
                skipped++;
                continue;
            }

            plannedCopies.Add(copy with { RelativeStart = start, Duration = end - start });
        }

        return new NoteDuplicationPlan(plannedCopies, clipped, skipped);
    }

    public static IReadOnlyList<NotePair> FindNotesIntersectingRange(
        IEnumerable<NotePair> sourceNotes, long rangeStartTick, long rangeEndTick)
    {
        if (rangeEndTick <= rangeStartTick)
            return [];

        return sourceNotes.Where(note =>
                note.StartTick < rangeEndTick &&
                checked(note.StartTick + note.Duration) > rangeStartTick)
            .ToArray();
    }

    public static int RemoveNotePairs(MidiDocument document, IEnumerable<NotePair> notes)
    {
        var targets = notes.ToHashSet();
        var removed = 0;
        foreach (var track in document.Tracks)
        {
            foreach (var note in track.Notes.Where(targets.Contains).ToArray())
            {
                track.Events.Remove(note.Start);
                track.Events.Remove(note.End);
                track.Notes.Remove(note);
                removed++;
            }
        }
        return removed;
    }

    public static List<NotePair> InsertNoteCopies(MidiDocument document, int destinationChannel,
        StyleSection destinationSection, IReadOnlyList<NoteCopy> copies)
    {
        if (destinationChannel is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(destinationChannel));
        if (!destinationSection.IsAvailable || destinationSection.EndTick <= destinationSection.StartTick)
            throw new ArgumentException("A seção de destino não está disponível.", nameof(destinationSection));
        if (document.Tracks.Count == 0)
            throw new InvalidDataException("O arquivo não contém faixas MIDI para receber as notas.");
        if (copies.Count == 0)
            return [];

        var channelInfo = BuildChannels(document, destinationSection)
            .FirstOrDefault(channel => channel.Number == destinationChannel) ??
            BuildChannels(document).FirstOrDefault(channel => channel.Number == destinationChannel);
        var trackIndex = channelInfo is { TrackIndices.Count: > 0 }
            ? channelInfo.TrackIndices.Min()
            : document.Tracks[0].Index;
        var track = document.Tracks.FirstOrDefault(item => item.Index == trackIndex) ??
            throw new InvalidDataException("Não foi possível localizar a faixa MIDI de destino.");
        var order = track.Events.Count == 0 ? 0 : track.Events.Max(item => item.Order) + 1;
        var inserted = new List<NotePair>(copies.Count);
        foreach (var copy in copies)
        {
            var startTick = checked(destinationSection.StartTick + copy.RelativeStart);
            var endTick = checked(startTick + copy.Duration);
            if (startTick < destinationSection.StartTick || endTick > destinationSection.EndTick)
                throw new InvalidDataException("Uma nota planejada excede os limites da seção de destino.");

            var start = new MidiEvent
            {
                Tick = startTick,
                Order = order++,
                Kind = "channel",
                Status = 0x90 | destinationChannel,
                Data = [(byte)copy.Pitch, (byte)copy.Velocity]
            };
            var end = new MidiEvent
            {
                Tick = endTick,
                Order = order++,
                Kind = "channel",
                Status = 0x80 | destinationChannel,
                Data = [(byte)copy.Pitch, 0]
            };
            var note = new NotePair
            {
                Start = start,
                End = end,
                Channel = destinationChannel,
                TrackIndex = track.Index,
                Pitch = copy.Pitch,
                Velocity = copy.Velocity,
                StartTick = startTick,
                Duration = copy.Duration
            };
            track.Events.Add(start);
            track.Events.Add(end);
            track.Notes.Add(note);
            inserted.Add(note);
        }

        return inserted;
    }

    public static List<NotePair> InsertRecordedNotes(MidiDocument document, int destinationChannel,
        StyleSection destinationSection, IReadOnlyList<RecordedNote> recordedNotes)
    {
        if (destinationChannel is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(destinationChannel));
        if (!destinationSection.IsAvailable ||
            destinationSection.EndTick <= destinationSection.StartTick)
            throw new ArgumentException("A seção de destino não está disponível.",
                nameof(destinationSection));
        if (document.Tracks.Count == 0)
            throw new InvalidDataException("O arquivo não contém faixas MIDI para receber as notas.");
        if (recordedNotes.Count == 0)
            return [];

        var channelInfo = BuildChannels(document, destinationSection)
            .FirstOrDefault(channel => channel.Number == destinationChannel) ??
            BuildChannels(document).FirstOrDefault(channel => channel.Number == destinationChannel);
        var trackIndex = channelInfo is { TrackIndices.Count: > 0 }
            ? channelInfo.TrackIndices.Min()
            : document.Tracks[0].Index;
        var track = document.Tracks.FirstOrDefault(item => item.Index == trackIndex) ??
            throw new InvalidDataException("Não foi possível localizar a faixa MIDI de destino.");
        var order = track.Events.Count == 0 ? 0 : track.Events.Max(item => item.Order) + 1;
        var sectionLength = destinationSection.EndTick - destinationSection.StartTick;
        var inserted = new List<NotePair>(recordedNotes.Count);
        foreach (var recordedNote in recordedNotes)
        {
            var relativeStart = Math.Max(0, recordedNote.StartTick);
            if (relativeStart >= sectionLength)
                continue;

            var startTick = checked(destinationSection.StartTick + relativeStart);
            var requestedEnd = checked(startTick + Math.Max(1, recordedNote.Duration));
            var endTick = Math.Min(destinationSection.EndTick, requestedEnd);
            var pitch = Math.Clamp(recordedNote.Pitch, 0, 127);
            var velocity = Math.Clamp(recordedNote.Velocity, 1, 127);
            var start = new MidiEvent
            {
                Tick = startTick,
                Order = order++,
                Kind = "channel",
                Status = 0x90 | destinationChannel,
                Data = [(byte)pitch, (byte)velocity]
            };
            var end = new MidiEvent
            {
                Tick = endTick,
                Order = order++,
                Kind = "channel",
                Status = 0x80 | destinationChannel,
                Data = [(byte)pitch, 0]
            };
            var note = new NotePair
            {
                Start = start,
                End = end,
                Channel = destinationChannel,
                TrackIndex = track.Index,
                Pitch = pitch,
                Velocity = velocity,
                StartTick = startTick,
                Duration = endTick - startTick
            };
            track.Events.Add(start);
            track.Events.Add(end);
            track.Notes.Add(note);
            inserted.Add(note);
        }

        return inserted;
    }

    public static long RecordingTickFromElapsed(double elapsedSeconds, double bpm, int division,
        long sectionLength)
    {
        if (!double.IsFinite(elapsedSeconds) || !double.IsFinite(bpm) || bpm <= 0 ||
            division <= 0 || sectionLength < 0)
            throw new ArgumentOutOfRangeException(nameof(elapsedSeconds),
                "Tempo, divisão MIDI e duração da seção devem ser válidos.");
        if (elapsedSeconds <= 0 || sectionLength == 0)
            return 0;
        var tick = elapsedSeconds * bpm * division / 60.0;
        if (!double.IsFinite(tick) || tick >= sectionLength)
            return sectionLength;
        return Math.Clamp((long)Math.Round(tick), 0, sectionLength);
    }

    public static (long LoopIndex, long Tick) RecordingLoopPositionFromElapsed(
        double elapsedSeconds, double bpm, int division, long sectionLength)
    {
        if (!double.IsFinite(elapsedSeconds) || !double.IsFinite(bpm) || bpm <= 0 ||
            division <= 0 || sectionLength < 0)
            throw new ArgumentOutOfRangeException(nameof(elapsedSeconds),
                "Tempo, divisão MIDI e duração da seção devem ser válidos.");
        if (elapsedSeconds <= 0 || sectionLength == 0)
            return (0, 0);

        var elapsedTicks = elapsedSeconds * bpm * division / 60.0;
        if (!double.IsFinite(elapsedTicks))
            throw new ArgumentOutOfRangeException(nameof(elapsedSeconds),
                "O tempo de gravação excede o intervalo suportado.");
        var totalTicks = elapsedTicks >= long.MaxValue
            ? long.MaxValue
            : Math.Max(0, (long)Math.Round(elapsedTicks));
        return (totalTicks / sectionLength, totalTicks % sectionLength);
    }

    public static List<(long Tick, bool Pressed, int Pitch, int Velocity)>
        BuildRecordingLoopPlaybackEvents(IEnumerable<RecordedNote> notes) =>
        notes.SelectMany(note => new[]
            {
                (note.StartTick, true, note.Pitch, note.Velocity),
                (note.StartTick + note.Duration, false, note.Pitch, 0)
            })
            .OrderBy(item => item.Item1)
            .ThenBy(item => item.Item2)
            .Select(item => (Tick: item.Item1, Pressed: item.Item2,
                Pitch: item.Item3, Velocity: item.Item4))
            .ToList();

    private static void Assert(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException($"Autoteste MIDI falhou: {description}.");
    }

    private sealed class Cursor(byte[] bytes)
    {
        public int Position { get; set; }
        public bool End => Position >= bytes.Length;

        public int ReadByte()
        {
            if (Position >= bytes.Length)
                throw new InvalidDataException("O arquivo terminou dentro de um evento MIDI.");
            return bytes[Position++];
        }

        public byte[] ReadBytes(long length)
        {
            if (length < 0 || length > bytes.Length - Position)
                throw new InvalidDataException("Os dados de um evento excedem o tamanho da faixa.");
            var result = bytes.AsSpan(Position, (int)length).ToArray();
            Position += (int)length;
            return result;
        }

        public int ReadVlq()
        {
            var value = 0;
            for (var count = 0; count < 4; count++)
            {
                var next = ReadByte();
                value = (value << 7) | (next & 0x7f);
                if ((next & 0x80) == 0)
                    return value;
            }
            throw new InvalidDataException("Valor MIDI VLQ inválido (mais de quatro bytes).");
        }
    }
}

internal sealed class StyleFile(string path)
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public override string ToString() => Name;
}

internal sealed class MainForm : Form
{
    internal static readonly string[] GmProgramNames =
    """
    Acoustic Grand Piano|Bright Acoustic Piano|Electric Grand Piano|Honky-tonk Piano|
    Electric Piano 1|Electric Piano 2|Harpsichord|Clavi|Celesta|Glockenspiel|Music Box|
    Vibraphone|Marimba|Xylophone|Tubular Bells|Dulcimer|Drawbar Organ|Percussive Organ|
    Rock Organ|Church Organ|Reed Organ|Accordion|Harmonica|Tango Accordion|
    Acoustic Guitar (nylon)|Acoustic Guitar (steel)|Electric Guitar (jazz)|
    Electric Guitar (clean)|Electric Guitar (muted)|Overdriven Guitar|Distortion Guitar|
    Guitar Harmonics|Acoustic Bass|Electric Bass (finger)|Electric Bass (pick)|
    Fretless Bass|Slap Bass 1|Slap Bass 2|Synth Bass 1|Synth Bass 2|Violin|Viola|Cello|
    Contrabass|Tremolo Strings|Pizzicato Strings|Orchestral Harp|Timpani|
    String Ensemble 1|String Ensemble 2|SynthStrings 1|SynthStrings 2|Choir Aahs|
    Voice Oohs|Synth Voice|Orchestra Hit|Trumpet|Trombone|Tuba|Muted Trumpet|
    French Horn|Brass Section|SynthBrass 1|SynthBrass 2|Soprano Sax|Alto Sax|Tenor Sax|
    Baritone Sax|Oboe|English Horn|Bassoon|Clarinet|Piccolo|Flute|Recorder|Pan Flute|
    Blown Bottle|Shakuhachi|Whistle|Ocarina|Lead 1 (square)|Lead 2 (sawtooth)|
    Lead 3 (calliope)|Lead 4 (chiff)|Lead 5 (charang)|Lead 6 (voice)|Lead 7 (fifths)|
    Lead 8 (bass + lead)|Pad 1 (new age)|Pad 2 (warm)|Pad 3 (polysynth)|Pad 4 (choir)|
    Pad 5 (bowed)|Pad 6 (metallic)|Pad 7 (halo)|Pad 8 (sweep)|FX 1 (rain)|
    FX 2 (soundtrack)|FX 3 (crystal)|FX 4 (atmosphere)|FX 5 (brightness)|
    FX 6 (goblins)|FX 7 (echoes)|FX 8 (sci-fi)|Sitar|Banjo|Shamisen|Koto|Kalimba|
    Bag pipe|Fiddle|Shanai|Tinkle Bell|Agogo|Steel Drums|Woodblock|Taiko Drum|
    Melodic Tom|Synth Drum|Reverse Cymbal|Guitar Fret Noise|Breath Noise|Seashore|
    Bird Tweet|Telephone Ring|Helicopter|Applause|Gunshot
    """.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static readonly Color Background = Color.FromArgb(17, 21, 18);
    private static readonly Color Panel = Color.FromArgb(26, 32, 27);
    private static readonly Color Raised = Color.FromArgb(34, 41, 35);
    private static readonly Color Border = Color.FromArgb(54, 65, 55);
    private static readonly Color Ink = Color.FromArgb(235, 241, 234);
    private static readonly Color Muted = Color.FromArgb(151, 164, 151);
    private static readonly Color Accent = Color.FromArgb(201, 243, 107);
    private static readonly Color[] ChannelColors =
    [
        Color.FromArgb(201, 243, 107), Color.FromArgb(93, 197, 230), Color.FromArgb(242, 165, 104),
        Color.FromArgb(200, 140, 235), Color.FromArgb(240, 126, 151), Color.FromArgb(111, 212, 169),
        Color.FromArgb(234, 213, 106), Color.FromArgb(120, 162, 245), Color.FromArgb(222, 154, 222),
        Color.FromArgb(160, 205, 112), Color.FromArgb(236, 177, 115), Color.FromArgb(118, 209, 211),
        Color.FromArgb(230, 131, 109), Color.FromArgb(165, 164, 238), Color.FromArgb(207, 220, 125),
        Color.FromArgb(132, 186, 233)
    ];
    private static readonly string RecentFilesConfigPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RithmLab", "recent.json");
    private static readonly string CasmReferencePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RithmLab", "casm-reference.casm");

    private sealed class ChannelPage
    {
        public required ChannelInfo Info { get; init; }
        public required StyleSection? Section { get; set; }
        public required TabPage Tab { get; init; }
        public required PianoRollControl PianoRoll { get; init; }
        public required ComboBox GridControl { get; init; }
        public required Label ZoomPercentLabel { get; init; }
        public required Button ZoomOutButton { get; init; }
        public required Button ZoomInButton { get; init; }
        public required Button CopyRangeButton { get; init; }
        public required Button PasteNotesButton { get; init; }
        public required NumericUpDown VelocityControl { get; init; }
        public int DefaultVelocity { get; set; } = 96;
        public bool UpdatingVelocity { get; set; }
        public bool UpdatingGrid { get; set; }
        public NotePair? SelectedNote { get; set; }
    }

    private sealed record ChannelChoice(int Number, string Name)
    {
        public override string ToString() => $"CH {Number + 1:00} - {Name}";
    }

    private sealed record GridNoteSnapshot(NotePair Note, int Pitch, int Velocity,
        long StartTick, long Duration);

    private sealed class ChannelRow
    {
        public required ChannelInfo Info { get; init; }
        public required Panel Card { get; init; }
        public required CheckBox Solo { get; init; }
        public required CheckBox Mute { get; init; }
        public required MiniPianoRollControl Roll { get; init; }
        public required ChannelActivityMeterControl ActivityMeter { get; init; }
        public required Dictionary<int, KnobControl> Knobs { get; init; }
        public List<(long Timestamp, double Amplitude)> RecentNoteOns { get; } = [];
    }

    private sealed class ChannelActivityMeterControl : Control
    {
        private const int SegmentCount = 16;
        private double _displayedLevel;

        public ChannelActivityMeterControl()
        {
            BackColor = Raised;
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.UserPaint, true);
        }

        public void SetLevel(double level)
        {
            var target = AudioMeterMath.ToDisplayLevel(level);
            var speed = target > _displayedLevel ? 0.65 : 0.28;
            var updated = _displayedLevel + (target - _displayedLevel) * speed;
            if (Math.Abs(updated - _displayedLevel) < 0.002)
                return;
            _displayedLevel = updated;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var gap = 2;
            var segmentWidth = Math.Max(1, (ClientSize.Width - (SegmentCount - 1) * gap) /
                (float)SegmentCount);
            var segmentHeight = Math.Max(1, ClientSize.Height - 2);
            var lit = (int)Math.Round(_displayedLevel * SegmentCount);
            using var empty = new SolidBrush(Border);
            using var green = new SolidBrush(Color.FromArgb(51, 209, 122));
            using var yellow = new SolidBrush(Color.FromArgb(255, 193, 7));
            using var red = new SolidBrush(Color.FromArgb(239, 83, 80));
            for (var index = 0; index < SegmentCount; index++)
            {
                var x = index * (segmentWidth + gap);
                var brush = index >= 15 ? red : index >= 13 ? yellow : green;
                e.Graphics.FillRectangle(index < lit ? brush : empty,
                    x, 1, segmentWidth, segmentHeight);
            }
        }
    }

    private sealed class StereoMeterControl : Control
    {
        private readonly double[] _displayedLevels = [0, 0];

        public StereoMeterControl()
        {
            BackColor = Background;
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.UserPaint, true);
        }

        public void SetLevels(double left, double right)
        {
            var changed = SetLevel(0, left) | SetLevel(1, right);
            if (changed)
                Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var graphics = e.Graphics;
            var barWidth = Math.Max(12, (ClientSize.Width - 42) / 2);
            var totalWidth = barWidth * 2 + 12;
            var leftX = (ClientSize.Width - totalWidth) / 2;
            var rightX = leftX + barWidth + 12;
            TextRenderer.DrawText(graphics, "ÁUDIO L/R", Font,
                new Rectangle(0, 6, ClientSize.Width, 20), Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(graphics, "L", Font,
                new Rectangle(leftX, 27, barWidth, 16), Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(graphics, "R", Font,
                new Rectangle(rightX, 27, barWidth, 16), Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            const int top = 46;
            const int gap = 2;
            var bottom = ClientSize.Height - 10;
            var availableHeight = Math.Max(0, bottom - top);
            var segments = Math.Clamp((availableHeight + gap) / 6, 8, 48);
            var segmentHeight = Math.Max(1,
                (availableHeight - (segments - 1) * gap) / (float)segments);
            using var empty = new SolidBrush(Raised);
            using var green = new SolidBrush(Color.FromArgb(51, 209, 122));
            using var yellow = new SolidBrush(Color.FromArgb(255, 193, 7));
            using var red = new SolidBrush(Color.FromArgb(239, 83, 80));
            using var border = new Pen(Border);
            for (var channel = 0; channel < 2; channel++)
            {
                var x = channel == 0 ? leftX : rightX;
                var lit = (int)Math.Round(_displayedLevels[channel] * segments);
                for (var index = 0; index < segments; index++)
                {
                    var y = bottom - (index + 1) * segmentHeight - index * gap;
                    var brush = index >= segments * 0.92 ? red
                        : index >= segments * 0.79 ? yellow
                        : green;
                    graphics.FillRectangle(index < lit ? brush : empty,
                        x, y, barWidth, segmentHeight);
                }
                graphics.DrawRectangle(border, x - 1, top - 1,
                    barWidth + 1, Math.Max(1, bottom - top + 1));
            }
        }

        private bool SetLevel(int index, double level)
        {
            var target = AudioMeterMath.ToDisplayLevel(level);
            var current = _displayedLevels[index];
            var speed = target > current ? 0.65 : 0.28;
            var updated = current + (target - current) * speed;
            if (Math.Abs(updated - current) < 0.002)
                return false;
            _displayedLevels[index] = updated;
            return true;
        }
    }

    private sealed class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
    }

    private sealed class BufferedLabel : Label
    {
        public BufferedLabel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
    }

    private sealed class BpmWheelControl : Control
    {
        private decimal _value = 120;

        public decimal Minimum { get; set; } = 30;
        public decimal Maximum { get; set; } = 300;
        public decimal Increment { get; set; } = 1;
        public event EventHandler? ValueChanged;

        public decimal Value
        {
            get => _value;
            set
            {
                var updated = Math.Clamp(value, Minimum, Maximum);
                if (_value == updated)
                    return;
                _value = updated;
                Invalidate();
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public BpmWheelControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable |
                ControlStyles.UserPaint, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleName = "Andamento de reprodução em BPM";
            AccessibleDescription = "Role a roda do mouse sobre o número para ajustar o BPM.";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            TextRenderer.DrawText(e.Graphics,
                _value.ToString(CultureInfo.InvariantCulture),
                Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Focus();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ApplyWheelDelta(e.Delta);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode is Keys.Up or Keys.Down)
            {
                Value += (e.KeyCode == Keys.Up ? 1 : -1) * Increment;
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }

        internal void ApplyWheelDelta(int delta)
        {
            if (delta == 0)
                return;
            var steps = Math.Max(1, Math.Abs(delta) / SystemInformation.MouseWheelScrollDelta);
            Value += (delta > 0 ? 1 : -1) * Increment * steps;
        }

        internal static void RunSelfTest()
        {
            using var control = new BpmWheelControl { Value = 100 };
            control.ApplyWheelDelta(120);
            if (control.Value != 101)
                throw new InvalidOperationException("A roda do mouse deve aumentar o BPM.");
            control.ApplyWheelDelta(-240);
            if (control.Value != 99)
                throw new InvalidOperationException("A roda do mouse deve reduzir o BPM por etapa.");
            control.Value = control.Maximum;
            control.ApplyWheelDelta(120);
            if (control.Value != control.Maximum)
                throw new InvalidOperationException("O BPM não pode ultrapassar o limite máximo.");
        }
    }

    private sealed record NoteUndoState(NotePair Note, int Pitch, int Velocity, long StartTick, long Duration);
    private sealed record EventUndoState(MidiEvent Event, long Tick);

    private sealed class UndoSnapshot
    {
        public required List<List<MidiEvent>> TrackEvents { get; init; }
        public required List<List<NotePair>> TrackNotes { get; init; }
        public required List<NoteUndoState> NoteStates { get; init; }
        public required List<EventUndoState> EventStates { get; init; }
        public bool RebuildTimeline { get; init; }
    }

    private readonly ListBox _library = new();
    private readonly FlowLayoutPanel _sectionList = new();
    private readonly TabControl _channelTabs = new();
    private readonly Panel _mainView = new();
    private readonly Panel _arrangementView = new();
    private readonly FlowLayoutPanel _arrangementLanes = new();
    private readonly Panel _generalMixerView = new();
    private readonly Dictionary<int, KnobControl> _generalMixerKnobs = [];
    private readonly Label _arrangementTitle = new();
    private readonly StereoMeterControl _stereoMeter = new();
    private readonly ToolTip _meterToolTip = new();
    private readonly CheckBox _showGeneralMixerToggle = new();
    private readonly CheckBox _applyControllersToAll = new();
    private readonly Button _addMidiChannelButton = new();
    private readonly ComboBox _midiInputPicker = new();
    private readonly ComboBox _midiOutputPicker = new();
    private readonly ComboBox _playbackScopePicker = new();
    private readonly Label _midiConnectionDot = new();
    private readonly Label _midiConnectionStatus = new();
    private readonly Label _fileLabel = new();
    private readonly Label _sectionHint = new();
    private readonly Label _statusLabel = new();
    private Label _trackCount = new();
    private Label _acmpStatus = new();
    private readonly BpmWheelControl _bpmControl = new();
    private ToolStripMenuItem _saveMenuItem = new("&Salvar");
    private ToolStripMenuItem _saveAsMenuItem = new("Salvar como...");
    private ToolStripMenuItem _undoMenuItem = new("&Desfazer");
    private ToolStripMenuItem _recentMenuItem = new("Recentes");
    private ToolStripMenuItem _removeCasmReferenceMenuItem = new("Remover referência CASM");
    private Button _addSectionButton = new();
    private Button _removeSectionButton = new();
    private Button _playButton = new();
    private Button _recordButton = new();
    private Button _stopButton = new();
    private CheckBox _loopRecordingToggle = new();
    private CheckBox _metronomeToggle = new();
    private Label _positionLabel = new();
    private Panel _positionMarks = new();
    private string? _lastPositionMarkKey;
    private MidiDocument? _lastPositionMarksDocument;
    private string? _lastPlaybackMetronomeBeatKey;
    private static System.Media.SoundPlayer? _accentedMetronomePlayer;
    private static System.Media.SoundPlayer? _regularMetronomePlayer;
    private readonly List<string> _recentFiles = [];
    private readonly List<StyleFile> _styles = [];
    private readonly Dictionary<int, ChannelPage> _channelPages = [];
    private readonly Dictionary<int, ChannelRow> _channelRows = [];
    private readonly Dictionary<int, MiniPianoRollControl> _arrangementRolls = [];
    private readonly Dictionary<string, Button> _sectionButtons = [];
    private Button _shortenSectionButton = new();
    private Button _lengthenSectionButton = new();
    private Button _organizeSectionButton = new();
    private readonly HashSet<int> _soloChannels = [];
    private readonly HashSet<int> _mutedChannels = [];
    private readonly HashSet<int> _inputPressedNotes = [];
    private int? _lastPlaybackChannelNumber;
    private List<StyleSection> _sections = [];
    private StyleSection? _activeSection;
    private AcmpChord? _acmpChord;
    private readonly IncomingPatchTracker _incomingPatchTracker = new();
    private readonly MidiInputService _midiInput = new();
    private readonly MidiOutputService _midiOutput = new();
    private readonly System.Windows.Forms.Timer _playbackTimer = new() { Interval = 30 };
    private readonly System.Windows.Forms.Timer _recordingTimer = new() { Interval = 30 };
    private readonly System.Windows.Forms.Timer _meterTimer = new() { Interval = 30 };
    private readonly System.Windows.Forms.Timer _midiConnectionTimer = new() { Interval = 2000 };
    private string? _midiDeviceSignature;
    private readonly System.Windows.Forms.Timer _metronomeNoteOffTimer = new() { Interval = 70 };
    private StereoAudioInputMeter? _audioInputMeter;
    private string? _audioInputDeviceId;
    private bool _audioMeterErrorReported;
    private bool _midiConnectionErrorReported;
    private long? _lastMeterPlaybackTick;
    private readonly Stack<UndoSnapshot> _undoStack = new();
    private readonly Dictionary<int, Queue<(long StartTick, int Velocity)>> _recordPending = [];
    private readonly Dictionary<int, int> _recordingLoopPlaybackActiveNotes = [];
    private readonly Dictionary<int, int> _keyboardMonitorPressedNotes = [];
    private readonly List<RecordedNote> _recordedNotes = [];
    private readonly List<RecordedNote> _recordingLoopNotes = [];
    private readonly List<(long Tick, bool Pressed, int Pitch, int Velocity)> _recordingLoopPlaybackEvents = [];
    private List<GridNoteSnapshot> _recordingAccompanimentGridSnapshot = [];
    private IReadOnlyList<NoteCopy> _noteClipboard = [];
    private MidiDocument? _document;
    private string? _currentPath;
    private bool _loading;
    private bool _dirty;
    private bool _countingIn;
    private bool _recording;
    private int? _activeEditorChannelNumber;
    private int _lastCountInBeat = -1;
    private long _countInStartedTimestamp;
    private long _recordStartedTimestamp;
    private long _recordingLoopIndex;
    private double _recordBpm = 120;
    private bool _recordingLoopEnabled;
    private bool _recordingAccompaniment;
    private bool _recordingLoopPlaybackEnabled;
    private MidiOutputDevice? _recordingLoopPlaybackDevice;
    private int _recordingLoopPlaybackEventIndex;
    private int _keyboardInputChannel;
    private int? _keyboardMonitorChannel;
    private int? _keyboardMonitorInputChannel;
    private MidiOutputDevice? _keyboardMonitorDevice;
    private bool _keyboardLocalControlDisabled;
    private int? _metronomePitch;
    private MidiOutputDevice? _metronomeDevice;
    private ChannelPage? _recordingPage;
    private StyleSection? _playbackSection;
    private string _gridResolution = "1/16";
    private int _pianoRollZoom = 100;

    internal static void RunBpmWheelSelfTest() => BpmWheelControl.RunSelfTest();

    internal static void RunMidiConnectionIndicatorSelfTest()
    {
        if (!IsKeyboardMidiDeviceName("Digital Keyboard-1") ||
            !IsKeyboardMidiDeviceName("Yamaha USB-MIDI") ||
            !IsKeyboardMidiDeviceName("PSR-SX600") ||
            IsKeyboardMidiDeviceName("Microsoft GS Wavetable Synth") ||
            IsKeyboardMidiDeviceName("MIDI 2.0 Virtual Devices"))
            throw new InvalidOperationException(
                "Autoteste falhou: identificação de portas MIDI do teclado.");
    }

    public MainForm(string? initialPath = null)
    {
        Text = "Rithm Lab — Editor de estilos para PSR-SX600";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1080, 660);
        Size = new Size(1280, 820);
        WindowState = FormWindowState.Maximized;
        BackColor = Background;
        ForeColor = Ink;
        Font = new Font("Segoe UI", 9F);
        KeyPreview = true;
        KeyDown += HandleEditorKeyDown;

        BuildInterface();
        LoadRecentFiles();
        _meterTimer.Tick += MeterTimerTick;
        _midiConnectionTimer.Tick += (_, _) => CheckMidiDeviceChanges();
        Shown += (_, _) =>
        {
            StartAudioMeter();
            CheckMidiDeviceChanges();
            _midiConnectionTimer.Start();
        };
        FormClosing += (_, e) =>
        {
            StopRecording();
            if (_dirty && MessageBox.Show(this, "Há alterações não salvas. Sair sem salvar?",
                    "Alterações não salvas", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _playbackTimer.Stop();
            _recordingTimer.Stop();
            _meterTimer.Stop();
            _midiConnectionTimer.Stop();
            _audioInputMeter?.Dispose();
            _meterToolTip.Dispose();
            DisableKeyboardMonitor();
            StopMetronomeClick();
            _metronomeNoteOffTimer.Stop();
            _midiInput.Dispose();
            _midiOutput.Dispose();
        };
        _playbackTimer.Tick += PlaybackTimerTick;
        _recordingTimer.Tick += RecordingTimerTick;
        _metronomeNoteOffTimer.Tick += (_, _) => StopMetronomeClick();
        _midiInput.NoteReceived += HandleMidiInputNote;
        _midiInput.ControllerReceived += HandleMidiInputController;
        _midiInput.ProgramChangeReceived += HandleMidiInputProgramChange;
        _midiInput.SystemExclusiveReceived += HandleMidiInputSystemExclusive;
        RefreshMidiOutputs();
        RefreshMidiInputs();
        UpdateMidiConnectionIndicator();
        if (!string.IsNullOrWhiteSpace(initialPath))
        {
            Shown += (_, _) =>
            {
                AddStyle(initialPath);
                OpenPath(initialPath);
            };
        }
    }

    private void HandleEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_channelTabs.Visible)
            return;
        var page = _channelPages.Values.FirstOrDefault(candidate =>
            ReferenceEquals(candidate.Tab, _channelTabs.SelectedTab));
        if (page is null)
            return;

        if (e.Control && e.KeyCode == Keys.C)
        {
            CopySelectedRange(page);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.Control && e.KeyCode == Keys.V)
        {
            BeginPasteNotes(page);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Escape && page.PianoRoll.IsPastePending)
        {
            page.PianoRoll.CancelPaste();
            SetStatus("Colagem cancelada.");
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Delete &&
                 (page.PianoRoll.Focused || page.PianoRoll.ContainsFocus))
        {
            DeleteSelectedOrRange(page);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    private void BuildInterface()
    {
        var menu = new MenuStrip
        {
            Dock = DockStyle.Top,
            RenderMode = ToolStripRenderMode.System
        };
        MainMenuStrip = menu;
        var fileMenu = new ToolStripMenuItem("&Arquivo");
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("&Novo ritmo...", null, (_, _) => CreateNewStyle())
        {
            ShortcutKeys = Keys.Control | Keys.N
        });
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("&Abrir...", null, (_, _) => OpenFile())
        {
            ShortcutKeys = Keys.Control | Keys.O
        });
        _saveMenuItem = new ToolStripMenuItem("&Salvar", null, (_, _) => SaveCurrent())
        {
            ShortcutKeys = Keys.Control | Keys.S
        };
        fileMenu.DropDownItems.Add(_saveMenuItem);
        _saveAsMenuItem = new ToolStripMenuItem("Salvar &como...", null, (_, _) => SaveAs());
        fileMenu.DropDownItems.Add(_saveAsMenuItem);
        _saveMenuItem.Enabled = false;
        _saveAsMenuItem.Enabled = false;
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(_recentMenuItem);
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("Definir referência CASM...", null,
            (_, _) => ConfigureCasmReference()));
        _removeCasmReferenceMenuItem = new ToolStripMenuItem("Remover referência CASM", null,
            (_, _) => RemoveCasmReference());
        fileMenu.DropDownItems.Add(_removeCasmReferenceMenuItem);
        RefreshCasmReferenceMenu();
        fileMenu.DropDownItems.Add(new ToolStripSeparator());
        fileMenu.DropDownItems.Add(new ToolStripMenuItem("Sai&r", null, (_, _) => Close()));
        menu.Items.Add(fileMenu);

        var editMenu = new ToolStripMenuItem("&Editar");
        _undoMenuItem = new ToolStripMenuItem("&Desfazer", null, (_, _) => Undo())
        {
            ShortcutKeys = Keys.Control | Keys.Z
        };
        editMenu.DropDownItems.Add(_undoMenuItem);
        _undoMenuItem.Enabled = false;
        editMenu.DropDownItems.Add(new ToolStripSeparator());
        editMenu.DropDownItems.Add(new ToolStripMenuItem("Compasso...", null,
            (_, _) => OpenTimeSignatureDialog()));
        menu.Items.Add(editMenu);

        var midiMenu = new ToolStripMenuItem("&MIDI");
        midiMenu.DropDownItems.Add(new ToolStripMenuItem("Abrir reprodutor MIDI...", null,
            (_, _) => OpenMidiPlayer()));
        menu.Items.Add(midiMenu);
        Controls.Add(menu);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Background,
            Padding = new Padding(18, 12, 18, 10)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Background };
        root.Controls.Add(header, 0, 0);

        var brand = new Label
        {
            Text = "RITHM LAB",
            ForeColor = Accent,
            Font = new Font("Segoe UI Semibold", 18F, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(2, 10)
        };
        header.Controls.Add(brand);
        var subtitle = new Label
        {
            Text = "EDITOR LOCAL DE ESTILOS  ·  PSR-SX600",
            ForeColor = Muted,
            Font = new Font("Consolas", 8.5F),
            AutoSize = true,
            Location = new Point(4, 45)
        };
        header.Controls.Add(subtitle);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Size = new Size(1100, 650),
            SplitterDistance = 220,
            FixedPanel = FixedPanel.Panel1,
            BackColor = Border,
            BorderStyle = BorderStyle.FixedSingle
        };
        root.Controls.Add(split, 0, 1);
        BuildLibrary(split.Panel1);
        var sectionSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Size = new Size(1030, 650),
            SplitterDistance = 150,
            Panel1MinSize = 135,
            Panel2MinSize = 600,
            FixedPanel = FixedPanel.Panel1,
            BackColor = Border,
            BorderStyle = BorderStyle.FixedSingle
        };
        split.Panel2.Controls.Add(sectionSplit);
        BuildSectionSidebar(sectionSplit.Panel1);

        BuildEditor(sectionSplit.Panel2);
    }

    private void BuildLibrary(Control parent)
    {
        parent.BackColor = Panel;
        var title = new Label
        {
            Text = "BIBLIOTECA",
            ForeColor = Accent,
            Font = new Font("Consolas", 9F, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(16, 17)
        };
        parent.Controls.Add(title);
        var folderButton = AddButton(parent, "Explorar pasta / USB", ChooseFolder, false);
        folderButton.Location = new Point(15, 47);
        folderButton.Width = 230;
        folderButton.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _library.Location = new Point(15, 96);
        _library.Size = new Size(230, 420);
        _library.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _library.BackColor = Panel;
        _library.ForeColor = Ink;
        _library.BorderStyle = BorderStyle.None;
        _library.Font = new Font("Segoe UI", 9F);
        _library.IntegralHeight = false;
        _library.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || _library.SelectedItem is not StyleFile style)
                return;
            OpenPath(style.Path);
        };
        parent.Controls.Add(_library);

        var tip = new Label
        {
            Text = "SX600: salve o ritmo em um pendrive pelo teclado e conecte o USB ao computador. A memória interna não é acessada diretamente.",
            ForeColor = Muted,
            BackColor = Raised,
            Font = new Font("Segoe UI", 8.5F),
            Padding = new Padding(10),
            AutoSize = false,
            Height = 84,
            Location = new Point(15, 530),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };
        parent.Controls.Add(tip);
        parent.Resize += (_, _) =>
        {
            folderButton.Width = parent.ClientSize.Width - 30;
            _library.Width = parent.ClientSize.Width - 30;
            _library.Height = Math.Max(120, parent.ClientSize.Height - 200);
            tip.Width = parent.ClientSize.Width - 30;
            tip.Top = parent.ClientSize.Height - tip.Height - 14;
        };
    }

    private void BuildSectionSidebar(Control parent)
    {
        parent.BackColor = Panel;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(8, 12, 8, 8),
            BackColor = Panel
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        parent.Controls.Add(layout);

        var heading = new Panel { Dock = DockStyle.Fill, BackColor = Panel };
        layout.RowStyles[0] = new RowStyle(SizeType.Absolute, 148);
        heading.Controls.Add(new Label
        {
            Text = "SEÇÕES DO ESTILO",
            ForeColor = Accent,
            Font = new Font("Consolas", 8F, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(1, 2)
        });
        _sectionHint.Text = "Aguardando arquivo";
        _sectionHint.ForeColor = Muted;
        _sectionHint.Font = new Font("Segoe UI", 7.5F);
        _sectionHint.AutoSize = false;
        _sectionHint.Location = new Point(1, 23);
        _sectionHint.Size = new Size(130, 32);
        heading.Controls.Add(_sectionHint);
        _shortenSectionButton = AddButton(heading, "-1 comp.", () => ResizeActiveSection(-1), false);
        _shortenSectionButton.Location = new Point(0, 60);
        _shortenSectionButton.Size = new Size(62, 25);
        _shortenSectionButton.Font = new Font("Segoe UI Semibold", 7.5F, FontStyle.Bold);
        _lengthenSectionButton = AddButton(heading, "+1 comp.", () => ResizeActiveSection(1), false);
        _lengthenSectionButton.Location = new Point(66, 60);
        _lengthenSectionButton.Size = new Size(62, 25);
        _lengthenSectionButton.Font = new Font("Segoe UI Semibold", 7.5F, FontStyle.Bold);
        _organizeSectionButton = AddButton(heading, "Reorganizar...", OpenSectionOrganizer, false);
        _organizeSectionButton.Location = new Point(0, 89);
        _organizeSectionButton.Size = new Size(128, 24);
        _organizeSectionButton.Font = new Font("Segoe UI Semibold", 7.5F, FontStyle.Bold);
        _addSectionButton = AddButton(heading, "+ Adicionar", OpenAddSectionDialog, false);
        _addSectionButton.Location = new Point(0, 119);
        _addSectionButton.Size = new Size(62, 24);
        _addSectionButton.Font = new Font("Segoe UI Semibold", 7.5F, FontStyle.Bold);
        _removeSectionButton = AddButton(heading, "- Remover", RemoveActiveSection, false);
        _removeSectionButton.Location = new Point(66, 119);
        _removeSectionButton.Size = new Size(62, 24);
        _removeSectionButton.Font = new Font("Segoe UI Semibold", 7.5F, FontStyle.Bold);
        layout.Controls.Add(heading, 0, 0);

        _sectionList.Dock = DockStyle.Fill;
        _sectionList.FlowDirection = FlowDirection.TopDown;
        _sectionList.WrapContents = false;
        _sectionList.AutoScroll = true;
        _sectionList.BackColor = Panel;
        _sectionList.Padding = new Padding(0, 2, 3, 4);
        _sectionList.Resize += (_, _) => ResizeSectionButtons();
        layout.Controls.Add(_sectionList, 0, 1);
        BuildSectionButtons();
    }

    private void BuildSectionButtons()
    {
        _sectionList.SuspendLayout();
        _sectionList.Controls.Clear();
        _sectionButtons.Clear();
        string? group = null;
        foreach (var section in _sections)
        {
            if (!string.Equals(group, section.Group, StringComparison.Ordinal))
            {
                group = section.Group;
                _sectionList.Controls.Add(new Label
                {
                    Text = group,
                    ForeColor = Muted,
                    Font = new Font("Consolas", 7F, FontStyle.Bold),
                    AutoSize = true,
                    Margin = new Padding(3, group == "INTRO" ? 2 : 8, 0, 2)
                });
            }

            var button = new Button
            {
                Text = section.Name,
                Height = 27,
                Width = Math.Max(105, _sectionList.ClientSize.Width - 10),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 0, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = Raised,
                ForeColor = Muted,
                Enabled = section.IsAvailable,
                UseVisualStyleBackColor = false,
                Font = new Font("Segoe UI", 8F, FontStyle.Bold),
                Margin = new Padding(0, 0, 0, 3),
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.BorderSize = 1;
            button.Click += (_, _) => SelectSection(section);
            _sectionButtons[section.Key] = button;
            _sectionList.Controls.Add(button);
        }
        ResizeSectionButtons();
        _sectionList.ResumeLayout();
        UpdateSectionButtons();
    }

    private void ResizeSectionButtons()
    {
        var width = Math.Max(105, _sectionList.ClientSize.Width - 10);
        foreach (var button in _sectionButtons.Values)
            button.Width = width;
    }

    private void UpdateSectionButtons()
    {
        _shortenSectionButton.Enabled = _activeSection is { IsAvailable: true };
        _lengthenSectionButton.Enabled = _activeSection is { IsAvailable: true };
        _removeSectionButton.Enabled = _activeSection is { IsAvailable: true };
        _addSectionButton.Enabled = _document is not null;
        _addMidiChannelButton.Enabled = _document is not null &&
            _activeSection is { IsAvailable: true };
        _organizeSectionButton.Enabled = _document is not null &&
            _sections.Count(section => section.IsAvailable) > 1;
        foreach (var section in _sections)
        {
            if (!_sectionButtons.TryGetValue(section.Key, out var button))
                continue;
            var selected = ReferenceEquals(section, _activeSection);
            button.BackColor = selected ? Color.FromArgb(57, 72, 48) : Raised;
            button.ForeColor = selected ? Accent : section.IsAvailable ? Ink : Muted;
            button.FlatAppearance.BorderColor = selected ? Accent : Border;
        }
        if (_sections.Count == 0)
            _sectionHint.Text = "Abra um .STY ou .MID";
        else if (_sections.All(section => !section.IsAvailable))
            _sectionHint.Text = "Sem marcadores Yamaha reconhecidos; exibindo o arquivo completo.";
        else
            _sectionHint.Text = "Clique para editar uma seção identificada no arquivo.";
    }

    private void SelectSection(StyleSection section)
    {
        if (!section.IsAvailable || _document is null)
            return;
        StopRecording();
        if (_midiOutput.IsPlaying)
            StopPlayback();
        _activeSection = section;
        UpdateSectionButtons();
        UpdatePlaybackPosition();
        BuildChannelTabs(_document, MidiCodec.BuildChannels(_document, section));
        SynchronizeMixerToKeyboard();
    }

    private void OpenSectionOrganizer()
    {
        if (_document is null)
            return;

        StopRecording();
        var sections = _sections.Where(section => section.IsAvailable)
            .OrderBy(section => section.StartTick).ToList();
        if (sections.Count < 2)
            return;

        using var dialog = new Form
        {
            Text = "Reorganizar seções",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(430, 390),
            BackColor = Background,
            ForeColor = Ink,
            Font = new Font("Segoe UI", 9F)
        };
        var hint = new Label
        {
            Text = "Selecione uma seção e use Subir/Descer para definir a nova ordem.",
            Location = new Point(16, 14),
            Size = new Size(398, 30),
            ForeColor = Muted
        };
        var sectionList = new ListBox
        {
            Location = new Point(16, 49),
            Size = new Size(284, 283),
            BackColor = Raised,
            ForeColor = Ink,
            Font = new Font("Segoe UI", 9F),
            IntegralHeight = false,
            SelectionMode = SelectionMode.One,
            AccessibleName = "Ordem das seções"
        };
        sectionList.Items.AddRange(sections.ToArray());
        sectionList.DisplayMember = nameof(StyleSection.Name);
        sectionList.SelectedIndex = 0;
        var moveUpButton = new Button
        {
            Text = "Subir",
            Location = new Point(315, 58),
            Size = new Size(98, 31),
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink
        };
        moveUpButton.FlatAppearance.BorderColor = Border;
        var moveDownButton = new Button
        {
            Text = "Descer",
            Location = new Point(315, 98),
            Size = new Size(98, 31),
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink
        };
        moveDownButton.FlatAppearance.BorderColor = Border;
        var cancelButton = new Button
        {
            Text = "Cancelar",
            Location = new Point(231, 345),
            Size = new Size(82, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink
        };
        cancelButton.FlatAppearance.BorderColor = Border;
        var applyButton = new Button
        {
            Text = "Aplicar",
            Location = new Point(321, 345),
            Size = new Size(92, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Background,
            Font = new Font("Segoe UI Semibold", 8.5F, FontStyle.Bold)
        };
        applyButton.FlatAppearance.BorderColor = Accent;

        void UpdateMoveButtons()
        {
            moveUpButton.Enabled = sectionList.SelectedIndex > 0;
            moveDownButton.Enabled = sectionList.SelectedIndex >= 0 &&
                sectionList.SelectedIndex < sectionList.Items.Count - 1;
        }

        void MoveSelected(int direction)
        {
            var sourceIndex = sectionList.SelectedIndex;
            var targetIndex = sourceIndex + direction;
            if (sourceIndex < 0 || targetIndex < 0 || targetIndex >= sectionList.Items.Count)
                return;
            var section = sectionList.Items[sourceIndex];
            sectionList.Items.RemoveAt(sourceIndex);
            sectionList.Items.Insert(targetIndex, section);
            sectionList.SelectedIndex = targetIndex;
        }

        sectionList.SelectedIndexChanged += (_, _) => UpdateMoveButtons();
        moveUpButton.Click += (_, _) => MoveSelected(-1);
        moveDownButton.Click += (_, _) => MoveSelected(1);
        cancelButton.Click += (_, _) => dialog.Close();
        applyButton.Click += (_, _) =>
        {
            var orderedKeys = sectionList.Items.Cast<StyleSection>()
                .Select(section => section.Key).ToList();
            if (orderedKeys.SequenceEqual(sections.Select(section => section.Key),
                    StringComparer.Ordinal))
            {
                dialog.Close();
                return;
            }

            PushUndoSnapshot(rebuildTimeline: true);
            try
            {
                MidiCodec.ReorderSections(_document, orderedKeys);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
            {
                _undoStack.Pop();
                UpdateUndoState();
                MessageBox.Show(dialog, ex.Message, "Reorganizar seções",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            RefreshSectionTimeline();
            MarkDirty("Ordem das seções reorganizada.");
            dialog.Close();
        };
        dialog.Controls.AddRange([hint, sectionList, moveUpButton, moveDownButton, cancelButton, applyButton]);
        dialog.CancelButton = cancelButton;
        UpdateMoveButtons();
        dialog.ShowDialog(this);
    }

    private void RefreshSectionTimeline()
    {
        if (_document is null)
            return;

        var updatedSections = MidiCodec.BuildSections(_document);
        foreach (var section in _sections)
        {
            var updated = updatedSections.FirstOrDefault(item => item.Key == section.Key);
            if (updated is null)
                continue;
            section.StartTick = updated.StartTick;
            section.EndTick = updated.EndTick;
            section.IsAvailable = updated.IsAvailable;
        }
        _activeSection = _activeSection is null
            ? null
            : _sections.FirstOrDefault(item => item.Key == _activeSection.Key && item.IsAvailable);
        UpdateSectionButtons();

        var channels = MidiCodec.BuildChannels(_document, _activeSection);
        var timelineStart = _activeSection?.StartTick ?? 0;
        long? timelineEnd = _activeSection?.EndTick;
        foreach (var page in _channelPages.Values)
        {
            var channel = channels.FirstOrDefault(item => item.Number == page.Info.Number);
            page.Info.Notes.Clear();
            if (channel is not null)
                page.Info.Notes.AddRange(channel.Notes);
            page.Section = _activeSection;
            page.SelectedNote = null;
            page.PianoRoll.SetNotes(page.Info.Notes, timelineStart, timelineEnd);
            page.PianoRoll.SetSelectedNote(null, notify: false);
            foreach (var pitch in _inputPressedNotes)
                page.PianoRoll.SetInputNote(pitch, true);
        }
        RefreshMiniPianoRolls();
        _arrangementTitle.Text = _activeSection is null
            ? "ARRANJO MIDI  ·  ARQUIVO COMPLETO"
            : $"ARRANJO MIDI  ·  {_activeSection.Name}";
    }

    private void BuildEditor(Control parent)
    {
        parent.BackColor = Background;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(18, 14, 18, 12),
            BackColor = Background
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        parent.Controls.Add(layout);

        _fileLabel.Text = "Abra um estilo para começar";
        _fileLabel.ForeColor = Ink;
        _fileLabel.Font = new Font("Segoe UI Semibold", 14F, FontStyle.Bold);
        _fileLabel.Dock = DockStyle.Fill;
        _fileLabel.TextAlign = ContentAlignment.MiddleLeft;
        layout.Controls.Add(_fileLabel, 0, 0);

        var statsBar = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Panel,
            Padding = new Padding(1),
            Margin = new Padding(0, 0, 0, 2)
        };
        statsBar.Paint += (_, e) =>
        {
            var bounds = statsBar.ClientRectangle;
            using var borderPen = new Pen(Border);
            e.Graphics.DrawRectangle(borderPen, 0, 0, bounds.Width - 1, bounds.Height - 1);
            using var dividerPen = new Pen(Color.FromArgb(54, 65, 55));
            for (var divider = 1; divider < 3; divider++)
            {
                var x = bounds.Width * divider / 3;
                e.Graphics.DrawLine(dividerPen, x, 8, x, bounds.Height - 8);
            }
        };
        var stats = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Panel,
            Padding = new Padding(10, 0, 10, 0),
            Margin = Padding.Empty
        };
        for (var i = 0; i < 3; i++)
            stats.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3));
        statsBar.Controls.Add(stats);
        _trackCount = AddStat(stats, "FAIXAS", 0);
        AddTempoControl(stats, 1);
        _acmpStatus = AddStat(stats, "ACORDE ACMP", 2);
        layout.Controls.Add(statsBar, 0, 1);

        layout.Controls.Add(BuildPlaybackControls(), 0, 2);

        layout.Controls.Add(BuildMainView(), 0, 3);

        _statusLabel.Text = "Arquivos ficam no computador. Metadados e outros eventos MIDI são preservados.";
        _statusLabel.ForeColor = Muted;
        _statusLabel.Font = new Font("Segoe UI", 8.5F);
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Background
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 218));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.Controls.Add(_statusLabel, 0, 0);
        var connectionPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Background,
            Margin = Padding.Empty
        };
        _midiConnectionDot.Text = "●";
        _midiConnectionDot.AutoSize = true;
        _midiConnectionDot.Font = new Font("Segoe UI Symbol", 11F, FontStyle.Bold);
        _midiConnectionDot.ForeColor = Color.FromArgb(239, 83, 80);
        _midiConnectionDot.Margin = new Padding(0, 3, 4, 0);
        _midiConnectionDot.AccessibleName = "MIDI desconectado";
        _midiConnectionStatus.Text = "Teclado MIDI indisponível";
        _midiConnectionStatus.AutoSize = true;
        _midiConnectionStatus.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
        _midiConnectionStatus.ForeColor = Color.FromArgb(239, 83, 80);
        _midiConnectionStatus.Margin = new Padding(0, 7, 0, 0);
        connectionPanel.Controls.Add(_midiConnectionDot);
        connectionPanel.Controls.Add(_midiConnectionStatus);
        footer.Controls.Add(connectionPanel, 1, 0);
        layout.Controls.Add(footer, 0, 4);
    }

    private Control BuildMainView()
    {
        _mainView.Dock = DockStyle.Fill;
        _mainView.BackColor = Background;

        var mainLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Background,
            Margin = Padding.Empty
        };
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _mainView.Controls.Add(mainLayout);

        _arrangementView.Dock = DockStyle.Fill;
        _arrangementView.BackColor = Background;
        var arrangementLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Background,
            Padding = new Padding(2, 4, 2, 2)
        };
        arrangementLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        arrangementLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        arrangementLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var arrangementHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Background
        };
        arrangementHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        arrangementHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        arrangementHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        arrangementHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 244));
        _arrangementTitle.ForeColor = Muted;
        _arrangementTitle.Font = new Font("Consolas", 8.5F, FontStyle.Bold);
        _arrangementTitle.Dock = DockStyle.Fill;
        _arrangementTitle.TextAlign = ContentAlignment.MiddleLeft;
        _applyControllersToAll.Text = "Aplicar às seções compatíveis";
        _applyControllersToAll.ForeColor = Muted;
        _applyControllersToAll.Font = new Font("Segoe UI", 8F);
        _applyControllersToAll.AutoSize = true;
        _applyControllersToAll.Anchor = AnchorStyles.Right;
        _applyControllersToAll.TextAlign = ContentAlignment.MiddleLeft;
        _applyControllersToAll.CheckAlign = ContentAlignment.MiddleLeft;
        _applyControllersToAll.Cursor = Cursors.Hand;
        _showGeneralMixerToggle.Text = "Mixer geral";
        _showGeneralMixerToggle.ForeColor = Muted;
        _showGeneralMixerToggle.Font = new Font("Segoe UI", 8F);
        _showGeneralMixerToggle.AutoSize = true;
        _showGeneralMixerToggle.Anchor = AnchorStyles.Right;
        _showGeneralMixerToggle.TextAlign = ContentAlignment.MiddleLeft;
        _showGeneralMixerToggle.CheckAlign = ContentAlignment.MiddleLeft;
        _showGeneralMixerToggle.Cursor = Cursors.Hand;
        _showGeneralMixerToggle.CheckedChanged += (_, _) =>
            SetGeneralMixerVisible(_showGeneralMixerToggle.Checked);
        _addMidiChannelButton.Text = "+ Canal";
        _addMidiChannelButton.Dock = DockStyle.Fill;
        _addMidiChannelButton.FlatStyle = FlatStyle.Flat;
        _addMidiChannelButton.BackColor = Raised;
        _addMidiChannelButton.ForeColor = Ink;
        _addMidiChannelButton.Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold);
        _addMidiChannelButton.Cursor = Cursors.Hand;
        _addMidiChannelButton.Margin = new Padding(3, 2, 3, 2);
        _addMidiChannelButton.UseVisualStyleBackColor = false;
        _addMidiChannelButton.FlatAppearance.BorderColor = Border;
        _addMidiChannelButton.Enabled = _activeSection is { IsAvailable: true };
        _addMidiChannelButton.Click += (_, _) => OpenAddMidiChannelDialog();
        arrangementHeader.Controls.Add(_arrangementTitle, 0, 0);
        arrangementHeader.Controls.Add(_addMidiChannelButton, 1, 0);
        arrangementHeader.Controls.Add(_showGeneralMixerToggle, 2, 0);
        arrangementHeader.Controls.Add(_applyControllersToAll, 3, 0);
        arrangementLayout.Controls.Add(arrangementHeader, 0, 0);
        _arrangementLanes.Dock = DockStyle.Fill;
        _arrangementLanes.FlowDirection = FlowDirection.TopDown;
        _arrangementLanes.WrapContents = false;
        _arrangementLanes.AutoScroll = true;
        _arrangementLanes.BackColor = Background;
        _arrangementLanes.Padding = new Padding(0, 4, 8, 8);
        _arrangementLanes.Resize += (_, _) => ResizeArrangementLanes();
        arrangementLayout.Controls.Add(_arrangementLanes, 0, 1);
        BuildGeneralMixerView();
        arrangementLayout.Controls.Add(_generalMixerView, 0, 1);
        _stereoMeter.Dock = DockStyle.Fill;
        _meterToolTip.SetToolTip(_stereoMeter,
            "RMS estéreo da entrada de áudio selecionada; sem sinal, mostra atividade MIDI estimada. " +
            "Para medir o teclado, encaminhe o áudio dele à entrada do computador.");
        _arrangementView.Controls.Add(arrangementLayout);

        _channelTabs.Dock = DockStyle.Fill;
        _channelTabs.BackColor = Background;
        _channelTabs.ForeColor = Ink;
        _channelTabs.Visible = false;
        _channelTabs.SelectedIndexChanged += (_, _) =>
        {
            if (_recordingPage is { } recordingPage &&
                !ReferenceEquals(recordingPage.Tab, _channelTabs.SelectedTab))
                StopRecording();
            foreach (var page in _channelPages.Values)
            {
                if (!ReferenceEquals(page.Tab, _channelTabs.SelectedTab))
                    page.PianoRoll.CancelPaste();
            }
            if (_channelTabs.Visible &&
                _channelPages.Values.FirstOrDefault(page =>
                    ReferenceEquals(page.Tab, _channelTabs.SelectedTab)) is { } selectedPage)
                ActivateChannelEditor(selectedPage);
        };
        mainLayout.Controls.Add(_arrangementView, 0, 0);
        mainLayout.Controls.Add(_channelTabs, 0, 0);
        mainLayout.Controls.Add(_stereoMeter, 1, 0);
        return _mainView;
    }

    private void BuildGeneralMixerView()
    {
        _generalMixerView.Dock = DockStyle.Fill;
        _generalMixerView.BackColor = Background;
        _generalMixerView.Visible = false;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Background,
            Padding = new Padding(12, 10, 12, 10)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var title = new Label
        {
            Text = "CONTROLES GERAIS · aplicados aos canais sem automação",
            ForeColor = Muted,
            Font = new Font("Consolas", 8F, FontStyle.Bold),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var controls = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Background
        };
        for (var i = 0; i < 4; i++)
            controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));

        var controllerDefinitions = new (int Controller, string Caption)[]
        {
            (7, "VOL"),
            (10, "PAN"),
            (91, "REVERB"),
            (94, "DSP")
        };
        for (var index = 0; index < controllerDefinitions.Length; index++)
        {
            var (controller, caption) = controllerDefinitions[index];
            var knob = new KnobControl(caption)
            {
                Anchor = AnchorStyles.None,
                Value = 0,
                FormatValue = _ => GeneralMixerValueText(controller)
            };
            knob.ValueChanged += (_, _) => ApplyGeneralController(controller, knob.Value);
            _meterToolTip.SetToolTip(knob,
                "Aplica este valor aos canais sem automação; canais automatizados são preservados.");
            _generalMixerKnobs[controller] = knob;
            controls.Controls.Add(knob, index, 0);
        }
        layout.Controls.Add(title, 0, 0);
        layout.Controls.Add(controls, 0, 1);
        _generalMixerView.Controls.Add(layout);
    }

    private void SetGeneralMixerVisible(bool visible)
    {
        _generalMixerView.Visible = visible;
        _arrangementLanes.Visible = !visible;
        if (visible)
        {
            RefreshGeneralMixerControls();
            _generalMixerView.BringToFront();
        }
        else
        {
            _arrangementLanes.BringToFront();
        }
    }

    private void RefreshGeneralMixerControls()
    {
        foreach (var (controller, knob) in _generalMixerKnobs)
        {
            var values = _channelRows.Values
                .Select(row => ChannelControllerValue(row.Info, controller))
                .ToList();
            knob.Enabled = values.Count > 0;
            knob.SetValueSilently(values.Count == 0
                ? 0
                : (int)Math.Round(values.Average()));
            knob.Invalidate();
        }
    }

    private string GeneralMixerValueText(int controller)
    {
        var rows = _channelRows.Values.ToList();
        if (rows.Count == 0)
            return "—";
        if (rows.Any(row => row.Info.AutomatedControllers.Contains(controller)))
            return "AUTO";
        var values = rows.Select(row => ChannelControllerValue(row.Info, controller)).Distinct().ToList();
        return values.Count == 1
            ? ControllerText(controller, values[0])
            : "MIX";
    }

    private static int ChannelControllerValue(ChannelInfo channel, int controller) => controller switch
    {
        7 => channel.Volume,
        10 => channel.Pan,
        91 => channel.Reverb,
        94 => channel.Dsp,
        _ => 0
    };

    private void ApplyGeneralController(int controller, int value)
    {
        if (_document is null || _channelRows.Count == 0)
        {
            SetStatus("Abra um arquivo MIDI para usar o mixer geral.");
            return;
        }

        var rows = _channelRows.Values.OrderBy(row => row.Info.Number).ToList();
        var editableRows = rows
            .Where(row => !row.Info.AutomatedControllers.Contains(controller))
            .ToList();
        var preservedCount = rows.Count - editableRows.Count;
        if (editableRows.Count == 0)
        {
            SetStatus($"Nenhum canal foi alterado: todos têm automação para CC{controller}.");
            return;
        }

        foreach (var row in editableRows)
        {
            MidiCodec.SetControllerForScope(_document, row.Info, controller, value, _activeSection,
                _sections, _applyControllersToAll.Checked);
            if (row.Knobs.TryGetValue(controller, out var channelKnob))
                channelKnob.SetValueSilently(value);
        }
        MarkDirty($"Mixer geral: CC{controller} atualizado em {editableRows.Count} canal(is).");
        RefreshGeneralMixerControls();

        if (_midiOutputPicker.SelectedItem is not MidiOutputDevice device)
        {
            SetStatus($"Mixer geral gravado em {editableRows.Count} canal(is), mas não enviado: selecione uma saída MIDI.",
                isError: true);
            return;
        }

        foreach (var row in editableRows)
        {
            try
            {
                _midiOutput.SendController(device, row.Info.Number, controller, value);
            }
            catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                SetStatus($"Mixer geral gravado, mas falhou ao enviar CC{controller} no canal " +
                    $"{row.Info.Number + 1:00}: {ex.Message}", isError: true);
                return;
            }
        }

        var preservedNote = preservedCount > 0
            ? $" {preservedCount} canal(is) com automação preservados."
            : string.Empty;
        SetStatus($"Mixer geral: CC{controller}={value} enviado a {editableRows.Count} canal(is) " +
            $"pela saída {device.Name}.{preservedNote}");
    }

    private Control BuildPlaybackControls()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 1,
            BackColor = Background
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        var transportRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Background,
            Padding = new Padding(0, 4, 0, 0)
        };
        layout.Controls.Add(transportRow, 0, 0);
        ConfigureMidiPicker(_midiInputPicker, 220);
        _midiInputPicker.SelectedIndexChanged += (_, _) => SelectMidiInput();
        ConfigureMidiPicker(_midiOutputPicker, 280);
        _midiOutputPicker.SelectedIndexChanged += (_, _) =>
        {
            var activePage = _channelTabs.Visible &&
                _activeEditorChannelNumber is { } channelNumber &&
                _channelPages.TryGetValue(channelNumber, out var page)
                    ? page
                    : null;
            DisableKeyboardMonitor();
            UpdatePlaybackButtons();
            SynchronizeMixerToKeyboard();
            if (activePage is not null)
                SendChannelPatchToKeyboard(activePage);
            UpdateMidiConnectionIndicator();
        };

        transportRow.Controls.Add(new Label
        {
            Text = "REPRODUÇÃO",
            ForeColor = Accent,
            Font = new Font("Consolas", 8F, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(0, 11, 7, 0)
        });
        _playButton = AddButton(transportRow, "▶", TogglePlayPausePlayback, true);
        _playButton.Width = 38;
        _playButton.Height = 30;
        _playButton.Margin = new Padding(0, 0, 3, 0);
        _playButton.AccessibleName = "Reproduzir";
        _playButton.Enabled = false;
        _recordButton = AddButton(transportRow, "●", ToggleRecordingFromToolbar, false);
        _recordButton.Width = 38;
        _recordButton.Height = 30;
        _recordButton.Margin = new Padding(0, 0, 3, 0);
        _recordButton.ForeColor = Color.FromArgb(255, 110, 110);
        _recordButton.FlatAppearance.BorderColor = Color.FromArgb(117, 52, 56);
        _recordButton.Enabled = false;
        _recordButton.AccessibleName = "Gravar notas pela entrada MIDI";
        _stopButton = AddButton(transportRow, "■", StopPlayback, false);
        _stopButton.Width = 38;
        _stopButton.Height = 30;
        _stopButton.Margin = new Padding(0, 0, 2, 0);
        _stopButton.Enabled = false;
        _stopButton.AccessibleName = "Parar reprodução";

        var positionPanel = new BufferedPanel
        {
            Width = 220,
            Height = 37,
            BackColor = Color.FromArgb(15, 23, 42),
            Margin = new Padding(6, 0, 7, 0),
            Padding = new Padding(6, 1, 6, 1)
        };
        positionPanel.Paint += (_, e) =>
        {
            using var pen = new Pen(Border);
            e.Graphics.DrawRectangle(pen, 0, 0, positionPanel.Width - 1, positionPanel.Height - 1);
        };
        var positionLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = positionPanel.BackColor,
            Margin = Padding.Empty
        };
        positionLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 10));
        positionLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _positionMarks = new BufferedPanel
        {
            Dock = DockStyle.Fill,
            BackColor = positionPanel.BackColor,
            Margin = Padding.Empty
        };
        _positionMarks.Paint += (_, e) => DrawPlaybackPositionMarks(e.Graphics,
            _positionMarks.ClientRectangle);
        positionLayout.Controls.Add(_positionMarks, 0, 0);
        _positionLabel = new BufferedLabel
        {
            Text = "001.01.0000",
            ForeColor = Color.FromArgb(248, 250, 252),
            BackColor = positionPanel.BackColor,
            Font = new Font("Consolas", 11.5F, FontStyle.Bold),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = Padding.Empty,
            AccessibleName = "Posição da reprodução"
        };
        positionLayout.Controls.Add(_positionLabel, 0, 1);
        positionPanel.Controls.Add(positionLayout);
        transportRow.Controls.Add(positionPanel);

        _loopRecordingToggle = new CheckBox
        {
            Text = "Gravar em looping",
            AutoSize = true,
            ForeColor = Muted,
            BackColor = Background,
            CheckAlign = ContentAlignment.MiddleLeft,
            TextAlign = ContentAlignment.MiddleLeft,
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 9, 5, 0),
            UseVisualStyleBackColor = false,
            Enabled = false,
            AccessibleName = "Gravar várias passagens da seção em loop"
        };
        _loopRecordingToggle.CheckedChanged += (_, _) =>
            _loopRecordingToggle.ForeColor = _loopRecordingToggle.Checked ? Accent : Muted;
        transportRow.Controls.Add(_loopRecordingToggle);

        _metronomeToggle = new CheckBox
        {
            Text = "Som de tick",
            AutoSize = true,
            ForeColor = Muted,
            BackColor = Background,
            CheckAlign = ContentAlignment.MiddleLeft,
            TextAlign = ContentAlignment.MiddleLeft,
            Cursor = Cursors.Hand,
            Margin = new Padding(2, 9, 5, 0),
            UseVisualStyleBackColor = false,
            AccessibleName = "Ativar som de tick na reprodução e na contagem de gravação"
        };
        _metronomeToggle.CheckedChanged += (_, _) =>
        {
            _lastPlaybackMetronomeBeatKey = null;
            if (!_metronomeToggle.Checked)
                StopMetronomeClick();
        };
        transportRow.Controls.Add(_metronomeToggle);

        transportRow.Controls.Add(new Label
        {
            Text = "CANAIS",
            ForeColor = Accent,
            Font = new Font("Consolas", 8F, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(4, 9, 5, 0)
        });
        ConfigureMidiPicker(_playbackScopePicker, 175);
        _playbackScopePicker.Items.AddRange(["Todos os canais", "Canal do piano roll"]);
        _playbackScopePicker.SelectedIndex = 0;
        _playbackScopePicker.SelectedIndexChanged += (_, _) => UpdateMidiChannelFilters();
        transportRow.Controls.Add(_playbackScopePicker);
        var audioConfigurationButton = AddButton(transportRow,
            "Configuração de áudio", OpenAudioConfiguration, false);
        audioConfigurationButton.Width = 158;
        audioConfigurationButton.Height = 30;
        audioConfigurationButton.Margin = new Padding(4, 2, 0, 0);
        audioConfigurationButton.AccessibleName = "Configurar dispositivos de áudio e MIDI";
        return layout;
    }

    private static void ConfigureMidiPicker(ComboBox picker, int width)
    {
        picker.DropDownStyle = ComboBoxStyle.DropDownList;
        picker.Width = width;
        picker.Height = 30;
        picker.BackColor = Raised;
        picker.ForeColor = Ink;
        picker.Margin = new Padding(0, 2, 4, 0);
    }

    private void RefreshMidiDevices()
    {
        RefreshMidiOutputs();
        RefreshMidiInputs();
    }

    private void OpenAudioConfiguration()
    {
        var audioDevices = GetAudioInputChoices();
        var dialog = new Form
        {
            Text = "Configuração de áudio",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(570, 238),
            BackColor = Background,
            ForeColor = Ink,
            Font = Font
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4,
            Padding = new Padding(16, 14, 16, 12),
            BackColor = Background
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        dialog.Controls.Add(layout);

        var audioPicker = CreateConfigurationPicker();
        var midiInputPicker = CreateConfigurationPicker();
        var midiOutputPicker = CreateConfigurationPicker();
        AddConfigurationRow(layout, 0, "ENTRADA DE ÁUDIO", audioPicker);
        AddConfigurationRow(layout, 1, "ENTRADA MIDI", midiInputPicker);
        AddConfigurationRow(layout, 2, "SAÍDA MIDI", midiOutputPicker);
        PopulateAudioInputPicker(audioPicker, audioDevices, _audioInputDeviceId);
        PopulateMidiInputPicker(midiInputPicker, (_midiInputPicker.SelectedItem as MidiInputDevice)?.Id);
        PopulateMidiOutputPicker(midiOutputPicker, (_midiOutputPicker.SelectedItem as MidiOutputDevice)?.Id);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Background,
            Padding = new Padding(0, 6, 0, 0)
        };
        var apply = AddButton(buttons, "Aplicar", () =>
        {
            if (midiInputPicker.SelectedItem is MidiInputDevice selectedInput)
                _midiInputPicker.SelectedItem = selectedInput;
            else
                _midiInputPicker.SelectedIndex = -1;
            if (midiOutputPicker.SelectedItem is MidiOutputDevice selectedOutput)
                _midiOutputPicker.SelectedItem = selectedOutput;
            else
                _midiOutputPicker.SelectedIndex = -1;
            var selectedAudio = audioPicker.SelectedItem as AudioInputDeviceChoice;
            if (_audioInputDeviceId != selectedAudio?.Id)
            {
                _audioInputDeviceId = selectedAudio?.Id;
                _audioInputMeter?.Dispose();
                _audioInputMeter = null;
                _audioMeterErrorReported = false;
                StartAudioMeter();
            }
            SetStatus("Configuração de áudio e MIDI aplicada.");
            dialog.DialogResult = DialogResult.OK;
        }, true);
        apply.Width = 100;
        apply.Height = 30;
        var cancel = AddButton(buttons, "Cancelar", () => dialog.DialogResult = DialogResult.Cancel, false);
        cancel.Width = 100;
        cancel.Height = 30;
        var refresh = AddButton(buttons, "Atualizar dispositivos", () =>
        {
            var audioId = (audioPicker.SelectedItem as AudioInputDeviceChoice)?.Id;
            var inputId = (midiInputPicker.SelectedItem as MidiInputDevice)?.Id;
            var outputId = (midiOutputPicker.SelectedItem as MidiOutputDevice)?.Id;
            RefreshMidiDevices();
            audioDevices = GetAudioInputChoices();
            PopulateAudioInputPicker(audioPicker, audioDevices, audioId);
            PopulateMidiInputPicker(midiInputPicker, inputId);
            PopulateMidiOutputPicker(midiOutputPicker, outputId);
        }, false);
        refresh.Width = 170;
        refresh.Height = 30;
        layout.Controls.Add(buttons, 0, 3);
        layout.SetColumnSpan(buttons, 2);
        dialog.AcceptButton = apply;
        dialog.CancelButton = cancel;
        dialog.ShowDialog(this);
    }

    private List<AudioInputDeviceChoice> GetAudioInputChoices()
    {
        try
        {
            var devices = StereoAudioInputMeter.EnumerateInputDevices();
            if (devices.Count == 0)
                devices.Add(new AudioInputDeviceChoice(null, "Padrão do Windows"));
            return devices;
        }
        catch (AudioMeterUnavailableException ex)
        {
            SetStatus($"Não foi possível listar entradas de áudio ({ex.Message}).");
            return [new AudioInputDeviceChoice(null, "Padrão do Windows")];
        }
    }

    private static ComboBox CreateConfigurationPicker()
    {
        var picker = new ComboBox();
        ConfigureMidiPicker(picker, 400);
        picker.Dock = DockStyle.Fill;
        picker.Margin = new Padding(0, 4, 0, 4);
        return picker;
    }

    private static void AddConfigurationRow(TableLayoutPanel layout, int row, string title, Control picker)
    {
        var label = new Label
        {
            Text = title,
            ForeColor = Accent,
            Font = new Font("Consolas", 8F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 3, 8, 3)
        };
        layout.Controls.Add(label, 0, row);
        layout.Controls.Add(picker, 1, row);
    }

    private static void PopulateAudioInputPicker(ComboBox picker,
        IEnumerable<AudioInputDeviceChoice> devices, string? selectedId)
    {
        picker.BeginUpdate();
        picker.Items.Clear();
        foreach (var device in devices)
            picker.Items.Add(device);
        picker.EndUpdate();
        var index = -1;
        for (var i = 0; i < picker.Items.Count; i++)
        {
            if (picker.Items[i] is AudioInputDeviceChoice device && device.Id == selectedId)
            {
                index = i;
                break;
            }
        }
        if (index < 0 && picker.Items.Count > 0)
            index = 0;
        picker.SelectedIndex = index;
    }

    private void PopulateMidiInputPicker(ComboBox picker, uint? selectedId)
    {
        PopulateMidiPicker(picker, _midiInputPicker.Items, selectedId,
            item => item is MidiInputDevice device ? device.Id : null);
    }

    private void PopulateMidiOutputPicker(ComboBox picker, uint? selectedId)
    {
        PopulateMidiPicker(picker, _midiOutputPicker.Items, selectedId,
            item => item is MidiOutputDevice device ? device.Id : null);
    }

    private static void PopulateMidiPicker(ComboBox picker, ComboBox.ObjectCollection devices,
        uint? selectedId, Func<object, uint?> getId)
    {
        picker.BeginUpdate();
        picker.Items.Clear();
        foreach (var device in devices)
            picker.Items.Add(device);
        picker.EndUpdate();
        var index = -1;
        for (var i = 0; i < picker.Items.Count; i++)
        {
            if (getId(picker.Items[i]!) == selectedId)
            {
                index = i;
                break;
            }
        }
        if (index < 0 && picker.Items.Count > 0)
            index = 0;
        picker.SelectedIndex = index;
    }

    private void RefreshMidiOutputs()
    {
        try
        {
            var previousId = (_midiOutputPicker.SelectedItem as MidiOutputDevice)?.Id;
            var devices = MidiOutputService.EnumerateDevices();
            _midiOutputPicker.BeginUpdate();
            _midiOutputPicker.Items.Clear();
            foreach (var device in devices)
                _midiOutputPicker.Items.Add(device);
            _midiOutputPicker.EndUpdate();

            var selectedIndex = devices.FindIndex(device => device.Id == previousId);
            if (selectedIndex < 0)
                selectedIndex = devices.FindIndex(device =>
                    device.Name.Contains("SX600", StringComparison.OrdinalIgnoreCase) ||
                    device.Name.Contains("Yamaha", StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0)
                selectedIndex = devices.FindIndex(device =>
                    device.Name.Contains("Digital Keyboard", StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0)
                selectedIndex = devices.FindIndex(device =>
                    device.Name.Contains("USB", StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0 && devices.Count > 0)
                selectedIndex = 0;
            _midiOutputPicker.SelectedIndex = selectedIndex;
            UpdatePlaybackButtons();
            UpdateMidiConnectionIndicator();

            SetStatus(devices.Count == 0
                ? "Nenhuma saída MIDI encontrada. Confira a conexão USB e o driver do teclado."
                : $"{devices.Count} saída(s) MIDI disponíveis. Selecione a porta USB do Yamaha.");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _midiOutputPicker.Items.Clear();
            UpdatePlaybackButtons();
            UpdateMidiConnectionIndicator();
            ShowError("Não foi possível acessar o serviço MIDI do Windows.", ex);
        }
    }

    private void RefreshMidiInputs()
    {
        try
        {
            var previousId = (_midiInputPicker.SelectedItem as MidiInputDevice)?.Id;
            var devices = MidiInputService.EnumerateDevices();
            _midiInputPicker.BeginUpdate();
            _midiInputPicker.Items.Clear();
            foreach (var device in devices)
                _midiInputPicker.Items.Add(device);
            _midiInputPicker.EndUpdate();

            var selectedIndex = devices.FindIndex(device => device.Id == previousId);
            if (selectedIndex < 0)
                selectedIndex = devices.FindIndex(device =>
                    device.Name.Contains("SX600", StringComparison.OrdinalIgnoreCase) ||
                    device.Name.Contains("Yamaha", StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0)
                selectedIndex = devices.FindIndex(device =>
                    device.Name.Contains("USB", StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0 && devices.Count > 0)
                selectedIndex = 0;
            _midiInputPicker.SelectedIndex = selectedIndex;
            UpdateMidiConnectionIndicator();
            if (selectedIndex < 0)
            {
                _midiInput.Close();
                SetStatus("Nenhuma entrada MIDI encontrada. Confira a conexão USB e o driver do teclado.");
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _midiInputPicker.Items.Clear();
            _midiInput.Close();
            UpdateMidiConnectionIndicator();
            ShowError("Não foi possível acessar as entradas MIDI do Windows.", ex);
        }
    }

    private void SelectMidiInput()
    {
        StopRecording();
        var activePage = _channelTabs.Visible &&
            _activeEditorChannelNumber is { } channelNumber &&
            _channelPages.TryGetValue(channelNumber, out var page)
                ? page
                : null;
        DisableKeyboardMonitor();
        if (_midiInputPicker.SelectedItem is not MidiInputDevice device)
        {
            _midiInput.Close();
            UpdatePlaybackButtons();
            UpdateMidiConnectionIndicator();
            if (activePage is not null)
                SendChannelPatchToKeyboard(activePage);
            return;
        }

        try
        {
            _midiInput.Open(device);
            UpdatePlaybackButtons();
            UpdateMidiConnectionIndicator();
            SetStatus($"Entrada MIDI ativa: “{device.Name}”.");
            if (activePage is not null)
                SendChannelPatchToKeyboard(activePage);
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            _midiInputPicker.SelectedIndex = -1;
            UpdatePlaybackButtons();
            UpdateMidiConnectionIndicator();
            if (activePage is not null)
                SendChannelPatchToKeyboard(activePage);
            ShowError($"Não foi possível abrir a entrada MIDI “{device.Name}”.", ex);
        }
    }

    private void HandleMidiInputSystemExclusive(byte[] message)
    {
        if (!MidiCodec.TryParseAcmpSysEx(message, out var chord, out var cancelled) ||
            IsDisposed || !IsHandleCreated)
            return;

        try
        {
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed)
                    return;
                if (cancelled)
                {
                    SetStatus("ACMP sem acorde; o último acorde recebido continua ativo para o CASM.");
                    return;
                }

                if (chord is null)
                    return;
                var label = MidiCodec.AcmpChordLabel(chord);
                _acmpChord = chord;
                _midiOutput.SetAcmpChord(chord);
                _acmpStatus.Text = label;
                SetStatus($"Acorde recebido pelo ACMP: {label}.");
            }));
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void HandleMidiInputNote(int inputChannel, int pitch, int velocity, bool pressed,
        long receivedTimestamp)
    {
        if (IsDisposed || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed)
                    return;
                var inputChannelChanged = _keyboardInputChannel != inputChannel;
                _keyboardInputChannel = inputChannel;
                if (pressed)
                    _inputPressedNotes.Add(pitch);
                else
                    _inputPressedNotes.Remove(pitch);

                if (_activeEditorChannelNumber is { } channelNumber &&
                    _channelPages.TryGetValue(channelNumber, out var page))
                {
                    page.PianoRoll.SetInputNote(pitch, pressed);
                }
                if (_recording && _recordingPage is { } recordingPage)
                    RecordMidiNote(recordingPage, pitch, velocity, pressed, receivedTimestamp);
                if (inputChannelChanged && _channelTabs.Visible &&
                    _activeEditorChannelNumber is { } activeChannel &&
                    _channelPages.TryGetValue(activeChannel, out var activePage))
                    SendChannelPatchToKeyboard(activePage);
                EchoKeyboardNote(pitch, velocity, pressed);
                if (pressed && !_countingIn && !_recording && _keyboardMonitorDevice is null)
                    SetStatus($"Teclado: {MidiPitchName(pitch)} · CH de entrada {inputChannel + 1:00}.");
            }));
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void ToggleRecording(ChannelPage page)
    {
        if (_countingIn)
        {
            CancelCountIn();
            return;
        }
        if (_recording)
        {
            StopRecording();
            return;
        }
        if (_document is null || page.Section is not { IsAvailable: true })
        {
            SetStatus("Selecione uma seção antes de gravar.");
            return;
        }
        if (!_midiInput.IsOpen)
        {
            SetStatus("Selecione e abra uma entrada MIDI antes de gravar.", isError: true);
            return;
        }

        if (_midiOutput.IsPlaying)
            StopPlayback();
        _recordingPage = page;
        _recordingLoopEnabled = _loopRecordingToggle.Checked;
        _recordBpm = (double)_bpmControl.Value;
        _countInStartedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        _lastCountInBeat = -1;
        _countingIn = true;
        _recordingTimer.Start();
        UpdatePlaybackButtons();
        UpdateRecordButtons();
        UpdatePlaybackPosition(page.Section.StartTick, page.Section.StartTick);
        SetStatus($"Contagem de quatro tempos antes de gravar {page.Section.Name}" +
            (_recordingLoopEnabled ? " em loop" : "") +
            $" — canal {page.Info.Number + 1:00}.");
    }

    private void RecordingTimerTick(object? sender, EventArgs e)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_countingIn)
        {
            var beatLength = 60.0 / _recordBpm;
            var elapsed = Math.Max(0,
                (now - _countInStartedTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency);
            if (elapsed >= 4 * beatLength)
            {
                _countingIn = false;
                BeginRecording(now);
                return;
            }

            var beat = (int)(elapsed / beatLength);
            if (beat != _lastCountInBeat)
            {
                _lastCountInBeat = beat;
                var remaining = 4 - beat;
                SetStatus($"Metrônomo — gravação em {remaining}...");
                if (_metronomeToggle.Checked)
                    MetronomeClick(beat);
            }
            UpdatePlaybackPosition(_recordingPage?.Section?.StartTick,
                _recordingPage?.Section?.StartTick);
            return;
        }

        if (!_recording || _recordingPage?.Section is not { } section)
            return;
        if (_recordingLoopEnabled)
            AdvanceRecordingLoop(now);
        var tick = RecordingTick(now);
        PlayRecordingLoopEvents(tick);
        _recordingPage.PianoRoll.SetPlayhead(section.StartTick + tick);
        UpdateRecordingPreview(_recordingPage, tick);
        UpdatePlaybackPosition(section.StartTick + tick, section.StartTick);
        if (!_recordingLoopEnabled && tick >= section.EndTick - section.StartTick)
            StopRecording();
    }

    private void BeginRecording(long timestamp)
    {
        _recordingTimer.Stop();
        _recordPending.Clear();
        _recordedNotes.Clear();
        _recordingLoopNotes.Clear();
        _recordingLoopPlaybackEvents.Clear();
        _recordingLoopPlaybackActiveNotes.Clear();
        _recordingLoopPlaybackEventIndex = 0;
        _recordingLoopPlaybackEnabled = false;
        _recordingLoopPlaybackDevice = null;
        _recordStartedTimestamp = timestamp;
        _recordingLoopIndex = 0;
        _recording = true;
        StopMetronomeClick();
        if (_recordingPage is { } page)
        {
            page.PianoRoll.SetRecordingPreviewNotes([]);
            page.PianoRoll.SetPlayhead(page.Section!.StartTick);
            SetStatus($"Gravando {page.Section.Name} — canal {page.Info.Number + 1:00}.");
            UpdatePlaybackPosition(page.Section.StartTick, page.Section.StartTick);
        }
        _recordingTimer.Start();
        UpdatePlaybackButtons();
        UpdateRecordButtons();
        if (_recordingPage is { } recordingPage)
        {
            var accompanimentStarted = StartStylePlayback(recordingPage.Section,
                isRecordingAccompaniment: true);
            _recordingLoopPlaybackEnabled = _recordingLoopEnabled && accompanimentStarted;
            _recordingLoopPlaybackDevice = _recordingLoopPlaybackEnabled
                ? _midiOutputPicker.SelectedItem as MidiOutputDevice
                : null;
        }
    }

    private void CancelCountIn()
    {
        if (!_countingIn)
            return;
        _countingIn = false;
        _recordingTimer.Stop();
        StopMetronomeClick();
        _recordingPage = null;
        _recordingLoopEnabled = false;
        _recordingLoopIndex = 0;
        UpdatePlaybackButtons();
        UpdateRecordButtons();
        SetStatus("Contagem cancelada; nenhuma nota foi gravada.");
    }

    private long RecordingTick(long timestamp)
    {
        if (_recordingPage?.Section is not { } section)
            return 0;
        var elapsed = Math.Max(0,
            (timestamp - _recordStartedTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency);
        if (_recordingLoopEnabled)
            return MidiCodec.RecordingLoopPositionFromElapsed(elapsed, _recordBpm,
                _document!.Division, section.EndTick - section.StartTick).Tick;
        return MidiCodec.RecordingTickFromElapsed(elapsed, _recordBpm,
            _document!.Division, section.EndTick - section.StartTick);
    }

    private void AdvanceRecordingLoop(long timestamp)
    {
        if (!_recordingLoopEnabled || _recordingPage?.Section is not { } section)
            return;

        var elapsed = Math.Max(0,
            (timestamp - _recordStartedTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency);
        var position = MidiCodec.RecordingLoopPositionFromElapsed(elapsed, _recordBpm,
            _document!.Division, section.EndTick - section.StartTick);
        if (position.LoopIndex <= _recordingLoopIndex)
            return;

        foreach (var pitch in _recordPending.Keys.ToArray())
        {
            while (_recordPending.ContainsKey(pitch))
                CloseRecordedNote(pitch, section.EndTick - section.StartTick);
        }
        _recordingLoopIndex = position.LoopIndex;
        if (_recordedNotes.Count > 0)
        {
            _recordingLoopNotes.AddRange(_recordedNotes);
            _recordedNotes.Clear();
            RebuildRecordingLoopPlaybackEvents();
        }
        ReleaseRecordingLoopPlaybackNotes();
        _recordingLoopPlaybackEventIndex = 0;
        if (_recordingAccompaniment && !RecordingAccompanimentGridMatchesSnapshot() &&
            !StartStylePlayback(section, isRecordingAccompaniment: true))
            StopRecordingLoopPlayback();
    }

    private void RebuildRecordingLoopPlaybackEvents()
    {
        _recordingLoopPlaybackEvents.Clear();
        _recordingLoopPlaybackEvents.AddRange(
            MidiCodec.BuildRecordingLoopPlaybackEvents(_recordingLoopNotes));
    }

    private void PlayRecordingLoopEvents(long tick)
    {
        if (!_recordingLoopPlaybackEnabled ||
            _recordingLoopPlaybackDevice is not { } device ||
            _recordingPage is not { } page)
            return;

        while (_recordingLoopPlaybackEventIndex < _recordingLoopPlaybackEvents.Count &&
            _recordingLoopPlaybackEvents[_recordingLoopPlaybackEventIndex].Tick <= tick)
        {
            var item = _recordingLoopPlaybackEvents[_recordingLoopPlaybackEventIndex++];
            try
            {
                if (item.Pressed)
                {
                    if (!_midiOutput.IsChannelAudible(page.Info.Number))
                        continue;
                    _midiOutput.PreviewNote(device, page.Info.Number, item.Pitch,
                        pressed: true, velocity: item.Velocity);
                    _recordingLoopPlaybackActiveNotes[item.Pitch] =
                        _recordingLoopPlaybackActiveNotes.GetValueOrDefault(item.Pitch) + 1;
                }
                else if (_recordingLoopPlaybackActiveNotes.TryGetValue(item.Pitch, out var count))
                {
                    _midiOutput.PreviewNote(device, page.Info.Number, item.Pitch, pressed: false);
                    if (count <= 1)
                        _recordingLoopPlaybackActiveNotes.Remove(item.Pitch);
                    else
                        _recordingLoopPlaybackActiveNotes[item.Pitch] = count - 1;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or
                DllNotFoundException or EntryPointNotFoundException)
            {
                SetStatus($"Falha ao reproduzir as notas gravadas no loop: {ex.Message}", isError: true);
                StopRecordingLoopPlayback();
                return;
            }
        }
    }

    private void ReleaseRecordingLoopPlaybackNotes()
    {
        if (_recordingLoopPlaybackDevice is not { } device ||
            _recordingPage is not { } page)
        {
            _recordingLoopPlaybackActiveNotes.Clear();
            return;
        }

        foreach (var (pitch, count) in _recordingLoopPlaybackActiveNotes.ToArray())
        {
            for (var index = 0; index < count; index++)
            {
                try
                {
                    _midiOutput.PreviewNote(device, page.Info.Number, pitch, pressed: false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or
                    DllNotFoundException or EntryPointNotFoundException)
                {
                    SetStatus($"Falha ao encerrar uma nota reproduzida no loop: {ex.Message}",
                        isError: true);
                    break;
                }
            }
        }
        _recordingLoopPlaybackActiveNotes.Clear();
    }

    private void StopRecordingLoopPlayback()
    {
        _recordingLoopPlaybackEnabled = false;
        ReleaseRecordingLoopPlaybackNotes();
        _recordingLoopPlaybackDevice = null;
    }

    private bool RecordingAccompanimentGridMatchesSnapshot()
    {
        if (_document is null)
            return false;
        var currentNotes = CaptureRecordingAccompanimentGrid();
        return currentNotes.SequenceEqual(_recordingAccompanimentGridSnapshot);
    }

    private List<GridNoteSnapshot> CaptureRecordingAccompanimentGrid() =>
        _document?.Tracks.SelectMany(track => track.Notes)
            .Select(note => new GridNoteSnapshot(note, note.Pitch, note.Velocity,
                note.StartTick, note.Duration))
            .ToList() ?? [];

    private void RecordMidiNote(ChannelPage page, int pitch, int velocity, bool pressed,
        long receivedTimestamp)
    {
        if (!_recording || !ReferenceEquals(page, _recordingPage) ||
            receivedTimestamp < _recordStartedTimestamp ||
            page.Section is not { IsAvailable: true } section)
            return;

        if (_recordingLoopEnabled)
            AdvanceRecordingLoop(receivedTimestamp);
        var tick = RecordingTick(receivedTimestamp);
        var sectionLength = section.EndTick - section.StartTick;
        if (pressed)
        {
            if (tick >= sectionLength)
                return;
            if (!_recordPending.TryGetValue(pitch, out var pending))
            {
                pending = new Queue<(long StartTick, int Velocity)>();
                _recordPending[pitch] = pending;
            }
            pending.Enqueue((tick, velocity));
            UpdateRecordingPreview(page, tick);
            return;
        }

        CloseRecordedNote(pitch, tick);
        UpdateRecordingPreview(page, tick);
    }

    private void CloseRecordedNote(int pitch, long endTick)
    {
        if (!_recordPending.TryGetValue(pitch, out var pending) || pending.Count == 0)
            return;
        var (startTick, velocity) = pending.Dequeue();
        if (pending.Count == 0)
            _recordPending.Remove(pitch);
        var sectionLength = _recordingPage?.Section is { } section
            ? section.EndTick - section.StartTick
            : 0;
        if (startTick >= sectionLength)
            return;
        var clampedEnd = Math.Min(sectionLength, Math.Max(startTick + 1, endTick));
        _recordedNotes.Add(new RecordedNote(pitch, Math.Clamp(velocity, 1, 127),
            startTick, clampedEnd - startTick));
    }

    private void UpdateRecordingPreview(ChannelPage page, long currentTick)
    {
        if (page.Section is not { IsAvailable: true } section)
            return;

        var sectionLength = section.EndTick - section.StartTick;
        var previewNotes = new List<NotePair>(
            _recordingLoopNotes.Count + _recordedNotes.Count + _recordPending.Count);
        foreach (var note in _recordingLoopNotes.Concat(_recordedNotes))
            previewNotes.Add(CreateRecordingPreviewNote(page.Info.Number, section.StartTick,
                note.Pitch, note.Velocity, note.StartTick, note.Duration));

        foreach (var (pitch, pendingNotes) in _recordPending)
        {
            foreach (var pending in pendingNotes)
            {
                var duration = Math.Max(1, Math.Min(sectionLength, currentTick) - pending.StartTick);
                previewNotes.Add(CreateRecordingPreviewNote(page.Info.Number, section.StartTick,
                    pitch, pending.Velocity, pending.StartTick, duration));
            }
        }

        page.PianoRoll.SetRecordingPreviewNotes(previewNotes);
    }

    private static NotePair CreateRecordingPreviewNote(int channel, long sectionStartTick,
        int pitch, int velocity, long startTick, long duration)
    {
        var absoluteStartTick = sectionStartTick + startTick;
        var absoluteEndTick = absoluteStartTick + Math.Max(1, duration);
        return new NotePair
        {
            Start = new MidiEvent
            {
                Tick = absoluteStartTick,
                Kind = "channel",
                Status = 0x90 | channel,
                Data = [(byte)pitch, (byte)velocity]
            },
            End = new MidiEvent
            {
                Tick = absoluteEndTick,
                Kind = "channel",
                Status = 0x80 | channel,
                Data = [(byte)pitch, 0]
            },
            Channel = channel,
            Pitch = pitch,
            Velocity = velocity,
            StartTick = absoluteStartTick,
            Duration = Math.Max(1, duration)
        };
    }

    private void StopRecording()
    {
        if (_countingIn)
        {
            CancelCountIn();
            return;
        }
        if (!_recording)
            return;

        var page = _recordingPage;
        var wasLoopRecording = _recordingLoopEnabled;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (wasLoopRecording)
            AdvanceRecordingLoop(now);
        var endTick = RecordingTick(now);
        var finalSectionStartTick = page?.Section?.StartTick ?? 0;
        foreach (var pitch in _recordPending.Keys.ToArray())
        {
            while (_recordPending.ContainsKey(pitch))
                CloseRecordedNote(pitch, endTick);
        }
        _recordPending.Clear();
        _recordingTimer.Stop();
        StopMetronomeClick();
        StopRecordingLoopPlayback();
        _recording = false;
        _recordingPage = null;
        _recordingLoopEnabled = false;
        _recordingLoopIndex = 0;
        if (_recordingAccompaniment)
            StopPlayback();

        var inserted = new List<NotePair>();
        var allRecordedNotes = _recordingLoopNotes.Concat(_recordedNotes).ToList();
        if (_document is not null && page?.Section is { IsAvailable: true } section &&
            allRecordedNotes.Count > 0)
        {
            PushUndoSnapshot();
            inserted = MidiCodec.InsertRecordedNotes(_document, page.Info.Number, section,
                allRecordedNotes);
            page.Info.Notes.AddRange(inserted);
            RefreshMiniPianoRolls();
            if (inserted.Count > 0)
                MarkDirty($"{inserted.Count} nota(s) gravada(s) no canal {page.Info.Number + 1:00}.");
        }

        page?.PianoRoll.SetNotes(page.Info.Notes);
        if (inserted.Count > 0)
            page?.PianoRoll.SetSelectedNotes(inserted, inserted.LastOrDefault());
        page?.PianoRoll.SetPlayhead(null);
        _recordedNotes.Clear();
        _recordingLoopNotes.Clear();
        _recordingLoopPlaybackEvents.Clear();
        UpdatePlaybackButtons();
        UpdateRecordButtons();
        UpdatePlaybackPosition(finalSectionStartTick + endTick, finalSectionStartTick);
        SetStatus(inserted.Count > 0
            ? wasLoopRecording
                ? $"Gravação em loop concluída: {inserted.Count} nota(s)."
                : $"Gravação concluída: {inserted.Count} nota(s)."
            : "Gravação encerrada sem notas.");
    }

    private void MetronomeClick(int beat)
    {
        var pitch = beat == 0 ? 76 : 77;
        if (_midiOutputPicker.SelectedItem is MidiOutputDevice device &&
            _midiOutput.IsChannelAudible(9))
        {
            try
            {
                StopMetronomeClick();
                _midiOutput.PreviewNote(device, 9, pitch, true, beat == 0 ? 127 : 100);
                _metronomePitch = pitch;
                _metronomeDevice = device;
                _metronomeNoteOffTimer.Start();
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or
                DllNotFoundException or EntryPointNotFoundException)
            {
                SetStatus($"Falha no clique MIDI: {ex.Message}. Usando clique sintetizado.");
            }
        }

        try
        {
            PlaySynthesizedMetronomeClick(beat == 0);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            SetStatus($"Falha no clique sintetizado: {ex.Message}", isError: true);
        }
    }

    private static void PlaySynthesizedMetronomeClick(bool accented)
    {
        var player = accented ? _accentedMetronomePlayer : _regularMetronomePlayer;
        if (player is null)
        {
            player = new System.Media.SoundPlayer(
                new MemoryStream(CreateMetronomeClickWave(accented)));
            player.Load();
            if (accented)
                _accentedMetronomePlayer = player;
            else
                _regularMetronomePlayer = player;
        }
        player.Play();
    }

    internal static byte[] CreateMetronomeClickWave(bool accented)
    {
        const int sampleRate = 22050;
        const int sampleCount = sampleRate * 45 / 1000;
        const int bytesPerSample = sizeof(short);
        var dataSize = sampleCount * bytesPerSample;
        using var stream = new MemoryStream(44 + dataSize);
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataSize);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(sampleRate);
            writer.Write(sampleRate * bytesPerSample);
            writer.Write((short)bytesPerSample);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataSize);

            var frequency = accented ? 1760.0 : 1320.0;
            var amplitude = accented ? 0.95 : 0.72;
            uint noiseState = accented ? 0xA341316Cu : 0xC8013EA4u;
            for (var sampleIndex = 0; sampleIndex < sampleCount; sampleIndex++)
            {
                noiseState ^= noiseState << 13;
                noiseState ^= noiseState >> 17;
                noiseState ^= noiseState << 5;
                var noise = noiseState / (double)uint.MaxValue * 2 - 1;
                var time = sampleIndex / (double)sampleRate;
                var transient = noise * Math.Exp(-time * 170);
                var tone = Math.Sin(2 * Math.PI * frequency * time) *
                    Math.Exp(-time * 65);
                var value = Math.Clamp(amplitude * (0.48 * transient + 0.52 * tone),
                    -1, 1);
                writer.Write((short)Math.Round(value * short.MaxValue));
            }
        }
        return stream.ToArray();
    }

    private void UpdatePlaybackMetronome(long tick, long sectionStartTick)
    {
        if (!_metronomeToggle.Checked)
        {
            _lastPlaybackMetronomeBeatKey = null;
            StopMetronomeClick();
            return;
        }

        if (!_midiOutput.IsPlaying)
        {
            _lastPlaybackMetronomeBeatKey = null;
            StopMetronomeClick();
            return;
        }

        if (_midiOutput.IsPaused)
        {
            StopMetronomeClick();
            return;
        }

        var position = MidiCodec.FormatPosition(_document, tick, sectionStartTick);
        var beatKey = PlaybackBeatKey(position);
        if (string.Equals(_lastPlaybackMetronomeBeatKey, beatKey,
                StringComparison.Ordinal))
            return;

        _lastPlaybackMetronomeBeatKey = beatKey;
        var parts = position.Split('.');
        if (parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var beatNumber))
            MetronomeClick(Math.Max(0, beatNumber - 1));
    }

    private void StopMetronomeClick()
    {
        _metronomeNoteOffTimer.Stop();
        _accentedMetronomePlayer?.Stop();
        _regularMetronomePlayer?.Stop();
        if (_metronomePitch is not { } pitch || _metronomeDevice is not { } device)
            return;
        _metronomePitch = null;
        _metronomeDevice = null;
        try
        {
            _midiOutput.PreviewNote(device, 9, pitch, false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            SetStatus($"Falha ao encerrar o clique do metrônomo: {ex.Message}", isError: true);
        }
    }

    private void UpdateRecordButtons()
    {
        var toolbarTarget = GetRecordingTargetPage();
        var toolbarTargetSelected = toolbarTarget?.Section is { IsAvailable: true };
        _loopRecordingToggle.Enabled = _midiInput.IsOpen && toolbarTargetSelected &&
            !_countingIn && !_recording;
        _recordButton.Enabled = _midiInput.IsOpen && toolbarTargetSelected &&
            (!_countingIn && !_recording ||
             ReferenceEquals(toolbarTarget, _recordingPage));
        _recordButton.Text = _recording ? "■" : "●";
        _recordButton.AccessibleName = _countingIn
            ? "Cancelar contagem para gravar"
            : _recording
                ? "Finalizar gravação"
                : toolbarTarget is null
                    ? "Gravar notas pela entrada MIDI"
                    : $"Gravar no canal {toolbarTarget.Info.Number + 1:00}";
        _recordButton.AccessibleDescription = toolbarTarget is null
            ? "Abra um ritmo com seção disponível e conecte uma entrada MIDI."
            : $"Destino: {toolbarTarget.Section?.Name ?? "sem seção"}, canal " +
                $"{toolbarTarget.Info.Number + 1:00}.";

    }

    private void HandleMidiInputController(int inputChannel, int controller, int value)
    {
        _incomingPatchTracker.ReceiveController(inputChannel, controller, value);
        if (controller is not 7 and not 10 and not 91 and not 94 ||
            IsDisposed || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || _document is null ||
                    !_channelRows.TryGetValue(inputChannel, out var row) ||
                    !row.Knobs.TryGetValue(controller, out var knob))
                    return;

                var mixerValue = MidiCodec.ControllerValueFromMidi(controller, value);
                var knobChanged = knob.Value != mixerValue;
                knob.SetLiveInputValueSilently(mixerValue);
                if (row.Info.AutomatedControllers.Contains(controller))
                {
                    if (knobChanged)
                        SetStatus($"CC{controller}={value} recebido no canal {inputChannel + 1:00} (mixer {mixerValue}); a seção tem automação e o arquivo foi preservado.");
                    return;
                }

                var currentValue = controller switch
                {
                    7 => row.Info.Volume,
                    10 => row.Info.Pan,
                    91 => row.Info.Reverb,
                    94 => row.Info.Dsp,
                    _ => value
                };
                if (currentValue == mixerValue)
                {
                    if (knobChanged)
                        SetStatus($"Entrada MIDI: CC{controller}={value} no canal {inputChannel + 1:00} (mixer {mixerValue}).");
                    return;
                }

                MidiCodec.SetControllerForScope(_document, row.Info, controller, mixerValue,
                    _activeSection, _sections, _applyControllersToAll.Checked);
                RefreshGeneralMixerControls();
                MarkDirty($"Ajuste MIDI recebido no canal {inputChannel + 1:00}.");
                SetStatus($"Entrada MIDI: CC{controller}={value} no canal {inputChannel + 1:00} (mixer {mixerValue}).");
            }));
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void HandleMidiInputProgramChange(int inputChannel, int program)
    {
        var patch = _incomingPatchTracker.ReceiveProgramChange(inputChannel, program);
        if (IsDisposed || !IsHandleCreated)
            return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (!IsDisposed)
                    SetStatus($"Timbre recebido pela entrada MIDI: MSB {patch.BankMsb}, " +
                        $"LSB {patch.BankLsb}, PC {patch.Program + 1}.");
            }));
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string MidiPitchName(int pitch)
    {
        string[] names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
        return $"{names[pitch % 12]}{pitch / 12 - 1}";
    }

    private ChannelPage? GetRecordingTargetPage()
    {
        if ((_countingIn || _recording) && _recordingPage is { } recordingPage)
            return recordingPage;
        if (_activeEditorChannelNumber is { } activeChannel &&
            _channelPages.TryGetValue(activeChannel, out var activePage))
            return activePage;
        if (_lastPlaybackChannelNumber is { } lastChannel &&
            _channelPages.TryGetValue(lastChannel, out var lastPage))
            return lastPage;
        return _channelPages.Values
            .OrderBy(page => page.Info.Number)
            .FirstOrDefault(page => page.Section is { IsAvailable: true });
    }

    private void ToggleRecordingFromToolbar()
    {
        var page = GetRecordingTargetPage();
        if (page is null)
        {
            SetStatus("Abra um ritmo e selecione uma seção/canal para gravar.");
            return;
        }
        ToggleRecording(page);
    }

    private void UpdatePlaybackPosition(long? tick = null, long? sectionStartTick = null)
    {
        var recordingSection = (_countingIn || _recording)
            ? _recordingPage?.Section
            : null;
        var section = recordingSection ?? _playbackSection ?? _activeSection;
        var startTick = sectionStartTick ?? section?.StartTick ?? 0;
        var currentTick = tick ??
            (_recording && recordingSection is not null
                ? startTick + RecordingTick(System.Diagnostics.Stopwatch.GetTimestamp())
                : _midiOutput.IsPlaying
                    ? _midiOutput.CurrentTick
                    : startTick);
        var formattedPosition = MidiCodec.FormatPosition(_document, currentTick, startTick);
        if (!string.Equals(_positionLabel.Text, formattedPosition, StringComparison.Ordinal))
            _positionLabel.Text = formattedPosition;

        var beatKey = PlaybackBeatKey(formattedPosition);
        if (!ReferenceEquals(_lastPositionMarksDocument, _document) ||
            !string.Equals(_lastPositionMarkKey, beatKey, StringComparison.Ordinal))
        {
            _lastPositionMarksDocument = _document;
            _lastPositionMarkKey = beatKey;
            _positionMarks.Invalidate();
        }
    }

    internal static string PlaybackBeatKey(string position)
    {
        var lastSeparator = position.LastIndexOf('.');
        return lastSeparator > 0 ? position[..lastSeparator] : position;
    }

    private void DrawPlaybackPositionMarks(Graphics graphics, Rectangle bounds)
    {
        var beatsPerBar = 4;
        if (_document is not null)
        {
            var timeSignature = _document.Tracks
                .SelectMany(track => track.Events)
                .Where(midiEvent => midiEvent.Kind == "meta" &&
                    midiEvent.MetaType == 0x58 && midiEvent.Data.Length >= 2)
                .OrderBy(midiEvent => midiEvent.Tick)
                .ThenBy(midiEvent => midiEvent.Order)
                .FirstOrDefault();
            if (timeSignature is not null && timeSignature.Data[0] > 0)
                beatsPerBar = timeSignature.Data[0];
        }

        var currentBeat = 0;
        var parts = _positionLabel.Text.Split('.');
        if (parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var beatNumber))
            currentBeat = Math.Clamp(beatNumber - 1, 0, beatsPerBar - 1);

        foreach (var (rectangle, beat) in CalculatePlaybackBeatSegments(bounds, beatsPerBar)
                     .Select((rectangle, beat) => (rectangle, beat)))
        {
            using var brush = new SolidBrush(beat == currentBeat
                ? Color.FromArgb(56, 189, 248)
                : Color.FromArgb(51, 65, 85));
            graphics.FillRectangle(brush, rectangle);
            using var pen = new Pen(Color.FromArgb(15, 23, 42));
            graphics.DrawRectangle(pen, rectangle.X, rectangle.Y,
                rectangle.Width - 1, rectangle.Height - 1);
        }
    }

    internal static Rectangle[] CalculatePlaybackBeatSegments(Rectangle bounds, int beatsPerBar)
    {
        if (beatsPerBar <= 0 || bounds.Width <= 0 || bounds.Height <= 2)
            return Array.Empty<Rectangle>();

        var gap = beatsPerBar > 1
            ? Math.Min(4, Math.Max(0,
                (bounds.Width - beatsPerBar) / (beatsPerBar - 1)))
            : 0;
        var usableWidth = bounds.Width - gap * (beatsPerBar - 1);
        var segmentWidth = usableWidth / beatsPerBar;
        var remainder = usableWidth % beatsPerBar;
        if (segmentWidth <= 0)
            return Array.Empty<Rectangle>();

        var segments = new Rectangle[beatsPerBar];
        var left = bounds.Left + remainder / 2;
        for (var beat = 0; beat < beatsPerBar; beat++)
        {
            segments[beat] = new Rectangle(left, bounds.Top + 1, segmentWidth,
                bounds.Height - 2);
            left += segmentWidth;
            if (beat < beatsPerBar - 1)
                left += gap;
        }
        return segments;
    }

    private void UpdatePlaybackButtons()
    {
        var canStartPlayback = _document is not null &&
            _midiOutputPicker.SelectedItem is MidiOutputDevice;
        _playButton.Enabled = (_midiOutput.IsPlaying || canStartPlayback) &&
            !_countingIn && !_recording;
        _playButton.Text = PlayPauseGlyph(_midiOutput.IsPlaying, _midiOutput.IsPaused);
        _playButton.AccessibleName = _midiOutput.IsPlaying && !_midiOutput.IsPaused
            ? "Pausar reprodução"
            : _midiOutput.IsPaused
                ? "Retomar reprodução"
                : "Reproduzir";
        _stopButton.Enabled = _midiOutput.IsPlaying;
        _midiOutputPicker.Enabled = !_midiOutput.IsPlaying && !_countingIn && !_recording;
        _midiInputPicker.Enabled = !_countingIn && !_recording;
        _bpmControl.Enabled = !_countingIn && !_recording;
        UpdateRecordButtons();
    }

    internal static string PlayPauseGlyph(bool isPlaying, bool isPaused) =>
        isPlaying && !isPaused ? "Ⅱ" : "▶";

    private void TogglePlayPausePlayback()
    {
        if (_midiOutput.IsPlaying)
        {
            TogglePausePlayback();
            return;
        }
        if (_countingIn || _recording)
            return;
        PlayStyle();
    }

    private void PlayStyle() => PlayStyle(_activeSection);

    private void PlayStyle(StyleSection? section) =>
        StartStylePlayback(section, isRecordingAccompaniment: false);

    private bool StartStylePlayback(StyleSection? section, bool isRecordingAccompaniment)
    {
        if (!isRecordingAccompaniment && (_countingIn || _recording))
        {
            SetStatus("Encerre a gravação antes de iniciar a reprodução.");
            return false;
        }
        if (_document is null || _midiOutputPicker.SelectedItem is not MidiOutputDevice device)
        {
            SetStatus(isRecordingAccompaniment
                ? "Gravação ativa sem acompanhamento: selecione uma saída MIDI conectada ao teclado."
                : "Selecione uma saída MIDI conectada ao teclado.", isError: true);
            return false;
        }

        try
        {
            List<CasmRule> casmRules;
            string casmStatus;
            try
            {
                casmRules = MidiCodec.CasmRules(_document, section);
                casmStatus = casmRules.Count == 0
                    ? "sem regra Ctb2 nesta seção; notas sem transposição CASM"
                    : $"{casmRules.Select(rule => rule.SourceChannel).Distinct().Count()} canais CASM";
            }
            catch (InvalidDataException ex)
            {
                casmRules = [];
                casmStatus = $"CASM inválido; reproduzindo sem transposição ({ex.Message})";
            }

            _midiOutput.SetPlaybackBpm(isRecordingAccompaniment
                ? _recordBpm
                : (double)_bpmControl.Value);
            var (soloChannels, mutedChannels) = GetPlaybackFilterChannels();
            StopMetronomeClick();
            _lastPlaybackMetronomeBeatKey = null;
            _midiOutput.Play(_document, device, soloChannels, mutedChannels, section, casmRules);
            _playbackSection = section;
            _recordingAccompaniment = isRecordingAccompaniment;
            _recordingAccompanimentGridSnapshot = isRecordingAccompaniment
                ? CaptureRecordingAccompanimentGrid()
                : [];
            UpdatePlaybackButtons();
            _playbackTimer.Start();
            UpdatePlaybackPosition(_midiOutput.CurrentTick, section?.StartTick ?? 0);
            var rangeLabel = section is null ? "arquivo completo" : section.Name;
            var chordLabel = _acmpChord is null
                ? "aguardando acorde ACMP"
                : $"acorde {_acmpStatus.Text}";
            SetStatus(isRecordingAccompaniment
                ? $"Gravando com acompanhamento de {rangeLabel} a {_recordBpm:0.#} BPM " +
                    $"em “{device.Name}”; {chordLabel}; {casmStatus}."
                : $"Reproduzindo {rangeLabel} a {_bpmControl.Value} BPM em “{device.Name}”; " +
                    $"{chordLabel}; {casmStatus}.");
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            _recordingAccompaniment = false;
            _recordingAccompanimentGridSnapshot = [];
            _playbackSection = null;
            UpdatePlaybackButtons();
            SetStatus($"Falha ao iniciar MIDI: {ex.Message}", isError: true);
            return false;
        }
    }

    private void StopPlayback()
    {
        var wasPlaying = _midiOutput.IsPlaying;
        var wasRecordingAccompaniment = _recordingAccompaniment;
        StopRecordingLoopPlayback();
        _recordingAccompaniment = false;
        _recordingAccompanimentGridSnapshot = [];
        _playbackTimer.Stop();
        _lastPlaybackMetronomeBeatKey = null;
        StopMetronomeClick();
        _midiOutput.Stop();
        _playbackSection = null;
        UpdatePlaybackButtons();
        UpdatePlayheads(null);
        UpdatePlaybackPosition();
        if (wasPlaying)
            SetStatus(wasRecordingAccompaniment && _recording
                ? "Acompanhamento interrompido; a gravação continua."
                : "Reprodução interrompida.");
    }

    private void TogglePausePlayback()
    {
        if (_countingIn || _recording || !_midiOutput.IsPlaying)
            return;

        var paused = _midiOutput.IsPaused;
        var changed = paused ? _midiOutput.Resume() : _midiOutput.Pause();
        if (!changed)
            return;

        if (_midiOutput.IsPaused)
            StopMetronomeClick();
        UpdatePlaybackButtons();
        SetStatus(_midiOutput.IsPaused ? "Reprodução pausada." : "Reprodução retomada.");
    }

    private void PlaybackTimerTick(object? sender, EventArgs e)
    {
        if (_midiOutput.IsPlaying)
        {
            var tick = _midiOutput.CurrentTick;
            var sectionStartTick = _playbackSection?.StartTick ?? 0;
            UpdatePlayheads(tick);
            if (!_recording)
                UpdatePlaybackPosition(tick, sectionStartTick);
            UpdatePlaybackMetronome(tick, sectionStartTick);
            return;
        }

        _playbackTimer.Stop();
        _lastPlaybackMetronomeBeatKey = null;
        StopMetronomeClick();
        if (!_recording)
            UpdatePlaybackPosition(_midiOutput.CurrentTick, _playbackSection?.StartTick ?? 0);
        _playbackSection = null;
        var wasRecordingAccompaniment = _recordingAccompaniment;
        StopRecordingLoopPlayback();
        _recordingAccompaniment = false;
        _recordingAccompanimentGridSnapshot = [];
        UpdatePlaybackButtons();
        UpdatePlayheads(null);
        if (_midiOutput.LastError is { Length: > 0 } error)
            SetStatus($"Erro durante a reprodução: {error}", isError: true);
        else if (wasRecordingAccompaniment && _recording)
            SetStatus("Acompanhamento encerrado; a gravação continua.");
        else
            SetStatus("Reprodução finalizada.");
    }

    private void StartAudioMeter()
    {
        try
        {
            _audioInputMeter = StereoAudioInputMeter.Start(_audioInputDeviceId);
        }
        catch (AudioMeterUnavailableException ex)
        {
            SetStatus($"Entrada de áudio indisponível ({ex.Message}); L/R usará atividade MIDI.");
        }
        _meterTimer.Start();
    }

    // Detecta portas MIDI que apareceram ou sumiram e reconecta o teclado.
    private void CheckMidiDeviceChanges()
    {
        string signature;
        try
        {
            signature =
                string.Join("|", MidiInputService.EnumerateDevices().Select(device => device.Name)) +
                "#" +
                string.Join("|", MidiOutputService.EnumerateDevices().Select(device => device.Name));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            UpdateMidiConnectionIndicator();
            return;
        }

        if (signature == _midiDeviceSignature)
        {
            UpdateMidiConnectionIndicator();
            return;
        }
        _midiDeviceSignature = signature;

        // Solta as portas antigas antes de listar de novo, pois os números podem mudar.
        StopRecording();
        DisableKeyboardMonitor();
        StopPlayback();
        _midiInput.Close();
        _midiOutputPicker.SelectedIndex = -1;
        _midiInputPicker.SelectedIndex = -1;
        RefreshMidiOutputs();
        RefreshMidiInputs();
    }

    private void UpdateMidiConnectionIndicator()
    {
        var connected = false;
        try
        {
            var selectedInput = _midiInputPicker.SelectedItem as MidiInputDevice;
            var selectedOutput = _midiOutputPicker.SelectedItem as MidiOutputDevice;
            var inputAvailable = selectedInput is not null &&
                IsKeyboardMidiDeviceName(selectedInput.Name) &&
                MidiInputService.EnumerateDevices().Any(device =>
                    device.Id == selectedInput.Id && IsKeyboardMidiDeviceName(device.Name));
            var outputAvailable = selectedOutput is not null &&
                IsKeyboardMidiDeviceName(selectedOutput.Name) &&
                MidiOutputService.EnumerateDevices().Any(device =>
                    device.Id == selectedOutput.Id && IsKeyboardMidiDeviceName(device.Name));
            connected = (_midiInput.IsOpen && inputAvailable) || outputAvailable;
            _midiConnectionErrorReported = false;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            if (!_midiConnectionErrorReported)
            {
                SetStatus("Não foi possível verificar os dispositivos MIDI do Windows.", isError: true);
                _midiConnectionErrorReported = true;
            }
        }

        var color = connected
            ? Color.FromArgb(51, 209, 122)
            : Color.FromArgb(239, 83, 80);
        _midiConnectionDot.ForeColor = color;
        _midiConnectionDot.AccessibleName = connected
            ? "MIDI conectado"
            : "MIDI indisponível";
        _midiConnectionStatus.Text = connected
            ? "Teclado MIDI conectado"
            : "Teclado MIDI indisponível";
        _midiConnectionStatus.ForeColor = color;
    }

    private static bool IsKeyboardMidiDeviceName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (name.Contains("SX600", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("Yamaha", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("Digital Keyboard", StringComparison.OrdinalIgnoreCase));

    private void MeterTimerTick(object? sender, EventArgs e)
    {
        var playbackActive = _midiOutput.IsPlaying && !_midiOutput.IsPaused;
        var tick = _midiOutput.CurrentTick;
        var allActiveAmplitudes = new List<double>();
        var allTransientLevels = new List<double>();
        var now = Stopwatch.GetTimestamp();
        const double transientHoldSeconds = 0.15;
        var transientHoldTicks = (long)(Stopwatch.Frequency * transientHoldSeconds);
        var loopStartTick = _playbackSection?.StartTick ?? 0;
        foreach (var row in _channelRows.Values)
        {
            var activeAmplitudes = new List<double>();
            var channelAudible = !row.Info.IsMuted &&
                (_soloChannels.Count == 0 || _soloChannels.Contains(row.Info.Number));
            if (playbackActive && channelAudible)
            {
                foreach (var note in row.Info.Notes)
                {
                    var crossedSinceLastUpdate = _lastMeterPlaybackTick is { } previousTick &&
                        (tick >= previousTick
                            ? note.StartTick > previousTick && note.StartTick <= tick
                            : note.StartTick >= loopStartTick && note.StartTick <= tick);
                    if (crossedSinceLastUpdate)
                        row.RecentNoteOns.Add((now,
                            AudioMeterMath.NoteAmplitude(note.Velocity, row.Info.Volume)));
                }
                foreach (var note in row.Info.Notes)
                {
                    if (note.StartTick > tick || tick >= note.StartTick + note.Duration)
                        continue;
                    var amplitude = AudioMeterMath.NoteAmplitude(note.Velocity, row.Info.Volume);
                    activeAmplitudes.Add(amplitude);
                    allActiveAmplitudes.Add(amplitude);
                }
            }
            if (!playbackActive)
                row.RecentNoteOns.Clear();
            else
                row.RecentNoteOns.RemoveAll(note => now - note.Timestamp >= transientHoldTicks);

            var transientLevels = new List<double>();
            foreach (var note in row.RecentNoteOns)
            {
                var ageSeconds = (now - note.Timestamp) / (double)Stopwatch.Frequency;
                var level = note.Amplitude * Math.Max(0, 1 - ageSeconds / transientHoldSeconds);
                transientLevels.Add(level);
                if (channelAudible)
                    allTransientLevels.Add(level);
            }
            var channelLevel = Math.Max(
                AudioMeterMath.MidiActivityLevel(activeAmplitudes),
                AudioMeterMath.MidiTransientLevel(transientLevels));
            row.ActivityMeter.SetLevel(channelLevel);
        }

        _lastMeterPlaybackTick = playbackActive ? tick : null;
        var midiLevel = Math.Max(AudioMeterMath.MidiActivityLevel(allActiveAmplitudes),
            AudioMeterMath.MidiTransientLevel(allTransientLevels));
        var audioLevels = _audioInputMeter?.Levels ?? default;
        double left;
        double right;
        if (Math.Max(audioLevels.Left, audioLevels.Right) > 0)
        {
            left = AudioMeterMath.RmsToLevel(audioLevels.Left);
            right = AudioMeterMath.RmsToLevel(audioLevels.Right);
        }
        else
        {
            left = midiLevel;
            right = midiLevel;
        }
        _stereoMeter.SetLevels(left, right);

        if (!_audioMeterErrorReported && _audioInputMeter?.Error is { Length: > 0 } error)
        {
            _audioMeterErrorReported = true;
            SetStatus($"Entrada de áudio interrompida ({error}); L/R usará atividade MIDI.");
        }
    }

    private void UpdatePlayheads(long? tick)
    {
        foreach (var page in _channelPages.Values)
            page.PianoRoll.SetPlayhead(tick);
        foreach (var roll in _arrangementRolls.Values)
            roll.SetPlayhead(tick);
    }

    private Label AddStat(Control parent, string title, int column)
    {
        var info = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Panel,
            Margin = Padding.Empty
        };
        var caption = new Label
        {
            Text = title,
            ForeColor = Muted,
            Font = new Font("Consolas", 7.5F),
            Height = 16,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        };
        var value = new Label
        {
            Text = "—",
            ForeColor = Accent,
            Font = new Font("Segoe UI Semibold", 14F, FontStyle.Bold),
            Height = 24,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        };
        info.Controls.Add(caption);
        info.Controls.Add(value);
        info.SizeChanged += (_, _) => PositionMetricPair(info, caption, value);
        value.TextChanged += (_, _) => PositionMetricPair(info, caption, value);
        PositionMetricPair(info, caption, value);
        ((TableLayoutPanel)parent).Controls.Add(info, column, 0);
        return value;
    }

    private void AddTempoControl(Control parent, int column)
    {
        var info = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Panel,
            Margin = Padding.Empty
        };
        var caption = new Label
        {
            Text = "BPM DE REPRODUÇÃO",
            ForeColor = Muted,
            Font = new Font("Consolas", 7.5F),
            Height = 16,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        };
        var bpmField = new Panel
        {
            Width = 200,
            Height = 40,
            BackColor = Raised,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(3),
            Margin = Padding.Empty
        };
        _bpmControl.Minimum = 30;
        _bpmControl.Maximum = 300;
        _bpmControl.Value = 120;
        _bpmControl.Increment = 1;
        _bpmControl.Dock = DockStyle.Fill;
        _bpmControl.Margin = Padding.Empty;
        _bpmControl.BackColor = Raised;
        _bpmControl.ForeColor = Accent;
        _bpmControl.Font = new Font("Segoe UI Semibold", 11F, FontStyle.Bold);
        _bpmControl.Cursor = Cursors.Hand;
        bpmField.Controls.Add(_bpmControl);
        _meterToolTip.SetToolTip(_bpmControl, "Use o scroll do mouse sobre o número para ajustar o BPM.");
        _bpmControl.ValueChanged += (_, _) =>
        {
            _midiOutput.SetPlaybackBpm((double)_bpmControl.Value);
            if (_midiOutput.IsPlaying)
                SetStatus($"Andamento de reprodução alterado para {_bpmControl.Value} BPM.");
        };
        info.Controls.Add(caption);
        info.Controls.Add(bpmField);
        info.SizeChanged += (_, _) => PositionMetricPair(info, caption, bpmField);
        PositionMetricPair(info, caption, bpmField);
        ((TableLayoutPanel)parent).Controls.Add(info, column, 0);
    }

    private static void PositionMetricPair(Panel panel, Label caption, Control value)
    {
        const int horizontalPadding = 10;
        const int topPadding = 1;
        const int verticalGap = 2;
        var availableWidth = Math.Max(0, panel.ClientSize.Width - horizontalPadding * 2);
        var valueWidth = value is Label ? availableWidth : Math.Min(value.Width, availableWidth);
        caption.SetBounds(horizontalPadding, topPadding, availableWidth, caption.Height);
        value.SetBounds(horizontalPadding, topPadding + caption.Height + verticalGap,
            valueWidth, value.Height);
    }

    private void BuildChannelTabs(MidiDocument document, List<ChannelInfo> channels)
    {
        DisableKeyboardMonitor();
        _activeEditorChannelNumber = null;
        _lastPlaybackChannelNumber = null;
        SetPlaybackScope(0);
        foreach (var page in _channelPages.Values)
            page.PianoRoll.CancelPaste();
        _channelTabs.SuspendLayout();
        _channelTabs.TabPages.Clear();
        _channelPages.Clear();
        if (channels.Count == 0)
        {
            var emptyTab = new TabPage("Sem canais") { BackColor = Background, ForeColor = Ink };
            emptyTab.Controls.Add(new Label
            {
                Text = "Este arquivo não contém eventos de canal MIDI.",
                Dock = DockStyle.Fill,
                ForeColor = Muted,
                TextAlign = ContentAlignment.MiddleCenter
            });
            _channelTabs.TabPages.Add(emptyTab);
        }
        else
        {
            foreach (var channel in channels)
                _channelTabs.TabPages.Add(CreateChannelTab(document, channel));
        }

        _channelTabs.SelectedIndex = 0;
        _channelTabs.Visible = false;
        _arrangementView.Visible = true;
        _channelTabs.ResumeLayout();
        BuildArrangementLanes(document, channels);
        _arrangementView.BringToFront();
        _arrangementTitle.Text = _activeSection is null
            ? "ARRANJO MIDI  ·  ARQUIVO COMPLETO"
            : $"ARRANJO MIDI  ·  {_activeSection.Name}";
        UpdateMidiChannelFilters();
        UpdateRecordButtons();
    }

    private TabPage CreateChannelTab(MidiDocument document, ChannelInfo channel)
    {
        var channelNumber = channel.Number + 1;
        var tab = new TabPage($"{channel.Name} · CH {channelNumber:00}") { BackColor = Background, ForeColor = Ink };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Background,
            Padding = new Padding(6)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tab.Controls.Add(layout);

        var controlBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Background,
            Padding = new Padding(0, 3, 0, 0)
        };
        var backButton = AddButton(controlBar, "← Faixas", ShowArrangement, false);
        backButton.Width = 92;
        backButton.Margin = new Padding(0, 16, 5, 0);
        controlBar.Controls.Add(new Label
        {
            Text = "GRADE",
            ForeColor = Accent,
            Font = new Font("Consolas", 8F, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(4, 17, 5, 0)
        });
        var gridControl = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 110,
            Height = 29,
            BackColor = Raised,
            ForeColor = Accent,
            Font = new Font("Segoe UI", 9F),
            Margin = new Padding(0, 10, 4, 0)
        };
        gridControl.Items.AddRange(PianoRollControl.GridOptions);
        gridControl.SelectedItem = _gridResolution;
        controlBar.Controls.Add(gridControl);
        controlBar.Controls.Add(new Label
        {
            Text = "VELOCITY",
            ForeColor = Accent,
            Font = new Font("Consolas", 8F, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(5, 17, 5, 0)
        });
        var velocityControl = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 127,
            Value = 96,
            Width = 60,
            Height = 29,
            BackColor = Raised,
            ForeColor = Accent,
            Font = new Font("Segoe UI", 9F),
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 10, 4, 0),
            AccessibleName = "Velocity da nota selecionada ou padrão para novas notas"
        };
        controlBar.Controls.Add(velocityControl);
        var quantizeButton = new Button
        {
            Text = "Quantizar",
            Width = 82,
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink,
            Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(3, 10, 2, 0),
            UseVisualStyleBackColor = false,
            AccessibleName = "Quantizar notas do canal"
        };
        quantizeButton.FlatAppearance.BorderColor = Border;
        controlBar.Controls.Add(quantizeButton);
        var copyRangeButton = new Button
        {
            Text = "Copiar trecho",
            Width = 96,
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink,
            Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(3, 10, 2, 0),
            UseVisualStyleBackColor = false,
            Enabled = _activeSection is { IsAvailable: true },
            AccessibleName = "Copiar notas do trecho selecionado"
        };
        copyRangeButton.FlatAppearance.BorderColor = Border;
        controlBar.Controls.Add(copyRangeButton);
        var pasteNotesButton = new Button
        {
            Text = "Colar",
            Width = 70,
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink,
            Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(3, 10, 2, 0),
            UseVisualStyleBackColor = false,
            Enabled = _noteClipboard.Count > 0 && _activeSection is { IsAvailable: true },
            AccessibleName = "Colar trecho de notas"
        };
        pasteNotesButton.FlatAppearance.BorderColor = Border;
        controlBar.Controls.Add(pasteNotesButton);
        var deleteNotesButton = new Button
        {
            Text = "Excluir",
            Width = 72,
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink,
            Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(3, 10, 2, 0),
            UseVisualStyleBackColor = false,
            AccessibleName = "Excluir notas do trecho ou seleção"
        };
        deleteNotesButton.FlatAppearance.BorderColor = Border;
        controlBar.Controls.Add(deleteNotesButton);
        var sectionPatchButton = new Button
        {
            Text = "Timbre...",
            Width = 78,
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink,
            Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(3, 10, 2, 0),
            UseVisualStyleBackColor = false,
            Enabled = _activeSection is { IsAvailable: true },
            AccessibleName = "Definir timbre desta seção e canal"
        };
        sectionPatchButton.FlatAppearance.BorderColor = Border;
        controlBar.Controls.Add(sectionPatchButton);
        controlBar.Controls.Add(new Label
        {
            Text = "ZOOM",
            ForeColor = Accent,
            Font = new Font("Consolas", 8F, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(8, 17, 5, 0)
        });
        var zoomOutButton = CreateZoomButton("-");
        var zoomPercentLabel = new Label
        {
            Text = $"{_pianoRollZoom}%",
            ForeColor = Ink,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(3, 16, 3, 0),
            TextAlign = ContentAlignment.MiddleCenter,
            MinimumSize = new Size(42, 18)
        };
        var zoomInButton = CreateZoomButton("+");
        zoomOutButton.Enabled = _pianoRollZoom > PianoRollControl.MinimumZoomPercent;
        zoomInButton.Enabled = _pianoRollZoom < PianoRollControl.MaximumZoomPercent;
        controlBar.Controls.Add(zoomOutButton);
        controlBar.Controls.Add(zoomPercentLabel);
        controlBar.Controls.Add(zoomInButton);
        var duplicateNotesButton = new Button
        {
            Text = "Duplicar notas",
            Width = 104,
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink,
            Font = new Font("Segoe UI Semibold", 8F, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(9, 10, 2, 0),
            UseVisualStyleBackColor = false,
            Enabled = _activeSection is { IsAvailable: true },
            AccessibleName = "Duplicar notas para uma seção e canal"
        };
        duplicateNotesButton.FlatAppearance.BorderColor = Border;
        controlBar.Controls.Add(duplicateNotesButton);
        ChannelPage page = null!;
        layout.Controls.Add(controlBar, 0, 0);

        var roll = new PianoRollControl(document.Division, channel.Notes,
            ChannelColors[channel.Number % ChannelColors.Length],
            _activeSection?.StartTick ?? 0, _activeSection?.EndTick)
        {
            Dock = DockStyle.Fill
        };
        layout.Controls.Add(roll, 0, 1);

        page = new ChannelPage
        {
            Info = channel,
            Section = _activeSection,
            Tab = tab,
            PianoRoll = roll,
            GridControl = gridControl,
            ZoomPercentLabel = zoomPercentLabel,
            ZoomOutButton = zoomOutButton,
            ZoomInButton = zoomInButton,
            CopyRangeButton = copyRangeButton,
            PasteNotesButton = pasteNotesButton,
            VelocityControl = velocityControl
        };
        _channelPages[channel.Number] = page;
        roll.SetZoomPercent(_pianoRollZoom);
        gridControl.SelectedIndexChanged += (_, _) => HandleGridChanged(page);
        zoomOutButton.Click += (_, _) => ChangePianoRollZoom(-1);
        zoomInButton.Click += (_, _) => ChangePianoRollZoom(1);
        quantizeButton.Click += (_, _) => OpenQuantizeDialog(page);
        duplicateNotesButton.Click += (_, _) => OpenDuplicateNotesDialog(page);
        copyRangeButton.Click += (_, _) => CopySelectedRange(page);
        pasteNotesButton.Click += (_, _) => BeginPasteNotes(page);
        deleteNotesButton.Click += (_, _) => DeleteSelectedOrRange(page);
        sectionPatchButton.Click += (_, _) => OpenSectionPatchDialog(page);
        velocityControl.ValueChanged += (_, _) => ApplyVelocityControl(page);
        roll.RangeSelectionChanged += _ => UpdateRangeClipboardButtons(page);
        roll.PasteRequested += tick => PasteNotesAt(page, tick);
        RenderChannelNotes(page);

        roll.NoteCreated += (tick, pitch) => AddNote(page, tick, pitch);
        roll.NoteRemoved += note => RemoveNote(page, note);
        roll.NoteEditStarting += note => PushUndoSnapshot();
        roll.NoteAudition += (pitch, pressed) =>
        {
            if (_midiOutputPicker.SelectedItem is not MidiOutputDevice device)
            {
                if (pressed)
                    SetStatus("Selecione uma saída MIDI para ouvir as notas do piano roll.", isError: true);
                return;
            }

            try
            {
                _midiOutput.PreviewNote(device, channel.Number, pitch, pressed);
            }
            catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                SetStatus($"Não foi possível tocar a nota: {ex.Message}", isError: true);
            }
        };
        roll.NoteChanged += note =>
        {
            MarkDirty($"Nota ajustada no canal {channelNumber:00}.");
        };
        roll.SelectionChanged += note =>
        {
            page.SelectedNote = note;
            page.UpdatingVelocity = true;
            velocityControl.Value = note is null
                ? page.DefaultVelocity
                : Math.Clamp(note.Velocity, 1, 127);
            page.UpdatingVelocity = false;
        };
        return tab;
    }

    private void UpdateRangeClipboardButtons(ChannelPage page)
    {
        var hasAvailableSection = page.Section is { IsAvailable: true };
        page.CopyRangeButton.Enabled = hasAvailableSection;
        page.PasteNotesButton.Enabled = hasAvailableSection && _noteClipboard.Count > 0;
    }

    private void CopySelectedRange(ChannelPage page)
    {
        if (_document is null || page.Section is not { IsAvailable: true } ||
            page.PianoRoll.SelectedRange is not { } range)
        {
            SetStatus("Arraste na régua do piano roll para selecionar um trecho antes de copiar.");
            return;
        }

        _noteClipboard = MidiCodec.CopyNoteRange(
            page.Info.Notes, range.StartTick, range.EndTick);
        foreach (var channelPage in _channelPages.Values)
            UpdateRangeClipboardButtons(channelPage);
        if (_noteClipboard.Count == 0)
        {
            SetStatus($"Não há notas no trecho selecionado do canal {page.Info.Number + 1:00}.");
            return;
        }

        SetStatus($"{_noteClipboard.Count} nota(s) copiadas. Use Colar e clique no destino do piano roll.");
    }

    private void BeginPasteNotes(ChannelPage page)
    {
        if (_document is null || page.Section is not { IsAvailable: true })
        {
            SetStatus("Selecione uma seção para colar notas.", isError: true);
            return;
        }
        if (_noteClipboard.Count == 0)
        {
            SetStatus("Copie primeiro um trecho que contenha notas.");
            return;
        }

        foreach (var channelPage in _channelPages.Values)
            channelPage.PianoRoll.CancelPaste();
        page.PianoRoll.BeginPaste();
        SetStatus("Clique no piano roll para escolher o início da colagem. Esc cancela.");
    }

    private void DeleteSelectedOrRange(ChannelPage page)
    {
        if (_document is null)
            return;
        StopRecording();

        List<NotePair> targets = page.PianoRoll.SelectedRange is { } range
            ? MidiCodec.FindNotesIntersectingRange(page.Info.Notes,
                range.StartTick, range.EndTick).ToList()
            : [];
        if (targets.Count == 0)
            targets = page.PianoRoll.SelectedNotes.ToList();
        if (targets.Count == 0)
        {
            SetStatus("Selecione notas ou um trecho com notas para excluir.");
            return;
        }

        PushUndoSnapshot();
        var removed = MidiCodec.RemoveNotePairs(_document, targets);
        if (removed == 0)
        {
            _undoStack.Pop();
            UpdateUndoState();
            SetStatus("As notas selecionadas já não estão no documento.", isError: true);
            return;
        }

        var targetSet = targets.ToHashSet();
        page.Info.Notes.RemoveAll(targetSet.Contains);
        page.PianoRoll.SetNotes(page.Info.Notes);
        page.PianoRoll.SetSelectedNotes([], null);
        RefreshMiniPianoRolls();
        MarkDirty($"{removed} nota(s) excluída(s).");
    }

    private void PasteNotesAt(ChannelPage page, long targetTick)
    {
        if (_document is null || page.Section is not { IsAvailable: true } section ||
            _noteClipboard.Count == 0)
            return;

        var plan = MidiCodec.PlanNotePaste(_noteClipboard, section, targetTick,
            PianoRollControl.GridSnapTicks(_document.Division, _gridResolution));
        if (plan.Notes.Count == 0)
        {
            SetStatus("Nenhuma nota do trecho cabe no destino selecionado.");
            return;
        }

        PushUndoSnapshot();
        var inserted = MidiCodec.InsertNoteCopies(
            _document, page.Info.Number, section, plan.Notes);
        page.Info.Notes.AddRange(inserted);
        page.PianoRoll.SetNotes(page.Info.Notes);
        page.PianoRoll.SetSelectedNotes(inserted, inserted[^1]);
        RefreshMiniPianoRolls();
        var details = new List<string>();
        if (plan.Clipped > 0)
            details.Add($"{plan.Clipped} encurtada(s)");
        if (plan.Skipped > 0)
            details.Add($"{plan.Skipped} ignorada(s)");
        var suffix = details.Count > 0 ? $" ({string.Join(", ", details)})" : "";
        MarkDirty($"{inserted.Count} nota(s) colada(s) no canal {page.Info.Number + 1:00}{suffix}.");
    }

    private void OpenSectionPatchDialog(ChannelPage page)
    {
        if (_document is null || page.Section is not { IsAvailable: true } section)
            return;

        var channel = page.Info.Number;
        var current = MidiCodec.GetPatchAtSection(_document, section, channel) ?? (0, 0, 0);
        using var dialog = new Form
        {
            Text = "Timbre da seção",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(490, 382),
            BackColor = Background,
            ForeColor = Ink,
            Font = new Font("Segoe UI", 9F)
        };
        var heading = new Label
        {
            Text = $"Seção: {section.Name}   |   Canal: {channel + 1:00}",
            Location = new Point(16, 14),
            Size = new Size(455, 24),
            ForeColor = Ink
        };
        var searchLabel = new Label
        {
            Text = "Pesquisar timbre GM",
            Location = new Point(16, 44),
            Size = new Size(285, 20),
            ForeColor = Muted
        };
        var search = new TextBox
        {
            Location = new Point(16, 65),
            Size = new Size(285, 25),
            BackColor = Raised,
            ForeColor = Ink
        };
        var programs = new ListBox
        {
            Location = new Point(16, 96),
            Size = new Size(285, 210),
            BackColor = Raised,
            ForeColor = Ink,
            IntegralHeight = false
        };
        var bankMsb = CreateNumberField(0, 127, current.BankMsb, 320, 112);
        var bankLsb = CreateNumberField(0, 127, current.BankLsb, 320, 176);
        var programNumber = CreateNumberField(1, 128, current.Program + 1, 320, 240);
        var fields = new[]
        {
            ("Banco MSB (0-127)", 320, 92),
            ("Banco LSB (0-127)", 320, 156),
            ("Programa (1-128)", 320, 220)
        };
        foreach (var (text, x, y) in fields)
        {
            dialog.Controls.Add(new Label
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(150, 18),
                ForeColor = Muted
            });
        }
        var hint = new Label
        {
            Text = "Selecione um nome GM para preencher banco 0 e programa. Para timbres Yamaha, informe os valores MSB/LSB/PC do Data List.",
            Location = new Point(320, 280),
            Size = new Size(155, 54),
            ForeColor = Muted
        };
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Location = new Point(16, 334),
            Size = new Size(458, 34),
            BackColor = Background
        };
        var applyButton = new Button
        {
            Text = "Aplicar",
            Width = 90,
            Height = 30,
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Background,
            Font = new Font("Segoe UI Semibold", 8.5F, FontStyle.Bold),
            UseVisualStyleBackColor = false
        };
        applyButton.FlatAppearance.BorderColor = Accent;
        var cancelButton = new Button
        {
            Text = "Cancelar",
            Width = 82,
            Height = 30,
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink,
            UseVisualStyleBackColor = false
        };
        cancelButton.FlatAppearance.BorderColor = Border;
        var captureButton = new Button
        {
            Text = "Capturar do teclado",
            Width = 142,
            Height = 30,
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink,
            UseVisualStyleBackColor = false
        };
        captureButton.FlatAppearance.BorderColor = Border;
        buttons.Controls.Add(applyButton);
        buttons.Controls.Add(cancelButton);
        buttons.Controls.Add(captureButton);
        dialog.Controls.AddRange([heading, searchLabel, search, programs, bankMsb, bankLsb,
            programNumber, hint, buttons]);
        dialog.AcceptButton = applyButton;
        dialog.CancelButton = cancelButton;

        void FilterPrograms(bool selectCurrent = false)
        {
            var previous = programs.SelectedItem as string;
            var matches = GmProgramNames.Where(name =>
                name.Contains(search.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
            programs.BeginUpdate();
            programs.Items.Clear();
            programs.Items.AddRange(matches);
            programs.EndUpdate();
            if (previous is not null && matches.Contains(previous, StringComparer.Ordinal))
                programs.SelectedItem = previous;
            else if (selectCurrent && channel is not (8 or 9) &&
                     current.BankMsb == 0 && current.BankLsb == 0 &&
                     current.Program < GmProgramNames.Length)
                programs.SelectedItem = GmProgramNames[current.Program];
        }

        FilterPrograms(selectCurrent: true);
        search.TextChanged += (_, _) => FilterPrograms();
        programs.SelectedIndexChanged += (_, _) =>
        {
            if (programs.SelectedItem is not string selected)
                return;
            var selectedProgram = Array.IndexOf(GmProgramNames, selected);
            if (selectedProgram < 0)
                return;
            bankMsb.Value = 0;
            bankLsb.Value = 0;
            programNumber.Value = selectedProgram + 1;
        };
        cancelButton.Click += (_, _) => dialog.Close();
        captureButton.Click += (_, _) =>
        {
            if (_incomingPatchTracker.LastPatch is not { } patch)
            {
                SetStatus("Nenhum timbre recebido. Selecione um timbre no teclado e tente novamente.",
                    isError: true);
                return;
            }

            programs.ClearSelected();
            search.Text = "";
            bankMsb.Value = patch.BankMsb;
            bankLsb.Value = patch.BankLsb;
            programNumber.Value = patch.Program + 1;
            if (channel is not (8 or 9) && patch.BankMsb == 0 && patch.BankLsb == 0)
                programs.SelectedItem = GmProgramNames[patch.Program];
            SetStatus($"Timbre do teclado capturado: MSB {patch.BankMsb}, LSB {patch.BankLsb}, " +
                $"PC {patch.Program + 1}. Clique em Aplicar para gravar.");
        };
        applyButton.Click += (_, _) =>
        {
            var restartPlayback = _midiOutput.IsPlaying;
            if (restartPlayback)
                StopPlayback();
            PushUndoSnapshot();
            MidiCodec.SetPatchAtSection(_document, section, channel,
                (int)bankMsb.Value, (int)bankLsb.Value, (int)programNumber.Value - 1);
            MarkDirty($"Timbre definido para {section.Name}, canal {channel + 1:00}.");
            SendChannelPatchToKeyboard(page);
            dialog.Close();
            if (restartPlayback)
                PlayStyle(_activeSection);
        };
        dialog.Shown += (_, _) => search.Focus();
        dialog.ShowDialog(this);
    }

    private static NumericUpDown CreateNumberField(int minimum, int maximum, int value, int x, int y) =>
        new()
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = Math.Clamp(value, minimum, maximum),
            Location = new Point(x, y),
            Size = new Size(120, 25),
            BackColor = Raised,
            ForeColor = Ink
        };

    private void OpenAddMidiChannelDialog()
    {
        if (_document is null || _activeSection is not { IsAvailable: true } section)
        {
            SetStatus("Selecione uma seção antes de adicionar um canal MIDI.", isError: true);
            return;
        }

        var existing = MidiCodec.BuildChannels(_document, section)
            .Select(channel => channel.Number)
            .ToHashSet();
        var available = Enumerable.Range(0, 16)
            .Where(channel => !existing.Contains(channel))
            .Select(channel => $"Canal {channel + 1:00}")
            .ToArray();
        if (available.Length == 0)
        {
            SetStatus("Todos os canais MIDI 1–16 já estão disponíveis nesta seção.");
            return;
        }

        using var dialog = new Form
        {
            Text = "Adicionar canal MIDI",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(330, 150),
            BackColor = Background,
            ForeColor = Ink,
            Font = new Font("Segoe UI", 9F)
        };
        var picker = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(20, 42),
            Size = new Size(290, 28),
            BackColor = Raised,
            ForeColor = Ink
        };
        picker.Items.AddRange(available.Cast<object>().ToArray());
        picker.SelectedIndex = 0;
        dialog.Controls.Add(new Label
        {
            Text = "Canais não exibidos nesta seção",
            Location = new Point(20, 18),
            Size = new Size(290, 18),
            ForeColor = Muted
        });
        dialog.Controls.Add(picker);
        var add = new Button
        {
            Text = "Adicionar",
            DialogResult = DialogResult.OK,
            Location = new Point(210, 105),
            Size = new Size(100, 31),
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Background
        };
        var cancel = new Button
        {
            Text = "Cancelar",
            DialogResult = DialogResult.Cancel,
            Location = new Point(104, 105),
            Size = new Size(100, 31),
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink
        };
        dialog.Controls.Add(add);
        dialog.Controls.Add(cancel);
        dialog.AcceptButton = add;
        dialog.CancelButton = cancel;

        if (dialog.ShowDialog(this) != DialogResult.OK || picker.SelectedIndex < 0)
            return;

        var channel = Enumerable.Range(0, 16)
            .Where(number => !existing.Contains(number))
            .ElementAt(picker.SelectedIndex);
        StopRecording();
        if (_midiOutput.IsPlaying)
            StopPlayback();
        PushUndoSnapshot(rebuildTimeline: true);

        var track = _document.Tracks[0];
        var order = track.Events.Count == 0 ? 0 : track.Events.Max(item => item.Order) + 1;
        track.Events.Add(new MidiEvent
        {
            Tick = section.StartTick,
            Order = order++,
            Kind = "channel",
            Status = 0xb0 | channel,
            Data = [0, 0]
        });
        track.Events.Add(new MidiEvent
        {
            Tick = section.StartTick,
            Order = order++,
            Kind = "channel",
            Status = 0xb0 | channel,
            Data = [32, 0]
        });
        track.Events.Add(new MidiEvent
        {
            Tick = section.StartTick,
            Order = order++,
            Kind = "channel",
            Status = 0xc0 | channel,
            Data = [0]
        });
        track.Events.Add(new MidiEvent
        {
            Tick = section.StartTick,
            Order = order++,
            Kind = "channel",
            Status = 0xb0 | channel,
            Data = [7, 100]
        });
        track.Events.Sort((left, right) =>
        {
            var tickOrder = left.Tick.CompareTo(right.Tick);
            return tickOrder != 0 ? tickOrder : left.Order.CompareTo(right.Order);
        });
        track.Notes = MidiCodec.PairNotesForTrack(track);

        RefreshSectionTimeline();
        BuildChannelTabs(_document, MidiCodec.BuildChannels(_document, _activeSection));
        _dirty = true;
        UpdateTitle();
        SetStatus($"Canal {channel + 1:00} adicionado à seção {_activeSection?.Name ?? section.Name}.");
    }

    private void OpenDuplicateNotesDialog(ChannelPage sourcePage)
    {
        if (_document is null || sourcePage.Section is not { IsAvailable: true } sourceSection)
            return;
        if (sourcePage.Info.Notes.Count == 0)
        {
            SetStatus("Não há notas neste canal e seção para duplicar.");
            return;
        }

        var destinations = _sections.Where(section => section.IsAvailable).ToList();
        if (destinations.Count == 0)
            return;

        using var dialog = new Form
        {
            Text = "Duplicar notas",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(430, 205),
            BackColor = Background,
            ForeColor = Ink,
            Font = new Font("Segoe UI", 9F)
        };
        var sourceLabel = new Label
        {
            Text = $"Origem: {sourceSection.Name} · canal {sourcePage.Info.Number + 1:00} · " +
                $"{sourcePage.Info.Notes.Count} nota(s)",
            Location = new Point(18, 18),
            Size = new Size(395, 24),
            ForeColor = Ink,
            AutoEllipsis = true
        };
        var sectionLabel = new Label
        {
            Text = "Seção de destino",
            Location = new Point(18, 61),
            Size = new Size(145, 24),
            ForeColor = Muted,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var sectionPicker = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(166, 61),
            Size = new Size(245, 28),
            BackColor = Raised,
            ForeColor = Ink
        };
        sectionPicker.Items.AddRange(destinations.Select(section => section.Name).ToArray());
        sectionPicker.SelectedItem = sourceSection.Name;

        var channelLabel = new Label
        {
            Text = "Canal de destino",
            Location = new Point(18, 99),
            Size = new Size(145, 24),
            ForeColor = Muted,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var channelPicker = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(166, 99),
            Size = new Size(245, 28),
            BackColor = Raised,
            ForeColor = Ink
        };
        var existingChannels = MidiCodec.BuildChannels(_document)
            .ToDictionary(channel => channel.Number);
        var channelChoices = Enumerable.Range(0, 16)
            .Select(number => new ChannelChoice(number,
                existingChannels.TryGetValue(number, out var channel) &&
                !string.IsNullOrWhiteSpace(channel.Name)
                    ? channel.Name
                    : $"Canal {number + 1:00}"))
            .ToArray();
        channelPicker.Items.AddRange(channelChoices);
        channelPicker.SelectedItem = channelChoices[
            (sourcePage.Info.Number + 1) % channelChoices.Length];

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Location = new Point(18, 151),
            Size = new Size(393, 38),
            BackColor = Background
        };
        var duplicateButton = new Button
        {
            Text = "Duplicar",
            Width = 92,
            Height = 31,
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Background,
            Font = new Font("Segoe UI Semibold", 8.5F, FontStyle.Bold),
            UseVisualStyleBackColor = false
        };
        duplicateButton.FlatAppearance.BorderColor = Accent;
        var cancelButton = new Button
        {
            Text = "Cancelar",
            Width = 82,
            Height = 31,
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink,
            UseVisualStyleBackColor = false
        };
        cancelButton.FlatAppearance.BorderColor = Border;
        buttons.Controls.Add(duplicateButton);
        buttons.Controls.Add(cancelButton);
        dialog.Controls.AddRange([sourceLabel, sectionLabel, sectionPicker,
            channelLabel, channelPicker, buttons]);
        dialog.AcceptButton = duplicateButton;
        dialog.CancelButton = cancelButton;
        cancelButton.Click += (_, _) => dialog.Close();
        duplicateButton.Click += (_, _) =>
        {
            if (sectionPicker.SelectedItem is not string destinationName ||
                channelPicker.SelectedItem is not ChannelChoice destinationChannel)
                return;
            var destinationSection = destinations.First(section => section.Name == destinationName);
            if (destinationSection.Key == sourceSection.Key &&
                destinationChannel.Number == sourcePage.Info.Number)
            {
                MessageBox.Show(dialog, "A seção e o canal de destino devem ser diferentes da origem.",
                    "Duplicar notas", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var plan = MidiCodec.PlanNoteDuplication(sourcePage.Info.Notes,
                sourceSection.StartTick, destinationSection.EndTick - destinationSection.StartTick);
            if (plan.Notes.Count == 0)
            {
                SetStatus("Nenhuma nota começa dentro da seção de destino.");
                dialog.Close();
                return;
            }

            PushUndoSnapshot();
            MidiCodec.InsertNoteCopies(_document, destinationChannel.Number, destinationSection, plan.Notes);
            if (destinationSection.Key == _activeSection?.Key)
            {
                if (_channelPages.ContainsKey(destinationChannel.Number))
                {
                    RefreshSectionTimeline();
                }
                else
                {
                    var wasEditing = _channelTabs.Visible;
                    var activeChannel = _activeEditorChannelNumber;
                    BuildChannelTabs(_document, MidiCodec.BuildChannels(_document, _activeSection));
                    if (wasEditing && activeChannel is { } channelNumber &&
                        _channelPages.ContainsKey(channelNumber))
                        OpenChannelEditor(channelNumber);
                }
            }

            var details = new List<string>();
            if (plan.Clipped > 0)
                details.Add($"{plan.Clipped} cortada(s) no fim da seção");
            if (plan.Skipped > 0)
                details.Add($"{plan.Skipped} ignorada(s) por começar fora da seção");
            var summary = $"{plan.Notes.Count} nota(s) duplicada(s) para {destinationSection.Name}, " +
                $"canal {destinationChannel.Number + 1:00}";
            MarkDirty(summary + (details.Count > 0 ? $"; {string.Join("; ", details)}." : "."));
            dialog.Close();
        };
        dialog.ShowDialog(this);
    }

    private void OpenQuantizeDialog(ChannelPage page)
    {
        if (_document is null)
            return;

        using var dialog = new Form
        {
            Text = "Quantizar notas",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(360, 250),
            BackColor = Background,
            ForeColor = Ink,
            Font = new Font("Segoe UI", 9F)
        };
        var grid = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(20, 42),
            Size = new Size(320, 28),
            BackColor = Raised,
            ForeColor = Ink
        };
        grid.Items.AddRange(PianoRollControl.GridOptions);
        grid.SelectedItem = page.GridControl.SelectedItem as string ?? "1/16";

        var strength = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 100,
            Value = 100,
            Location = new Point(20, 96),
            Size = new Size(320, 28),
            BackColor = Raised,
            ForeColor = Ink
        };
        var duration = new CheckBox
        {
            Text = "Quantizar duração das notas",
            Location = new Point(20, 132),
            Size = new Size(320, 24),
            Checked = false,
            ForeColor = Ink
        };

        dialog.Controls.Add(new Label
        {
            Text = "Grade",
            Location = new Point(20, 18),
            Size = new Size(320, 18),
            ForeColor = Muted
        });
        dialog.Controls.Add(grid);
        dialog.Controls.Add(new Label
        {
            Text = "Força (%)",
            Location = new Point(20, 76),
            Size = new Size(320, 18),
            ForeColor = Muted
        });
        dialog.Controls.Add(strength);
        dialog.Controls.Add(duration);

        var apply = new Button
        {
            Text = "Quantizar",
            DialogResult = DialogResult.OK,
            Location = new Point(240, 205),
            Size = new Size(100, 31),
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Background
        };
        var cancel = new Button
        {
            Text = "Cancelar",
            DialogResult = DialogResult.Cancel,
            Location = new Point(134, 205),
            Size = new Size(100, 31),
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink
        };
        dialog.Controls.Add(apply);
        dialog.Controls.Add(cancel);
        dialog.AcceptButton = apply;
        dialog.CancelButton = cancel;

        if (dialog.ShowDialog(this) != DialogResult.OK ||
            grid.SelectedItem is not string selectedGrid)
            return;

        IReadOnlyList<NotePair> targets;
        if (page.PianoRoll.SelectedNotes.Count > 0)
        {
            targets = page.PianoRoll.SelectedNotes.ToArray();
        }
        else if (page.PianoRoll.SelectedRange is { } range)
        {
            targets = MidiCodec.FindNotesIntersectingRange(
                page.Info.Notes, range.StartTick, range.EndTick).ToArray();
        }
        else
        {
            targets = page.Info.Notes.ToArray();
        }
        if (targets.Count == 0)
        {
            SetStatus("Nenhuma nota disponível para quantizar.", isError: true);
            return;
        }

        StopRecording();
        if (_midiOutput.IsPlaying)
            StopPlayback();
        PushUndoSnapshot();

        var snapTicks = PianoRollControl.GridSnapTicks(_document.Division, selectedGrid);
        var changed = MidiCodec.QuantizeNotes(
            targets,
            page.Section?.StartTick ?? 0,
            page.Section?.EndTick,
            snapTicks,
            (int)strength.Value,
            duration.Checked);
        if (changed == 0)
        {
            _undoStack.Pop();
            SetStatus("As notas já estão alinhadas à grade.");
            return;
        }

        RenderChannelNotes(page);
        MarkDirty($"Quantize aplicado a {changed} nota(s) na grade {selectedGrid}.");
    }

    private void HandleGridChanged(ChannelPage page)
    {
        if (page.UpdatingGrid || page.GridControl.SelectedItem is not string grid)
            return;

        _gridResolution = grid;
        foreach (var channelPage in _channelPages.Values)
        {
            channelPage.PianoRoll.SetGridResolution(grid);
            if (string.Equals(channelPage.GridControl.SelectedItem as string, grid,
                    StringComparison.Ordinal))
                continue;
            channelPage.UpdatingGrid = true;
            channelPage.GridControl.SelectedItem = grid;
            channelPage.UpdatingGrid = false;
        }
        SetStatus($"Grade do piano roll: {grid}.");
    }

    private Button CreateZoomButton(string text) => new()
    {
        Text = text,
        Width = 30,
        Height = 28,
        FlatStyle = FlatStyle.Flat,
        BackColor = Raised,
        ForeColor = Ink,
        Font = new Font("Segoe UI Semibold", 10F, FontStyle.Bold),
        Cursor = Cursors.Hand,
        Margin = new Padding(2, 10, 2, 0),
        UseVisualStyleBackColor = false,
        AccessibleName = text == "+" ? "Aumentar zoom" : "Diminuir zoom"
    };

    private void ChangePianoRollZoom(int direction)
    {
        var nextZoom = Math.Clamp(
            _pianoRollZoom + direction * PianoRollControl.ZoomStepPercent,
            PianoRollControl.MinimumZoomPercent, PianoRollControl.MaximumZoomPercent);
        if (nextZoom == _pianoRollZoom)
            return;

        _pianoRollZoom = nextZoom;
        foreach (var channelPage in _channelPages.Values)
        {
            channelPage.PianoRoll.SetZoomPercent(nextZoom);
            channelPage.ZoomPercentLabel.Text = $"{nextZoom}%";
            channelPage.ZoomOutButton.Enabled = nextZoom > PianoRollControl.MinimumZoomPercent;
            channelPage.ZoomInButton.Enabled = nextZoom < PianoRollControl.MaximumZoomPercent;
        }
        SetStatus($"Zoom do piano roll: {nextZoom}%.");
    }

    private CheckBox CreateChannelToggle(string text, Point location)
    {
        var toggle = new CheckBox
        {
            Appearance = Appearance.Button,
            AutoSize = false,
            Text = text,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = location,
            Size = new Size(27, 26),
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Muted,
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false
        };
        toggle.FlatAppearance.BorderColor = Border;
        toggle.FlatAppearance.CheckedBackColor = Accent;
        return toggle;
    }

    private static void UpdateChannelToggle(CheckBox toggle, bool isSolo)
    {
        toggle.BackColor = toggle.Checked
            ? isSolo ? Accent : Color.FromArgb(230, 112, 99)
            : Raised;
        toggle.ForeColor = toggle.Checked ? Background : Muted;
    }

    private void BuildArrangementLanes(MidiDocument document, IReadOnlyList<ChannelInfo> channels)
    {
        _arrangementLanes.SuspendLayout();
        _arrangementLanes.Controls.Clear();
        _arrangementRolls.Clear();
        _channelRows.Clear();
        if (channels.Count == 0)
        {
            _arrangementLanes.Controls.Add(new Label
            {
                Text = "Abra um arquivo .STY ou .MID para visualizar as faixas.",
                ForeColor = Muted,
                Font = new Font("Segoe UI", 10F),
                AutoSize = true,
                Margin = new Padding(10, 18, 0, 0)
            });
            _arrangementLanes.ResumeLayout();
            RefreshGeneralMixerControls();
            return;
        }

        var timelineStart = _activeSection?.StartTick ?? 0;
        var timelineEnd = _activeSection?.EndTick ?? Math.Max(document.Division * 4L,
            document.Tracks.SelectMany(track => track.Events).Select(item => item.Tick).DefaultIfEmpty(0).Max());
        foreach (var channel in channels)
        {
            channel.IsSolo = _soloChannels.Contains(channel.Number);
            channel.IsMuted = _mutedChannels.Contains(channel.Number);
            const int channelInfoWidth = 500;
            var laneWidth = Math.Max(600, _arrangementLanes.ClientSize.Width - 28);
            var card = new Panel
            {
                Width = laneWidth,
                Height = 78,
                BackColor = Panel,
                Margin = new Padding(0, 0, 0, 5),
                BorderStyle = BorderStyle.FixedSingle,
                Cursor = Cursors.Hand
            };
            var channelInfo = new Panel
            {
                Location = Point.Empty,
                Size = new Size(channelInfoWidth, card.Height),
                BackColor = Raised
            };
            var name = new Label
            {
                Text = channel.Name,
                Location = new Point(8, 6),
                Size = new Size(104, 21),
                ForeColor = Ink,
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                AutoEllipsis = true,
                Cursor = Cursors.Hand
            };
            var number = new Label
            {
                Text = $"CH {channel.Number + 1:00}",
                Location = new Point(8, 29),
                Size = new Size(62, 16),
                ForeColor = Muted,
                Font = new Font("Consolas", 7.5F),
                Cursor = Cursors.Hand
            };
            var solo = CreateChannelToggle("S", new Point(123, 25));
            var mute = CreateChannelToggle("M", new Point(154, 25));
            solo.Checked = channel.IsSolo;
            mute.Checked = channel.IsMuted;
            var activityMeter = new ChannelActivityMeterControl
            {
                Location = new Point(8, 53),
                Size = new Size(104, 14)
            };
            _meterToolTip.SetToolTip(activityMeter,
                "Atividade MIDI estimada pela velocity das notas; não é medição acústica do canal.");
            var knobs = new Dictionary<int, KnobControl>
            {
                [7] = AddChannelKnob(channelInfo, channel, 7, "VOL", channel.Volume, 190),
                [10] = AddChannelKnob(channelInfo, channel, 10, "PAN", channel.Pan, 248),
                [91] = AddChannelKnob(channelInfo, channel, 91, "REVERB", channel.Reverb, 306),
                [94] = AddChannelKnob(channelInfo, channel, 94, "DSP", channel.Dsp, 364)
            };
            var patchButton = new Button
            {
                Text = "TIMBRE",
                Location = new Point(430, 25),
                Size = new Size(58, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Accent,
                ForeColor = Background,
                Font = new Font("Segoe UI Semibold", 7.5F, FontStyle.Bold),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            patchButton.FlatAppearance.BorderColor = Accent;

            var roll = new MiniPianoRollControl(document.Division, channel.Number, channel.Notes,
                ChannelColors[channel.Number % ChannelColors.Length], timelineStart, timelineEnd)
            {
                Location = new Point(channelInfoWidth, 0),
                Width = Math.Max(170, laneWidth - channelInfoWidth),
                Height = 78,
                Margin = Padding.Empty,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Cursor = Cursors.Hand
            };
            var row = new ChannelRow
            {
                Info = channel,
                Card = card,
                Solo = solo,
                Mute = mute,
                Roll = roll,
                ActivityMeter = activityMeter,
                Knobs = knobs
            };
            _channelRows[channel.Number] = row;
            roll.Click += (_, _) => OpenChannelEditor(channel.Number);
            patchButton.Click += (_, _) =>
            {
                if (_channelPages.TryGetValue(channel.Number, out var page))
                    OpenSectionPatchDialog(page);
            };
            card.Click += (_, _) => OpenChannelEditor(channel.Number);
            channelInfo.Click += (_, _) => OpenChannelEditor(channel.Number);
            name.Click += (_, _) => OpenChannelEditor(channel.Number);
            number.Click += (_, _) => OpenChannelEditor(channel.Number);
            solo.CheckedChanged += (_, _) =>
            {
                channel.IsSolo = solo.Checked;
                if (solo.Checked)
                    _soloChannels.Add(channel.Number);
                else
                    _soloChannels.Remove(channel.Number);
                UpdateChannelToggle(solo, true);
                UpdateMidiChannelFilters();
            };
            mute.CheckedChanged += (_, _) =>
            {
                channel.IsMuted = mute.Checked;
                if (mute.Checked)
                    _mutedChannels.Add(channel.Number);
                else
                    _mutedChannels.Remove(channel.Number);
                UpdateChannelToggle(mute, false);
                UpdateMidiChannelFilters();
            };
            channelInfo.Controls.Add(name);
            channelInfo.Controls.Add(number);
            channelInfo.Controls.Add(solo);
            channelInfo.Controls.Add(mute);
            channelInfo.Controls.Add(activityMeter);
            channelInfo.Controls.Add(patchButton);
            card.Controls.Add(channelInfo);
            card.Controls.Add(roll);
            UpdateChannelToggle(solo, true);
            UpdateChannelToggle(mute, false);
            _arrangementRolls[channel.Number] = roll;
            _arrangementLanes.Controls.Add(card);
        }
        ResizeArrangementLanes();
        _arrangementLanes.ResumeLayout();
        RefreshGeneralMixerControls();
    }

    private void ResizeArrangementLanes()
    {
        const int channelInfoWidth = 500;
        var width = Math.Max(600, _arrangementLanes.ClientSize.Width - 28);
        foreach (var row in _channelRows.Values)
        {
            row.Card.Width = width;
            row.Roll.Width = Math.Max(170, width - channelInfoWidth);
        }
    }

    private void OpenChannelEditor(int channelNumber)
    {
        if (!_channelPages.TryGetValue(channelNumber, out var page))
            return;
        if (_recordingPage is { } recordingPage && !ReferenceEquals(recordingPage, page))
            StopRecording();

        _arrangementView.Visible = false;
        _channelTabs.Visible = true;
        _channelTabs.SelectedTab = page.Tab;
        ActivateChannelEditor(page);
        _channelTabs.BringToFront();
    }

    private void ActivateChannelEditor(ChannelPage page)
    {
        _lastPlaybackChannelNumber = page.Info.Number;
        SetPlaybackScope(1);
        if (_activeEditorChannelNumber == page.Info.Number)
            return;
        if (_activeEditorChannelNumber is { } previousChannel &&
            previousChannel != page.Info.Number &&
            _channelPages.TryGetValue(previousChannel, out var previousPage))
        {
            foreach (var pitch in _inputPressedNotes)
                previousPage.PianoRoll.SetInputNote(pitch, false);
        }
        _activeEditorChannelNumber = page.Info.Number;
        foreach (var pitch in _inputPressedNotes)
            page.PianoRoll.SetInputNote(pitch, true);
        foreach (var pair in _arrangementRolls)
            pair.Value.IsSelected = pair.Key == page.Info.Number;
        foreach (var pair in _channelRows)
            pair.Value.Card.BackColor = pair.Key == page.Info.Number ? Raised : Panel;
        SendChannelPatchToKeyboard(page);
        UpdateRecordButtons();
    }

    private void SendChannelPatchToKeyboard(ChannelPage page)
    {
        if (_document is null || page.Section is not { IsAvailable: true } section)
            return;
        if (_midiOutputPicker.SelectedItem is not MidiOutputDevice device)
        {
            DisableKeyboardMonitor();
            SetStatus("Selecione uma saída MIDI para enviar o timbre do canal ao teclado.");
            return;
        }

        var patch = MidiCodec.GetPatchAtSection(_document, section, page.Info.Number) ?? (0, 0, 0);
        try
        {
            if (_channelTabs.Visible &&
                _activeEditorChannelNumber == page.Info.Number && _midiInput.IsOpen)
            {
                ConfigureKeyboardMonitor(page, device, patch);
                return;
            }

            DisableKeyboardMonitor();
            _midiOutput.SendPatch(device, page.Info.Number,
                patch.BankMsb, patch.BankLsb, patch.Program);
            SetStatus($"Timbre do piano roll enviado ao teclado: canal {page.Info.Number + 1:00}, " +
                $"MSB {patch.BankMsb}, LSB {patch.BankLsb}, PC {patch.Program + 1}.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            DisableKeyboardMonitor();
            SetStatus($"Não foi possível enviar o timbre do canal ao teclado: {ex.Message}",
                isError: true);
        }
    }

    private void ConfigureKeyboardMonitor(ChannelPage page, MidiOutputDevice device,
        (int BankMsb, int BankLsb, int Program) patch)
    {
        var inputChannel = _keyboardInputChannel;
        if (_keyboardMonitorDevice is { } currentDevice &&
            (currentDevice.Id != device.Id || _keyboardMonitorInputChannel != inputChannel))
            DisableKeyboardMonitor();

        if (_keyboardMonitorDevice is not null)
        {
            if (_keyboardMonitorChannel != page.Info.Number)
                ReleaseKeyboardMonitorNotes();
            _midiOutput.SendPatch(device, page.Info.Number,
                patch.BankMsb, patch.BankLsb, patch.Program);
            _keyboardMonitorChannel = page.Info.Number;
            SetKeyboardMonitorStatus(page, inputChannel, patch);
            return;
        }

        _midiOutput.SendPatch(device, page.Info.Number,
            patch.BankMsb, patch.BankLsb, patch.Program);
        try
        {
            _midiOutput.SendController(device, inputChannel, 122, 0);
        }
        catch
        {
            try
            {
                _midiOutput.SendController(device, inputChannel, 122, 127);
            }
            catch (Exception restoreException) when (restoreException is InvalidOperationException or
                DllNotFoundException or EntryPointNotFoundException)
            {
                SetStatus($"Falha ao restaurar Local Control: {restoreException.Message}", isError: true);
            }
            throw;
        }

        _keyboardMonitorDevice = device;
        _keyboardMonitorChannel = page.Info.Number;
        _keyboardMonitorInputChannel = inputChannel;
        _keyboardLocalControlDisabled = true;
        SetKeyboardMonitorStatus(page, inputChannel, patch);
    }

    private void SetKeyboardMonitorStatus(ChannelPage page, int inputChannel,
        (int BankMsb, int BankLsb, int Program) patch)
    {
        SetStatus($"Monitoramento ativo: teclado CH {inputChannel + 1:00} toca o timbre " +
            $"do piano roll CH {page.Info.Number + 1:00} " +
            $"(MSB {patch.BankMsb}, LSB {patch.BankLsb}, PC {patch.Program + 1}); " +
            "Local Control será restaurado ao sair do piano roll.");
    }

    private void EchoKeyboardNote(int pitch, int velocity, bool pressed)
    {
        if (_keyboardMonitorDevice is not { } device ||
            _keyboardMonitorChannel is not { } channel)
            return;

        try
        {
            _midiOutput.PreviewNote(device, channel, pitch, pressed,
                pressed ? Math.Clamp(velocity, 1, 127) : 0, respectChannelFilters: false);
            if (pressed)
                _keyboardMonitorPressedNotes[pitch] =
                    _keyboardMonitorPressedNotes.GetValueOrDefault(pitch) + 1;
            else if (_keyboardMonitorPressedNotes.TryGetValue(pitch, out var count))
            {
                if (count <= 1)
                    _keyboardMonitorPressedNotes.Remove(pitch);
                else
                    _keyboardMonitorPressedNotes[pitch] = count - 1;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            DisableKeyboardMonitor();
            SetStatus($"Falha ao monitorar a nota do teclado: {ex.Message}", isError: true);
        }
    }

    private void ReleaseKeyboardMonitorNotes()
    {
        if (_keyboardMonitorDevice is not { } device ||
            _keyboardMonitorChannel is not { } channel)
            return;

        foreach (var (pitch, count) in _keyboardMonitorPressedNotes.ToArray())
        {
            for (var index = 0; index < count; index++)
            {
                try
                {
                    _midiOutput.PreviewNote(device, channel, pitch, pressed: false,
                        respectChannelFilters: false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or
                    DllNotFoundException or EntryPointNotFoundException)
                {
                    SetStatus($"Falha ao encerrar a nota monitorada: {ex.Message}", isError: true);
                    break;
                }
            }
        }
        _keyboardMonitorPressedNotes.Clear();
    }

    private void DisableKeyboardMonitor()
    {
        if (_keyboardMonitorDevice is not { } device)
            return;

        ReleaseKeyboardMonitorNotes();
        try
        {
            if (_keyboardLocalControlDisabled && _keyboardMonitorInputChannel is { } inputChannel)
                _midiOutput.SendController(device, inputChannel, 122, 127);
        }
        catch (Exception ex) when (ex is InvalidOperationException or
            DllNotFoundException or EntryPointNotFoundException)
        {
            SetStatus($"Falha ao restaurar o som local do teclado: {ex.Message}", isError: true);
        }
        finally
        {
            _keyboardMonitorDevice = null;
            _keyboardMonitorChannel = null;
            _keyboardMonitorInputChannel = null;
            _keyboardLocalControlDisabled = false;
        }
    }

    private void ShowArrangement()
    {
        StopRecording();
        DisableKeyboardMonitor();
        if (_activeEditorChannelNumber is { } channelNumber &&
            _channelPages.TryGetValue(channelNumber, out var page))
        {
            foreach (var pitch in _inputPressedNotes)
                page.PianoRoll.SetInputNote(pitch, false);
        }
        _activeEditorChannelNumber = null;
        _channelTabs.Visible = false;
        _arrangementView.Visible = true;
        _arrangementView.BringToFront();
        SetPlaybackScope(0);
    }

    private void SetPlaybackScope(int index)
    {
        if (_playbackScopePicker.Items.Count > index && index >= 0 &&
            _playbackScopePicker.SelectedIndex != index)
            _playbackScopePicker.SelectedIndex = index;
        UpdateMidiChannelFilters();
    }

    private void UpdateMidiChannelFilters()
    {
        var (soloChannels, mutedChannels) = GetPlaybackFilterChannels();
        _midiOutput.SetChannelFilters(soloChannels, mutedChannels);
    }

    private (IEnumerable<int> SoloChannels, IEnumerable<int> MutedChannels)
        GetPlaybackFilterChannels()
    {
        if (_playbackScopePicker.SelectedIndex == 1 &&
            (_lastPlaybackChannelNumber ?? _activeEditorChannelNumber) is { } channelNumber)
        {
            return (
                [channelNumber],
                _channelRows.Values.Where(row => row.Info.IsMuted &&
                    row.Info.Number != channelNumber).Select(row => row.Info.Number).ToArray());
        }

        return (
            _channelRows.Values.Where(row => row.Info.IsSolo).Select(row => row.Info.Number),
            _channelRows.Values.Where(row => row.Info.IsMuted).Select(row => row.Info.Number));
    }

    private KnobControl AddChannelKnob(Panel parent, ChannelInfo channel, int controller, string caption,
        int value, int x)
    {
        var knob = new KnobControl(caption)
        {
            Location = new Point(x, 2),
            Value = Math.Clamp(value, 0, 127),
            IsAutomated = channel.AutomatedControllers.Contains(controller),
            FormatValue = nextValue => ControllerText(controller, nextValue)
        };
        if (controller == 91)
            _meterToolTip.SetToolTip(knob, "Reverb do canal (MIDI CC91).");
        knob.ValueChanged += (_, _) =>
        {
            if (_document is null)
                return;
            ApplyChannelController(channel, controller, knob.Value, caption);
        };
        parent.Controls.Add(knob);
        return knob;
    }

    private void ApplyChannelController(ChannelInfo channel, int controller, int value, string title)
    {
        if (_document is null)
            return;

        MidiCodec.SetControllerForScope(_document, channel, controller, value, _activeSection,
            _sections, _applyControllersToAll.Checked);
        RefreshGeneralMixerControls();
        MarkDirty($"{title} atualizado no canal {channel.Number + 1:00}.");
        if (_midiOutputPicker.SelectedItem is MidiOutputDevice device)
        {
            try
            {
                _midiOutput.SendController(device, channel.Number, controller, value);
                SetStatus($"{title}={value} (CC{controller}={value}) enviado pela saída {device.Name}, canal {channel.Number + 1:00}.");
            }
            catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                SetStatus($"Não foi possível aplicar {title} ao teclado: {ex.Message}", isError: true);
            }
        }
        else
        {
            SetStatus($"{title} gravado, mas não enviado: selecione uma saída MIDI para atualizar o teclado.",
                isError: true);
        }
    }

    private void SynchronizeMixerToKeyboard()
    {
        if (_document is null || _channelRows.Count == 0)
            return;
        if (_midiOutputPicker.SelectedItem is not MidiOutputDevice device)
        {
            SetStatus("Selecione uma saída MIDI para sincronizar os volumes com o teclado.",
                isError: true);
            return;
        }

        var sentChannels = 0;
        foreach (var row in _channelRows.Values.OrderBy(item => item.Info.Number))
        {
            try
            {
                _midiOutput.SendController(device, row.Info.Number, 7, row.Info.Volume);
                sentChannels++;
            }
            catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
            {
                SetStatus($"Falha ao sincronizar VOL no canal {row.Info.Number + 1:00}: {ex.Message}",
                    isError: true);
                return;
            }
        }

        SetStatus($"Volumes sincronizados em {sentChannels} canal(is) pela saída {device.Name}.");
    }

    private static string ControllerText(int controller, int value) => controller switch
    {
        10 when value < 60 => $"{value} · L",
        10 when value > 68 => $"{value} · R",
        10 => $"{value} · C",
        _ => value.ToString(CultureInfo.InvariantCulture)
    };

    private Button AddButton(Control parent, string title, Action action, bool primary)
    {
        var button = new Button
        {
            Text = title,
            Height = 36,
            Width = primary ? 145 : 132,
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Raised,
            ForeColor = primary ? Color.FromArgb(25, 32, 19) : Ink,
            Font = new Font("Segoe UI Semibold", 8.5F, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(7, 0, 0, 0),
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        button.FlatAppearance.BorderSize = 1;
        button.Click += (_, _) => action();
        parent.Controls.Add(button);
        return button;
    }

    private bool TryChooseTimeSignature(out int numerator, out int denominator)
    {
        numerator = 4;
        denominator = 4;
        using var dialog = new Form
        {
            Text = "Fórmula de compasso",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(350, 190),
            BackColor = Background,
            ForeColor = Ink,
            Font = new Font("Segoe UI", 9F)
        };
        var preset = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(20, 42),
            Size = new Size(310, 28),
            BackColor = Raised,
            ForeColor = Ink
        };
        preset.Items.AddRange([
            "4/4",
            "3/4",
            "2/4",
            "6/8 composto",
            "9/8 composto",
            "12/8 composto",
            "Personalizado"
        ]);
        preset.SelectedIndex = 0;

        var numeratorControl = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 32,
            Value = 4,
            Location = new Point(20, 96),
            Size = new Size(145, 28),
            BackColor = Raised,
            ForeColor = Ink,
            Enabled = false
        };
        var denominatorControl = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 32,
            Value = 4,
            Location = new Point(185, 96),
            Size = new Size(145, 28),
            BackColor = Raised,
            ForeColor = Ink,
            Enabled = false
        };
        preset.SelectedIndexChanged += (_, _) =>
        {
            var custom = preset.SelectedItem as string == "Personalizado";
            numeratorControl.Enabled = custom;
            denominatorControl.Enabled = custom;
            if (!custom)
                return;
        };
        dialog.Controls.Add(new Label
        {
            Text = "Compasso",
            Location = new Point(20, 18),
            Size = new Size(310, 18),
            ForeColor = Muted
        });
        dialog.Controls.Add(preset);
        dialog.Controls.Add(new Label
        {
            Text = "Numerador",
            Location = new Point(20, 76),
            Size = new Size(145, 18),
            ForeColor = Muted
        });
        dialog.Controls.Add(numeratorControl);
        dialog.Controls.Add(new Label
        {
            Text = "Denominador",
            Location = new Point(185, 76),
            Size = new Size(145, 18),
            ForeColor = Muted
        });
        dialog.Controls.Add(denominatorControl);
        var apply = new Button
        {
            Text = "Usar",
            DialogResult = DialogResult.OK,
            Location = new Point(230, 145),
            Size = new Size(100, 31),
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Background
        };
        var cancel = new Button
        {
            Text = "Cancelar",
            DialogResult = DialogResult.Cancel,
            Location = new Point(124, 145),
            Size = new Size(100, 31),
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink
        };
        dialog.Controls.Add(apply);
        dialog.Controls.Add(cancel);
        dialog.AcceptButton = apply;
        dialog.CancelButton = cancel;

        if (dialog.ShowDialog(this) != DialogResult.OK)
            return false;

        var selected = preset.SelectedItem as string;
        (numerator, denominator) = selected switch
        {
            "3/4" => (3, 4),
            "2/4" => (2, 4),
            "6/8 composto" => (6, 8),
            "9/8 composto" => (9, 8),
            "12/8 composto" => (12, 8),
            "Personalizado" => ((int)numeratorControl.Value, (int)denominatorControl.Value),
            _ => (4, 4)
        };
        if (denominator is not (1 or 2 or 4 or 8 or 16 or 32))
        {
            SetStatus("Denominador inválido. Use 1, 2, 4, 8, 16 ou 32.", isError: true);
            return false;
        }
        return true;
    }

    private void OpenTimeSignatureDialog()
    {
        if (_document is null)
            return;
        if (!TryChooseTimeSignature(out var numerator, out var denominator))
            return;
        if (_midiOutput.IsPlaying)
            StopPlayback();
        PushUndoSnapshot(rebuildTimeline: true);
        MidiCodec.SetTimeSignature(_document, numerator, denominator);
        RefreshSectionTimeline();
        _dirty = true;
        UpdateTitle();
        SetStatus($"Compasso alterado para {numerator}/{denominator}.");
    }

    private void CreateNewStyle()
    {
        if (!ConfirmDiscard())
            return;

        if (!TryChooseTimeSignature(out var numerator, out var denominator))
            return;

        byte[]? savedReference = null;
        MidiDocument? template = null;
        string? templatePath = null;
        if (File.Exists(CasmReferencePath))
        {
            try
            {
                savedReference = File.ReadAllBytes(CasmReferencePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex.Message, "Não foi possível ler a referência CASM",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }
        else
        {
            var templateChoice = MessageBox.Show(this,
                "Ainda não há uma referência CASM salva.\n\n" +
                "Sim: escolher um estilo .sty. Só as regras CASM serão copiadas e salvas " +
                "para os próximos ritmos; notas e timbres não serão copiados.\n" +
                "Não: criar sem regras CASM.\nCancelar: desistir.",
                "Regras CASM", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (templateChoice == DialogResult.Cancel)
                return;
            if (templateChoice == DialogResult.Yes)
            {
                using var dialog = new OpenFileDialog
                {
                    Title = "Selecionar estilo de referência CASM",
                    Filter = "Estilos Yamaha (*.sty)|*.sty|Todos os arquivos (*.*)|*.*",
                    CheckFileExists = true,
                    Multiselect = false
                };
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;

                try
                {
                    template = MidiCodec.Parse(File.ReadAllBytes(dialog.FileName));
                    templatePath = dialog.FileName;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    InvalidDataException)
                {
                    MessageBox.Show(this, ex.Message, "Não foi possível usar o estilo de referência",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
        }

        var newDocument = MidiCodec.CreateNewStyle(120, numerator, denominator);
        var casmStatus = "";
        try
        {
            if (savedReference is not null)
            {
                var imported = MidiCodec.ApplyCasmReference(newDocument, savedReference);
                newDocument = imported.Document;
                casmStatus = " Referência CASM local aplicada automaticamente " +
                    $"({imported.Segments} segmentos, {imported.Rules} regras).";
            }
            else if (template is not null)
            {
                var imported = MidiCodec.ApplyCasmTemplate(newDocument, template);
                SaveCasmReference(imported.Document.TrailingData);
                newDocument = imported.Document;
                RefreshCasmReferenceMenu();
                casmStatus = $" Referência CASM salva de {Path.GetFileName(templatePath)} " +
                    $"({imported.Segments} segmentos, {imported.Rules} regras).";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException)
        {
            MessageBox.Show(this, ex.Message, "Não foi possível aplicar a referência CASM",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        StopRecording();
        StopPlayback();
        _document = newDocument;
        _undoStack.Clear();
        _noteClipboard = [];
        foreach (var page in _channelPages.Values)
            page.PianoRoll.CancelPaste();
        _soloChannels.Clear();
        _mutedChannels.Clear();
        _currentPath = null;
        _dirty = true;
        _fileLabel.Text = "Novo ritmo";
        _sections = MidiCodec.BuildSections(_document);
        _activeSection = null;
        BuildSectionButtons();
        BuildChannelTabs(_document, MidiCodec.BuildChannels(_document, null));
        _trackCount.Text = _document.Tracks.Count.ToString(CultureInfo.InvariantCulture);
        _bpmControl.Value = 120;
        _midiOutput.SetPlaybackBpm(120);
        UpdateTitle();
        UpdatePlaybackButtons();
        UpdateUndoState();
        SetStatus("Novo ritmo criado com 16 canais Yamaha vazios. Adicione uma seção para começar." +
            casmStatus);
    }

    private void OpenAddSectionDialog()
    {
        if (_document is null)
            return;

        var templates = new[]
        {
            ("Intro 1", "I1", "SInt"),
            ("Intro 2", "I2", "SInt2"),
            ("Intro 3", "I3", "SInt3"),
            ("Main A", "MA", "Main A"),
            ("Main B", "MB", "Main B"),
            ("Main C", "MC", "Main C"),
            ("Main D", "MD", "Main D"),
            ("Fill A", "FA", "Fill In AA"),
            ("Fill B", "FB", "Fill In BB"),
            ("Fill C", "FC", "Fill In CC"),
            ("Fill D", "FD", "Fill In DD"),
            ("Break", "BR", "Break"),
            ("Ending 1", "E1", "Ending A"),
            ("Ending 2", "E2", "Ending B"),
            ("Ending 3", "E3", "Ending C")
        };

        using var dialog = new Form
        {
            Text = "Adicionar seção",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ClientSize = new Size(330, 188),
            BackColor = Background,
            ForeColor = Ink,
            Font = new Font("Segoe UI", 9F)
        };
        var sectionPicker = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(20, 42),
            Size = new Size(290, 28),
            BackColor = Raised,
            ForeColor = Ink
        };
        sectionPicker.Items.AddRange(templates.Select(item => item.Item1).Cast<object>().ToArray());
        sectionPicker.SelectedIndex = 3;
        var bars = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 64,
            Value = 4,
            Location = new Point(20, 96),
            Size = new Size(290, 28),
            BackColor = Raised,
            ForeColor = Ink
        };

        dialog.Controls.Add(new Label
        {
            Text = "Seção",
            Location = new Point(20, 18),
            Size = new Size(290, 18),
            ForeColor = Muted
        });
        dialog.Controls.Add(sectionPicker);
        dialog.Controls.Add(new Label
        {
            Text = "Duração em compassos",
            Location = new Point(20, 76),
            Size = new Size(290, 18),
            ForeColor = Muted
        });
        dialog.Controls.Add(bars);
        var add = new Button
        {
            Text = "Adicionar",
            DialogResult = DialogResult.OK,
            Location = new Point(210, 145),
            Size = new Size(100, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Background
        };
        var cancel = new Button
        {
            Text = "Cancelar",
            DialogResult = DialogResult.Cancel,
            Location = new Point(104, 145),
            Size = new Size(100, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = Raised,
            ForeColor = Ink
        };
        dialog.Controls.Add(add);
        dialog.Controls.Add(cancel);
        dialog.AcceptButton = add;
        dialog.CancelButton = cancel;

        if (dialog.ShowDialog(this) != DialogResult.OK ||
            sectionPicker.SelectedIndex < 0)
            return;

        var (name, key, markerName) = templates[sectionPicker.SelectedIndex];
        var existing = MidiCodec.BuildSections(_document)
            .FirstOrDefault(section => section.Key == key && section.IsAvailable);
        if (existing is not null)
        {
            SetStatus($"A seção {name} já existe.", isError: true);
            return;
        }

        StopRecording();
        if (_midiOutput.IsPlaying)
            StopPlayback();
        PushUndoSnapshot(rebuildTimeline: true);

        var track = _document.Tracks[0];
        var barTicks = MidiCodec.BarTicks(_document);
        var fileEnd = track.Events.Select(item => item.Tick).DefaultIfEmpty(0).Max();
        var startTick = fileEnd;
        var endTick = checked(startTick + (long)bars.Value * barTicks);

        track.Events.RemoveAll(item =>
            item.Kind == "meta" && item.MetaType == 0x2f &&
            item.Tick >= startTick);
        track.Events.Add(new MidiEvent
        {
            Tick = startTick,
            Order = track.Events.Count,
            Kind = "meta",
            MetaType = 0x06,
            Data = Encoding.Latin1.GetBytes(markerName)
        });
        var patchOrder = track.Events.Count;
        for (var channel = 8; channel < 16; channel++)
        {
            track.Events.Add(new MidiEvent
            {
                Tick = startTick,
                Order = patchOrder++,
                Kind = "channel",
                Status = 0xb0 | channel,
                Data = [0, 0]
            });
            track.Events.Add(new MidiEvent
            {
                Tick = startTick,
                Order = patchOrder++,
                Kind = "channel",
                Status = 0xb0 | channel,
                Data = [32, 0]
            });
            track.Events.Add(new MidiEvent
            {
                Tick = startTick,
                Order = patchOrder++,
                Kind = "channel",
                Status = 0xc0 | channel,
                Data = [0]
            });
            track.Events.Add(new MidiEvent
            {
                Tick = startTick,
                Order = patchOrder++,
                Kind = "channel",
                Status = 0xb0 | channel,
                Data = [7, 100]
            });
        }
        track.Events.Add(new MidiEvent
        {
            Tick = endTick,
            Order = track.Events.Count,
            Kind = "meta",
            MetaType = 0x2f,
            Data = []
        });
        track.Events.Sort((left, right) =>
        {
            var tickOrder = left.Tick.CompareTo(right.Tick);
            return tickOrder != 0 ? tickOrder : left.Order.CompareTo(right.Order);
        });
        track.Notes = MidiCodec.PairNotesForTrack(track);

        RefreshSectionTimeline();
        BuildSectionButtons();
        _activeSection = _sections.FirstOrDefault(section =>
            section.Key == key && section.IsAvailable);
        BuildChannelTabs(_document, MidiCodec.BuildChannels(_document, _activeSection));
        _dirty = true;
        UpdateTitle();
        UpdateSectionButtons();
        SetStatus($"Seção {name} adicionada com {(int)bars.Value} compasso(s).");
    }

    private void RemoveActiveSection()
    {
        if (_document is null || _activeSection is not { IsAvailable: true } section)
            return;
        if (MessageBox.Show(this,
                $"Remover a seção {section.Name}?\\n\\nO marcador será excluído; as notas existentes serão mantidas.",
                "Remover seção",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        StopRecording();
        if (_midiOutput.IsPlaying)
            StopPlayback();
        PushUndoSnapshot(rebuildTimeline: true);

        foreach (var track in _document.Tracks)
        {
            track.Events.RemoveAll(item =>
                item.Kind == "meta" &&
                item.MetaType == 0x06 &&
                MidiCodec.IsStyleMarkerForSection(item.Data, section.Key));
        }

        RefreshSectionTimeline();
        BuildSectionButtons();
        BuildChannelTabs(_document, MidiCodec.BuildChannels(_document, null));
        _activeSection = null;
        _dirty = true;
        UpdateTitle();
        UpdateSectionButtons();
        SetStatus($"Seção {section.Name} removida.");
    }

    private void OpenFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Abrir estilo ou arquivo MIDI",
            Filter = "Estilos Yamaha e MIDI (*.sty;*.mid;*.midi)|*.sty;*.mid;*.midi|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            AddStyle(dialog.FileName);
            OpenPath(dialog.FileName);
        }
    }

    private void OpenMidiPlayer()
    {
        if (_countingIn || _recording)
        {
            SetStatus("Encerre a gravação antes de abrir o reprodutor MIDI.");
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Title = "Abrir arquivo para o reprodutor MIDI",
            Filter = "Arquivos MIDI (*.mid;*.midi)|*.mid;*.midi|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            var document = MidiCodec.Parse(File.ReadAllBytes(dialog.FileName));
            var devices = _midiOutputPicker.Items.Cast<MidiOutputDevice>().ToList();
            var selectedDevice = _midiOutputPicker.SelectedItem as MidiOutputDevice;
            StopPlayback();
            AddRecentFile(dialog.FileName);
            using var player = new MidiPlayerForm(dialog.FileName, document,
                devices, selectedDevice, _midiOutput, _midiInput,
                _recentFiles, AddRecentFile);
            player.ShowDialog(this);
            UpdatePlaybackButtons();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException)
        {
            MessageBox.Show(this, ex.Message, "Não foi possível abrir o MIDI",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.ToString(), "Erro ao abrir o reprodutor MIDI",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ConfigureCasmReference()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Escolher estilo doador da referência CASM",
            Filter = "Estilos Yamaha (*.sty)|*.sty|Todos os arquivos (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            var donor = MidiCodec.Parse(File.ReadAllBytes(dialog.FileName));
            var reference = MidiCodec.ApplyCasmTemplate(MidiCodec.CreateNewStyle(120), donor);
            SaveCasmReference(reference.Document.TrailingData);
            RefreshCasmReferenceMenu();
            SetStatus($"Referência CASM salva de {Path.GetFileName(dialog.FileName)} " +
                $"({reference.Segments} segmentos, {reference.Rules} regras).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidDataException)
        {
            MessageBox.Show(this, ex.Message, "Não foi possível definir a referência CASM",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void SaveCasmReference(byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CasmReferencePath)!);
        var temporaryPath = CasmReferencePath + ".tmp";
        File.WriteAllBytes(temporaryPath, data);
        File.Move(temporaryPath, CasmReferencePath, overwrite: true);
    }

    private void RemoveCasmReference()
    {
        if (!File.Exists(CasmReferencePath))
        {
            RefreshCasmReferenceMenu();
            return;
        }
        if (MessageBox.Show(this, "Remover a referência CASM salva neste computador?",
                "Remover referência CASM", MessageBoxButtons.YesNo, MessageBoxIcon.Question) !=
            DialogResult.Yes)
            return;

        try
        {
            File.Delete(CasmReferencePath);
            RefreshCasmReferenceMenu();
            SetStatus("Referência CASM removida.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Não foi possível remover a referência CASM",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void RefreshCasmReferenceMenu() =>
        _removeCasmReferenceMenuItem.Enabled = File.Exists(CasmReferencePath);

    private void LoadRecentFiles()
    {
        try
        {
            if (File.Exists(RecentFilesConfigPath))
            {
                var saved = JsonSerializer.Deserialize<List<string>>(
                    File.ReadAllText(RecentFilesConfigPath));
                if (saved is not null)
                {
                    foreach (var path in saved)
                    {
                        if (string.IsNullOrWhiteSpace(path))
                            continue;
                        var fullPath = Path.GetFullPath(path);
                        if (!_recentFiles.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                            _recentFiles.Add(fullPath);
                        if (_recentFiles.Count == 5)
                            break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            SetStatus($"Não foi possível carregar os arquivos recentes: {ex.Message}", isError: true);
        }

        RefreshRecentMenu();
    }

    private void AddRecentFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        _recentFiles.RemoveAll(item => string.Equals(item, fullPath, StringComparison.OrdinalIgnoreCase));
        _recentFiles.Insert(0, fullPath);
        if (_recentFiles.Count > 5)
            _recentFiles.RemoveRange(5, _recentFiles.Count - 5);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentFilesConfigPath)!);
            File.WriteAllText(RecentFilesConfigPath, JsonSerializer.Serialize(_recentFiles));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SetStatus($"Arquivo aberto, mas não foi possível salvar a lista de recentes: {ex.Message}",
                isError: true);
        }

        RefreshRecentMenu();
    }

    private void RefreshRecentMenu()
    {
        _recentMenuItem.DropDownItems.Clear();
        _recentMenuItem.Enabled = true;
        if (_recentFiles.Count == 0)
        {
            _recentMenuItem.DropDownItems.Add(new ToolStripMenuItem("Nenhum arquivo recente")
            {
                Enabled = false
            });
            return;
        }

        for (var index = 0; index < _recentFiles.Count; index++)
        {
            var path = _recentFiles[index];
            var item = new ToolStripMenuItem($"{index + 1} {Path.GetFileName(path)}")
            {
                ToolTipText = path
            };
            item.Click += (_, _) =>
            {
                AddStyle(path);
                OpenPath(path);
            };
            _recentMenuItem.DropDownItems.Add(item);
        }
    }

    private void ChooseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Escolha a pasta de estilos ou o pendrive conectado ao computador.",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            var files = Directory.EnumerateFiles(dialog.SelectedPath, "*.*", SearchOption.TopDirectoryOnly)
                .Where(IsSupportedFile)
                .OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            _loading = true;
            _styles.Clear();
            _styles.AddRange(files.Select(path => new StyleFile(path)));
            _library.Items.Clear();
            foreach (var file in _styles)
                _library.Items.Add(file);
            _loading = false;
            SetStatus(files.Count == 0
                ? "Nenhum arquivo .sty, .mid ou .midi encontrado nesta pasta."
                : $"{files.Count} arquivo(s) encontrados. Selecione um estilo para abrir.");
        }
        catch (UnauthorizedAccessException ex)
        {
            _loading = false;
            ShowError("Não foi possível ler a pasta selecionada.", ex);
        }
        catch (IOException ex)
        {
            _loading = false;
            ShowError("Erro ao listar os arquivos da pasta.", ex);
        }
    }

    private static bool IsSupportedFile(string path) =>
        string.Equals(Path.GetExtension(path), ".sty", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Path.GetExtension(path), ".mid", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Path.GetExtension(path), ".midi", StringComparison.OrdinalIgnoreCase);

    private void AddStyle(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var existing = _styles.FindIndex(file => string.Equals(file.Path, fullPath, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            _loading = true;
            _library.SelectedIndex = existing;
            _loading = false;
            return;
        }

        _styles.Insert(0, new StyleFile(fullPath));
        _loading = true;
        _library.Items.Insert(0, _styles[0]);
        _library.SelectedIndex = 0;
        _loading = false;
    }

    private void OpenPath(string path)
    {
        StopRecording();
        if (!ConfirmDiscard())
        {
            RestoreLibrarySelection();
            return;
        }

        StopPlayback();
        try
        {
            var document = MidiCodec.Parse(File.ReadAllBytes(path));
            _noteClipboard = [];
            foreach (var page in _channelPages.Values)
                page.PianoRoll.CancelPaste();
            _document = document;
            _undoStack.Clear();
            _soloChannels.Clear();
            _mutedChannels.Clear();
            _currentPath = Path.GetFullPath(path);
            _dirty = false;
            _fileLabel.Text = Path.GetFileName(path);
            _sections = MidiCodec.BuildSections(document);
            _activeSection = _sections.FirstOrDefault(section => section.IsAvailable);
            UpdatePlaybackPosition();
            BuildSectionButtons();
            BuildChannelTabs(document, MidiCodec.BuildChannels(document, _activeSection));
            _trackCount.Text = document.Tracks.Count.ToString(CultureInfo.InvariantCulture);
            var fileBpm = MidiCodec.TempoBpm(document) ?? 120;
            _bpmControl.Value = Math.Clamp((int)Math.Round(fileBpm), 30, 300);
            _midiOutput.SetPlaybackBpm((double)_bpmControl.Value);
            UpdateTitle();
            UpdatePlaybackButtons();
            SetStatus("Estilo aberto. Edite as notas e salve uma cópia ou confirme para substituir o arquivo.");
            SynchronizeMixerToKeyboard();
            AddRecentFile(_currentPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
        {
            RestoreLibrarySelection();
            ShowError($"Não foi possível abrir “{Path.GetFileName(path)}”. O original não foi alterado.", ex);
        }
    }

    private void RestoreLibrarySelection()
    {
        _loading = true;
        _library.SelectedIndex = _currentPath is null
            ? -1
            : _styles.FindIndex(file => string.Equals(file.Path, _currentPath, StringComparison.OrdinalIgnoreCase));
        _loading = false;
    }

    private void RenderChannelNotes(ChannelPage page)
    {
        page.PianoRoll.SetNotes(page.Info.Notes);
        RefreshMiniPianoRolls();
        SelectNote(page, page.SelectedNote);
    }

    private void RefreshMiniPianoRolls()
    {
        if (_document is null || _arrangementRolls.Count == 0)
            return;
        var timelineStart = _activeSection?.StartTick ?? 0;
        var timelineEnd = _activeSection?.EndTick ?? Math.Max(_document.Division * 4L,
            _document.Tracks.SelectMany(track => track.Events).Select(item => item.Tick).DefaultIfEmpty(0).Max());
        foreach (var channel in MidiCodec.BuildChannels(_document, _activeSection))
        {
            if (_arrangementRolls.TryGetValue(channel.Number, out var roll))
                roll.SetNotes(channel.Notes, timelineStart, timelineEnd);
        }
    }

    private void AddNote(ChannelPage page, long tick, int pitch)
    {
        if (_document is null)
            return;
        var defaultDuration = PianoRollControl.NewNoteDurationTicks(_document.Division, _gridResolution);
        var duration = page.Section is { } section
            ? Math.Min(defaultDuration, section.EndTick - tick)
            : defaultDuration;
        if (duration <= 0)
            return;
        PushUndoSnapshot();
        var trackIndex = page.Info.TrackIndices.Count > 0 ? page.Info.TrackIndices.Min() : 0;
        var track = _document.Tracks[trackIndex];
        var order = track.Events.Count == 0 ? 0 : track.Events.Max(item => item.Order) + 1;
        var start = new MidiEvent
        {
            Tick = tick,
            Order = order,
            Kind = "channel",
            Status = 0x90 | page.Info.Number,
            Data = [(byte)pitch, (byte)page.DefaultVelocity]
        };
        var end = new MidiEvent
        {
            Tick = tick + duration,
            Order = order + 1,
            Kind = "channel",
            Status = 0x80 | page.Info.Number,
            Data = [(byte)pitch, 0]
        };
        var note = new NotePair
        {
            Start = start,
            End = end,
            Channel = page.Info.Number,
            TrackIndex = track.Index,
            Pitch = pitch,
            Velocity = page.DefaultVelocity,
            StartTick = tick,
            Duration = duration
        };
        track.Events.Add(start);
        track.Events.Add(end);
        track.Notes.Add(note);
        page.Info.Notes.Add(note);
        page.Info.TrackIndices.Add(track.Index);
        page.SelectedNote = note;
        RenderChannelNotes(page);
        MarkDirty($"Nota adicionada ao canal {page.Info.Number + 1:00}.");
    }

    private void ApplyVelocityControl(ChannelPage page)
    {
        if (page.UpdatingVelocity)
            return;

        var velocity = (int)page.VelocityControl.Value;
        var selectedNotes = page.PianoRoll.SelectedNotes.ToList();
        if (selectedNotes.Count == 0)
        {
            page.DefaultVelocity = velocity;
            return;
        }

        var changedNotes = selectedNotes.Where(note => note.Velocity != velocity).ToList();
        if (changedNotes.Count == 0)
            return;

        PushUndoSnapshot();
        MidiCodec.SetNoteVelocity(changedNotes, velocity);
        page.PianoRoll.InvalidateRoll();
        MarkDirty($"Velocity ajustada para {velocity} em {changedNotes.Count} nota(s).");
    }

    private void RemoveNote(ChannelPage page, NotePair note)
    {
        if (_document is null)
            return;
        PushUndoSnapshot();
        var track = _document.Tracks[note.TrackIndex];
        if (!track.Notes.Contains(note))
            return;
        track.Events.Remove(note.Start);
        track.Events.Remove(note.End);
        track.Notes.Remove(note);
        page.Info.Notes.Remove(note);
        if (ReferenceEquals(page.SelectedNote, note))
            page.SelectedNote = null;
        RenderChannelNotes(page);
        MarkDirty($"Nota removida do canal {page.Info.Number + 1:00}.");
    }

    private void SelectNote(ChannelPage page, NotePair? note)
    {
        page.SelectedNote = note;
        page.PianoRoll.SetSelectedNote(note, notify: false);
    }

    private void MarkDirty(string message)
    {
        _dirty = true;
        UpdateTitle();
        SetStatus(message);
    }

    private void PushUndoSnapshot(bool rebuildTimeline = false)
    {
        if (_document is null)
            return;
        _undoStack.Push(new UndoSnapshot
        {
            TrackEvents = _document.Tracks.Select(track => track.Events.ToList()).ToList(),
            TrackNotes = _document.Tracks.Select(track => track.Notes.ToList()).ToList(),
            NoteStates = _document.Tracks.SelectMany(track => track.Notes)
                .Select(note => new NoteUndoState(
                    note, note.Pitch, note.Velocity, note.StartTick, note.Duration))
                .ToList(),
            EventStates = _document.Tracks.SelectMany(track => track.Events)
                .Select(midiEvent => new EventUndoState(midiEvent, midiEvent.Tick))
                .ToList(),
            RebuildTimeline = rebuildTimeline
        });
        if (_undoStack.Count > 100)
        {
            var kept = _undoStack.ToArray().Take(100).Reverse().ToArray();
            _undoStack.Clear();
            foreach (var snapshot in kept)
                _undoStack.Push(snapshot);
        }
        UpdateUndoState();
    }

    private void Undo()
    {
        StopRecording();
        if (_document is null || _undoStack.Count == 0)
            return;

        var snapshot = _undoStack.Pop();
        for (var index = 0; index < _document.Tracks.Count; index++)
        {
            var track = _document.Tracks[index];
            track.Events.Clear();
            track.Events.AddRange(snapshot.TrackEvents[index]);
            track.Notes.Clear();
            track.Notes.AddRange(snapshot.TrackNotes[index]);
        }

        foreach (var state in snapshot.NoteStates)
        {
            state.Note.Pitch = state.Pitch;
            state.Note.Velocity = state.Velocity;
            state.Note.StartTick = state.StartTick;
            state.Note.Duration = state.Duration;
            MidiCodec.ApplyNote(state.Note);
        }

        foreach (var state in snapshot.EventStates)
            state.Event.Tick = state.Tick;

        if (snapshot.RebuildTimeline)
        {
            RefreshSectionTimeline();
            _dirty = true;
            UpdateTitle();
            UpdateUndoState();
            SetStatus("Duração da seção restaurada.");
            return;
        }

        var channels = MidiCodec.BuildChannels(_document, _activeSection);
        var channelNumbers = channels.Select(channel => channel.Number).ToHashSet();
        if (!_channelPages.Keys.ToHashSet().SetEquals(channelNumbers))
        {
            var wasEditing = _channelTabs.Visible;
            var activeChannel = _activeEditorChannelNumber;
            BuildChannelTabs(_document, channels);
            if (wasEditing && activeChannel is { } channelNumber &&
                _channelPages.ContainsKey(channelNumber))
                OpenChannelEditor(channelNumber);
        }
        else
        {
            foreach (var page in _channelPages.Values)
            {
                var channel = channels.First(item => item.Number == page.Info.Number);
                page.Info.Notes.Clear();
                page.Info.Notes.AddRange(channel.Notes);
                if (page.SelectedNote is not null && !page.Info.Notes.Contains(page.SelectedNote))
                    page.SelectedNote = null;
                page.PianoRoll.SetNotes(page.Info.Notes);
                page.PianoRoll.SetSelectedNote(page.SelectedNote, notify: false);
            }
        }
        RefreshMiniPianoRolls();
        _dirty = true;
        UpdateTitle();
        UpdateUndoState();
        SetStatus("Última alteração desfeita.");
    }

    private void ResizeActiveSection(int deltaBars)
    {
        if (_document is null || _activeSection is null)
            return;

        var section = _activeSection;
        var barTicks = MidiCodec.BarTicks(_document);
        if (section.EndTick - section.StartTick + deltaBars * barTicks < barTicks)
        {
            SetStatus("A seção precisa ter pelo menos um compasso.", isError: true);
            return;
        }

        StopRecording();
        if (_midiOutput.IsPlaying)
            StopPlayback();
        PushUndoSnapshot(rebuildTimeline: true);
        MidiCodec.ResizeSection(_document, section.Key, deltaBars);
        RefreshSectionTimeline();
        _dirty = true;
        UpdateTitle();
        SetStatus($"{section.Name}: duração ajustada em {Math.Abs(deltaBars)} compasso(s).");
    }

    private void UpdateUndoState()
    {
        _undoMenuItem.Enabled = _document is not null && _undoStack.Count > 0;
    }

    private bool ConfirmDiscard()
    {
        if (!_dirty)
            return true;
        return MessageBox.Show(this,
            "Há alterações não salvas. Deseja descartá-las e abrir outro arquivo?\n\nUse Arquivo > Salvar antes para gravar no arquivo atual.",
            "Alterações não salvas",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private void SaveCurrent()
    {
        StopRecording();
        if (_document is null || _currentPath is null || !_dirty)
            return;
        var answer = MessageBox.Show(this,
            $"Isso substituirá o arquivo:\n{_currentPath}\n\nUma cópia de segurança .bak será criada ao lado dele. Deseja continuar?",
            "Confirmar gravação",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
            return;

        try
        {
            var bytes = MidiCodec.Serialize(_document);
            var temporary = _currentPath + ".rithmlab.tmp";
            File.WriteAllBytes(temporary, bytes);
            var backup = _currentPath + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".bak";
            if (File.Exists(_currentPath))
                File.Replace(temporary, _currentPath, backup, ignoreMetadataErrors: true);
            else
                File.Move(temporary, _currentPath);
            _dirty = false;
            UpdateTitle();
            SetStatus($"Salvo. Backup criado em {Path.GetFileName(backup)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
        {
            ShowError("Não foi possível salvar o arquivo. O original foi mantido.", ex);
        }
    }

    private void SaveAs()
    {
        StopRecording();
        if (_document is null)
            return;

        var original = _currentPath is null ? "ritmo.sty" : Path.GetFileName(_currentPath);
        var extension = Path.GetExtension(original);
        var name = Path.GetFileNameWithoutExtension(original) + "-editado" +
            (string.IsNullOrEmpty(extension) ? ".sty" : extension);
        using var dialog = new SaveFileDialog
        {
            Title = "Salvar uma cópia do estilo",
            Filter = "Estilos Yamaha (*.sty)|*.sty|Arquivos MIDI (*.mid)|*.mid|Todos os arquivos (*.*)|*.*",
            FileName = name,
            AddExtension = true,
            DefaultExt = extension.TrimStart('.')
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            if (File.Exists(dialog.FileName))
            {
                var answer = MessageBox.Show(this, "O arquivo de destino já existe. Deseja substituí-lo?",
                    "Confirmar substituição", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes)
                    return;
            }
            File.WriteAllBytes(dialog.FileName, MidiCodec.Serialize(_document));
            _dirty = false;
            UpdateTitle();
            SetStatus($"Cópia salva em {dialog.FileName}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
        {
            ShowError("Não foi possível salvar a cópia.", ex);
        }
    }

    private void UpdateTitle()
    {
        var marker = _dirty ? " *" : "";
        var file = _currentPath is null ? "Editor de estilos" : Path.GetFileName(_currentPath);
        Text = $"Rithm Lab — {file}{marker}";
        _saveMenuItem.Enabled = _document is not null && _dirty;
        _saveAsMenuItem.Enabled = _document is not null;
        UpdateUndoState();
    }

    private void SetStatus(string message, bool isError = false)
    {
        _statusLabel.Text = message;
        _statusLabel.ForeColor = isError ? Color.FromArgb(235, 166, 112) : Muted;
    }

    private void ShowError(string message, Exception exception)
    {
        SetStatus(message, isError: true);
        MessageBox.Show(this, $"{message}\n\nDetalhe: {exception.Message}",
            "Rithm Lab", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

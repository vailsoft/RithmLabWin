using System.Runtime.InteropServices;
using NAudio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RithmLab;

internal readonly record struct StereoLevels(double Left, double Right);

internal sealed record AudioInputDeviceChoice(string? Id, string Name)
{
    public override string ToString() => Name;
}

internal sealed class AudioMeterUnavailableException(string message, Exception innerException)
    : Exception(message, innerException);

internal sealed class StereoAudioInputMeter : IDisposable
{
    private static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    private readonly WasapiCapture _capture;
    private readonly MMDeviceEnumerator? _deviceEnumerator;
    private readonly MMDevice? _device;
    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;
    private readonly object _sync = new();
    private StereoLevels _levels;
    private string? _error;
    private volatile bool _started;
    private bool _disposed;

    private StereoAudioInputMeter(WasapiCapture capture, MMDeviceEnumerator? deviceEnumerator,
        MMDevice? device)
    {
        _capture = capture;
        _deviceEnumerator = deviceEnumerator;
        _device = device;
        var format = capture.WaveFormat;
        _channels = format.Channels;
        _bytesPerSample = format.BitsPerSample / 8;
        _isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat ||
            format is WaveFormatExtensible extensible &&
            extensible.SubFormat == IeeeFloatSubFormat;
        var isPcm = format.Encoding == WaveFormatEncoding.Pcm ||
            format is WaveFormatExtensible pcmExtensible &&
            pcmExtensible.SubFormat == PcmSubFormat;
        if (_channels < 1 || _bytesPerSample < 1 ||
            !(_isFloat && format.BitsPerSample == 32 ||
              isPcm && format.BitsPerSample is 8 or 16 or 24 or 32) ||
            format.BlockAlign < _channels * _bytesPerSample)
            throw new NotSupportedException($"Formato de entrada de áudio não suportado: {format}.");
    }

    public StereoLevels Levels
    {
        get
        {
            lock (_sync)
                return _levels;
        }
    }

    public string? Error
    {
        get
        {
            lock (_sync)
                return _error;
        }
    }

    public static List<AudioInputDeviceChoice> EnumerateInputDevices()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var choices = new List<AudioInputDeviceChoice>();
            string? defaultId = null;
            try
            {
                using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
                defaultId = defaultDevice.ID;
                choices.Add(new AudioInputDeviceChoice(null,
                    $"Padrão do Windows — {defaultDevice.FriendlyName}"));
            }
            catch (Exception ex) when (ex is COMException or MmException or InvalidOperationException)
            {
                choices.Add(new AudioInputDeviceChoice(null, "Padrão do Windows (indisponível)"));
            }

            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device)
                {
                    if (string.Equals(device.ID, defaultId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    choices.Add(new AudioInputDeviceChoice(device.ID, device.FriendlyName));
                }
            }
            return choices;
        }
        catch (Exception ex) when (ex is COMException or MmException or InvalidOperationException)
        {
            throw new AudioMeterUnavailableException(ex.Message, ex);
        }
    }

    public static StereoAudioInputMeter Start(string? deviceId)
    {
        MMDeviceEnumerator? enumerator = null;
        MMDevice? device = null;
        WasapiCapture? capture = null;
        try
        {
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                capture = new WasapiCapture();
            }
            else
            {
                enumerator = new MMDeviceEnumerator();
                device = enumerator.GetDevice(deviceId);
                capture = new WasapiCapture(device);
            }
            var meter = new StereoAudioInputMeter(capture, enumerator, device);
            capture.DataAvailable += meter.OnDataAvailable;
            capture.RecordingStopped += meter.OnRecordingStopped;
            capture.StartRecording();
            meter._started = true;
            return meter;
        }
        catch (Exception ex) when (ex is COMException or MmException or
            InvalidOperationException or NotSupportedException or ArgumentException)
        {
            capture?.Dispose();
            device?.Dispose();
            enumerator?.Dispose();
            throw new AudioMeterUnavailableException(ex.Message, ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _capture.DataAvailable -= OnDataAvailable;
        _capture.RecordingStopped -= OnRecordingStopped;
        if (_started)
            _capture.StopRecording();
        _capture.Dispose();
        _device?.Dispose();
        _deviceEnumerator?.Dispose();
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var format = _capture.WaveFormat;
        var blockAlign = format.BlockAlign;
        var frames = e.BytesRecorded / blockAlign;
        if (frames == 0)
            return;

        var leftSquares = 0.0;
        var rightSquares = 0.0;
        for (var frame = 0; frame < frames; frame++)
        {
            var offset = frame * blockAlign;
            var left = ReadSample(e.Buffer, offset);
            var right = _channels > 1
                ? ReadSample(e.Buffer, offset + _bytesPerSample)
                : left;
            leftSquares += left * left;
            rightSquares += right * right;
        }

        lock (_sync)
            _levels = new StereoLevels(Math.Sqrt(leftSquares / frames), Math.Sqrt(rightSquares / frames));
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        _started = false;
        lock (_sync)
        {
            _error = e.Exception?.Message;
            _levels = default;
        }
    }

    private double ReadSample(byte[] buffer, int offset)
    {
        if (_isFloat)
            return BitConverter.ToSingle(buffer, offset);

        return _bytesPerSample switch
        {
            1 => (buffer[offset] - 128) / 128.0,
            2 => BitConverter.ToInt16(buffer, offset) / 32768.0,
            3 => ReadInt24(buffer, offset) / 8388608.0,
            4 => BitConverter.ToInt32(buffer, offset) / 2147483648.0,
            _ => throw new NotSupportedException("Profundidade de amostra de áudio não suportada.")
        };
    }

    private static int ReadInt24(byte[] buffer, int offset)
    {
        var value = buffer[offset] | buffer[offset + 1] << 8 | buffer[offset + 2] << 16;
        return (value & 0x800000) == 0 ? value : value | unchecked((int)0xff000000);
    }
}

internal static class AudioMeterMath
{
    private const double MinimumDb = -60;

    public static double RmsToLevel(double rms)
    {
        if (!double.IsFinite(rms) || rms <= 0)
            return 0;
        var db = Math.Max(MinimumDb, 20 * Math.Log10(rms));
        return Math.Clamp((db - MinimumDb) / -MinimumDb, 0, 1);
    }

    public static double NoteAmplitude(int velocity, int channelVolume) =>
        Math.Clamp(velocity, 0, 127) / 127.0 * Math.Clamp(channelVolume, 0, 127) / 127.0;

    public static double MidiActivityLevel(IEnumerable<double> noteAmplitudes)
    {
        var sumSquares = 0.0;
        foreach (var amplitude in noteAmplitudes)
        {
            var boundedAmplitude = Math.Clamp(amplitude, 0, 1);
            sumSquares += boundedAmplitude * boundedAmplitude;
        }
        return Math.Min(1, Math.Sqrt(sumSquares / 8));
    }

    public static double MidiTransientLevel(IEnumerable<double> transientLevels)
    {
        var sumSquares = 0.0;
        foreach (var level in transientLevels)
        {
            var boundedLevel = Math.Clamp(level, 0, 1);
            sumSquares += boundedLevel * boundedLevel;
        }
        return Math.Min(1, Math.Sqrt(sumSquares / 4));
    }

    public static double ToDisplayLevel(double level) =>
        Math.Sqrt(Math.Clamp(level, 0, 1));

    public static void RunSelfTest()
    {
        if (RmsToLevel(0) != 0 || RmsToLevel(1) != 1 ||
            Math.Abs(RmsToLevel(0.5) - 0.8996567) > 0.00001 ||
            NoteAmplitude(127, 0) != 0 ||
            Math.Abs(MidiActivityLevel([1]) - Math.Sqrt(1.0 / 8)) > 0.000001 ||
            MidiTransientLevel([1]) != 0.5 ||
            MidiActivityLevel(Enumerable.Repeat(1.0, 8)) != 1 ||
            ToDisplayLevel(0.25) != 0.5)
            throw new InvalidOperationException("Falha no self-test dos medidores de áudio e atividade MIDI.");
    }
}

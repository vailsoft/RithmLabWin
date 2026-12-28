using System.Runtime.InteropServices;
using System.Text;

namespace RithmLab;

internal sealed record MidiInputDevice(uint Id, string Name)
{
    public override string ToString() => Name;
}

internal sealed class MidiInputService : IDisposable
{
    private const uint CallbackFunction = 0x00030000;
    private const uint MidiData = 0x03C3;
    private const uint MidiMoreData = 0x03CC;
    private const uint MidiLongData = 0x03C4;
    private const uint MidiLongError = 0x03C5;
    private const int SysExBufferSize = 256;
    private readonly object _sync = new();
    private readonly MidiInProc _callback;
    private readonly List<MidiSysExBuffer> _sysExBuffers = [];
    private IntPtr _inputHandle;

    public event Action<int, int, int, bool, long>? NoteReceived;
    public event Action<int, int, int>? ControllerReceived;
    public event Action<int, int>? ProgramChangeReceived;
    public event Action<byte[]>? SystemExclusiveReceived;
    public string? LastError { get; private set; }
    public bool IsOpen =>
        Interlocked.CompareExchange(ref _inputHandle, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero;

    public MidiInputService()
    {
        _callback = OnMidiMessage;
    }

    public static List<MidiInputDevice> EnumerateDevices()
    {
        var devices = new List<MidiInputDevice>();
        var count = midiInGetNumDevs();
        for (uint id = 0; id < count; id++)
        {
            var result = midiInGetDevCaps(new UIntPtr(id), out var caps,
                (uint)Marshal.SizeOf<MidiInCaps>());
            if (result == 0)
                devices.Add(new MidiInputDevice(id, caps.ProductName.TrimEnd('\0')));
        }
        return devices;
    }

    public void Open(MidiInputDevice device)
    {
        lock (_sync)
        {
            CloseCore();
            var result = midiInOpen(out var handle, device.Id, _callback,
                UIntPtr.Zero, CallbackFunction);
            CheckResult(result);
            Interlocked.Exchange(ref _inputHandle, handle);
            try
            {
                for (var index = 0; index < 4; index++)
                {
                    var buffer = new MidiSysExBuffer(SysExBufferSize);
                    _sysExBuffers.Add(buffer);
                    var headerSize = (uint)Marshal.SizeOf<MidiHeader>();
                    CheckResult(midiInPrepareHeader(handle, buffer.Header, headerSize));
                    buffer.Prepared = true;
                    CheckResult(midiInAddBuffer(handle, buffer.Header, headerSize));
                }

                CheckResult(midiInStart(handle));
                LastError = null;
            }
            catch
            {
                CloseCore();
                throw;
            }
        }
    }

    public void Close()
    {
        lock (_sync)
            CloseCore();
    }

    private void CloseCore()
    {
        var handle = Interlocked.Exchange(ref _inputHandle, IntPtr.Zero);
        if (handle == IntPtr.Zero)
            return;

        midiInStop(handle);
        midiInReset(handle);
        foreach (var buffer in _sysExBuffers)
        {
            if (buffer.Prepared)
            {
                var unprepareResult = midiInUnprepareHeader(handle, buffer.Header,
                    (uint)Marshal.SizeOf<MidiHeader>());
                if (unprepareResult != 0)
                    LastError = GetErrorText(unprepareResult);
            }
            buffer.Dispose();
        }
        _sysExBuffers.Clear();
        var result = midiInClose(handle);
        if (result != 0)
            LastError = GetErrorText(result);
    }

    private void OnMidiMessage(IntPtr handle, uint message, UIntPtr instance,
        UIntPtr parameter1, UIntPtr parameter2)
    {
        if (message is MidiLongData or MidiLongError)
        {
            HandleLongMessage(handle, message, parameter1);
            return;
        }
        if (message is not MidiData and not MidiMoreData)
            return;

        var packed = unchecked((uint)parameter1.ToUInt64());
        var status = (byte)(packed & 0xff);
        var command = status & 0xf0;
        if (command == 0xb0)
        {
            var controller = (int)((packed >> 8) & 0x7f);
            var value = (int)((packed >> 16) & 0x7f);
            try
            {
                ControllerReceived?.Invoke(status & 0x0f, controller, value);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
            return;
        }
        if (TryGetProgramChange(packed, out var programChannel, out var program))
        {
            try
            {
                ProgramChangeReceived?.Invoke(programChannel, program);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
            return;
        }

        if (command is not 0x80 and not 0x90)
            return;

        var pitch = (int)((packed >> 8) & 0x7f);
        var velocity = (int)((packed >> 16) & 0x7f);
        var pressed = command == 0x90 && velocity > 0;
        try
        {
            NoteReceived?.Invoke(status & 0x0f, pitch, velocity, pressed,
                System.Diagnostics.Stopwatch.GetTimestamp());
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    internal static bool TryGetProgramChange(uint packed, out int channel, out int program)
    {
        var status = (byte)(packed & 0xff);
        if ((status & 0xf0) != 0xc0)
        {
            channel = 0;
            program = 0;
            return false;
        }

        channel = status & 0x0f;
        program = (int)((packed >> 8) & 0x7f);
        return true;
    }

    private void HandleLongMessage(IntPtr handle, uint message, UIntPtr parameter1)
    {
        var activeHandle = Interlocked.CompareExchange(ref _inputHandle, IntPtr.Zero, IntPtr.Zero);
        if (handle == IntPtr.Zero || handle != activeHandle || parameter1 == UIntPtr.Zero)
            return;

        var headerPointer = unchecked((IntPtr)(long)parameter1.ToUInt64());
        var header = Marshal.PtrToStructure<MidiHeader>(headerPointer);
        if (message == MidiLongData && header.BytesRecorded > 0)
        {
            var length = (int)Math.Min(header.BytesRecorded, header.BufferLength);
            var data = new byte[length];
            Marshal.Copy(header.Data, data, 0, length);
            try
            {
                SystemExclusiveReceived?.Invoke(data);
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }
        else if (message == MidiLongError)
        {
            LastError = "O driver MIDI sinalizou um erro ao receber SysEx.";
        }

        if (activeHandle != Interlocked.CompareExchange(ref _inputHandle, IntPtr.Zero, IntPtr.Zero))
            return;
        header.BytesRecorded = 0;
        Marshal.StructureToPtr(header, headerPointer, fDeleteOld: false);
        var result = midiInAddBuffer(handle, headerPointer, (uint)Marshal.SizeOf<MidiHeader>());
        if (result != 0)
            LastError = GetErrorText(result);
    }

    private static string GetErrorText(uint result)
    {
        var message = new StringBuilder(256);
        if (midiInGetErrorText(result, message, (uint)message.Capacity) == 0 &&
            message.Length > 0)
            return message.ToString();
        return $"Erro de entrada MIDI do Windows ({result}).";
    }

    private static void CheckResult(uint result)
    {
        if (result != 0)
            throw new InvalidOperationException(GetErrorText(result));
    }

    public void Dispose() => Close();

    private sealed class MidiSysExBuffer : IDisposable
    {
        private readonly byte[] _data;
        private GCHandle _dataHandle;
        private bool _disposed;

        public IntPtr Header { get; }
        public bool Prepared { get; set; }

        public MidiSysExBuffer(int size)
        {
            _data = new byte[size];
            _dataHandle = GCHandle.Alloc(_data, GCHandleType.Pinned);
            Header = Marshal.AllocHGlobal(Marshal.SizeOf<MidiHeader>());
            Marshal.StructureToPtr(new MidiHeader
            {
                Data = _dataHandle.AddrOfPinnedObject(),
                BufferLength = (uint)_data.Length,
                BytesRecorded = 0,
                User = UIntPtr.Zero,
                Flags = 0,
                Next = IntPtr.Zero,
                Reserved = new UIntPtr[8]
            }, Header, fDeleteOld: false);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            Marshal.FreeHGlobal(Header);
            if (_dataHandle.IsAllocated)
                _dataHandle.Free();
            _disposed = true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MidiHeader
    {
        public IntPtr Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public UIntPtr User;
        public uint Flags;
        public IntPtr Next;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public UIntPtr[] Reserved;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void MidiInProc(IntPtr handle, uint message, UIntPtr instance,
        UIntPtr parameter1, UIntPtr parameter2);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MidiInCaps
    {
        public ushort ManufacturerId;
        public ushort ProductId;
        public uint DriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ProductName;
        public uint Support;
    }

    [DllImport("winmm.dll", EntryPoint = "midiInGetNumDevs")]
    private static extern uint midiInGetNumDevs();

    [DllImport("winmm.dll", EntryPoint = "midiInGetDevCapsW", CharSet = CharSet.Unicode)]
    private static extern uint midiInGetDevCaps(UIntPtr deviceId, out MidiInCaps caps, uint size);

    [DllImport("winmm.dll", EntryPoint = "midiInOpen")]
    private static extern uint midiInOpen(out IntPtr handle, uint deviceId, MidiInProc callback,
        UIntPtr instance, uint flags);

    [DllImport("winmm.dll", EntryPoint = "midiInStart")]
    private static extern uint midiInStart(IntPtr handle);

    [DllImport("winmm.dll", EntryPoint = "midiInPrepareHeader")]
    private static extern uint midiInPrepareHeader(IntPtr handle, IntPtr header, uint size);

    [DllImport("winmm.dll", EntryPoint = "midiInAddBuffer")]
    private static extern uint midiInAddBuffer(IntPtr handle, IntPtr header, uint size);

    [DllImport("winmm.dll", EntryPoint = "midiInUnprepareHeader")]
    private static extern uint midiInUnprepareHeader(IntPtr handle, IntPtr header, uint size);

    [DllImport("winmm.dll", EntryPoint = "midiInStop")]
    private static extern uint midiInStop(IntPtr handle);

    [DllImport("winmm.dll", EntryPoint = "midiInReset")]
    private static extern uint midiInReset(IntPtr handle);

    [DllImport("winmm.dll", EntryPoint = "midiInClose")]
    private static extern uint midiInClose(IntPtr handle);

    [DllImport("winmm.dll", EntryPoint = "midiInGetErrorTextW", CharSet = CharSet.Unicode)]
    private static extern uint midiInGetErrorText(uint error, StringBuilder message, uint size);
}

internal sealed class IncomingPatchTracker
{
    private readonly object _sync = new();
    private readonly Dictionary<int, (int BankMsb, int BankLsb, int? Program)> _patches = [];
    private (int BankMsb, int BankLsb, int Program)? _lastPatch;

    public (int BankMsb, int BankLsb, int Program)? LastPatch
    {
        get
        {
            lock (_sync)
                return _lastPatch;
        }
    }

    public void ReceiveController(int channel, int controller, int value)
    {
        if (controller is not 0 and not 32)
            return;
        if (channel is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(channel));
        if (value is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(value));

        lock (_sync)
        {
            var state = _patches.GetValueOrDefault(channel,
                (BankMsb: 0, BankLsb: 0, Program: (int?)null));
            _patches[channel] = controller == 0
                ? (value, state.BankLsb, state.Program)
                : (state.BankMsb, value, state.Program);
        }
    }

    public (int BankMsb, int BankLsb, int Program) ReceiveProgramChange(int channel, int program)
    {
        if (channel is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(channel));
        if (program is < 0 or > 127)
            throw new ArgumentOutOfRangeException(nameof(program));

        lock (_sync)
        {
            var state = _patches.GetValueOrDefault(channel,
                (BankMsb: 0, BankLsb: 0, Program: (int?)null));
            _patches[channel] = (state.BankMsb, state.BankLsb, program);
            _lastPatch = (state.BankMsb, state.BankLsb, program);
            return _lastPatch.Value;
        }
    }

    public static void RunSelfTest()
    {
        var tracker = new IncomingPatchTracker();
        tracker.ReceiveController(2, 0, 7);
        tracker.ReceiveController(2, 32, 11);
        var firstPatch = tracker.ReceiveProgramChange(2, 23);
        tracker.ReceiveController(3, 0, 4);
        var secondPatch = tracker.ReceiveProgramChange(3, 19);
        if (firstPatch != (7, 11, 23) || secondPatch != (4, 0, 19) ||
            tracker.LastPatch != (4, 0, 19) ||
            !MidiInputService.TryGetProgramChange(0x000017c2, out var channel, out var program) ||
            channel != 2 || program != 23 ||
            MidiInputService.TryGetProgramChange(0x000017b2, out _, out _))
            throw new InvalidOperationException("Autoteste de captura de timbre MIDI falhou.");
    }
}

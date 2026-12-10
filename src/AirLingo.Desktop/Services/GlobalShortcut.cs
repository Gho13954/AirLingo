using System.Runtime.InteropServices;
using AirLingo.Interface;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace AirLingo.Desktop.Services
{
    public sealed class GlobalShortcut : IGlobalShortcut
    {
        private readonly Window _window;
        private readonly string _name;
        private readonly EventCallback _macCallback;
        private IntPtr _handler;
        private Registration? _current;
        private string? _suspended;
        private static int _nextID = 100;
        private long _lastPressed;
        private bool _disposed;
        private bool _keyHeld;
        public event Action? Pressed;

        public GlobalShortcut(Window window, string name = "截图")
        {
            _window = window;
            _name = name;
            _macCallback = MacEvent;
            if (OperatingSystem.IsWindows()) Win32Properties.AddWndProcHookCallback(window, WindowMessage);
        }

        public IShortcutChange Prepare(string shortcut)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (string.IsNullOrWhiteSpace(shortcut))
                return new Change(() => { _current?.Dispose(); _current = null; _suspended = null; _keyHeld = false; }, null);
            var binding = ShortcutBinding.Parse(shortcut);
            if (_current?.Value == binding.Value) return new Change(null, null);
            var next = Register(binding);
            return new Change(() => { _current?.Dispose(); _current = next; _suspended = null; _keyHeld = false; }, next.Dispose);
        }

        public static IShortcutChange PreparePair(IGlobalShortcut? first, string firstValue, IGlobalShortcut? second, string secondValue)
        {
            if (first is not GlobalShortcut a || second is not GlobalShortcut b || !ReferenceEquals(a._window, b._window))
            {
                var firstChange = first?.Prepare(firstValue);
                try
                {
                    var secondChange = second?.Prepare(secondValue);
                    return new Change(() => { firstChange?.Commit(); secondChange?.Commit(); firstChange?.Dispose(); secondChange?.Dispose(); },
                        () => { secondChange?.Dispose(); firstChange?.Dispose(); });
                }
                catch { firstChange?.Dispose(); throw; }
            }
            ObjectDisposedException.ThrowIf(a._disposed, a);
            ObjectDisposedException.ThrowIf(b._disposed, b);
            var old = new[] { a._current, b._current }.OfType<Registration>().ToArray();
            var reserved = new List<Registration>();
            Registration? Reserve(GlobalShortcut owner, string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return null;
                var binding = ShortcutBinding.Parse(value);
                // Transfer an existing registration when exchanging actions or moving a
                // cleared key to the other action; never unregister working keys early.
                if (old.FirstOrDefault(x => x.Value == binding.Value) is { } existing)
                {
                    if (OperatingSystem.IsMacOS()) owner.EnsureMacHandler();
                    return existing;
                }
                var next = owner.Register(binding); reserved.Add(next); return next;
            }
            try
            {
                var nextA = Reserve(a, firstValue);
                var nextB = Reserve(b, secondValue);
                if (nextA != null && ReferenceEquals(nextA, nextB)) throw new ArgumentException("截图和显示窗口不能使用相同的组合。");
                return new Change(() =>
                {
                    a._current = nextA; b._current = nextB;
                    a._suspended = b._suspended = null;
                    a._keyHeld = b._keyHeld = false;
                    foreach (var previous in old)
                        if (!ReferenceEquals(previous, nextA) && !ReferenceEquals(previous, nextB)) previous.Dispose();
                }, () => { foreach (var item in reserved) item.Dispose(); });
            }
            catch { foreach (var item in reserved) item.Dispose(); throw; }
        }

        public void Suspend()
        {
            if (_suspended != null) return;
            _suspended = _current?.Value;
            _keyHeld = false;
            _current?.Dispose(); _current = null;
        }

        public void Resume()
        {
            if (_disposed || _suspended == null) return;
            string previous = _suspended;
            using var change = Prepare(previous);
            change.Commit();
        }

        private Registration Register(ShortcutBinding binding)
        {
            int id = Interlocked.Increment(ref _nextID);
            KeyModifiers m = binding.Modifiers;
            if (OperatingSystem.IsWindows())
            {
                IntPtr hwnd = _window.TryGetPlatformHandle()?.Handle ?? throw new InvalidOperationException("窗口尚未就绪。");
                uint modifiers = 0x4000u | (m.HasFlag(KeyModifiers.Alt) ? 1u : 0) | (m.HasFlag(KeyModifiers.Control) ? 2u : 0) | (m.HasFlag(KeyModifiers.Shift) ? 4u : 0);
                uint code = binding.Key >= Key.F1 && binding.Key <= Key.F24 ? (uint)(0x70 + binding.Key - Key.F1) :
                    binding.Key >= Key.A && binding.Key <= Key.Z ? (uint)('A' + binding.Key - Key.A) : (uint)('0' + binding.Key - Key.D0);
                if (!RegisterHotKey(hwnd, id, modifiers, code)) throw Conflict();
                return new Registration(binding.Value, id, () => UnregisterHotKey(hwnd, id));
            }
            if (OperatingSystem.IsMacOS())
            {
                EnsureMacHandler();
                uint modifiers = (m.HasFlag(KeyModifiers.Meta) ? 256u : 0) | (m.HasFlag(KeyModifiers.Control) ? 4096u : 0) |
                    (m.HasFlag(KeyModifiers.Shift) ? 512u : 0) | (m.HasFlag(KeyModifiers.Alt) ? 2048u : 0);
                uint code = MacKeys[binding.Key];
                if (RegisterEventHotKey(code, modifiers, new HotKeyID { Signature = 0x4169724C, ID = (uint)id }, GetApplicationEventTarget(), 0, out IntPtr handle) != 0)
                    throw Conflict();
                return new Registration(binding.Value, id, () => UnregisterEventHotKey(handle));
            }
            throw new PlatformNotSupportedException("当前系统暂不支持全局快捷键。");
        }

        private InvalidOperationException Conflict() => new($"{_name}快捷键已被系统或其他程序占用，请换一个组合。");

        private void EnsureMacHandler()
        {
            if (_handler != IntPtr.Zero) return;
            EventType[] types = [new() { Class = 0x6B657962, Kind = 5 }, new() { Class = 0x6B657962, Kind = 6 }];
            if (InstallEventHandler(GetApplicationEventTarget(), _macCallback, 2, types, IntPtr.Zero, out _handler) != 0)
                throw new InvalidOperationException($"无法初始化{_name}快捷键。");
        }

        private IntPtr WindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x0312 && wParam.ToInt32() == _current?.ID) { handled = true; Trigger(); }
            return IntPtr.Zero;
        }

        private int MacEvent(IntPtr handler, IntPtr evt, IntPtr data)
        {
            if (GetEventParameter(evt, 0x2D2D2D2D, 0x686B6964, IntPtr.Zero, (uint)Marshal.SizeOf<HotKeyID>(), IntPtr.Zero, out var id) != 0 || id.Signature != 0x4169724C || id.ID != _current?.ID)
                return -9874; // eventNotHandledErr
            if (GetEventKind(evt) == 6) _keyHeld = false;
            else if (!_keyHeld) { _keyHeld = true; Trigger(); }
            return 0;
        }

        private void Trigger()
        {
            long now = Environment.TickCount64;
            int? id = _current?.ID;
            if (_disposed || id == null || now - _lastPressed < 400) return;
            _lastPressed = now;
            Dispatcher.UIThread.Post(() => { if (!_disposed && _suspended == null && _current?.ID == id) Pressed?.Invoke(); });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _current?.Dispose(); _current = null;
            if (_handler != IntPtr.Zero) { RemoveEventHandler(_handler); _handler = IntPtr.Zero; }
            if (OperatingSystem.IsWindows()) Win32Properties.RemoveWndProcHookCallback(_window, WindowMessage);
        }

        private sealed class Registration(string value, int id, Action unregister) : IDisposable
        {
            public string Value { get; } = value;
            public int ID { get; } = id;
            private bool _disposed;
            public void Dispose() { if (!_disposed) { _disposed = true; unregister(); } }
        }
        private sealed class Change(Action? commit, Action? rollback) : IShortcutChange
        {
            private bool _finished;
            public void Commit() { if (!_finished) { _finished = true; commit?.Invoke(); } }
            public void Dispose() { if (!_finished) { _finished = true; rollback?.Invoke(); } }
        }

        private static readonly Dictionary<Key, uint> MacKeys = new()
        {
            [Key.F1]=122,[Key.F2]=120,[Key.F3]=99,[Key.F4]=118,[Key.F5]=96,[Key.F6]=97,[Key.F7]=98,[Key.F8]=100,[Key.F9]=101,[Key.F10]=109,
            [Key.F11]=103,[Key.F12]=111,[Key.F13]=105,[Key.F14]=107,[Key.F15]=113,[Key.F16]=106,[Key.F17]=64,[Key.F18]=79,[Key.F19]=80,[Key.F20]=90,
            [Key.A]=0,[Key.S]=1,[Key.D]=2,[Key.F]=3,[Key.H]=4,[Key.G]=5,[Key.Z]=6,[Key.X]=7,[Key.C]=8,[Key.V]=9,[Key.B]=11,
            [Key.Q]=12,[Key.W]=13,[Key.E]=14,[Key.R]=15,[Key.Y]=16,[Key.T]=17,[Key.O]=31,[Key.U]=32,[Key.I]=34,[Key.P]=35,
            [Key.L]=37,[Key.J]=38,[Key.K]=40,[Key.N]=45,[Key.M]=46,
            [Key.D1]=18,[Key.D2]=19,[Key.D3]=20,[Key.D4]=21,[Key.D6]=22,[Key.D5]=23,[Key.D9]=25,[Key.D7]=26,[Key.D8]=28,[Key.D0]=29
        };
        private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
        [StructLayout(LayoutKind.Sequential)] private struct HotKeyID { public uint Signature; public uint ID; }
        [StructLayout(LayoutKind.Sequential)] private struct EventType { public uint Class; public uint Kind; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EventCallback(IntPtr handler, IntPtr evt, IntPtr data);
        [DllImport(Carbon)] private static extern IntPtr GetApplicationEventTarget();
        [DllImport(Carbon)] private static extern int InstallEventHandler(IntPtr target, EventCallback callback, uint count, [In] EventType[] types, IntPtr data, out IntPtr handler);
        [DllImport(Carbon)] private static extern uint GetEventKind(IntPtr evt);
        [DllImport(Carbon)] private static extern int RemoveEventHandler(IntPtr handler);
        [DllImport(Carbon)] private static extern int RegisterEventHotKey(uint key, uint modifiers, HotKeyID id, IntPtr target, uint options, out IntPtr handle);
        [DllImport(Carbon)] private static extern int UnregisterEventHotKey(IntPtr handle);
        [DllImport(Carbon)] private static extern int GetEventParameter(IntPtr evt, uint name, uint type, IntPtr actualType, uint size, IntPtr actualSize, out HotKeyID data);
        [DllImport("user32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    }
}

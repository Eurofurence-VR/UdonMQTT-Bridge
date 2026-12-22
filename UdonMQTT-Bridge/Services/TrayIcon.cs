using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using UdonMQTT;
using UdonMQTT_Bridge.Controls;
using UdonMQTT_Bridge.ViewModels;

namespace UdonMQTT_Bridge.Services
{
    /// <summary>
    /// The two computers of a dial-up connection in the notification area while a world is
    /// connected. One screen lights up for lines sent to the world, the other for messages
    /// published by it. Double-click opens the window, right-click shows a menu.
    /// </summary>
    public sealed class TrayIcon : IDisposable
    {
        private const string IconDll = "netshell.dll";
        private const int IconIdle = 206, IconToWorld = 204, IconFromWorld = 205, IconBoth = 202;

        private const int WmCallback = 0x8001;      // WM_APP + 1
        private const int WmLButtonDblClk = 0x0203, WmRButtonUp = 0x0205;
        private const uint NimAdd = 0, NimModify = 1, NimDelete = 2;
        private const uint NifMessage = 1, NifIcon = 2, NifTip = 4;
        private const int MenuOpen = 1, MenuStop = 2;

        private readonly Window _window;
        private readonly MainViewModel _vm;
        private readonly HwndSource _source;
        private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        private readonly DispatcherTimer _timer;
        private readonly Dictionary<int, IntPtr> _icons = new();
        private NotifyIconData _data;
        private bool _visible;
        private long _toWorld, _fromWorld;

        public TrayIcon(Window window, MainViewModel vm)
        {
            _window = window;
            _vm = vm;
            _source = new HwndSource(new HwndSourceParameters("UdonMQTT-Bridge tray") { WindowStyle = 0, Width = 0, Height = 0 });
            _source.AddHook(WndProc);
            foreach (int id in new[] { IconIdle, IconToWorld, IconFromWorld, IconBoth })
                _icons[id] = LoadIcon(id);

            _data = new NotifyIconData
            {
                Size = Marshal.SizeOf<NotifyIconData>(),
                Window = _source.Handle,
                Id = 1,
                Flags = NifMessage | NifIcon | NifTip,
                CallbackMessage = WmCallback,
                Icon = _icons[IconIdle],
                Tip = "",
                Info = "",
                InfoTitle = "",
            };

            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += (_, _) => ShowTraffic();

            _vm.PropertyChanged += OnStateChanged;
            _vm.Debug.PropertyChanged += OnStateChanged;
            Update();
        }

        private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainViewModel.IsRunning)
                or nameof(DebugViewModel.WorldConnected) or nameof(DebugViewModel.MetricsAvailable))
                Update();
        }

        private void Update()
        {
            bool show = _vm.IsRunning && _vm.Debug.MetricsAvailable && _vm.Debug.WorldConnected;
            if (show == _visible) return;
            _visible = show;
            if (show)
            {
                (_toWorld, _fromWorld) = PrometheusMetricsNet.WorldTraffic;
                _data.Icon = _icons[IconIdle];
                _data.Tip = Tip();
                Shell_NotifyIconW(NimAdd, ref _data);
                _timer.Start();
            }
            else
            {
                _timer.Stop();
                Shell_NotifyIconW(NimDelete, ref _data);
            }
        }

        private void ShowTraffic()
        {
            var (toWorld, fromWorld) = PrometheusMetricsNet.WorldTraffic;
            bool to = toWorld != _toWorld, from = fromWorld != _fromWorld;
            (_toWorld, _fromWorld) = (toWorld, fromWorld);

            IntPtr icon = _icons[to && from ? IconBoth : to ? IconToWorld : from ? IconFromWorld : IconIdle];
            if (icon == _data.Icon && !to && !from) return;
            _data.Icon = icon;
            _data.Tip = Tip();
            Shell_NotifyIconW(NimModify, ref _data);
        }

        private string Tip() => $"UdonMQTT Bridge\nWorld connected\nSent: {_toWorld:N0} lines\nReceived: {_fromWorld:N0} messages";

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmCallback)
            {
                handled = true;
                switch ((int)lParam)
                {
                    case WmLButtonDblClk: OpenWindow(); break;
                    case WmRButtonUp:     ShowMenu();   break;
                }
            }
            else if (msg == _taskbarCreated && _visible)
            {
                // Explorer started again and lost all icons
                Shell_NotifyIconW(NimAdd, ref _data);
            }
            return IntPtr.Zero;
        }

        private void OpenWindow()
        {
            if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
            _window.Activate();
        }

        private void ShowMenu()
        {
            IntPtr menu = CreatePopupMenu();
            AppendMenuW(menu, 0, MenuOpen, "&Open");
            AppendMenuW(menu, 0, MenuStop, "&Stop");
            SetMenuDefaultItem(menu, MenuOpen, 0);
            GetCursorPos(out var p);
            // without the foreground the menu stays open when the user clicks elsewhere
            SetForegroundWindow(_source.Handle);
            int choice = TrackPopupMenu(menu, 0x0100 | 0x0002 | 0x0020, p.X, p.Y, 0, _source.Handle, IntPtr.Zero); // RETURNCMD | RIGHTBUTTON | BOTTOMALIGN
            DestroyMenu(menu);
            if (choice == MenuOpen) OpenWindow();
            else if (choice == MenuStop && _vm.StopCommand.CanExecute(null)) _vm.StopCommand.Execute(null);
        }

        private static IntPtr LoadIcon(int id)
        {
            int size = GetSystemMetrics(49); // SM_CXSMICON
            IntPtr icon = WindowsIcon.Load(IconDll, id, size);
            if (icon != IntPtr.Zero) return icon;
            var small = new IntPtr[1];
            ExtractIconExW(Environment.ProcessPath ?? "", 0, null, small, 1);
            return small[0];
        }

        public void Dispose()
        {
            _timer.Stop();
            _vm.PropertyChanged -= OnStateChanged;
            _vm.Debug.PropertyChanged -= OnStateChanged;
            if (_visible) Shell_NotifyIconW(NimDelete, ref _data);
            _visible = false;
            foreach (var icon in _icons.Values) WindowsIcon.Destroy(icon);
            _icons.Clear();
            _source.Dispose();
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NotifyIconData
        {
            public int Size;
            public IntPtr Window;
            public uint Id;
            public uint Flags;
            public int CallbackMessage;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
            public uint State;
            public uint StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
            public uint Version;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
            public uint InfoFlags;
            public Guid Guid;
            public IntPtr BalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point { public int X, Y; }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[] small, uint count);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessageW(string name);
        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool AppendMenuW(IntPtr menu, uint flags, nint id, string text);
        [DllImport("user32.dll")]
        private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
        [DllImport("user32.dll")]
        private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);
    }
}

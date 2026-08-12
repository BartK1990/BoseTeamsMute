using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace BoseTeamsMute
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            // Only one instance at a time.
            using var mutex = new Mutex(true, "BoseTeamsMute_SingleInstance", out bool isNew);
            if (!isNew)
            {
                MessageBox.Show("BoseTeamsMute is already running (check your system tray).",
                    "BoseTeamsMute", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            ApplicationConfiguration.Initialize();
            Application.Run(new TrayAppContext());
        }
    }

    /// <summary>
    /// Runs with no visible window. Lives entirely in the system tray.
    /// Hooks the "Play/Pause" media key (what the Bose QC45's MFB sends on a
    /// single press over Bluetooth) and converts it into Windows' native
    /// Win+Alt+K "toggle call mute" shortcut, which Teams (and Zoom, etc.)
    /// listen to globally - regardless of which window has focus.
    /// </summary>
    public class TrayAppContext : ApplicationContext
    {
        private readonly NotifyIcon _trayIcon;
        private readonly KeyboardHook _hook;
        private bool _muted; // best-effort local tracking, just for the tray tooltip/icon

        public TrayAppContext()
        {
            _trayIcon = new NotifyIcon
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application,
                Visible = true,
                Text = "BoseTeamsMute - listening for MFB (media play/pause)"
            };

            var menu = new ContextMenuStrip();

            var startWithWindows = new ToolStripMenuItem("Start with Windows")
            {
                Checked = StartupManager.IsEnabled,
                CheckOnClick = true
            };
            startWithWindows.CheckedChanged += (_, _) => StartupManager.SetEnabled(startWithWindows.Checked);
            menu.Items.Add(startWithWindows);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => ExitApp());

            _trayIcon.ContextMenuStrip = menu;

            _hook = new KeyboardHook();
            _hook.MediaPlayPausePressed += OnMfbSinglePress;
            _hook.Start();
        }

        private void OnMfbSinglePress()
        {
            _muted = !_muted;
            NativeInput.SendGlobalMuteToggle(); // Win+Alt+K

            _trayIcon.Text = _muted
                ? "BoseTeamsMute - muted (best guess)"
                : "BoseTeamsMute - unmuted (best guess)";

            // Small, non-intrusive confirmation. Comment out if you find it noisy.
            _trayIcon.BalloonTipTitle = "BoseTeamsMute";
            _trayIcon.BalloonTipText = _muted ? "Mute toggled (muted)" : "Mute toggled (unmuted)";
            _trayIcon.ShowBalloonTip(800);
        }

        private void ExitApp()
        {
            _hook.Stop();
            _trayIcon.Visible = false;
            Application.Exit();
        }
    }

    /// <summary>
    /// Low-level, system-wide keyboard hook. Swallows VK_MEDIA_PLAY_PAUSE so it
    /// doesn't ALSO pause/play Spotify or whatever else is listening, then fires
    /// an event. Double/triple MFB presses arrive as VK_MEDIA_NEXT_TRACK /
    /// VK_MEDIA_PREV_TRACK from the headset firmware itself (Bose already does
    /// the multi-press detection on-device), so we don't need our own timing
    /// logic - we just ignore those two keys and let them pass through untouched.
    /// </summary>
    public sealed class KeyboardHook
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int VK_MEDIA_PLAY_PAUSE = 0xB3;

        private LowLevelKeyboardProc? _proc;
        private IntPtr _hookId = IntPtr.Zero;

        public event Action? MediaPlayPausePressed;

        public void Start()
        {
            _proc = HookCallback;
            using var curProcess = System.Diagnostics.Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule!;
            _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc,
                GetModuleHandle(curModule.ModuleName!), 0);

            if (_hookId == IntPtr.Zero)
                throw new InvalidOperationException("Failed to install keyboard hook.");
        }

        public void Stop()
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
            {
                int vkCode = Marshal.ReadInt32(lParam);
                if (vkCode == VK_MEDIA_PLAY_PAUSE)
                {
                    MediaPlayPausePressed?.Invoke();
                    return 1; // swallow - don't pass to other apps
                }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
    }

    /// <summary>
    /// Simulates the Win+Alt+K global "toggle call mute" shortcut that Teams
    /// (new client) and several other calling apps register with Windows.
    /// </summary>
    public static class NativeInput
    {
        private const ushort VK_LWIN = 0x5B;
        private const ushort VK_MENU = 0x12; // Alt
        private const ushort VK_K = 0x4B;

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        // Must include mi/hi, not just ki: the real Win32 INPUT union's size is
        // driven by MOUSEINPUT (its largest member). Omitting them undersizes
        // this struct vs. the native one, so the cbSize passed to SendInput
        // won't match and the call is rejected outright (ERROR_INVALID_PARAMETER).
        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        public static void SendGlobalMuteToggle()
        {
            INPUT Down(ushort vk) => new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = 0 } }
            };
            INPUT Up(ushort vk) => new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP } }
            };

            var inputs = new[]
            {
                Down(VK_LWIN), Down(VK_MENU), Down(VK_K),
                Up(VK_K), Up(VK_MENU), Up(VK_LWIN)
            };

            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
    }

    /// <summary>
    /// Adds/removes a "run at Windows startup" entry via the standard
    /// HKCU\...\Run registry key. No admin rights required.
    /// </summary>
    public static class StartupManager
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "BoseTeamsMute";

        public static bool IsEnabled
        {
            get
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
                return key?.GetValue(ValueName) != null;
            }
        }

        public static void SetEnabled(bool enabled)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true)
                             ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled)
            {
                string exePath = Application.ExecutablePath;
                key!.SetValue(ValueName, $"\"{exePath}\"");
            }
            else
            {
                key!.DeleteValue(ValueName, false);
            }
        }
    }
}

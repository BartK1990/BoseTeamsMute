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

            // Lets you confirm the Win+Alt+K injection works at all, independent
            // of whether the headset/Bluetooth stack is delivering the MFB press.
            menu.Items.Add("Simulate MFB press (test)", null, (_, _) => OnMfbSinglePress());
            menu.Items.Add("Open debug log", null, (_, _) => OpenDebugLog());

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (_, _) => ExitApp());

            _trayIcon.ContextMenuStrip = menu;

            Log.Write("=== BoseTeamsMute starting ===");

            _hook = new KeyboardHook();
            _hook.MediaPlayPausePressed += OnMfbSinglePress;
            try
            {
                _hook.Start();
                Log.Write("Keyboard hook installed.");
            }
            catch (Exception ex)
            {
                Log.Write($"Keyboard hook FAILED to install: {ex}");
                MessageBox.Show(
                    "BoseTeamsMute could not install its keyboard hook, so it won't be able " +
                    "to react to the MFB button. See the debug log for details.",
                    "BoseTeamsMute", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static void OpenDebugLog()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Log.FilePath)!);
                if (!File.Exists(Log.FilePath))
                    File.WriteAllText(Log.FilePath, string.Empty);

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = Log.FilePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Couldn't open the log file:\n{Log.FilePath}\n\n{ex.Message}",
                    "BoseTeamsMute", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnMfbSinglePress()
        {
            Log.Write("MFB single-press handled -> sending Win+Alt+K.");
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
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int VK_MEDIA_PLAY_PAUSE = 0xB3;

        // Whitelist of "special" VKs worth logging for diagnosing what the
        // headset is actually sending. Deliberately does NOT include normal
        // keys - this must never behave like a keylogger.
        private static readonly HashSet<int> DiagnosticVks = new()
        {
            0xAD, // VK_VOLUME_MUTE
            0xAE, // VK_VOLUME_DOWN
            0xAF, // VK_VOLUME_UP
            0xB0, // VK_MEDIA_NEXT_TRACK
            0xB1, // VK_MEDIA_PREV_TRACK
            0xB2, // VK_MEDIA_STOP
            0xB3, // VK_MEDIA_PLAY_PAUSE
            0xB5, // VK_LAUNCH_MEDIA_SELECT
        };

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
            if (nCode >= 0)
            {
                bool isDown = wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN;
                bool isUp = wParam == (IntPtr)WM_KEYUP || wParam == (IntPtr)WM_SYSKEYUP;

                if (isDown || isUp)
                {
                    int vkCode = Marshal.ReadInt32(lParam);

                    if (DiagnosticVks.Contains(vkCode))
                        Log.Write($"Hook saw VK 0x{vkCode:X2} ({(isDown ? "down" : "up")}).");

                    if (vkCode == VK_MEDIA_PLAY_PAUSE)
                    {
                        if (isDown)
                            MediaPlayPausePressed?.Invoke();
                        return 1; // swallow both down and up - don't pass to other apps
                    }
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
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint MAPVK_VK_TO_VSC = 0;

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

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
            // Fill in real hardware scan codes (and mark Win as an extended
            // key) rather than leaving wScan at 0, the same way AutoHotkey's
            // Send does. Some global-hotkey listeners key off the scan code
            // in the input packet, not just the virtual-key code, so a
            // scan-code-less SendInput can look like a real Win+Alt+K to some
            // apps but be silently ignored by others.
            INPUT Make(ushort vk, bool keyUp)
            {
                bool extended = vk == VK_LWIN;
                uint flags = keyUp ? KEYEVENTF_KEYUP : 0;
                if (extended) flags |= KEYEVENTF_EXTENDEDKEY;

                return new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = vk,
                            wScan = (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC),
                            dwFlags = flags
                        }
                    }
                };
            }

            var inputs = new[]
            {
                Make(VK_LWIN, false), Make(VK_MENU, false), Make(VK_K, false),
                Make(VK_K, true), Make(VK_MENU, true), Make(VK_LWIN, true)
            };

            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
            if (sent != inputs.Length)
            {
                int err = Marshal.GetLastWin32Error();
                Log.Write($"SendInput only accepted {sent}/{inputs.Length} events. GetLastError={err}");
            }
            else
            {
                Log.Write("SendInput: Win+Alt+K sent successfully.");
            }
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

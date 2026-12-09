using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace imgsaver
{
    /// <summary>
    /// Installs a low-level keyboard hook on a dedicated background STA message-loop thread
    /// so that heavy or modal WPF UI-thread work never stalls system-wide keyboard input.
    /// </summary>
    public class GlobalHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const uint WM_QUIT = 0x0012;

        private readonly LowLevelKeyboardProc _proc;
        private IntPtr _hookID = IntPtr.Zero;
        private Thread? _hookThread;
        private uint _hookThreadId;
        private int _disposed;
        private readonly ManualResetEventSlim _readyEvent = new(false);

        // Event triggered when a key is pressed
        public event Action<Keys>? OnKeyPressed;

        public GlobalHook()
        {
            _proc = HookCallback;
            _hookThread = new Thread(RunHookLoop)
            {
                IsBackground = true,
                Name = "GlobalKeyboardHookThread"
            };
            _hookThread.SetApartmentState(ApartmentState.STA);
            _hookThread.Start();
            _readyEvent.Wait(TimeSpan.FromSeconds(2));
        }

        private void RunHookLoop()
        {
            try
            {
                _hookThreadId = GetCurrentThreadId();
                _hookID = SetHook(_proc);
                _readyEvent.Set();

                if (_hookID != IntPtr.Zero)
                {
                    Application.Run();
                }
            }
            catch
            {
                _readyEvent.Set();
            }
            finally
            {
                if (_hookID != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hookID);
                    _hookID = IntPtr.Zero;
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try
            {
                if (_hookThreadId != 0)
                {
                    PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
                }

                if (_hookThread != null && _hookThread.IsAlive && Thread.CurrentThread != _hookThread)
                {
                    _hookThread.Join(500);
                }
            }
            catch { }
            finally
            {
                _readyEvent.Dispose();
            }
        }

        private IntPtr SetHook(LowLevelKeyboardProc proc)
        {
            return SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam == (IntPtr)WM_KEYDOWN)
            {
                try
                {
                    var hookStruct = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

                    // Ignore our own internal keystrokes to prevent double typing/feedback loops
                    if (hookStruct.dwExtraInfo == InputSimulator.ExtraInfoMagic)
                    {
                        return CallNextHookEx(_hookID, nCode, wParam, lParam);
                    }

                    // Send pressed key to subscribers without blocking the hook callback
                    OnKeyPressed?.Invoke((Keys)hookStruct.vkCode);
                }
                catch { }
            }
            return CallNextHookEx(_hookID, nCode, wParam, lParam);
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);
    }
}
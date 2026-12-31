using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DisableRightClick
{
    internal enum RightClick
    {
        Off = 0,
        On = 1,
        Default = 2,
    }
    internal static class Program
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_RBUTTONDBLCLK = 0x0206;

        private const string PolicySubKey = @"Software\Policies\CustomMouse";
        private const string PolicyValueName = "DisableRightClick"; // 1 = On, 0 = Off , 2/missing = Default

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        private static readonly LowLevelMouseProc HookCallbackDelegate = HookCallback;
        private static IntPtr _hookId = IntPtr.Zero;
        private static volatile bool _blockEnabled = false;
        private static System.Windows.Forms.Timer _timer;

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            string mutexName = @"Global\DisableRightClickWatcher_" + Environment.UserName;

            using (var mutex = new Mutex(true, mutexName, out createdNew))
            {
                if (!createdNew)
                    return;

                try
                {
                    RightClick initialState = GetDesiredState();


                    switch (initialState)
                    {
                        case RightClick.Default:
                            return;
                        case RightClick.On:
                            InstallHook();
                            _blockEnabled = true;
                            break;
                        case RightClick.Off:
                        default:
                            break;
                    }

                    _timer = new System.Windows.Forms.Timer();
                    _timer.Interval = 2000;
                    _timer.Tick += OnTimerTick;
                    _timer.Start();

                    Application.Run();
                }
                catch (Exception ex)
                {
                    LogError(ex);
                }
                finally
                {
                    _blockEnabled = false;
                    RemoveHook();

                    if (_timer != null)
                    {
                        _timer.Stop();
                        _timer.Dispose();
                    }

                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }

        private static void OnTimerTick(object sender, EventArgs e)
        {
            try
            {
                RightClick state = GetDesiredState();
                switch (state)
                {
                    case RightClick.On:
                        InstallHook();
                        _blockEnabled = true;
                        break;

                    case RightClick.Off:
                        InstallHook();
                        _blockEnabled = false;
                        break;

                    case RightClick.Default:
                    default:
                        _blockEnabled = false;
                        RemoveHook();
                        if (_timer != null) _timer.Stop();
                        Application.ExitThread();
                        break;
                }
            }
            catch (Exception ex)
            {
                LogError(ex);
            }
        }

        private static RightClick GetDesiredState()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(PolicySubKey, false))
            {
                if (key == null)
                    return RightClick.Default;

                object val = key.GetValue(PolicyValueName, null);
                if (val == null)
                    return RightClick.Default;

                try
                {
                    return (RightClick)Convert.ToInt32(val);
                }
                catch
                {
                    return RightClick.Default;
                }
            }
        }

        private static void InstallHook()
        {
            if (_hookId != IntPtr.Zero)
                return;

            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr hMod = GetModuleHandle(curModule.ModuleName);
                _hookId = SetWindowsHookEx(WH_MOUSE_LL, HookCallbackDelegate, hMod, 0);
                if (_hookId == IntPtr.Zero)
                {
                    throw new InvalidOperationException("SetWindowsHookEx failed. Win32Error=" + Marshal.GetLastWin32Error());
                }
            }
        }

        private static void RemoveHook()
        {
            if (_hookId == IntPtr.Zero)
                return;

            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _blockEnabled)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP || msg == WM_RBUTTONDBLCLK)
                {
                    return (IntPtr)1;
                }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private static void LogError(Exception ex)
        {
            try
            {
                string logPath = Path.Combine(Path.GetTempPath(), "DisableRightClick.err");
                File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + ex + Environment.NewLine);
            }
            catch { }
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
    }
}
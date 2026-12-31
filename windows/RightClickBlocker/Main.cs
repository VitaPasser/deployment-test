using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

/*
    Служба, створеная системою, запускає в кожному користувачі свою 
    копію з ключем --hook, теж під власністью SYSTEM. Копії тримають
    хук миші.
*/
class RcBlock : ServiceBase
{
    static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--hook") Hook.Run(int.Parse(args[1]), args[2]);
        else ServiceBase.Run(new RcBlock());
    }

    readonly Dictionary<int, Process> children = new Dictionary<int, Process>();
    readonly object sync = new object();
    Timer timer;
    bool stopping;

    RcBlock() { ServiceName = "RcBlock"; }

    protected override void OnStart(string[] args)
    {
        timer = new Timer(Supervise, null, 0, 2000);
    }

    protected override void OnStop()
    {
        lock (sync)
        {
            stopping = true;
            timer.Dispose();
            foreach (Process p in children.Values)
            {
                try { p.Kill(); } catch (Exception) { }
            }
        }
    }

    void Supervise(object state)
    {
        lock (sync)
        {
            if (stopping) return;
            try
            {
                foreach (KeyValuePair<int, string> user in Native.UserSessions())
                {
                    int session = user.Key;
                    Process p;
                    if (children.TryGetValue(session, out p) && !p.HasExited) continue;
                    children[session] = Native.StartInSession(session, user.Value);
                }
            }
            catch (Exception e)
            {
                EventLog.WriteEntry(e.ToString(), EventLogEntryType.Error);
            }
        }
    }
}

static class Hook
{
    const string PolicyKey = @"SOFTWARE\Policies\RcBlock";
    const int WH_MOUSE_LL = 14, SM_SWAPBUTTON = 23;
    const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202;
    const int WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205;

    static volatile bool enabled;
    static string sid;
    static HookProc proc = Callback; // for GC not throw

    public static void Run(int parentPid, string userSid)
    {
        sid = userSid;
        Thread watch = new Thread(delegate ()
        {
            try { Process.GetProcessById(parentPid).WaitForExit(); } catch (Exception) { }
            Environment.Exit(0);
        });
        watch.IsBackground = true;
        watch.Start();

        Timer t = new Timer(delegate { enabled = ReadPolicy(); }, null, 0, 2000);

        if (SetWindowsHookEx(WH_MOUSE_LL, proc, GetModuleHandle(null), 0) == IntPtr.Zero)
            Environment.Exit(1);

        MSG msg;
        while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { }
        GC.KeepAlive(t);
    }

    static bool ReadPolicy()
    {
        try
        {
            using (RegistryKey key = Registry.Users.OpenSubKey(sid + "\\" + PolicyKey))
            {
                return key != null && Convert.ToInt32(key.GetValue("Enabled", 0)) == 1;
            }
        }
        catch (Exception) { return false; }
    }

    static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && enabled)
        {
            bool swapped = GetSystemMetrics(SM_SWAPBUTTON) != 0;
            int m = wParam.ToInt32();
            int down = swapped ? WM_LBUTTONDOWN : WM_RBUTTONDOWN;
            int up = swapped ? WM_LBUTTONUP : WM_RBUTTONUP;
            if (m == down || m == up) return (IntPtr)1;
        }
        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd; public uint message; public IntPtr wParam, lParam;
        public uint time; public int x, y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint threadId);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string name);
}

static class Native
{
    public static Dictionary<int, string> UserSessions()
    {
        Dictionary<int, string> result = new Dictionary<int, string>();
        IntPtr list; int count;
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out list, out count)) return result;

        int size = Marshal.SizeOf(typeof(WTS_SESSION_INFO));
        for (int i = 0; i < count; i++)
        {
            WTS_SESSION_INFO s = (WTS_SESSION_INFO)Marshal.PtrToStructure(
                new IntPtr(list.ToInt64() + i * size), typeof(WTS_SESSION_INFO));
            IntPtr token;
            if (s.SessionId != 0 && WTSQueryUserToken(s.SessionId, out token))
            {
                using (WindowsIdentity id = new WindowsIdentity(token))
                {
                    result[s.SessionId] = id.User.Value;
                }
                CloseHandle(token);
            }
        }
        WTSFreeMemory(list);
        return result;
    }

    public static Process StartInSession(int session, string sid)
    {
        IntPtr own = IntPtr.Zero, token = IntPtr.Zero;
        try
        {
            // TOKEN_ALL_ACCESS
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0xF01FF, out own)) Fail();
            // SecurityImpersonation = 2, TokenPrimary = 1
            if (!DuplicateTokenEx(own, 0xF01FF, IntPtr.Zero, 2, 1, out token)) Fail();
            // TokenSessionId = 12
            if (!SetTokenInformation(token, 12, ref session, 4)) Fail();

            STARTUPINFO si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            si.lpDesktop = @"winsta0\default";

            string exe = Process.GetCurrentProcess().MainModule.FileName;
            string cmd = "\"" + exe + "\" --hook " + Process.GetCurrentProcess().Id + " " + sid;

            PROCESS_INFORMATION pi;
            // CREATE_NO_WINDOW
            if (!CreateProcessAsUser(token, exe, cmd, IntPtr.Zero, IntPtr.Zero, false,
                    0x08000000, IntPtr.Zero, null, ref si, out pi)) Fail();

            Process child = Process.GetProcessById(pi.dwProcessId);
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return child;
        }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
            if (own != IntPtr.Zero) CloseHandle(own);
        }
    }

    static void Fail()
    {
        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WTS_SESSION_INFO { public int SessionId; public IntPtr Station; public int State; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr info, out int count);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSQueryUserToken(int session, out IntPtr token);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attrs, int level, int type, out IntPtr newToken);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool SetTokenInformation(IntPtr token, int cls, ref int info, int length);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessAsUser(IntPtr token, string app, string cmd, IntPtr procAttrs,
        IntPtr threadAttrs, bool inherit, uint flags, IntPtr env, string dir,
        ref STARTUPINFO si, out PROCESS_INFORMATION pi);
}
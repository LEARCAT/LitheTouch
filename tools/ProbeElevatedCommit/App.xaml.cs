using System.Runtime.InteropServices;
using System.Windows;

namespace ProbeElevatedCommit;

/// <summary>
/// 受控实测：以管理员权限模拟手写板上屏（写剪贴板 + Ctrl+V / SendInput Unicode）
/// 到美团收银备注框，并把每一步写日志，验证 UIPI 提权后能否注入。
/// </summary>
public partial class App : System.Windows.Application
{
    private const string LogPath = @"C:\Users\learc\WorkBuddy\2026-12-14-00-24-23\probe-commit.log";

    [DllImport("user32.dll")] static extern IntPtr FindWindow(string cls, string? title);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint f, IntPtr e);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
    [DllImport("shell32.dll")] static extern bool IsUserAnAdmin();

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT
    {
        public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo;
    }
    [StructLayout(LayoutKind.Sequential)] struct INPUT
    {
        public uint type; public KEYBDINPUT ki;
    }

    static void Log(string s) => System.IO.File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {s}\n");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0 && e.Args[0] == "deploy")
        {
            DeployHelper.Run();
            Shutdown();
            return;
        }

        if (e.Args.Length > 0 && e.Args[0] == "click")
        {
            ElevatedClick.Run();
            Shutdown();
            return;
        }

        if (e.Args.Length > 0 && e.Args[0] == "uia")
        {
            FindEdit.Run();
            Shutdown();
            return;
        }

        if (e.Args.Length > 0 && e.Args[0] == "memtest")
        {
            MemorySpotTest.Run();
            Shutdown();
            return;
        }

        if (e.Args.Length > 0 && e.Args[0] == "probeedit")
        {
            ProbeEditAt.Run();
            Shutdown();
            return;
        }

        if (e.Args.Length > 0 && e.Args[0] == "speedtest")
        {
            SpeedTest.Run();
            Shutdown();
            return;
        }

        System.IO.File.WriteAllText(LogPath, "");
        Log($"started pid={GetCurrentProcessId()} isAdmin={IsUserAnAdmin()}");

        try
        {
            RunTest();
        }
        catch (Exception ex)
        {
            Log("EXCEPTION " + ex);
        }
        Shutdown();
    }

    private void RunTest()
    {
        var meituan = FindWindow("SunAwtFrame", "美团收银-智能版");
        Log($"meituan hwnd={meituan}");
        if (meituan == IntPtr.Zero) { Log("NO_MEITUAN"); return; }

        ShowWindow(meituan, 9);
        SetForegroundWindow(meituan);
        System.Threading.Thread.Sleep(400);
        Log($"foreground={GetForegroundWindow()} (meituan={meituan})");

        // 点击左下角备注框
        SetCursorPos(360, 994);
        System.Threading.Thread.Sleep(100);
        mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);
        mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);
        System.Threading.Thread.Sleep(300);
        Log("clicked remark box at (360,994)");

        // —— 测法 A：剪贴板 + Ctrl+V ——
        const string markA = "ZZADMCTRLV";
        System.Windows.Clipboard.SetText(markA);
        Log("clipboard set to " + markA);
        keybd_event(0x11, 0, 0, IntPtr.Zero);   // Ctrl down
        keybd_event(0x56, 0, 0, IntPtr.Zero);   // V down
        keybd_event(0x56, 0, 2, IntPtr.Zero);   // V up
        keybd_event(0x11, 0, 2, IntPtr.Zero);   // Ctrl up
        System.Threading.Thread.Sleep(600);
        Capture("probe-commit-ctrlv-admin");
        Log("method A Ctrl+V done");

        // 清理 A
        for (var i = 0; i < markA.Length; i++)
        {
            keybd_event(0x08, 0, 0, IntPtr.Zero); keybd_event(0x08, 0, 2, IntPtr.Zero);
        }

        // —— 测法 B：SendInput Unicode（模拟手写板真实上屏通道）——
        const string markB = "ZZADMUNICODE";
        var inputs = new INPUT[markB.Length * 2];
        for (var i = 0; i < markB.Length; i++)
        {
            inputs[i * 2] = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = 0, wScan = markB[i], dwFlags = 4 } }; // KEYEVENTF_UNICODE
            inputs[i * 2 + 1] = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = 0, wScan = markB[i], dwFlags = 4 | 2 } };
        }
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        System.Threading.Thread.Sleep(600);
        Capture("probe-commit-unicode-admin");
        Log($"method B SendInput Unicode sent={sent}/{inputs.Length}");

        // 清理 B
        for (var i = 0; i < markB.Length; i++)
        {
            keybd_event(0x08, 0, 0, IntPtr.Zero); keybd_event(0x08, 0, 2, IntPtr.Zero);
        }
        Log("done");
    }

    private static void Capture(string name)
    {
        var bounds = System.Windows.Forms.SystemInformation.VirtualScreen;
        using var bmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
        bmp.Save($@"C:\Users\learc\WorkBuddy\2026-12-14-00-24-23\{name}.png", System.Drawing.Imaging.ImageFormat.Png);
    }
}

using System.Diagnostics;

namespace ProbeElevatedCommit;

/// <summary>管理员权限下的部署助手：停止旧进程 → 覆盖 exe → 重启。</summary>
public static class DeployHelper
{
    private const string LogPath = @"C:\Users\learc\WorkBuddy\2026-12-14-00-24-23\deploy-helper.log";
    private const string Src = @"E:\LitheTouch\artifacts\publish\HandwritingIme.exe";
    private const string Dst = @"E:\LitheTouch\LitheTouch.exe";

    public static void Run()
    {
        System.IO.File.WriteAllText(LogPath, "");
        Log($"isAdmin={new System.Security.Principal.WindowsPrincipal(
            System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(
            System.Security.Principal.WindowsBuiltInRole.Administrator)}");
        try
        {
            foreach (var p in Process.GetProcessesByName("LitheTouch"))
            {
                Log($"killing pid={p.Id}");
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
            }
            // 清理卡在 UIA 遍历里的旧测试进程（自身除外）。
            foreach (var p in Process.GetProcessesByName("ProbeElevatedCommit"))
            {
                if (p.Id == Environment.ProcessId) continue;
                Log($"killing stale probe pid={p.Id}");
                try { p.Kill(true); } catch { }
            }
            System.Threading.Thread.Sleep(500);
            System.IO.File.Copy(Src, Dst, overwrite: true);
            var md5 = System.Security.Cryptography.MD5.HashData(System.IO.File.ReadAllBytes(Dst));
            Log("copied. md5=" + BitConverter.ToString(md5).Replace("-", ""));
            Process.Start(new ProcessStartInfo(Dst) { UseShellExecute = true });
            Log("started new LitheTouch");
        }
        catch (Exception ex)
        {
            Log("EXCEPTION " + ex);
        }
    }

    private static void Log(string s) =>
        System.IO.File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss}] {s}\n");
}

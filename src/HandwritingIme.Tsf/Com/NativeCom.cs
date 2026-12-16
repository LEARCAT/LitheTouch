using System.Runtime.InteropServices;

namespace HandwritingIme.Tsf.Com;

/// <summary>
/// 直接读 COM vtable 调用系统接口。
/// TSF 宿主进程里走普通 RCW 出站封送偶尔会触发 CLR 内部错误；这里只取需要的方法槽位，
/// 把风险限制在我们明确声明过的几个原生签名上。
/// </summary>
internal static class NativeCom
{
    public static int QueryInterface(IntPtr unknown, Guid iid, out IntPtr interfacePtr)
        => Marshal.QueryInterface(unknown, ref iid, out interfacePtr);

    /// <param name="index">从 0 开始的自有方法序号，不包含 IUnknown 三个槽位。</param>
    public static T GetMethod<T>(IntPtr instance, int index) where T : Delegate
    {
        if (instance == IntPtr.Zero)
        {
            throw new ArgumentNullException(nameof(instance));
        }

        var vtable = Marshal.ReadIntPtr(instance);
        var function = Marshal.ReadIntPtr(vtable, IntPtr.Size * (3 + index));
        if (function == IntPtr.Zero)
        {
            throw new InvalidOperationException($"COM vtable 槽位 {index} 为空。");
        }

        return Marshal.GetDelegateForFunctionPointer<T>(function);
    }
}

using System.Reflection;
using System.Runtime.InteropServices;
using HandwritingIme.Tsf.Com;
using HandwritingIme.Tsf.TextService;
using Microsoft.Win32;

namespace HandwritingIme.Tsf.Registration;

/// <summary>
/// TSF 文本服务注册：把 net48 程序集按 regasm /codebase 方式注册为 COM 类
/// （InprocServer32 = mscoree.dll，Class/AssemblyName/CodeBase 指向本 DLL），
/// 随后注册 TSF 文本服务和语言 profile。
/// 写 HKLM 与注册 TSF profile 需要管理员权限。
/// </summary>
public sealed class TsfRegistrar
{
    private readonly string _assemblyPath;
    private readonly string _description;

    public TsfRegistrar(string assemblyPath, string description = "轻格手写")
    {
        _assemblyPath = assemblyPath ?? throw new ArgumentNullException(nameof(assemblyPath));
        _description = description ?? throw new ArgumentNullException(nameof(description));
    }

    public static Guid TextServiceClsid => TsfGuids.TextServiceClsid;

    public static Guid ProfileGuid => TsfGuids.TextServiceProfile;

    public bool IsComClassRegistered
        => Registry.ClassesRoot.OpenSubKey($@"CLSID\{TsfGuids.TextServiceClsidRegistry}\InprocServer32") is not null;

    public bool IsProfileRegistered
        => Registry.LocalMachine.OpenSubKey(ProfileRegistryPath) is not null;

    private static string ProfileRegistryPath
        => $@"SOFTWARE\Microsoft\CTF\TIP\{TsfGuids.TextServiceClsidRegistry}\LanguageProfile\0x{TsfGuids.LangIdZhCn:X8}\{TsfGuids.TextServiceProfileRegistry}";

    public void Register()
    {
        RunOnStaThread(() =>
        {
            RegisterComClass();
            RegisterTsfProfile();
            RegisterKeyboardCategory();
        });
    }

    public void Unregister()
    {
        RunOnStaThread(() =>
        {
            UnregisterKeyboardCategory();
            UnregisterTsfProfile();
            UnregisterComClass();
        });
    }

    /// <summary>TSF Profiles 对象是 Apartment 线程模型，必须在 STA 线程上调用。</summary>
    private static void RunOnStaThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        {
            IsBackground = false,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            throw failure;
        }
    }

    private void RegisterComClass()
    {
        if (!File.Exists(_assemblyPath))
        {
            throw new FileNotFoundException("找不到 HandwritingIme.Tsf.dll，无法注册 COM 类。", _assemblyPath);
        }

        var assemblyName = AssemblyName.GetAssemblyName(_assemblyPath);
        var assemblyVersion = assemblyName.Version?.ToString() ?? "0.0.0.0";
        var codeBase = new Uri(Path.GetFullPath(_assemblyPath)).AbsoluteUri;

        // AnyCPU 程序集要同时供 32/64 位进程里的 TSF 宿主加载，注册表两个视图都要写。
        RegisterComClassView(RegistryView.Registry32, assemblyName.FullName, assemblyVersion, codeBase);
        RegisterComClassView(RegistryView.Registry64, assemblyName.FullName, assemblyVersion, codeBase);
    }

    private void RegisterComClassView(RegistryView view, string assemblyFullName, string assemblyVersion, string codeBase)
    {
        try
        {
            using var classes = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
            using var clsid = classes.CreateSubKey($@"CLSID\{TsfGuids.TextServiceClsidRegistry}");
            clsid.SetValue(null, _description);

            using var inproc = clsid.CreateSubKey("InprocServer32");
            // .NET Framework 进程内 COM 统一由 mscoree.dll 承载。
            var systemDirectory = view == RegistryView.Registry32
                ? Environment.GetFolderPath(Environment.SpecialFolder.SystemX86)
                : Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (string.IsNullOrEmpty(systemDirectory))
            {
                systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
            }

            inproc.SetValue(null, Path.Combine(systemDirectory, "mscoree.dll"));
            inproc.SetValue("ThreadingModel", "Both");
            inproc.SetValue("Class", typeof(LitheTouchTextService).FullName);
            inproc.SetValue("AssemblyName", assemblyFullName);
            inproc.SetValue("RuntimeVersion", "v4.0.30319");
            inproc.SetValue("CodeBase", codeBase);

            using var versionKey = inproc.CreateSubKey(assemblyVersion);
            versionKey.SetValue("Class", typeof(LitheTouchTextService).FullName);
            versionKey.SetValue("AssemblyName", assemblyFullName);
            versionKey.SetValue("RuntimeVersion", "v4.0.30319");
            versionKey.SetValue("CodeBase", codeBase);
        }
        catch (Exception ex)
        {
            // 32 位系统没有 Registry64 视图，属正常情况；其它失败交由上层 status 检查暴露。
            TsfLog.Write("RegisterComClassView", $"view={view}: {ex.Message}");
        }
    }

    private static void UnregisterComClass()
    {
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            try
            {
                using var classes = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
                classes.DeleteSubKeyTree($@"CLSID\{TsfGuids.TextServiceClsidRegistry}", false);
            }
            catch (Exception ex)
            {
                TsfLog.Write("UnregisterComClass", $"view={view}: {ex.Message}");
            }
        }
    }

    private void RegisterTsfProfile()
    {
        var profiles = CreateProfiles();
        var pClsid = IntPtr.Zero;
        var pProfile = IntPtr.Zero;
        var pDescription = IntPtr.Zero;
        try
        {
            pClsid = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
            Marshal.StructureToPtr(TsfGuids.TextServiceClsid, pClsid, false);
            pProfile = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
            Marshal.StructureToPtr(TsfGuids.TextServiceProfile, pProfile, false);
            pDescription = Marshal.StringToHGlobalUni(_description);

            Check(profiles.Register(pClsid), "ITfInputProcessorProfiles.Register");
            Check(
                profiles.AddLanguageProfile(
                    pClsid,
                    TsfGuids.LangIdZhCn,
                    pProfile,
                    pDescription,
                    -1,
                    IntPtr.Zero,
                    -1,
                    0),
                "ITfInputProcessorProfiles.AddLanguageProfile");

            // AddLanguageProfile 不保证写 Enable；缺值时语言列表可能不显示本输入法。
            using var key = Registry.LocalMachine.CreateSubKey(ProfileRegistryPath);
            key.SetValue("Enable", 1, RegistryValueKind.DWord);
        }
        finally
        {
            if (pDescription != IntPtr.Zero) Marshal.FreeHGlobal(pDescription);
            if (pProfile != IntPtr.Zero) Marshal.FreeHGlobal(pProfile);
            if (pClsid != IntPtr.Zero) Marshal.FreeHGlobal(pClsid);
            Marshal.ReleaseComObject(profiles);
        }
    }

    private static void UnregisterTsfProfile()
    {
        var profiles = CreateProfiles();
        var pClsid = IntPtr.Zero;
        try
        {
            pClsid = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
            Marshal.StructureToPtr(TsfGuids.TextServiceClsid, pClsid, false);

            var hr = profiles.Unregister(pClsid);
            // 未注册过时忽略；其它失败也只记录，不阻断 COM 类清理。
            TsfLog.Write("UnregisterTsfProfile", $"Unregister hr=0x{hr:X8}");
        }
        finally
        {
            if (pClsid != IntPtr.Zero) Marshal.FreeHGlobal(pClsid);
            Marshal.ReleaseComObject(profiles);
        }

        try
        {
            Registry.LocalMachine.DeleteSubKeyTree(ProfileRegistryPath, false);
        }
        catch (Exception ex)
        {
            TsfLog.Write("UnregisterTsfProfile", $"清理 profile 注册表失败：{ex.Message}");
        }
    }

    private static void RegisterKeyboardCategory()
    {
        var categoryManager = CreateCategoryManager();
        var pClsid = IntPtr.Zero;
        var pCategory = IntPtr.Zero;
        try
        {
            pClsid = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
            Marshal.StructureToPtr(TsfGuids.TextServiceClsid, pClsid, false);
            pCategory = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
            Marshal.StructureToPtr(TsfGuids.GUID_TFCAT_TIP_KEYBOARD, pCategory, false);

            var hr = categoryManager.RegisterCategory(pClsid, pCategory, pClsid);
            TsfLog.Write("RegisterKeyboardCategory", $"hr=0x{hr:X8}");
            Check(hr, "ITfCategoryMgr.RegisterCategory");
        }
        finally
        {
            if (pCategory != IntPtr.Zero) Marshal.FreeHGlobal(pCategory);
            if (pClsid != IntPtr.Zero) Marshal.FreeHGlobal(pClsid);
            Marshal.ReleaseComObject(categoryManager);
        }
    }

    private static void UnregisterKeyboardCategory()
    {
        ITfCategoryMgr categoryManager;
        try
        {
            categoryManager = CreateCategoryManager();
        }
        catch (Exception ex)
        {
            TsfLog.Write("UnregisterKeyboardCategory", $"跳过：{ex.Message}");
            return;
        }

        var pClsid = IntPtr.Zero;
        var pCategory = IntPtr.Zero;
        try
        {
            pClsid = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
            Marshal.StructureToPtr(TsfGuids.TextServiceClsid, pClsid, false);
            pCategory = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
            Marshal.StructureToPtr(TsfGuids.GUID_TFCAT_TIP_KEYBOARD, pCategory, false);
            var hr = categoryManager.UnregisterCategory(pClsid, pCategory, pClsid);
            TsfLog.Write("UnregisterKeyboardCategory", $"hr=0x{hr:X8}");
        }
        finally
        {
            if (pCategory != IntPtr.Zero) Marshal.FreeHGlobal(pCategory);
            if (pClsid != IntPtr.Zero) Marshal.FreeHGlobal(pClsid);
            Marshal.ReleaseComObject(categoryManager);
        }
    }

    private static ITfInputProcessorProfiles CreateProfiles()
    {
        var hrInit = CoInitializeEx(IntPtr.Zero, 0); // COINIT_APARTMENTTHREADED
        TsfLog.Write("CreateProfiles", $"CoInitializeEx hr=0x{hrInit:X8}");

        var clsid = TsfGuids.CLSID_TF_InputProcessorProfiles;
        var iid = TsfGuids.IID_ITfInputProcessorProfiles;
        var hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out var ptr);
        Check(hr, "CoCreateInstance(TF_InputProcessorProfiles)");

        return (ITfInputProcessorProfiles)Marshal.GetObjectForIUnknown(ptr);
    }

    private static ITfCategoryMgr CreateCategoryManager()
    {
        var hr = TF_CreateCategoryMgr(out var ptr);
        Check(hr, "TF_CreateCategoryMgr");
        return (ITfCategoryMgr)Marshal.GetObjectForIUnknown(ptr);
    }

    private static void Check(int hr, string operation)
    {
        if (hr != HResults.S_OK)
        {
            throw new COMException($"{operation} 失败，HRESULT=0x{hr:X8}", hr);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int CoCreateInstance(
        ref Guid clsid,
        IntPtr outer,
        uint context,
        ref Guid iid,
        out IntPtr result);

    [DllImport("msctf.dll")]
    private static extern int TF_CreateCategoryMgr(out IntPtr categoryManager);
}

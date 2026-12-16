using System.Security.Principal;
using System.Text;
using HandwritingIme.Tsf.Registration;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length == 0 || string.Equals(args[0], "--help", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("用法：LitheTouchTsfRegister <register|unregister|status> [HandwritingIme.Tsf.dll 路径]");
    return 0;
}

var command = args[0].ToLowerInvariant();
var comhostPath = args.Length > 1
    ? args[1]
    : Path.Combine(AppContext.BaseDirectory, "HandwritingIme.Tsf.dll");

var registrar = new TsfRegistrar(comhostPath);

try
{
    switch (command)
    {
        case "status":
            Console.WriteLine($"TSF 程序集: {comhostPath} ({(File.Exists(comhostPath) ? "存在" : "不存在")})");
            Console.WriteLine($"COM 类已注册: {registrar.IsComClassRegistered}");
            Console.WriteLine($"TSF profile 已注册: {registrar.IsProfileRegistered}");
            Console.WriteLine($"CLSID: {TsfRegistrar.TextServiceClsid:B}");
            Console.WriteLine($"Profile: {TsfRegistrar.ProfileGuid:B}");
            return 0;

        case "register":
        case "unregister":
            if (!IsAdministrator())
            {
                Console.Error.WriteLine("此操作需要管理员权限。请右键“以管理员身份运行”终端后重试。");
                return 2;
            }

            if (command == "register")
            {
                registrar.Register();
                Console.WriteLine("轻格手写 TSF 文本服务已注册。请在“设置 → 时间和语言 → 输入 → 添加键盘”中添加“中文(简体，中国) - 轻格手写”。");
            }
            else
            {
                registrar.Unregister();
                Console.WriteLine("轻格手写 TSF 文本服务已卸载。");
            }
            return 0;

        default:
            Console.Error.WriteLine($"未知命令：{args[0]}");
            return 1;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine($"{ex.GetType().Name}: {ex.Message}");
    return 1;
}

static bool IsAdministrator()
{
    using var identity = WindowsIdentity.GetCurrent();
    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
}

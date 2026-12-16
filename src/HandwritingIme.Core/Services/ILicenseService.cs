namespace HandwritingIme.Core.Services;

/// <summary>激活结果。社区实现始终返回未激活，官方实现复用真实验签结果。</summary>
public sealed record LicenseActivationResult(
    bool IsValid,
    string Message,
    string? Type = null,
    string? IssuedAt = null,
    string? ExpiresAt = null);

/// <summary>
/// 设置页与 App 只依赖这个接口；公开仓库提供未激活的社区实现，
/// 私有覆盖提供真实的机器码绑定验签与本地激活文件读写。
/// </summary>
public interface ILicenseService
{
    bool IsActivated { get; }

    string MachineDisplay { get; }

    string StatusMessage { get; }

    string LicenseType { get; }

    string LicenseIssuedAt { get; }

    /// <summary>年费版到期日（yyyy-MM-dd）；终身版为空。</summary>
    string LicenseExpiresAt { get; }

    /// <summary>当前生效的是否为年费版授权（用于显示升级终身版入口）。</summary>
    bool IsAnnualLicense { get; }

    string? ActivatedCode { get; }

    bool Refresh();

    LicenseActivationResult Activate(string code);
}

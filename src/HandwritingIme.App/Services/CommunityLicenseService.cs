using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Services;

/// <summary>
/// 开源社区版的授权实现：始终未激活，保留机器码展示以便用户查看，
/// 但不包含任何验签密钥、激活文件写入或授权功能解锁。
/// </summary>
public sealed class CommunityLicenseService : ILicenseService
{
    private readonly MachineIdResult _machine = HardwareIdProvider.ComputeMachineId();

    public bool IsActivated => false;

    public string MachineDisplay => _machine.IsValid ? _machine.Display : "机器码获取失败";

    public string StatusMessage => "社区版未启用授权功能";

    public string LicenseType => "—";

    public string LicenseIssuedAt => string.Empty;

    public string LicenseExpiresAt => string.Empty;

    public bool IsAnnualLicense => false;

    public bool CanUseThirdPartyBackends => false;

    public string? ActivatedCode => null;

    public bool Refresh() => false;

    public LicenseActivationResult Activate(string code) =>
        new(false, "社区版未启用授权功能，请使用官方版激活");
}

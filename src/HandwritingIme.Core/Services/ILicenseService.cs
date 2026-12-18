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

    /// <summary>年费版到期日（yyyy-MM-dd）；标准版 / 旗舰版为空。</summary>
    string LicenseExpiresAt { get; }

    /// <summary>当前生效的是否为年费版授权（用于显示升级永久版入口）。</summary>
    bool IsAnnualLicense { get; }

    /// <summary>
    /// 是否可接入第三方手写识别 / 语音后端（PaddleOCR、ONNX、Whisper 等）。
    /// 仅旗舰版为 true；年费版、标准版、未激活均为 false。
    /// 视觉类功能（配色 / 图案 / 键盘风格）不受此属性限制，任意授权档位均由 IsActivated 解锁。
    /// </summary>
    bool CanUseThirdPartyBackends { get; }

    string? ActivatedCode { get; }

    bool Refresh();

    LicenseActivationResult Activate(string code);
}

using System.Reflection;

namespace HandwritingIme.Core.Services;

/// <summary>公开的许可协议文本；社区版和官方版共用，不包含任何授权密钥。</summary>
public static class LicenseAgreement
{
    private const string ResourceName = "HandwritingIme.Core.LicenseAgreement.txt";

    public static string LoadText()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return "许可协议文本缺失，请联系作者。";
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

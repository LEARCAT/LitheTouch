using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class UpdateCatalogTests
{
    [Theory]
    [InlineData("0.1.0", 0, 1, 0)]
    [InlineData("v0.2.3", 0, 2, 3)]
    [InlineData("V1.2.3-beta", 1, 2, 3)]
    public void ParseVersion_reads_three_numeric_segments(string text, int major, int minor, int patch)
    {
        Assert.Equal(new Version(major, minor, patch), UpdateCatalog.ParseVersion(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("1.2")]
    public void ParseVersion_rejects_invalid_versions(string text)
    {
        Assert.Null(UpdateCatalog.ParseVersion(text));
    }

    [Fact]
    public void IsNewer_is_conservative_when_version_cannot_be_parsed()
    {
        Assert.True(UpdateCatalog.IsNewer("v0.1.1", "0.1.0"));
        Assert.False(UpdateCatalog.IsNewer("0.1.0", "0.1.0"));
        Assert.False(UpdateCatalog.IsNewer("bad", "0.1.0"));
        Assert.False(UpdateCatalog.IsNewer("0.1.1", "bad"));
    }

    [Fact]
    public void ParseReleaseResponse_reads_setup_asset_and_checksum()
    {
        var json = """
        {
          "tag_name": "v0.1.2",
          "body": "轻格手写 0.1.2\n- 修复更新提示",
          "assets": [
            {"name":"source.zip","browser_download_url":"https://gitee.com/x/source.zip"},
            {"name":"LitheTouchSetup-0.1.2.exe","browser_download_url":"https://gitee.com/x/setup.exe"},
            {"name":"LitheTouchSetup-0.1.2.exe.sha256","browser_download_url":"https://gitee.com/x/setup.exe.sha256"}
          ]
        }
        """;

        var release = UpdateCatalog.ParseReleaseResponse(json);

        Assert.NotNull(release);
        Assert.Equal("0.1.2", release!.Version);
        Assert.Equal("https://gitee.com/x/setup.exe", release.InstallerUrl);
        Assert.Equal("https://gitee.com/x/setup.exe.sha256", release.ChecksumUrl);
    }

    [Fact]
    public void ParseReleaseResponse_falls_back_to_standard_urls()
    {
        var json = """{"tag_name":"v0.1.3","body":"","assets":[]}""";
        var release = UpdateCatalog.ParseReleaseResponse(json);

        Assert.NotNull(release);
        Assert.Equal(
            "https://gitee.com/learcat/lithetouch/releases/download/v0.1.3/LitheTouchSetup-0.1.3.exe",
            release!.InstallerUrl);
        Assert.EndsWith(".sha256", release.ChecksumUrl);
    }

    [Fact]
    public void PickRelease_takes_higher_version_and_ties_prefer_gitee()
    {
        var gitee = new UpdateRelease("0.1.2", "https://gitee/setup.exe", null, string.Empty);
        var github = new UpdateRelease("0.1.3", "https://github/setup.exe", null, string.Empty);
        var higher = UpdateCatalog.PickRelease(gitee, github);
        Assert.Equal("0.1.3", higher!.Version);
        Assert.Equal("https://github/setup.exe", higher.InstallerUrl);

        var tiedGitee = new UpdateRelease("0.1.3", "https://gitee/setup.exe", null, string.Empty);
        var tiedGithub = new UpdateRelease("0.1.3", "https://github/setup.exe", null, string.Empty);
        Assert.Equal("https://gitee/setup.exe", UpdateCatalog.PickRelease(tiedGitee, tiedGithub)!.InstallerUrl);

        var giteeWithoutAsset = new UpdateRelease("0.1.3", null, null, string.Empty);
        Assert.Equal("https://github/setup.exe", UpdateCatalog.PickRelease(giteeWithoutAsset, tiedGithub)!.InstallerUrl);
    }

    [Fact]
    public void PickRelease_ties_prefer_end_with_real_asset()
    {
        var giteeNoAsset = new UpdateRelease("0.1.1", "https://gitee.com/.../setup.exe", null, string.Empty, HasAsset: false);
        var githubWithAsset = new UpdateRelease("0.1.1", "https://github.com/.../setup.exe", null, string.Empty, HasAsset: true);
        Assert.Equal("https://github.com/.../setup.exe", UpdateCatalog.PickRelease(giteeNoAsset, githubWithAsset)!.InstallerUrl);
    }

    [Fact]
    public void ParseReleaseResponse_marks_no_asset_and_uses_source_fallback()
    {
        var giteeJson = """{"tag_name":"v0.1.3","body":"","assets":[]}""";
        var giteeRelease = UpdateCatalog.ParseReleaseResponse(giteeJson, gitee: true);
        Assert.NotNull(giteeRelease);
        Assert.False(giteeRelease!.HasAsset);
        Assert.Contains("gitee.com", giteeRelease.InstallerUrl!);

        var githubRelease = UpdateCatalog.ParseReleaseResponse(giteeJson, gitee: false);
        Assert.NotNull(githubRelease);
        Assert.False(githubRelease!.HasAsset);
        Assert.Contains("github.com", githubRelease.InstallerUrl!);
    }

    [Fact]
    public void Evaluate_distinguishes_new_version_up_to_date_and_offline()
    {
        var release = new UpdateRelease(
            "0.1.2",
            "https://gitee.com/x/setup.exe",
            null,
            "轻格手写 0.1.2\n- 修复更新提示");

        var newer = UpdateCatalog.Evaluate("0.1.1", release, null);
        Assert.Equal(UpdateCheckStatus.NewVersion, newer.Status);
        Assert.Contains("0.1.2", newer.Message);
        Assert.Contains("修复更新提示", newer.Message);
        Assert.Contains("软件更新", newer.Message);

        var current = UpdateCatalog.Evaluate("0.1.2", release, null);
        Assert.Equal(UpdateCheckStatus.UpToDate, current.Status);
        Assert.Equal("已是最新版本 v0.1.2", current.Message);

        var offline = UpdateCatalog.Evaluate("0.1.1", null, null);
        Assert.Equal(UpdateCheckStatus.Unavailable, offline.Status);
        Assert.Equal("暂时无法连接更新服务器", offline.Message);
    }

    [Theory]
    [InlineData("abc 0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF def", "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("SHA256: 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    public void ExtractChecksum_reads_hex_hash(string text, string expected)
    {
        Assert.Equal(expected, UpdateCatalog.ExtractChecksum(text));
    }
}

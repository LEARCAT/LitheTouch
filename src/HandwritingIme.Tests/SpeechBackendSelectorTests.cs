using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class SpeechBackendSelectorTests
{
    [Fact]
    public void SystemSpeech_Available_CanUse()
    {
        var selection = SpeechBackendSelector.Select(
            SpeechBackendKind.SystemSpeech,
            whisperModelPath: null,
            new SpeechBackendProbe(SystemSpeechAvailable: true));

        Assert.True(selection.CanUse);
        Assert.Null(selection.Error);
        Assert.Equal(SpeechBackendKind.SystemSpeech, selection.Backend);
        Assert.False(string.IsNullOrWhiteSpace(selection.DisplayName));
    }

    [Fact]
    public void SystemSpeech_MissingChineseRecognizer_ReturnsInstallGuidance()
    {
        var selection = SpeechBackendSelector.Select(
            SpeechBackendKind.SystemSpeech,
            whisperModelPath: null,
            new SpeechBackendProbe(SystemSpeechAvailable: false));

        Assert.False(selection.CanUse);
        Assert.NotNull(selection.Error);
        Assert.Equal(SpeechErrorCode.NoChineseRecognizer, selection.Error!.Code);
        Assert.Contains("设置", selection.Error.Message);
        Assert.Contains("语音", selection.Error.Message);
        Assert.Contains("中文", selection.Error.Message);
    }

    [Fact]
    public void SystemSpeech_UsesProbeMessageWhenProvided()
    {
        var selection = SpeechBackendSelector.Select(
            SpeechBackendKind.SystemSpeech,
            whisperModelPath: null,
            new SpeechBackendProbe(SystemSpeechAvailable: false, SystemSpeechMessage: "自定义提示"));

        Assert.Equal("自定义提示", selection.Error!.Message);
    }

    [Fact]
    public void Whisper_WithoutModelPath_IsNotConfigured()
    {
        var selection = SpeechBackendSelector.Select(
            SpeechBackendKind.Whisper,
            whisperModelPath: "   ",
            new SpeechBackendProbe(SystemSpeechAvailable: false));

        Assert.False(selection.CanUse);
        Assert.Equal(SpeechErrorCode.NotConfigured, selection.Error!.Code);
        Assert.Contains("fetch-whisper-model.ps1", selection.Error.Message);
    }

    [Fact]
    public void Whisper_ModelFileMissing_ReturnsModelMissing()
    {
        var selection = SpeechBackendSelector.Select(
            SpeechBackendKind.Whisper,
            whisperModelPath: @"C:\models\ggml-small.bin",
            new SpeechBackendProbe(
                SystemSpeechAvailable: false,
                FileExists: _ => false));

        Assert.False(selection.CanUse);
        Assert.Equal(SpeechErrorCode.ModelMissing, selection.Error!.Code);
        Assert.Contains("模型文件不存在", selection.Error.Message);
    }

    [Fact]
    public void Whisper_ModelReady_CanUse()
    {
        var selection = SpeechBackendSelector.Select(
            SpeechBackendKind.Whisper,
            whisperModelPath: @"C:\models\ggml-small.bin",
            new SpeechBackendProbe(
                SystemSpeechAvailable: false,
                FileExists: path => path.EndsWith("ggml-small.bin", StringComparison.Ordinal)));

        Assert.True(selection.CanUse);
        Assert.Null(selection.Error);
        Assert.Equal(SpeechBackendKind.Whisper, selection.Backend);
    }

    [Fact]
    public void Whisper_RuntimeUnavailable_ReportsBackendUnavailable()
    {
        var selection = SpeechBackendSelector.Select(
            SpeechBackendKind.Whisper,
            whisperModelPath: @"C:\models\ggml-small.bin",
            new SpeechBackendProbe(
                SystemSpeechAvailable: false,
                WhisperRuntimeAvailable: false,
                FileExists: _ => true));

        Assert.False(selection.CanUse);
        Assert.Equal(SpeechErrorCode.BackendUnavailable, selection.Error!.Code);
        Assert.Contains("Whisper.net.Runtime", selection.Error.Message);
    }

    [Fact]
    public void UnknownBackend_IsRejectedWithGuidance()
    {
        var selection = SpeechBackendSelector.Select(
            (SpeechBackendKind)99,
            whisperModelPath: null,
            new SpeechBackendProbe(SystemSpeechAvailable: true));

        Assert.False(selection.CanUse);
        Assert.Equal(SpeechErrorCode.NotConfigured, selection.Error!.Code);
        Assert.Contains("未知语音后端", selection.Error.Message);
    }

    [Fact]
    public void Catalog_ContainsBothBackends()
    {
        Assert.Contains(SpeechBackendCatalog.All, item => item.Kind == SpeechBackendKind.SystemSpeech);
        Assert.Contains(SpeechBackendCatalog.All, item => item.Kind == SpeechBackendKind.Whisper);
        Assert.Contains("Whisper", SpeechBackendCatalog.DisplayNameOf(SpeechBackendKind.Whisper));
        Assert.Null(SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.None));
        Assert.NotNull(SpeechBackendCatalog.GuidanceOf(SpeechErrorCode.NoChineseRecognizer));
    }
}

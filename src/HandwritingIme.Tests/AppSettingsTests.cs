using System.Text.Json;
using HandwritingIme.Core.Models;
using Xunit;

namespace HandwritingIme.Tests;

public class AppSettingsTests
{
    [Theory]
    [InlineData(KeyStyle.Classic)]
    [InlineData(KeyStyle.Ios)]
    [InlineData(KeyStyle.Flat)]
    [InlineData(KeyStyle.Raised)]
    [InlineData(KeyStyle.Mechanical)]
    [InlineData(KeyStyle.VintageTypewriter)]
    [InlineData(KeyStyle.DarkGray)]
    [InlineData(KeyStyle.ColorfulLight)]
    [InlineData(KeyStyle.SlateFunction)]
    [InlineData(KeyStyle.BaiduWhite)]
    [InlineData(KeyStyle.CreamNine)]
    [InlineData(KeyStyle.LotusPink)]
    public void KeyStyle_SurvivesNormalizeCloneAndJson(KeyStyle style)
    {
        var normalized = new AppSettings { KeyStyle = style }.Normalize();
        Assert.Equal(style, normalized.KeyStyle);
        Assert.Equal(style, normalized.Clone().KeyStyle);

        var json = JsonSerializer.Serialize(new AppSettings { KeyStyle = style },
            new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
        var restored = JsonSerializer.Deserialize<AppSettings>(json,
            new JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
        Assert.NotNull(restored);
        Assert.Equal(style, restored!.KeyStyle);
    }

    [Fact]
    public void IdleHideFloatingBall_SurvivesNormalizeCloneAndJson()
    {
        var settings = new AppSettings { IdleHideFloatingBall = true };

        Assert.True(settings.Normalize().IdleHideFloatingBall);
        Assert.True(settings.Clone().IdleHideFloatingBall);

        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings));
        Assert.NotNull(restored);
        Assert.True(restored!.IdleHideFloatingBall);
    }

    [Fact]
    public void RestrictForLicense_Unactivated_ClampsPremiumOptions()
    {
        var settings = new AppSettings
        {
            KeyStyle = KeyStyle.Ios,
            Recognizer = RecognizerKind.Dual,
            SpeechBackend = SpeechBackendKind.Whisper,
            WhisperModelPath = @"C:\models\ggml-small.bin",
            IconTone = IconTone.Mint,
            FloatingBallIcon = FloatingBallIcon.MouseVivid,
        };

        settings.RestrictForLicense(false);

        Assert.Equal(KeyStyle.Classic, settings.KeyStyle);
        Assert.Equal(RecognizerKind.WindowsInk, settings.Recognizer);
        Assert.Equal(SpeechBackendKind.SystemSpeech, settings.SpeechBackend);
        Assert.Equal(IconTone.Default, settings.IconTone);
        Assert.Equal(FloatingBallIcon.Default, settings.FloatingBallIcon);
        Assert.Equal(string.Empty, settings.WhisperModelPath);
    }

    [Fact]
    public void RestrictForLicense_Activated_KeepsAllOptions()
    {
        var settings = new AppSettings
        {
            KeyStyle = KeyStyle.Mechanical,
            Recognizer = RecognizerKind.PaddleOcr,
            SpeechBackend = SpeechBackendKind.Whisper,
            WhisperModelPath = @"C:\models\ggml-small.bin",
            IconTone = IconTone.Mint,
            FloatingBallIcon = FloatingBallIcon.MouseVivid,
        };

        settings.RestrictForLicense(true);

        Assert.Equal(KeyStyle.Mechanical, settings.KeyStyle);
        Assert.Equal(RecognizerKind.PaddleOcr, settings.Recognizer);
        Assert.Equal(SpeechBackendKind.Whisper, settings.SpeechBackend);
        Assert.Equal(IconTone.Mint, settings.IconTone);
        Assert.Equal(FloatingBallIcon.MouseVivid, settings.FloatingBallIcon);
        Assert.Equal(@"C:\models\ggml-small.bin", settings.WhisperModelPath);
    }

    [Fact]
    public void RestrictForLicense_AnnualOrStandard_KeepsVisualButClampsThirdPartyBackends()
    {
        // 年费版 / 标准版：视觉类功能保留，第三方手写/语音后端夹回系统自带档。
        var settings = new AppSettings
        {
            KeyStyle = KeyStyle.Mechanical,
            Recognizer = RecognizerKind.PaddleOcr,
            SpeechBackend = SpeechBackendKind.Whisper,
            WhisperModelPath = @"C:\models\ggml-small.bin",
            IconTone = IconTone.Mint,
            FloatingBallIcon = FloatingBallIcon.MouseVivid,
        };

        settings.RestrictForLicense(isActivated: true, canUseThirdPartyBackends: false);

        Assert.Equal(KeyStyle.Mechanical, settings.KeyStyle);
        Assert.Equal(IconTone.Mint, settings.IconTone);
        Assert.Equal(FloatingBallIcon.MouseVivid, settings.FloatingBallIcon);
        Assert.Equal(RecognizerKind.WindowsInk, settings.Recognizer);
        Assert.Equal(SpeechBackendKind.SystemSpeech, settings.SpeechBackend);
        Assert.Equal(string.Empty, settings.WhisperModelPath);
    }

    [Fact]
    public void Defaults_AreSensible()
    {
        var settings = new AppSettings();

        Assert.Equal(AppSettings.DefaultHotkey, settings.Hotkey);
        Assert.Equal(6, settings.CandidateCount);
        Assert.Equal(480, settings.PadWidth);
        Assert.Equal(360, settings.PadHeight);
        Assert.Equal(ThemeMode.Auto, settings.Theme);
        Assert.Equal(IconTone.Default, settings.IconTone);
        Assert.Equal(KeyStyle.Classic, settings.KeyStyle);
        Assert.Equal(InjectionMethod.Auto, settings.InjectionMethod);
        Assert.Equal(WritingMode.SingleCharacter, settings.WritingMode);
        Assert.True(settings.AutoRecognize);
        Assert.Equal(80, settings.AutoRecognizeDelayMs);
        Assert.True(settings.AutoStart);
    }

    [Fact]
    public void AutoStart_SurvivesNormalizeAndClone()
    {
        var off = new AppSettings { AutoStart = false }.Normalize();
        Assert.False(off.AutoStart);
        Assert.False(off.Clone().AutoStart);

        var on = new AppSettings { AutoStart = true }.Normalize();
        Assert.True(on.AutoStart);
        Assert.True(on.Clone().AutoStart);
    }

    [Fact]
    public void Normalize_ClampsNumericRanges()
    {
        var settings = new AppSettings
        {
            CandidateCount = 99,
            PadWidth = 5000,
            PadHeight = 10,
            AutoRecognizeDelayMs = 10,
        }.Normalize();

        Assert.Equal(20, settings.CandidateCount);
        Assert.Equal(980, settings.PadWidth);
        Assert.Equal(320, settings.PadHeight);
        Assert.Equal(40, settings.AutoRecognizeDelayMs);

        var lower = new AppSettings
        {
            CandidateCount = 0,
            PadWidth = 100,
            PadHeight = 5000,
            AutoRecognizeDelayMs = 99999,
        }.Normalize();

        Assert.Equal(1, lower.CandidateCount);
        Assert.Equal(480, lower.PadWidth);
        Assert.Equal(1080, lower.PadHeight);
        Assert.Equal(5000, lower.AutoRecognizeDelayMs);
    }

    [Fact]
    public void Normalize_ClampsFloatingBallOpacityToFullTransparencyRange()
    {
        Assert.Equal(1.0, new AppSettings().FloatingBallOpacity);
        Assert.Equal(0.0, new AppSettings { FloatingBallOpacity = -0.05 }.Normalize().FloatingBallOpacity);
        Assert.Equal(0.05, new AppSettings { FloatingBallOpacity = 0.05 }.Normalize().FloatingBallOpacity);
        Assert.Equal(1.0, new AppSettings { FloatingBallOpacity = 1.5 }.Normalize().FloatingBallOpacity);
        Assert.Equal(1.0, new AppSettings { FloatingBallOpacity = double.NaN }.Normalize().FloatingBallOpacity);
    }

    [Theory]
    [InlineData("H")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+A+B")]
    [InlineData("")]
    public void Normalize_ResetsInvalidHotkey(string hotkey)
    {
        var settings = new AppSettings { Hotkey = hotkey }.Normalize();

        Assert.Equal(AppSettings.DefaultHotkey, settings.Hotkey);
    }

    [Fact]
    public void Normalize_KeepsValidHotkeyAndTrims()
    {
        var settings = new AppSettings { Hotkey = "  Alt+Shift+D " }.Normalize();

        Assert.Equal("Alt+Shift+D", settings.Hotkey);
    }

    [Fact]
    public void Normalize_ResetsUnknownEnumValues()
    {
        var settings = new AppSettings
        {
            Theme = (ThemeMode)99,
            IconTone = (IconTone)99,
            KeyStyle = (KeyStyle)99,
            InjectionMethod = (InjectionMethod)99,
            WritingMode = (WritingMode)99,
            Recognizer = (RecognizerKind)99,
        }.Normalize();

        Assert.Equal(ThemeMode.Auto, settings.Theme);
        Assert.Equal(IconTone.Default, settings.IconTone);
        Assert.Equal(KeyStyle.Classic, settings.KeyStyle);
        Assert.Equal(InjectionMethod.Auto, settings.InjectionMethod);
        Assert.Equal(WritingMode.SingleCharacter, settings.WritingMode);
        Assert.Equal(RecognizerKind.WindowsInk, settings.Recognizer);
    }

    [Fact]
    public void Normalize_DoesNotMutateOriginal()
    {
        var original = new AppSettings { CandidateCount = 99 };

        var normalized = original.Normalize();

        Assert.Equal(99, original.CandidateCount);
        Assert.Equal(20, normalized.CandidateCount);
    }

    [Fact]
    public void Clone_IsIndependentCopy()
    {
        var original = new AppSettings { CandidateCount = 6, Hotkey = "Ctrl+Shift+K" };

        var clone = original.Clone();
        clone.CandidateCount = 12;
        clone.Hotkey = "Ctrl+Alt+J";

        Assert.Equal(6, original.CandidateCount);
        Assert.Equal("Ctrl+Shift+K", original.Hotkey);
    }

    [Fact]
    public void Defaults_EnableEnglishCompletionSettings()
    {
        var settings = new AppSettings();

        Assert.True(settings.EnglishCompletion);
        Assert.Equal(8, settings.EnglishSuggestionCount);
        Assert.True(settings.EnglishAutoCorrect);
        Assert.True(settings.EnglishSentenceCapitalization);
    }

    [Fact]
    public void LegacyJsonWithoutEnglishFields_UsesDefaults()
    {
        const string json = "{\"CandidateCount\":6,\"DefaultInputMode\":\"EnglishSymbol\"}";

        var settings = JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        });

        Assert.NotNull(settings);
        Assert.Equal(6, settings.CandidateCount);
        Assert.Equal(InputMode.EnglishSymbol, settings.DefaultInputMode);
        Assert.True(settings.EnglishCompletion);
        Assert.Equal(8, settings.EnglishSuggestionCount);
        Assert.True(settings.EnglishAutoCorrect);
        Assert.True(settings.EnglishSentenceCapitalization);
    }

    [Fact]
    public void Normalize_ClampsEnglishSuggestionCountAndKeepsToggles()
    {
        var settings = new AppSettings
        {
            EnglishSuggestionCount = 99,
            EnglishCompletion = false,
            EnglishAutoCorrect = false,
            EnglishSentenceCapitalization = false,
        }.Normalize();

        Assert.Equal(20, settings.EnglishSuggestionCount);
        Assert.False(settings.EnglishCompletion);
        Assert.False(settings.EnglishAutoCorrect);
        Assert.False(settings.EnglishSentenceCapitalization);

        Assert.Equal(1, new AppSettings { EnglishSuggestionCount = 0 }.Normalize().EnglishSuggestionCount);
    }

    [Fact]
    public void Defaults_IncludeInputModeAndFuzzyOptions()
    {
        var settings = new AppSettings();

        Assert.Equal(InputMode.Handwriting, settings.DefaultInputMode);
        Assert.Equal(PageKeys.CommaPeriod, settings.PageKeys);
        Assert.False(settings.FuzzyPinyin.AnyEnabled);
        Assert.Equal(AppSettings.DefaultModeHotkey, settings.ModeSwitchHotkey);
    }

    [Fact]
    public void Normalize_ResetsUnknownInputEnums()
    {
        var settings = new AppSettings
        {
            DefaultInputMode = (InputMode)99,
            PageKeys = (PageKeys)99,
        }.Normalize();

        Assert.Equal(InputMode.Handwriting, settings.DefaultInputMode);
        Assert.Equal(PageKeys.CommaPeriod, settings.PageKeys);
    }

    [Fact]
    public void NumbersDefaultKeyboard_SurvivesJsonAndNormalize()
    {
        const string json = "{\"DefaultInputMode\":\"Numbers\"}";
        var settings = JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        });

        Assert.NotNull(settings);
        Assert.Equal(InputMode.Numbers, settings.DefaultInputMode);
        Assert.Equal(InputMode.Numbers, settings.Normalize().DefaultInputMode);
    }

    [Fact]
    public void Normalize_ResetsInvalidModeHotkey()
    {
        var settings = new AppSettings { ModeSwitchHotkey = "M" }.Normalize();

        Assert.Equal(AppSettings.DefaultModeHotkey, settings.ModeSwitchHotkey);
    }

    [Fact]
    public void Clone_DeepCopiesFuzzyOptions()
    {
        var original = new AppSettings { FuzzyPinyin = new FuzzyPinyinOptions { ZhZ = true } };

        var clone = original.Clone();
        clone.FuzzyPinyin = clone.FuzzyPinyin with { NL = true };

        Assert.True(original.FuzzyPinyin.ZhZ);
        Assert.False(original.FuzzyPinyin.NL);
        Assert.True(clone.FuzzyPinyin.NL);
    }

    [Fact]
    public void Defaults_IncludeSpeechSettings()
    {
        var settings = new AppSettings();

        Assert.Equal(SpeechBackendKind.SystemSpeech, settings.SpeechBackend);
        Assert.Equal(60, settings.SpeechMaxDurationSeconds);
        Assert.Equal(SpeechResultMode.DirectCommit, settings.SpeechResultMode);
        Assert.Equal(string.Empty, settings.WhisperModelPath);
    }

    [Fact]
    public void Normalize_ClampsSpeechDuration()
    {
        Assert.Equal(10, new AppSettings { SpeechMaxDurationSeconds = 1 }.Normalize().SpeechMaxDurationSeconds);
        Assert.Equal(300, new AppSettings { SpeechMaxDurationSeconds = 9999 }.Normalize().SpeechMaxDurationSeconds);
        Assert.Equal(60, new AppSettings { SpeechMaxDurationSeconds = 60 }.Normalize().SpeechMaxDurationSeconds);
    }

    [Fact]
    public void Normalize_ResetsUnknownSpeechEnums()
    {
        var settings = new AppSettings
        {
            SpeechBackend = (SpeechBackendKind)99,
            SpeechResultMode = (SpeechResultMode)99,
        }.Normalize();

        Assert.Equal(SpeechBackendKind.SystemSpeech, settings.SpeechBackend);
        Assert.Equal(SpeechResultMode.DirectCommit, settings.SpeechResultMode);
    }

    [Fact]
    public void Normalize_TrimsWhisperModelPathAndKeepsValue()
    {
        var settings = new AppSettings { WhisperModelPath = "  C:\\models\\ggml-small.bin  " }.Normalize();

        Assert.Equal(@"C:\models\ggml-small.bin", settings.WhisperModelPath);
    }

    [Fact]
    public void LegacyJsonWithoutSpeechFields_UsesDefaults()
    {
        const string json = "{\"CandidateCount\":6}";

        var settings = JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        });

        Assert.NotNull(settings);
        Assert.Equal(SpeechBackendKind.SystemSpeech, settings.SpeechBackend);
        Assert.Equal(60, settings.SpeechMaxDurationSeconds);
        Assert.Equal(SpeechResultMode.DirectCommit, settings.SpeechResultMode);
        Assert.Equal(string.Empty, settings.WhisperModelPath);
    }
}

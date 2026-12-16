using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

public class RecognitionThrottleTests
{
    [Fact]
    public void ShouldTrigger_WaitsForDebounceWindow()
    {
        var throttle = new RecognitionThrottle(debounceMs: 180);

        Assert.False(throttle.ShouldTrigger(lastInputTimestampMs: 1000, nowTimestampMs: 1100));
        Assert.True(throttle.ShouldTrigger(lastInputTimestampMs: 1000, nowTimestampMs: 1180));
        Assert.True(throttle.ShouldTrigger(lastInputTimestampMs: 1000, nowTimestampMs: 1500));
    }

    [Fact]
    public void ShouldTrigger_ReturnsFalseWhileBusy()
    {
        var throttle = new RecognitionThrottle(debounceMs: 0);
        throttle.Begin();

        Assert.True(throttle.IsBusy);
        Assert.False(throttle.ShouldTrigger(0, 10_000));
    }

    [Fact]
    public void Cancel_InvalidatesPreviousTicket()
    {
        var throttle = new RecognitionThrottle();
        var ticket = throttle.Begin();

        throttle.Cancel();

        Assert.False(throttle.IsCurrent(ticket));
        Assert.False(throttle.IsBusy);
    }

    [Fact]
    public void NewRecognition_SupersedesOldTicket()
    {
        var throttle = new RecognitionThrottle();
        var first = throttle.Begin();
        throttle.Cancel();
        var second = throttle.Begin();

        Assert.False(throttle.IsCurrent(first));
        Assert.True(throttle.IsCurrent(second));
    }

    [Fact]
    public void Complete_FromStaleTicket_DoesNotClearNewBusyState()
    {
        var throttle = new RecognitionThrottle();
        var first = throttle.Begin();
        throttle.Cancel();
        var second = throttle.Begin();

        throttle.Complete(first);

        Assert.True(throttle.IsBusy);
        throttle.Complete(second);
        Assert.False(throttle.IsBusy);
    }

    [Fact]
    public void DebounceMs_IsClamped()
    {
        Assert.Equal(RecognitionThrottle.MaximumDebounceMs, new RecognitionThrottle(-100) { DebounceMs = 99_999 }.DebounceMs);
        Assert.Equal(0, new RecognitionThrottle(-100).DebounceMs);
    }
}

public class StrokeSamplingTests
{
    [Fact]
    public void ShouldAppendSample_RejectsPointsTooClose()
    {
        var points = new[] { new InkPoint(10, 10, 0.5f, 0) };

        Assert.False(StrokeProcessor.ShouldAppendSample(points, new InkPoint(11, 10, 0.5f, 1)));
        Assert.True(StrokeProcessor.ShouldAppendSample(points, new InkPoint(12, 10, 0.5f, 2)));
    }

    [Fact]
    public void ShouldAppendSample_AcceptsFirstValidPoint()
    {
        Assert.True(StrokeProcessor.ShouldAppendSample(
            Array.Empty<InkPoint>(),
            new InkPoint(10, 10, 0.5f, 0)));
    }

    [Fact]
    public void ShouldAppendSample_RejectsInvalidPoint()
    {
        var points = new[] { new InkPoint(10, 10, 0.5f, 0) };

        Assert.False(StrokeProcessor.ShouldAppendSample(points, new InkPoint(float.NaN, 0, 0.5f, 1)));
    }
}

public class AppSettingsKeyboardAndBallTests
{
    [Fact]
    public void Defaults_EnableKeyboardAndFloatingBall()
    {
        var settings = new AppSettings();

        Assert.True(settings.KeyboardExpandedInPinyin);
        Assert.True(settings.KeyboardExpandedInStroke);
        Assert.True(settings.KeyboardExpandedInEnglish);
        Assert.Equal(KeyboardKeySize.Medium, settings.KeyboardKeySize);
        Assert.Equal(PinyinKeyboardLayoutMode.Qwerty26, settings.PinyinKeyboardLayout);
        Assert.Equal(KeyboardHookMode.Minimal, settings.HookMode);
        Assert.True(settings.ShowFloatingBall);
        Assert.Null(settings.FloatingBallLeft);
        Assert.False(settings.LogRecognitionTiming);
    }

    [Fact]
    public void Normalize_ResetsUnknownNewEnums()
    {
        var settings = new AppSettings
        {
            KeyboardKeySize = (KeyboardKeySize)99,
            PinyinKeyboardLayout = (PinyinKeyboardLayoutMode)99,
            HookMode = (KeyboardHookMode)99,
            FloatingBallEdge = (BallDockEdge)99,
        }.Normalize();

        Assert.Equal(KeyboardKeySize.Medium, settings.KeyboardKeySize);
        Assert.Equal(PinyinKeyboardLayoutMode.Qwerty26, settings.PinyinKeyboardLayout);
        Assert.Equal(KeyboardHookMode.Minimal, settings.HookMode);
        Assert.Equal(BallDockEdge.None, settings.FloatingBallEdge);
    }

    [Fact]
    public void Normalize_ClampsBallCoordinatesAndDropsInvalidValues()
    {
        var settings = new AppSettings
        {
            FloatingBallLeft = 99_999,
            FloatingBallTop = double.NaN,
        }.Normalize();

        Assert.Equal(32_000, settings.FloatingBallLeft);
        Assert.Null(settings.FloatingBallTop);
    }

    [Fact]
    public void Normalize_KeepsEveryKeyboardSizeTier()
    {
        // 四档都要能原样往返（含新增的“特大”），否则设置里选了会被打回默认。
        foreach (var size in NmCompat.GetValues<KeyboardKeySize>())
        {
            var normalized = new AppSettings { KeyboardKeySize = size }.Normalize();
            Assert.Equal(size, normalized.KeyboardKeySize);
        }
    }

    [Fact]
    public void Clone_KeepsKeyboardAndBallSettings()
    {
        var original = new AppSettings
        {
            KeyboardExpandedInPinyin = false,
            KeyboardExpandedInStroke = false,
            KeyboardExpandedInEnglish = true,
            KeyboardKeySize = KeyboardKeySize.Large,
            PinyinKeyboardLayout = PinyinKeyboardLayoutMode.T9Nine,
            HookMode = KeyboardHookMode.Off,
            FloatingBallLeft = 120,
            FloatingBallTop = 240,
        };

        var normalized = original.Normalize();

        Assert.False(normalized.KeyboardExpandedInPinyin);
        Assert.False(normalized.KeyboardExpandedInStroke);
        Assert.True(normalized.KeyboardExpandedInEnglish);
        Assert.Equal(KeyboardKeySize.Large, normalized.KeyboardKeySize);
        Assert.Equal(PinyinKeyboardLayoutMode.T9Nine, normalized.PinyinKeyboardLayout);
        Assert.Equal(KeyboardHookMode.Off, normalized.HookMode);
        Assert.Equal(120, normalized.FloatingBallLeft);
        Assert.Equal(240, normalized.FloatingBallTop);
    }
}

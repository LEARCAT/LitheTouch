using HandwritingIme.Core.Services;
using Xunit;

namespace HandwritingIme.Tests;

/// <summary>
/// 崩溃日志格式化：必须包含异常类型、Message、StackTrace 与全部 InnerException，
/// 这样 Windows 上只拿到一行 ExceptionWrapper 栈时也能凭 error.log 定位。
/// </summary>
public class CrashReportTests
{
    private static Exception Capture(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            return ex;
        }

        throw new InvalidOperationException("用例没有触发异常");
    }

    [Fact]
    public void Build_ContainsSourceTypeMessageAndStackTrace()
    {
        var exception = Capture(() => throw new InvalidOperationException("测试消息"));

        var text = CrashReport.Build("DispatcherUnhandledException", exception);

        Assert.Contains("来源: DispatcherUnhandledException", text);
        Assert.Contains($"类型: {typeof(InvalidOperationException).FullName}", text);
        Assert.Contains("消息: 测试消息", text);
        Assert.Contains("StackTrace:", text);
        // 栈里必须带出真实方法名，否则这行日志没有定位价值。
        Assert.Contains(nameof(Build_ContainsSourceTypeMessageAndStackTrace), text);
    }

    [Fact]
    public void Build_ExpandsInnerExceptionChain()
    {
        var exception = new InvalidOperationException(
            "外层失败",
            new ArgumentException("内层参数错误", "value"));

        var text = CrashReport.Build("测试", exception);

        Assert.Contains("消息: 外层失败", text);
        Assert.Contains("--- InnerException[1] ---", text);
        Assert.Contains($"类型: {typeof(ArgumentException).FullName}", text);
        Assert.Contains("消息: 内层参数错误", text);
    }

    [Fact]
    public void Build_ExpandsEveryAggregateExceptionChild()
    {
        var exception = new AggregateException(
            new IOException("第一个子异常"),
            new TimeoutException("第二个子异常"));

        var text = CrashReport.Build("测试", exception);

        Assert.Contains("--- AggregateException[0] ---", text);
        Assert.Contains("--- AggregateException[1] ---", text);
        Assert.Contains("第一个子异常", text);
        Assert.Contains("第二个子异常", text);
    }

    [Fact]
    public void Build_UsesProvidedTimestamp()
    {
        var timestamp = new DateTimeOffset(2026, 12, 13, 9, 8, 7, TimeSpan.FromHours(8));

        var text = CrashReport.Build("测试", new Exception("x"), timestamp);

        Assert.Contains("2026-12-13 09:08:07.000 +08:00", text);
    }

    [Fact]
    public void Build_AlwaysHasOpeningAndClosingMarkers()
    {
        var text = CrashReport.Build(string.Empty, new Exception("x"));

        Assert.StartsWith("===== 未处理异常 =====", text);
        Assert.Contains("来源: 未知", text);
        Assert.Contains("===== 异常结束 =====", text);
    }

    [Fact]
    public void Build_StopsAtDepthLimitForDeepChains()
    {
        Exception exception = new InvalidOperationException("第 0 层");
        for (var depth = 1; depth <= CrashReport.MaxInnerDepth + 2; depth++)
        {
            exception = new InvalidOperationException($"第 {depth} 层", exception);
        }

        var text = CrashReport.Build("测试", exception);

        Assert.Contains("已达最大展开层数", text);
    }
}

using System.Text;

namespace HandwritingIme.Core.Services;

/// <summary>
/// 把未处理异常格式化成一段完整、可直接追加到 error.log 的文本：
/// 异常类型、Message、StackTrace、InnerException 逐层展开，外加时间与来源。
/// 纯函数（不读写文件、不依赖 WPF），因此可以在 Linux 上单测。
/// </summary>
public static class CrashReport
{
    /// <summary>内部异常最多展开的层数，避免病态的自我嵌套把日志刷爆。</summary>
    public const int MaxInnerDepth = 8;

    public static string Build(string source, Exception exception)
        => Build(source, exception, DateTimeOffset.Now);

    public static string Build(string source, Exception exception, DateTimeOffset timestamp)
    {
        NmCompat.ThrowIfNull(exception);

        var builder = new StringBuilder(2048);
        builder.AppendLine("===== 未处理异常 =====");
        builder.Append("时间: ").AppendLine(timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"));
        builder.Append("来源: ").AppendLine(string.IsNullOrWhiteSpace(source) ? "未知" : source);

        AppendException(builder, exception, depth: 0);

        builder.AppendLine("===== 异常结束 =====");
        return builder.ToString();
    }

    private static void AppendException(StringBuilder builder, Exception exception, int depth)
    {
        if (depth == 0)
        {
            builder.Append("类型: ").AppendLine(exception.GetType().FullName ?? exception.GetType().Name);
            builder.Append("消息: ").AppendLine(exception.Message);
            builder.Append("目标: ").AppendLine(exception.TargetSite?.ToString() ?? "(无)");
            builder.Append("StackTrace:").AppendLine();
            builder.AppendLine(string.IsNullOrWhiteSpace(exception.StackTrace) ? "(无)" : exception.StackTrace.TrimEnd());
        }
        else
        {
            builder.Append("--- InnerException[").Append(depth).Append("] ---").AppendLine();
            builder.Append("类型: ").AppendLine(exception.GetType().FullName ?? exception.GetType().Name);
            builder.Append("消息: ").AppendLine(exception.Message);
            builder.Append("StackTrace:").AppendLine();
            builder.AppendLine(string.IsNullOrWhiteSpace(exception.StackTrace) ? "(无)" : exception.StackTrace.TrimEnd());
        }

        if (exception is AggregateException aggregate && aggregate.InnerExceptions.Count > 1)
        {
            // Task / Parallel 抛出的聚合异常：每个子异常单独展开，避免只看到第一条。
            for (var index = 0; index < aggregate.InnerExceptions.Count; index++)
            {
                builder.Append("--- AggregateException[").Append(index).Append("] ---").AppendLine();
                AppendExceptionBody(builder, aggregate.InnerExceptions[index], depth + 1);
            }

            return;
        }

        if (exception.InnerException is not null)
        {
            if (depth + 1 > MaxInnerDepth)
            {
                builder.AppendLine("--- InnerException: 已达最大展开层数，后续内容省略 ---");
                return;
            }

            AppendException(builder, exception.InnerException, depth + 1);
        }
    }

    /// <summary>聚合异常里的单个子项：只输出类型 / 消息 / 栈，不再递归到它的内部异常之外。</summary>
    private static void AppendExceptionBody(StringBuilder builder, Exception exception, int depth)
    {
        builder.Append("类型: ").AppendLine(exception.GetType().FullName ?? exception.GetType().Name);
        builder.Append("消息: ").AppendLine(exception.Message);
        builder.Append("目标: ").AppendLine(exception.TargetSite?.ToString() ?? "(无)");
        builder.Append("StackTrace:").AppendLine();
        builder.AppendLine(string.IsNullOrWhiteSpace(exception.StackTrace) ? "(无)" : exception.StackTrace.TrimEnd());

        if (exception.InnerException is not null && depth < MaxInnerDepth)
        {
            builder.Append("--- InnerException[").Append(depth).Append("] ---").AppendLine();
            AppendExceptionBody(builder, exception.InnerException, depth + 1);
        }
    }
}

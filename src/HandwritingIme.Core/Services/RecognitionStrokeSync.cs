namespace HandwritingIme.Core.Services;

/// <summary>
/// 增量同步计划：<see cref="Rebuild"/> 为 false 时只需把第 <see cref="SkipCount"/> 笔之后的新笔画追加进
/// 已有的 InkStrokeContainer；为 true 时说明笔迹被撤销 / 清空 / 乱序，必须整体重建。
/// </summary>
public readonly record struct StrokeSyncPlan(bool Rebuild, int SkipCount)
{
    public int NewStrokeCount(int requestedCount) => Math.Max(0, requestedCount - SkipCount);
}

/// <summary>
/// 手写识别容器的增量同步判定。WinRT 的 InkStrokeContainer 无法按索引删除笔画，
/// 因此只在“已有笔迹是新请求的前缀”时做增量追加，其余情况整体重建（正确性优先）。
/// 纯逻辑，可在 Linux 上单测。
/// </summary>
public static class RecognitionStrokeSync
{
    public static StrokeSyncPlan Plan(IReadOnlyList<int> cachedIds, IReadOnlyList<int> requestedIds)
    {
        NmCompat.ThrowIfNull(cachedIds);
        NmCompat.ThrowIfNull(requestedIds);

        if (requestedIds.Count == 0)
        {
            // 没有可识别的笔画：清空容器最稳妥。
            return new StrokeSyncPlan(Rebuild: true, SkipCount: 0);
        }

        if (cachedIds.Count == 0)
        {
            return new StrokeSyncPlan(Rebuild: false, SkipCount: 0);
        }

        if (cachedIds.Count > requestedIds.Count)
        {
            return new StrokeSyncPlan(Rebuild: true, SkipCount: 0);
        }

        for (var index = 0; index < cachedIds.Count; index++)
        {
            if (cachedIds[index] != requestedIds[index])
            {
                return new StrokeSyncPlan(Rebuild: true, SkipCount: 0);
            }
        }

        return new StrokeSyncPlan(Rebuild: false, SkipCount: cachedIds.Count);
    }
}

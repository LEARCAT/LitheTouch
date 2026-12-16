namespace HandwritingIme.Core.Services;

/// <summary>候选分页。默认 8 个/页，页码从 0 开始；越界时自动夹取。</summary>
public static class CandidatePager
{
    public const int DefaultPageSize = 8;

    public static int PageCount(int total, int pageSize)
    {
        if (total <= 0 || pageSize <= 0)
        {
            return 0;
        }

        return (total + pageSize - 1) / pageSize;
    }

    public static int ClampPage(int pageIndex, int pageCount)
    {
        if (pageCount <= 0)
        {
            return 0;
        }

        return NmCompat.Clamp(pageIndex, 0, pageCount - 1);
    }

    public static IReadOnlyList<T> Slice<T>(IReadOnlyList<T> items, int pageIndex, int pageSize, out int pageCount)
    {
        NmCompat.ThrowIfNull(items);

        pageCount = PageCount(items.Count, pageSize);
        if (pageCount == 0)
        {
            return Array.Empty<T>();
        }

        var page = ClampPage(pageIndex, pageCount);
        var start = page * pageSize;
        var count = Math.Min(pageSize, items.Count - start);
        if (count <= 0)
        {
            return Array.Empty<T>();
        }

        var result = new T[count];
        for (var index = 0; index < count; index++)
        {
            result[index] = items[start + index];
        }

        return result;
    }
}

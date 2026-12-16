namespace HandwritingIme.Core.Services;

/// <summary>
/// 以整数 token 为边的紧凑 Trie。拼音音节 Trie 与简拼（首字母）Trie 共用这一实现。
///
/// 每个节点用「首子节点 + 下一个兄弟」链表表示，避免为每个节点创建 Dictionary；
/// 每个节点的直接词条也用链表串起来。节点保存子树最大词频，查询时用优先队列
/// 做最佳优先遍历，可以在不展开整棵子树的情况下取出高频候选。
/// </summary>
internal sealed class TokenTrie
{
    private const int NoNode = -1;
    private const int NoEntry = -1;

    private struct Node
    {
        public int FirstChild;
        public int NextSibling;
        public int Key;
        public int EntryHead;
        public int MaxFrequency;
    }

    private struct Entry
    {
        public int WordId;
        public int Frequency;
        public int Next;
    }

    private readonly List<Node> _nodes = new() { new Node { FirstChild = NoNode, NextSibling = NoNode, EntryHead = NoEntry } };
    private readonly List<Entry> _entries = new();

    public int NodeCount => _nodes.Count;

    public int EntryCount => _entries.Count;

    public int Root => 0;

    public int Add(ReadOnlySpan<int> keys, int wordId, int frequency)
    {
        var node = 0;

        foreach (var key in keys)
        {
            var child = FindChild(node, key);
            if (child < 0)
            {
                child = _nodes.Count;
                _nodes.Add(new Node
                {
                    FirstChild = NoNode,
                    NextSibling = _nodes[node].FirstChild,
                    Key = key,
                    EntryHead = NoEntry,
                    MaxFrequency = frequency,
                });

                var parent = _nodes[node];
                parent.FirstChild = child;
                _nodes[node] = parent;
            }

            node = child;
        }

        // 从根到叶更新子树最大词频，供最佳优先遍历剪枝。
        var cursor = 0;
        UpdateMaxFrequency(cursor, frequency);
        foreach (var key in keys)
        {
            cursor = FindChild(cursor, key);
            UpdateMaxFrequency(cursor, frequency);
        }

        var entryIndex = _entries.Count;
        _entries.Add(new Entry
        {
            WordId = wordId,
            Frequency = frequency,
            Next = _nodes[node].EntryHead,
        });

        var terminal = _nodes[node];
        terminal.EntryHead = entryIndex;
        _nodes[node] = terminal;
        return node;
    }

    public int FindChild(int node, int key)
    {
        for (var child = _nodes[node].FirstChild; child != NoNode; child = _nodes[child].NextSibling)
        {
            if (_nodes[child].Key == key)
            {
                return child;
            }
        }

        return -1;
    }

    public IReadOnlyList<int> Children(int node)
    {
        var result = new List<int>();
        for (var child = _nodes[node].FirstChild; child != NoNode; child = _nodes[child].NextSibling)
        {
            result.Add(child);
        }

        return result;
    }

    public int KeyOf(int node) => _nodes[node].Key;

    public int MaxFrequencyOf(int node) => _nodes[node].MaxFrequency;

    /// <summary>
    /// 从 node 开始做最佳优先遍历，最多收集 limit 个词条。
    /// visitor 的第二个参数表示该词条是否直接挂在起始节点上（用于“完全匹配”加分）。
    /// </summary>
    public void Collect(int node, int limit, Action<int, bool> visitor)
    {
        NmCompat.ThrowIfNull(visitor);

        if (limit <= 0)
        {
            return;
        }

        var queue = new PriorityQueue<HeapItem, int>();
        queue.Enqueue(new HeapItem(true, node, _nodes[node].MaxFrequency, false), -_nodes[node].MaxFrequency);

        var emitted = 0;
        while (queue.Count > 0 && emitted < limit)
        {
            var item = queue.Dequeue();

            if (item.IsNode)
            {
                var isStart = item.Id == node;
                for (var entry = _nodes[item.Id].EntryHead; entry != NoEntry; entry = _entries[entry].Next)
                {
                    var value = _entries[entry];
                    queue.Enqueue(new HeapItem(false, value.WordId, value.Frequency, isStart), -value.Frequency);
                }

                for (var child = _nodes[item.Id].FirstChild; child != NoNode; child = _nodes[child].NextSibling)
                {
                    queue.Enqueue(new HeapItem(true, child, _nodes[child].MaxFrequency, false), -_nodes[child].MaxFrequency);
                }
            }
            else
            {
                visitor(item.Id, item.Direct);
                emitted++;
            }
        }
    }

    /// <summary>起始节点的直接词条（不展开子树）。</summary>
    public IReadOnlyList<int> DirectWords(int node)
    {
        var result = new List<int>();
        for (var entry = _nodes[node].EntryHead; entry != NoEntry; entry = _entries[entry].Next)
        {
            result.Add(_entries[entry].WordId);
        }

        return result;
    }

    private void UpdateMaxFrequency(int node, int frequency)
    {
        if (_nodes[node].MaxFrequency >= frequency)
        {
            return;
        }

        var value = _nodes[node];
        value.MaxFrequency = frequency;
        _nodes[node] = value;
    }

    private readonly record struct HeapItem(bool IsNode, int Id, int Frequency, bool Direct);
}

namespace HandwritingIme.Core.Services;

/// <summary>
/// 以整数 token 为边的紧凑 Trie。拼音音节 Trie 与简拼（首字母）Trie 共用这一实现。
///
/// 每个节点用「首子节点 + 下一个兄弟」链表表示，避免为每个节点创建 Dictionary；
/// 度数较高的节点（如根节点）额外建一张子表，把 O(度数) 的线性比较降为 O(1)。
/// 每个节点的直接词条也用链表串起来。节点保存子树最大词频，查询时用优先队列
/// 做最佳优先遍历，可以在不展开整棵子树的情况下取出高频候选。
/// </summary>
internal sealed class TokenTrie
{
    private const int NoNode = -1;
    private const int NoEntry = -1;
    /// <summary>子节点超过该数量时建立哈希索引。</summary>
    private const int IndexThreshold = 8;

    private struct Node
    {
        public int FirstChild;
        public int NextSibling;
        public int Key;
        public int EntryHead;
        public int MaxFrequency;
        public int ChildCount;
    }

    private struct Entry
    {
        public int WordId;
        public int Frequency;
        public int Next;
    }

    private readonly Dictionary<int, Dictionary<int, int>> _childMaps = new();
    private Node[] _nodes = new Node[16];
    private int _nodeCount = 1;
    private Entry[] _entries = new Entry[16];
    private int _entryCount;
    private int[] _addPath = new int[64];
    [ThreadStatic]
    private static PriorityQueue<HeapItem, int>? _collectQueue;

    public TokenTrie()
    {
        _nodes[0] = new Node { FirstChild = NoNode, NextSibling = NoNode, EntryHead = NoEntry };
    }

    public int NodeCount => _nodeCount;

    public int EntryCount => _entryCount;

    public int Root => 0;

    public int Add(ReadOnlySpan<int> keys, int wordId, int frequency)
    {
        var node = 0;
        if (_addPath.Length < keys.Length + 1)
        {
            _addPath = new int[keys.Length + 1];
        }

        _addPath[0] = 0;
        for (var depth = 0; depth < keys.Length; depth++)
        {
            var key = keys[depth];
            var child = FindChild(node, key);
            if (child < 0)
            {
                // 数组直接按下标读写，避免 List<Node> 每次索引都复制 24 字节结构体。
                if (_nodeCount == _nodes.Length)
                {
                    Array.Resize(ref _nodes, _nodes.Length * 2);
                }

                child = _nodeCount++;
                var parentFirst = _nodes[node].FirstChild;
                var childCount = _nodes[node].ChildCount + 1;
                _nodes[child] = new Node
                {
                    FirstChild = NoNode,
                    NextSibling = parentFirst,
                    Key = key,
                    EntryHead = NoEntry,
                    MaxFrequency = frequency,
                };
                _nodes[node].FirstChild = child;
                _nodes[node].ChildCount = childCount;

                if (childCount == IndexThreshold)
                {
                    BuildChildMap(node);
                }
                else if (childCount > IndexThreshold)
                {
                    // 到达阈值时已建索引，之后只需更新；不再每个节点都探测一次字典。
                    _childMaps[node][key] = child;
                }
            }

            node = child;
            _addPath[depth + 1] = node;
        }

        // 从根到叶更新子树最大词频；路径节点已在上面记录，不再二次查找。
        for (var depth = 0; depth <= keys.Length; depth++)
        {
            UpdateMaxFrequency(_addPath[depth], frequency);
        }

        if (_entryCount == _entries.Length)
        {
            Array.Resize(ref _entries, _entries.Length * 2);
        }

        var entryIndex = _entryCount++;
        _entries[entryIndex] = new Entry
        {
            WordId = wordId,
            Frequency = frequency,
            Next = _nodes[node].EntryHead,
        };
        _nodes[node].EntryHead = entryIndex;
        return node;
    }

    public int FindChild(int node, int key)
    {
        // 只有子节点数量达到阈值时才建过哈希索引，用 ChildCount 判断即可，
        // 避免每次查询都对绝大多数无索引节点做一次 _childMaps 字典探测。
        if (_nodes[node].ChildCount >= IndexThreshold)
        {
            return _childMaps[node].TryGetValue(key, out var mapped) ? mapped : -1;
        }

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

        // Collect 在一次按键里会被调用数百次，且不会重入；复用每线程堆避免反复分配底层数组。
        var queue = _collectQueue ?? new PriorityQueue<HeapItem, int>();
        _collectQueue = null;
        queue.Clear();
        try
        {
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
        finally
        {
            _collectQueue = queue;
        }
    }

    private void BuildChildMap(int node)
    {
        var map = new Dictionary<int, int>();
        for (var child = _nodes[node].FirstChild; child != NoNode; child = _nodes[child].NextSibling)
        {
            map[_nodes[child].Key] = child;
        }

        _childMaps[node] = map;
    }

    private void UpdateMaxFrequency(int node, int frequency)
    {
        if (_nodes[node].MaxFrequency >= frequency)
        {
            return;
        }

        _nodes[node].MaxFrequency = frequency;
    }

    private readonly record struct HeapItem(bool IsNode, int Id, int Frequency, bool Direct);
}

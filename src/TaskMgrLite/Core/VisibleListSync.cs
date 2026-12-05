namespace TaskMgrLite.Core;

/// <summary>
/// 把“想要的可见序列”同步到实际集合上，只做必要的插入/移动/删除。
///
/// 正常情况下树上只有三种变化：新增节点、删除节点、整棵子树展开/折叠，
/// 所以两指针一遍就能处理完；只有“父进程退出导致子树改挂到根”这种少见情况
/// 才会走到线性查找 + 移动。
///
/// 整表换序（切模式、换排序列、搜索词变化）不适合逐条移动：几百次 Move 事件
/// 比一次 Reset 慢得多。这种时候由调用方传 forceReplaceAll。
/// </summary>
public static class VisibleListSync
{
    public static void Apply<T>(
        IList<T> target,
        List<ProcKey> desiredKeys,
        Func<T, ProcKey> keyOf,
        Func<ProcKey, T> resolve,
        HashSet<ProcKey> scratch,
        int bulkThreshold = 32,
        List<T>? bulkBuffer = null,
        Action<IList<T>>? replaceAll = null,
        bool forceReplaceAll = false)
    {
        // 批量展开/折叠：逐条 Insert 会触发几百次 CollectionChanged，
        // ListCollectionView 会同步重建/重排，直接把 UI 卡死。
        // 数量差超过阈值（或调用方明确要求整表换序）时整表 Reset 一次。
        if (bulkBuffer is not null &&
            replaceAll is not null &&
            (forceReplaceAll || Math.Abs(desiredKeys.Count - target.Count) > bulkThreshold))
        {
            bulkBuffer.Clear();
            for (int i = 0; i < desiredKeys.Count; i++)
                bulkBuffer.Add(resolve(desiredKeys[i]));

            replaceAll(bulkBuffer);
            return;
        }

        scratch.Clear();
        for (int i = 0; i < desiredKeys.Count; i++)
            scratch.Add(desiredKeys[i]);

        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!scratch.Contains(keyOf(target[i])))
                target.RemoveAt(i);
        }

        int t = 0;

        for (int i = 0; i < desiredKeys.Count; i++)
        {
            ProcKey key = desiredKeys[i];

            if (t < target.Count && keyOf(target[t]).Equals(key))
            {
                t++;
                continue;
            }

            int existing = -1;
            for (int j = t + 1; j < target.Count; j++)
            {
                if (keyOf(target[j]).Equals(key))
                {
                    existing = j;
                    break;
                }
            }

            if (existing >= 0)
            {
                T item = target[existing];
                target.RemoveAt(existing);
                target.Insert(t, item);
            }
            else
            {
                target.Insert(t, resolve(key));
            }

            t++;
        }
    }
}

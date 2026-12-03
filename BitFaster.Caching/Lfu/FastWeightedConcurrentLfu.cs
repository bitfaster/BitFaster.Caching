using System.Collections.Generic;
using BitFaster.Caching.Scheduler;

namespace BitFaster.Caching.Lfu
{
    internal sealed class FastWeightedConcurrentLfu<K, V, N, P> : WeightedConcurrentLfuBase<K, V, N, P, NoEventPolicy<K, V>>
        where K : notnull
        where N : LfuNode<K, V>
        where P : struct, INodePolicy<K, V, N, NoEventPolicy<K, V>>, INodeWeight<N>
    {
        internal FastWeightedConcurrentLfu(int concurrencyLevel, int capacity, IScheduler scheduler, IEqualityComparer<K> comparer, P nodePolicy)
            : base(concurrencyLevel, capacity, scheduler, comparer, nodePolicy)
        {
        }

        public override Optional<ICacheEvents<K, V>> Events => Optional<ICacheEvents<K, V>>.None();
    }
}

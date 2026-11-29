namespace BitFaster.Caching.Lfu
{
    internal sealed class WeightBoundedAccessOrderNode<K, V> : LfuNode<K, V>
        where K : notnull
    {
        internal WeightBoundedAccessOrderNode(K key, V value, int weight)
            : base(key, value)
        {
            this.Weight = weight;
        }

        internal volatile int Weight;

        // Only maintenance changes AccountedWeight: buffered updates must discount the last accounted weight.
        internal int AccountedWeight;
    }

    internal sealed class WeightBoundedTimeOrderNode<K, V> : TimeOrderNode<K, V>
        where K : notnull
    {
        internal WeightBoundedTimeOrderNode(K key, V value, int weight)
            : base(key, value)
        {
            this.Weight = weight;
        }

        internal volatile int Weight;
        internal int AccountedWeight;
    }
}

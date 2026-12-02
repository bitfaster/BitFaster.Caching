using System;
using System.Runtime.CompilerServices;

namespace BitFaster.Caching.Lfu
{
    internal struct WeightBoundedAccessOrderPolicy<K, V, E> : INodePolicy<K, V, WeightBoundedAccessOrderNode<K, V>, E>, INodeWeight<WeightBoundedAccessOrderNode<K, V>>
        where K : notnull
        where E : struct, IEventPolicy<K, V>
    {
        private readonly IWeightCalculator<K, V> weightCalculator;
        internal WeightBoundedEvictionPolicy<K, V, WeightBoundedAccessOrderNode<K, V>, WeightBoundedAccessOrderPolicy<K, V, E>> eviction;

        internal WeightBoundedAccessOrderPolicy(IWeightCalculator<K, V> weightCalculator)
        {
            this.weightCalculator = weightCalculator;
            this.eviction = null!;
        }

        public LfuEvictionPolicy<K, V> Eviction => this.eviction;
        public IExpiryCalculator<K, V>? ExpiryCalculator => null;

        public void Initialize(int capacity)
        {
            this.eviction = new WeightBoundedEvictionPolicy<K, V, WeightBoundedAccessOrderNode<K, V>, WeightBoundedAccessOrderPolicy<K, V, E>>(capacity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public WeightBoundedAccessOrderNode<K, V> Create(K key, V value)
        {
            return new WeightBoundedAccessOrderNode<K, V>(key, value, WeightCalculator.GetValidatedWeight(this.weightCalculator, key, value));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool UpdateValue(WeightBoundedAccessOrderNode<K, V> node, V value)
        {
            int weight = WeightCalculator.GetValidatedWeight(this.weightCalculator, node.Key, value);
            bool weightChanged = weight != node.Weight;
            node.Value = value;
            node.Weight = weight;
            return weightChanged;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsExpired(WeightBoundedAccessOrderNode<K, V> node) => false;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnRead(WeightBoundedAccessOrderNode<K, V> node)
        {
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnWrite(WeightBoundedAccessOrderNode<K, V> node)
        {
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AfterRead(WeightBoundedAccessOrderNode<K, V> node)
        {
            this.eviction.OnAccess(node);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool AfterWrite<P>(ref ConcurrentLfuCore<K, V, WeightBoundedAccessOrderNode<K, V>, P, E> cache, WeightBoundedAccessOrderNode<K, V> node)
            where P : struct, INodePolicy<K, V, WeightBoundedAccessOrderNode<K, V>, E>
        {
            return this.eviction.OnWrite(ref cache, node);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnEvict(WeightBoundedAccessOrderNode<K, V> node)
        {
            this.eviction.Remove(node);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ExpireEntries<P>(ref ConcurrentLfuCore<K, V, WeightBoundedAccessOrderNode<K, V>, P, E> cache)
            where P : struct, INodePolicy<K, V, WeightBoundedAccessOrderNode<K, V>, E>
        {
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EvictEntries<P>(ref ConcurrentLfuCore<K, V, WeightBoundedAccessOrderNode<K, V>, P, E> cache, CmSketch<K> sketch, ItemRemovedReason reason)
            where P : struct, INodePolicy<K, V, WeightBoundedAccessOrderNode<K, V>, E>
        {
            this.eviction.EvictEntries(ref cache, sketch, reason);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OptimizePartitioning(ICacheMetrics metrics, int sampleThreshold)
        {
            this.eviction.OptimizePartitioning(metrics, sampleThreshold);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetWeight(WeightBoundedAccessOrderNode<K, V> node) => node.Weight;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetAccountedWeight(WeightBoundedAccessOrderNode<K, V> node) => node.AccountedWeight;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetAccountedWeight(WeightBoundedAccessOrderNode<K, V> node, int weight) => node.AccountedWeight = weight;
    }

    internal struct WeightBoundedExpireAfterPolicy<K, V, E> : INodePolicy<K, V, WeightBoundedTimeOrderNode<K, V>, E>, INodeWeight<WeightBoundedTimeOrderNode<K, V>>
        where K : notnull
        where E : struct, IEventPolicy<K, V>
    {
        private readonly IWeightCalculator<K, V> weightCalculator;
        private ExpiryPolicy<K, V> expiry;
        internal WeightBoundedEvictionPolicy<K, V, WeightBoundedTimeOrderNode<K, V>, WeightBoundedExpireAfterPolicy<K, V, E>> eviction;

        internal WeightBoundedExpireAfterPolicy(IWeightCalculator<K, V> weightCalculator, IExpiryCalculator<K, V> expiryCalculator)
        {
            this.weightCalculator = weightCalculator;
            this.expiry = new ExpiryPolicy<K, V>(expiryCalculator);
            this.eviction = null!;
        }

        public LfuEvictionPolicy<K, V> Eviction => this.eviction;
        public IExpiryCalculator<K, V> ExpiryCalculator => this.expiry.Calculator;

        public void Initialize(int capacity)
        {
            this.eviction = new WeightBoundedEvictionPolicy<K, V, WeightBoundedTimeOrderNode<K, V>, WeightBoundedExpireAfterPolicy<K, V, E>>(capacity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public WeightBoundedTimeOrderNode<K, V> Create(K key, V value)
        {
            int weight = WeightCalculator.GetValidatedWeight(this.weightCalculator, key, value);
            return new WeightBoundedTimeOrderNode<K, V>(key, value, weight) { TimeToExpire = this.expiry.GetExpireAfterCreate(key, value) };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool UpdateValue(WeightBoundedTimeOrderNode<K, V> node, V value)
        {
            int weight = WeightCalculator.GetValidatedWeight(this.weightCalculator, node.Key, value);
            bool weightChanged = weight != node.Weight;
            node.Value = value;
            node.Weight = weight;
            return weightChanged;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsExpired(WeightBoundedTimeOrderNode<K, V> node) => this.expiry.IsExpired(node);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnRead(WeightBoundedTimeOrderNode<K, V> node) => this.expiry.OnRead(node);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnWrite(WeightBoundedTimeOrderNode<K, V> node) => this.expiry.OnWrite(node);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AfterRead(WeightBoundedTimeOrderNode<K, V> node)
        {
            this.eviction.OnAccess(node);
            this.expiry.AfterRead(node);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool AfterWrite<P>(ref ConcurrentLfuCore<K, V, WeightBoundedTimeOrderNode<K, V>, P, E> cache, WeightBoundedTimeOrderNode<K, V> node)
            where P : struct, INodePolicy<K, V, WeightBoundedTimeOrderNode<K, V>, E>
        {
            bool updated = this.eviction.OnWrite(ref cache, node);
            if (!node.WasRemoved)
            {
                this.expiry.AfterWrite(node);
            }

            return updated;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnEvict(WeightBoundedTimeOrderNode<K, V> node)
        {
            this.eviction.Remove(node);
            TimerWheel<K, V>.Deschedule(node);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ExpireEntries<P>(ref ConcurrentLfuCore<K, V, WeightBoundedTimeOrderNode<K, V>, P, E> cache)
            where P : struct, INodePolicy<K, V, WeightBoundedTimeOrderNode<K, V>, E>
        {
            this.expiry.ExpireEntries(ref cache);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EvictEntries<P>(ref ConcurrentLfuCore<K, V, WeightBoundedTimeOrderNode<K, V>, P, E> cache, CmSketch<K> sketch, ItemRemovedReason reason)
            where P : struct, INodePolicy<K, V, WeightBoundedTimeOrderNode<K, V>, E>
        {
            this.eviction.EvictEntries(ref cache, sketch, reason);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OptimizePartitioning(ICacheMetrics metrics, int sampleThreshold)
        {
            this.eviction.OptimizePartitioning(metrics, sampleThreshold);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetWeight(WeightBoundedTimeOrderNode<K, V> node) => node.Weight;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetAccountedWeight(WeightBoundedTimeOrderNode<K, V> node) => node.AccountedWeight;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetAccountedWeight(WeightBoundedTimeOrderNode<K, V> node, int weight) => node.AccountedWeight = weight;
    }

    internal static class WeightCalculator
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int GetValidatedWeight<K, V>(IWeightCalculator<K, V> weightCalculator, K key, V value)
        {
            int weight = weightCalculator.GetWeight(key, value);
            if (weight < 0)
                Throw.ArgOutOfRange(nameof(weight), "Weight calculator must return a non-negative weight.");

            return weight;
        }
    }
}

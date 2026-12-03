using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BitFaster.Caching.Atomic;
using BitFaster.Caching.Lfu;
using BitFaster.Caching.Scheduler;
using FluentAssertions;
using Xunit;

namespace BitFaster.Caching.UnitTests.Lfu
{
    public class ConcurrentLfuBuilderTests
    {
        [Fact]
        public void BuildWithWeightedEntriesEvictsWhenTotalWeightExceedsCapacity()
        {
            var cache = CreateWeightedBuilder().Build();

            AssertWeightEvictionWithoutEvents(cache);
            cache.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfter.HasValue.Should().BeFalse();
            ((ITimePolicy)cache).TimeToLive.Should().Be(TimeSpan.Zero);
        }

        [Fact]
        public void BuildWithWeightedEntriesAndEventsRaisesItemRemovedOnWeightEviction()
        {
            var cache = CreateWeightedBuilder()
                .WithEvents()
                .Build();

            AssertWeightEvictionWithEvents(cache);
            cache.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfter.HasValue.Should().BeFalse();
            ((ITimePolicy)cache).TimeToLive.Should().Be(TimeSpan.Zero);
        }

        [Fact]
        public void BuildWithWeightedEntriesExposesExpireAfterWritePolicy()
        {
            var timeToLive = TimeSpan.FromMinutes(10);
            var cache = CreateWeightedBuilder()
                .WithExpireAfterWrite(timeToLive)
                .Build();

            AssertWeightEvictionWithoutEvents(cache);
            cache.Policy.ExpireAfterWrite.HasValue.Should().BeTrue();
            cache.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfter.HasValue.Should().BeFalse();
            ((ITimePolicy)cache).TimeToLive.Should().Be(timeToLive);
        }

        [Fact]
        public void BuildWithWeightedEntriesAndEventsExposesExpireAfterWritePolicy()
        {
            var timeToLive = TimeSpan.FromMinutes(10);
            var cache = CreateWeightedBuilder()
                .WithExpireAfterWrite(timeToLive)
                .WithEvents()
                .Build();

            AssertWeightEvictionWithEvents(cache);
            cache.Policy.ExpireAfterWrite.HasValue.Should().BeTrue();
            cache.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfter.HasValue.Should().BeFalse();
            ((ITimePolicy)cache).TimeToLive.Should().Be(timeToLive);
        }

        [Fact]
        public void BuildWithWeightedEntriesExposesExpireAfterAccessPolicy()
        {
            var timeToLive = TimeSpan.FromMinutes(10);
            var cache = CreateWeightedBuilder()
                .WithExpireAfterAccess(timeToLive)
                .Build();

            AssertWeightEvictionWithoutEvents(cache);
            cache.Policy.ExpireAfterAccess.HasValue.Should().BeTrue();
            cache.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfter.HasValue.Should().BeFalse();
            ((ITimePolicy)cache).TimeToLive.Should().Be(timeToLive);
        }

        [Fact]
        public void BuildWithWeightedEntriesAndEventsExposesExpireAfterAccessPolicy()
        {
            var timeToLive = TimeSpan.FromMinutes(10);
            var cache = CreateWeightedBuilder()
                .WithExpireAfterAccess(timeToLive)
                .WithEvents()
                .Build();

            AssertWeightEvictionWithEvents(cache);
            cache.Policy.ExpireAfterAccess.HasValue.Should().BeTrue();
            cache.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfter.HasValue.Should().BeFalse();
            ((ITimePolicy)cache).TimeToLive.Should().Be(timeToLive);
        }

        [Fact]
        public void BuildWithWeightedEntriesExposesCustomExpiryPolicy()
        {
            var cache = CreateWeightedBuilder()
                .WithExpireAfter(new TestExpiryCalculator<int, int>((k, v) => Duration.FromMinutes(10)))
                .Build();

            AssertWeightEvictionWithoutEvents(cache);
            cache.Policy.ExpireAfter.HasValue.Should().BeTrue();
            cache.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            ((ITimePolicy)cache).TimeToLive.Should().Be(TimeSpan.Zero);
        }

        [Fact]
        public void BuildWithWeightedEntriesAndEventsExposesCustomExpiryPolicy()
        {
            var cache = CreateWeightedBuilder()
                .WithExpireAfter(new TestExpiryCalculator<int, int>((k, v) => Duration.FromMinutes(10)))
                .WithEvents()
                .Build();

            AssertWeightEvictionWithEvents(cache);
            cache.Policy.ExpireAfter.HasValue.Should().BeTrue();
            cache.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
            cache.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            ((ITimePolicy)cache).TimeToLive.Should().Be(TimeSpan.Zero);
        }

        [Theory]
        [InlineData(0L, 4)]
        [InlineData(3L, 3)]
        [InlineData(long.MaxValue, 1)]
        public void TrimWithoutEventsRemovesRequestedWeightAndRetainsZeroWeightEntries(long weightToTrim, int expectedCount)
        {
            var cache = CreateWeightedBuilder().Build();
            cache.AddOrUpdate(0, 0);
            cache.AddOrUpdate(1, 3);
            cache.AddOrUpdate(2, 3);
            cache.AddOrUpdate(3, 3);

            cache.Policy.WeightBoundedEviction.Value.Trim(weightToTrim);

            cache.Count.Should().Be(expectedCount);
            cache.Keys.Should().Contain(0);
        }

        [Fact]
        public async Task TryGetWeightOnAsyncCacheWithExpiryWithoutEventsReturnsUpdatedWeight()
        {
            var cache = CreateWeightedBuilder()
                .WithExpireAfterWrite(TimeSpan.FromMinutes(10))
                .AsAsyncCache()
                .Build();
            await cache.GetOrAddAsync(1, _ => Task.FromResult(2));
            cache.TryUpdate(1, 7).Should().BeTrue();

            cache.Policy.WeightBoundedEviction.Value.TryGetWeight(1, out var weight).Should().BeTrue();

            weight.Should().Be(7);
        }

        [Fact]
        public void WithWeightedEntriesRejectsNullWeightCalculator()
        {
            Action configure = () => new ConcurrentLfuBuilder<int, int>().WithWeightedEntries(null);

            configure.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void BuildWithAtomicGetOrAddRejectsIncompatibleWeightCalculator()
        {
            var builder = new ConcurrentLfuBuilder<int, int>()
                .WithWeightedEntries(new TestWeightCalculator<int, int>((k, v) => v))
                .WithAtomicGetOrAdd();
            Action build = () => builder.Build();

            build.Should().Throw<InvalidOperationException>().WithMessage("*IWeightCalculator*");
        }

        [Fact]
        public void BuildAsScopedCacheRejectsIncompatibleWeightCalculator()
        {
            var builder = new ConcurrentLfuBuilder<int, Disposable>()
                .WithWeightedEntries(new TestWeightCalculator<int, Disposable>((k, v) => 1))
                .AsScopedCache();
            Action build = () => builder.Build();

            build.Should().Throw<InvalidOperationException>().WithMessage("*IWeightCalculator*");
        }

        [Fact]
        public void TestConcurrencyLevel()
        {
            var b = new ConcurrentLfuBuilder<int, int>()
                .WithConcurrencyLevel(0);

            Action constructor = () => { var x = b.Build(); };

            constructor.Should().Throw<ArgumentOutOfRangeException>();
        }

        [Fact]
        public void TestIntCapacity()
        {
            ICache<int, int> lfu = new ConcurrentLfuBuilder<int, int>()
                .WithCapacity(3)
                .Build();

            lfu.Policy.Eviction.Value.Capacity.Should().Be(3);
            lfu.Policy.WeightBoundedEviction.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestScheduler()
        {
            ICache<int, int> lfu = new ConcurrentLfuBuilder<int, int>()
                .WithScheduler(new NullScheduler())
                .WithEvents()
                .Build();

            var clfu = lfu as ConcurrentLfu<int, int>;
            clfu!.Scheduler.Should().BeOfType<NullScheduler>();
        }

        [Fact]
        public void TestComparer()
        {
            ICache<string, int> lfu = new ConcurrentLfuBuilder<string, int>()
                .WithKeyComparer(StringComparer.OrdinalIgnoreCase)
                .Build();

            lfu.GetOrAdd("a", k => 1);
            lfu.TryGet("A", out var value).Should().BeTrue();
        }

        [Fact]
        public void TestWithEvents()
        {
            ICache<string, int> lfu = new ConcurrentLfuBuilder<string, int>()
                .WithEvents()
                .Build();

            lfu.Should().BeAssignableTo<ConcurrentLfu<string, int>>();

            lfu.Events.HasValue.Should().BeTrue();
            lfu.Policy.WeightBoundedEviction.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestExpireAfterAccess()
        {
            ICache<string, int> expireAfterAccess = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfterAccess(TimeSpan.FromSeconds(1))
                .Build();

            expireAfterAccess.Should().BeAssignableTo<FastConcurrentLfu<string, int, TimeOrderNode<string, int>, ExpireAfterPolicy<string, int, NoEventPolicy<string, int>>>>();

            expireAfterAccess.Policy.ExpireAfterAccess.HasValue.Should().BeTrue();
            expireAfterAccess.Policy.ExpireAfterAccess.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));
            expireAfterAccess.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
            expireAfterAccess.Policy.ExpireAfter.HasValue.Should().BeFalse();

            expireAfterAccess.Events.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestExpireAfterAccessWithEvents()
        {
            ICache<string, int> expireAfterAccess = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfterAccess(TimeSpan.FromSeconds(1))
                .WithEvents()
                .Build();

            expireAfterAccess.Should().BeAssignableTo<ConcurrentTLfu<string, int>>();

            expireAfterAccess.Policy.ExpireAfterAccess.HasValue.Should().BeTrue();
            expireAfterAccess.Policy.ExpireAfterAccess.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));
            expireAfterAccess.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
            expireAfterAccess.Policy.ExpireAfter.HasValue.Should().BeFalse();

            expireAfterAccess.Events.HasValue.Should().BeTrue();
        }

        [Fact]
        public void TestExpireAfterWrite()
        {
            ICache<string, int> expireAfterWrite = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfterWrite(TimeSpan.FromSeconds(1))
                .Build();

            expireAfterWrite.Should().BeAssignableTo<FastConcurrentLfu<string, int, TimeOrderNode<string, int>, ExpireAfterPolicy<string, int, NoEventPolicy<string, int>>>>();

            expireAfterWrite.Policy.ExpireAfterWrite.HasValue.Should().BeTrue();
            expireAfterWrite.Policy.ExpireAfterWrite.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));

            expireAfterWrite.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            expireAfterWrite.Policy.ExpireAfter.HasValue.Should().BeFalse();

            expireAfterWrite.Events.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestExpireAfterWriteWithEvents()
        {
            ICache<string, int> expireAfterWrite = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfterWrite(TimeSpan.FromSeconds(1))
                .WithEvents()
                .Build();

            expireAfterWrite.Should().BeAssignableTo<ConcurrentTLfu<string, int>>();

            expireAfterWrite.Policy.ExpireAfterWrite.HasValue.Should().BeTrue();
            expireAfterWrite.Policy.ExpireAfterWrite.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));

            expireAfterWrite.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            expireAfterWrite.Policy.ExpireAfter.HasValue.Should().BeFalse();

            expireAfterWrite.Events.HasValue.Should().BeTrue();
        }

        [Fact]
        public void TestExpireAfterAccessAndExpireAfterWriteThrows()
        {
            var builder = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfterAccess(TimeSpan.FromSeconds(1))
                .WithExpireAfterWrite(TimeSpan.FromSeconds(2));

            Action act = () => builder.Build();
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void TestExpireAfter()
        {
            ICache<string, int> expireAfter = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfter(new TestExpiryCalculator<string, int>((k, v) => Duration.FromMinutes(5)))
                .Build();

            expireAfter.Should().BeAssignableTo<FastConcurrentLfu<string, int, TimeOrderNode<string, int>, ExpireAfterPolicy<string, int, NoEventPolicy<string, int>>>>();

            expireAfter.Policy.ExpireAfter.HasValue.Should().BeTrue();

            expireAfter.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            expireAfter.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestExpireAfterWithEvents()
        {
            ICache<string, int> expireAfter = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfter(new TestExpiryCalculator<string, int>((k, v) => Duration.FromMinutes(5)))
                .WithEvents()
                .Build();

            expireAfter.Should().BeAssignableTo<ConcurrentTLfu<string, int>>();

            expireAfter.Policy.ExpireAfter.HasValue.Should().BeTrue();

            expireAfter.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            expireAfter.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestAsyncExpireAfter()
        {
            IAsyncCache<string, int> expireAfter = new ConcurrentLfuBuilder<string, int>()
                .AsAsyncCache()
                .WithExpireAfter(new TestExpiryCalculator<string, int>((k, v) => Duration.FromMinutes(5)))
                .Build();

            expireAfter.Should().BeAssignableTo<FastConcurrentLfu<string, int, TimeOrderNode<string, int>, ExpireAfterPolicy<string, int, NoEventPolicy<string, int>>>>();

            expireAfter.Policy.ExpireAfter.HasValue.Should().BeTrue();

            expireAfter.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
            expireAfter.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestExpireAfterWriteAndExpireAfterThrows()
        {
            var builder = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfterWrite(TimeSpan.FromSeconds(1))
                .WithExpireAfter(new TestExpiryCalculator<string, int>((k, v) => Duration.FromMinutes(5)));

            Action act = () => builder.Build();
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void TestExpireAfterAccessAndExpireAfterThrows()
        {
            var builder = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfterAccess(TimeSpan.FromSeconds(1))
                .WithExpireAfter(new TestExpiryCalculator<string, int>((k, v) => Duration.FromMinutes(5)));

            Action act = () => builder.Build();
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void TestExpireAfterAccessAndWriteAndExpireAfterThrows()
        {
            var builder = new ConcurrentLfuBuilder<string, int>()
                .WithExpireAfterWrite(TimeSpan.FromSeconds(1))
                .WithExpireAfterAccess(TimeSpan.FromSeconds(1))
                .WithExpireAfter(new TestExpiryCalculator<string, int>((k, v) => Duration.FromMinutes(5)));

            Action act = () => builder.Build();
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void TestScopedWithExpireAfterThrows()
        {
            var builder = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfter(new TestExpiryCalculator<string, Disposable>((k, v) => Duration.FromMinutes(5)))
                .AsScopedCache();

            Action act = () => builder.Build();
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void TestScopedAtomicWithExpireAfterThrows()
        {
            var builder = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfter(new TestExpiryCalculator<string, Disposable>((k, v) => Duration.FromMinutes(5)))
                .AsScopedCache()
                .WithAtomicGetOrAdd();

            Action act = () => builder.Build();
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void TestAsyncScopedWithExpireAfterThrows()
        {
            var builder = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfter(new TestExpiryCalculator<string, Disposable>((k, v) => Duration.FromMinutes(5)))
                .AsAsyncCache()
                .AsScopedCache();

            Action act = () => builder.Build();
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void TestAsyncScopedAtomicWithExpireAfterThrows()
        {
            var builder = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfter(new TestExpiryCalculator<string, Disposable>((k, v) => Duration.FromMinutes(5)))
                .AsAsyncCache()
                .AsScopedCache()
                .WithAtomicGetOrAdd();

            Action act = () => builder.Build();
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void TestScopedWithExpireAfterWrite()
        {
            var expireAfterWrite = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfterWrite(TimeSpan.FromSeconds(1))
                .AsScopedCache()
                .Build();

            expireAfterWrite.Policy.ExpireAfterWrite.HasValue.Should().BeTrue();
            expireAfterWrite.Policy.ExpireAfterWrite.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));
            expireAfterWrite.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestScopedWithExpireAfterAccess()
        {
            var expireAfterAccess = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfterAccess(TimeSpan.FromSeconds(1))
                .AsScopedCache()
                .Build();

            expireAfterAccess.Policy.ExpireAfterAccess.HasValue.Should().BeTrue();
            expireAfterAccess.Policy.ExpireAfterAccess.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));
            expireAfterAccess.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestAtomicWithExpireAfterWrite()
        {
            var expireAfterWrite = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfterWrite(TimeSpan.FromSeconds(1))
                .WithAtomicGetOrAdd()
                .Build();

            expireAfterWrite.Policy.ExpireAfterWrite.HasValue.Should().BeTrue();
            expireAfterWrite.Policy.ExpireAfterWrite.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));
            expireAfterWrite.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestAtomicWithExpireAfterAccess()
        {
            var expireAfterAccess = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfterAccess(TimeSpan.FromSeconds(1))
                .WithAtomicGetOrAdd()
                .Build();

            expireAfterAccess.Policy.ExpireAfterAccess.HasValue.Should().BeTrue();
            expireAfterAccess.Policy.ExpireAfterAccess.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));
            expireAfterAccess.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestScopedAtomicWithExpireAfterWrite()
        {
            var expireAfterWrite = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfterWrite(TimeSpan.FromSeconds(1))
                .AsScopedCache()
                .WithAtomicGetOrAdd()
                .Build();

            expireAfterWrite.Policy.ExpireAfterWrite.HasValue.Should().BeTrue();
            expireAfterWrite.Policy.ExpireAfterWrite.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));
            expireAfterWrite.Policy.ExpireAfterAccess.HasValue.Should().BeFalse();
        }

        [Fact]
        public void TestScopedAtomicWithExpireAfterAccess()
        {
            var expireAfterAccess = new ConcurrentLfuBuilder<string, Disposable>()
                .WithExpireAfterAccess(TimeSpan.FromSeconds(1))
                .AsScopedCache()
                .WithAtomicGetOrAdd()
                .Build();

            expireAfterAccess.Policy.ExpireAfterAccess.HasValue.Should().BeTrue();
            expireAfterAccess.Policy.ExpireAfterAccess.Value.TimeToLive.Should().Be(TimeSpan.FromSeconds(1));
            expireAfterAccess.Policy.ExpireAfterWrite.HasValue.Should().BeFalse();
        }

        // 1
        [Fact]
        public void WithScopedValues()
        {
            IScopedCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .AsScopedCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeOfType<ScopedCache<int, Disposable>>();
            lru.Policy.Eviction.Value.Capacity.Should().Be(3);
        }

        // 2
        [Fact]
        public void WithAtomicFactory()
        {
            ICache<int, int> lru = new ConcurrentLfuBuilder<int, int>()
                .WithAtomicGetOrAdd()
                .WithCapacity(3)
                .Build();

            lru.Should().BeOfType<AtomicFactoryCache<int, int>>();
        }

        // 3
        [Fact]
        public void AsAsync()
        {
            IAsyncCache<int, int> lru = new ConcurrentLfuBuilder<int, int>()
                .AsAsyncCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IAsyncCache<int, int>>();
        }

        // 4
        [Fact]
        public void WithAtomicWithScope()
        {
            IScopedCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .WithAtomicGetOrAdd()
                .AsScopedCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeOfType<AtomicFactoryScopedCache<int, Disposable>>();
            lru.Policy.Eviction.Value.Capacity.Should().Be(3);
        }

        // 5
        [Fact]
        public void WithScopedWithAtomic()
        {
            IScopedCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .AsScopedCache()
                .WithAtomicGetOrAdd()
                .WithCapacity(3)
                .Build();

            lru.Should().BeOfType<AtomicFactoryScopedCache<int, Disposable>>();
            lru.Policy.Eviction.Value.Capacity.Should().Be(3);
        }

        // 6
        [Fact]
        public void AsAsyncWithScoped()
        {
            IScopedAsyncCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .AsAsyncCache()
                .AsScopedCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IScopedAsyncCache<int, Disposable>>();

            lru.Policy.Eviction.Value.Capacity.Should().Be(3);
        }

        // 7
        [Fact]
        public void WithScopedAsAsync()
        {
            IScopedAsyncCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .AsScopedCache()
                .AsAsyncCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IScopedAsyncCache<int, Disposable>>();
            lru.Policy.Eviction.Value.Capacity.Should().Be(3);
        }

        // 8
        [Fact]
        public void WithAtomicAsAsync()
        {
            IAsyncCache<int, int> lru = new ConcurrentLfuBuilder<int, int>()
                .WithAtomicGetOrAdd()
                .AsAsyncCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IAsyncCache<int, int>>();
        }

        // 9
        [Fact]
        public void AsAsyncWithAtomic()
        {
            IAsyncCache<int, int> lru = new ConcurrentLfuBuilder<int, int>()
                .AsAsyncCache()
                .WithAtomicGetOrAdd()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IAsyncCache<int, int>>();
        }

        // 10
        [Fact]
        public void WithAtomicWithScopedAsAsync()
        {
            IScopedAsyncCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .WithAtomicGetOrAdd()
                .AsScopedCache()
                .AsAsyncCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IScopedAsyncCache<int, Disposable>>();
        }

        // 11
        [Fact]
        public void WithAtomicAsAsyncWithScoped()
        {
            IScopedAsyncCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .WithAtomicGetOrAdd()
                .AsAsyncCache()
                .AsScopedCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IScopedAsyncCache<int, Disposable>>();
        }

        // 12
        [Fact]
        public void WithScopedWithAtomicAsAsync()
        {
            IScopedAsyncCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .AsScopedCache()
                .WithAtomicGetOrAdd()
                .AsAsyncCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IScopedAsyncCache<int, Disposable>>();
        }

        // 13
        [Fact]
        public void WithScopedAsAsyncWithAtomic()
        {
            IScopedAsyncCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .AsScopedCache()
                .AsAsyncCache()
                .WithAtomicGetOrAdd()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IScopedAsyncCache<int, Disposable>>();
        }

        // 14
        [Fact]
        public void AsAsyncWithScopedWithAtomic()
        {
            IScopedAsyncCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .AsAsyncCache()
                .AsScopedCache()
                .WithAtomicGetOrAdd()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IScopedAsyncCache<int, Disposable>>();
        }

        // 15
        [Fact]
        public void AsAsyncWithAtomicWithScoped()
        {
            IScopedAsyncCache<int, Disposable> lru = new ConcurrentLfuBuilder<int, Disposable>()
                .AsAsyncCache()
                .WithAtomicGetOrAdd()
                .AsScopedCache()
                .WithCapacity(3)
                .Build();

            lru.Should().BeAssignableTo<IScopedAsyncCache<int, Disposable>>();
        }

        private static ConcurrentLfuBuilder<int, int> CreateWeightedBuilder()
        {
            return new ConcurrentLfuBuilder<int, int>()
                .WithCapacity(10)
                .WithScheduler(new ForegroundScheduler())
                .WithWeightedEntries(new TestWeightCalculator<int, int>((key, value) => value));
        }

        private static void AssertWeightEvictionWithoutEvents(ICache<int, int> cache)
        {
            cache.Events.HasValue.Should().BeFalse();

            AssertEvictsWhenOverWeightBudget(cache);
        }

        private static void AssertWeightEvictionWithEvents(ICache<int, int> cache)
        {
            cache.Events.HasValue.Should().BeTrue();

            var removed = new List<ItemRemovedEventArgs<int, int>>();
            cache.Events.Value.ItemRemoved += (sender, args) => removed.Add(args);

            AssertEvictsWhenOverWeightBudget(cache);
            removed.Should().ContainSingle().Which.Reason.Should().Be(ItemRemovedReason.Evicted);
        }

        private static void AssertEvictsWhenOverWeightBudget(ICache<int, int> cache)
        {
            cache.Should().NotBeAssignableTo<IBoundedPolicy>();
            cache.Policy.Eviction.HasValue.Should().BeFalse();
            cache.Policy.WeightBoundedEviction.HasValue.Should().BeTrue();
            cache.Policy.WeightBoundedEviction.Value.Should().BeSameAs(cache);
            cache.Policy.WeightBoundedEviction.Value.Capacity.Should().Be(10);

            cache.AddOrUpdate(1, 6);
            cache.AddOrUpdate(2, 6);

            cache.Count.Should().Be(1);
        }
    }
}

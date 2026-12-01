using System;
using System.Linq;
using System.Reflection;
using BitFaster.Caching.Buffers;
using FluentAssertions;
using Xunit;

namespace BitFaster.Caching.UnitTests.Buffers
{
    public class StripedMpscBufferTests
    {
        const int bufferSize = 16;
        const int stripeCount = 2;
        private readonly StripedMpscBuffer<string> buffer = new StripedMpscBuffer<string>(stripeCount, bufferSize);

        [Theory]
        [InlineData(0, 4, "initialStripeCount")]
        [InlineData(-1, 4, "initialStripeCount")]
        [InlineData((1 << 30) + 1, 4, "initialStripeCount")]
        [InlineData(1, 0, "maxStripeCount")]
        [InlineData(1, -1, "maxStripeCount")]
        [InlineData(1, (1 << 30) + 1, "maxStripeCount")]
        [InlineData(8, 4, "maxStripeCount")]
        public void ConstructorWithInvalidStripeCountsThrowsArgumentOutOfRangeException(int initialStripeCount, int maxStripeCount, string parameterName)
        {
            Action create = () => new StripedMpscBuffer<string>(initialStripeCount, maxStripeCount, bufferSize);

            create.Should().Throw<ArgumentOutOfRangeException>().WithParameterName(parameterName);
        }

        [Theory]
        [InlineData(1, 5, 1)]
        [InlineData(3, 5, 4)]
        [InlineData(7, 5, 8)]
        public void ConstructorWithNonPowerOfTwoStripeCountsAllocatesRoundedInitialStripeCount(int initialStripeCount, int maxStripeCount, int expectedStripeCount)
        {
            var growable = new StripedMpscBuffer<string>(initialStripeCount, maxStripeCount, bufferSize);

            GetAllocatedStripeCount(growable).Should().Be(expectedStripeCount);
        }

        [Theory]
        [InlineData(1, 5, 16, 128)]
        [InlineData(3, 5, 17, 256)]
        public void CapacityWithGrowableStripesReturnsRoundedMaximumCapacity(int initialStripeCount, int maxStripeCount, int bufferSize, int expectedCapacity)
        {
            var growable = new StripedMpscBuffer<string>(initialStripeCount, maxStripeCount, bufferSize);

            growable.Capacity.Should().Be(expectedCapacity);
        }

        [Fact]
        public void TryAddWhenInitialStripeIsFullReturnsFullWithoutGrowing()
        {
            var growable = new StripedMpscBuffer<string>(1, 8, 2);
            growable.TryAdd("first").Should().Be(BufferStatus.Success);
            growable.TryAdd("second").Should().Be(BufferStatus.Success);

            growable.TryAdd("overflow").Should().Be(BufferStatus.Full);

            GetAllocatedStripeCount(growable).Should().Be(1);
            growable.Count.Should().Be(2);
        }

        [Fact]
        public void TryAddWithEqualInitialAndMaximumStripeCountsRemainsBounded()
        {
            var growable = new StripedMpscBuffer<string>(2, 2, 2);
            for (var i = 0; i < 4; i++)
            {
                growable.TryAdd(i.ToString()).Should().Be(BufferStatus.Success);
            }

            growable.TryAdd("overflow").Should().Be(BufferStatus.Full);

            growable.Capacity.Should().Be(4);
            growable.Count.Should().Be(4);
        }

        [Fact]
        public void DrainToAfterGrowingReadsItemsAddedThroughOriginalStripeSnapshot()
        {
            var growable = new StripedMpscBuffer<string>(1, 8, 2);
            var originalBuffers = GetBuffers(growable);
            growable.TryAdd("before growth").Should().Be(BufferStatus.Success);

            typeof(StripedMpscBuffer<string>).GetMethod("TryGrow", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(growable, new object[] { originalBuffers });
            GetAllocatedStripeCount(growable).Should().Be(2);
            originalBuffers[0].TryAdd("after growth").Should().Be(BufferStatus.Success);

            var output = new string[2];
            growable.DrainTo(output).Should().Be(2);
            output.Should().Equal("before growth", "after growth");
        }

#if NETCOREAPP3_0_OR_GREATER
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(16)]
        [InlineData(20)]
        [InlineData(32)]
        [InlineData(40)]
        public void DrainToSpanWithOffsetAndLimitedLengthPreservesItemsOutsideDestination(int length)
        {
            var growable = new StripedMpscBuffer<string>(2, 8, bufferSize);
            var expected = Enumerable.Range(0, bufferSize * 2).Select(i => i.ToString()).ToArray();
            foreach (var item in expected)
            {
                growable.TryAdd(item).Should().Be(BufferStatus.Success);
            }
            var output = Enumerable.Repeat("untouched", length + 4).ToArray();

            var drained = growable.DrainTo(output.AsSpan(2, length));

            drained.Should().Be(Math.Min(length, expected.Length));
            output.Take(2).Should().OnlyContain(item => item == "untouched");
            output.Skip(2 + drained).Should().OnlyContain(item => item == "untouched");
            growable.Count.Should().Be(expected.Length - drained);
            var remaining = new string[expected.Length];
            var remainingCount = growable.DrainTo(remaining);
            output.Skip(2).Take(drained).Concat(remaining.Take(remainingCount)).Should().BeEquivalentTo(expected);
        }
#endif

        [Fact]
        public void CapacityReturnsCapacity()
        {
            buffer.Capacity.Should().Be(32);
        }

        [Fact]
        public void CountReturnsCount()
        {
            buffer.Count.Should().Be(0);

            for (var i = 0; i < stripeCount; i++)
            {
                for (var j = 0; j < bufferSize; j++)
                {
                    buffer.TryAdd(1.ToString()).Should().Be(BufferStatus.Success);
                }
            }

            buffer.Count.Should().Be(buffer.Capacity);
        }

        [Fact]
        public void WhenBufferIsFullTryAddReturnsFull()
        {
            for (var i = 0; i < stripeCount; i++)
            {
                for (var j = 0; j < bufferSize; j++)
                {
                    buffer.TryAdd(1.ToString()).Should().Be(BufferStatus.Success);
                }
            }

            buffer.TryAdd("1").Should().Be(BufferStatus.Full);
        }

        [Fact]
        public void WhenBufferIsEmptyDrainReturnsZero()
        {
            var array = new string[bufferSize];
            buffer.DrainTo(array).Should().Be(0);
        }

        [Fact]
        public void WhenBufferIsFullDrainReturnsItemCount()
        {
            for (var i = 0; i < stripeCount; i++)
            {
                for (var j = 0; j < bufferSize; j++)
                {
                    buffer.TryAdd("1");
                }
            }

            var array = new string[bufferSize * stripeCount];
            buffer.DrainTo(array).Should().Be(stripeCount * bufferSize);
        }

        [Fact]
        public void WhenDrainBufferIsSmallerThanStripedBufferDrainReturnsBufferItemCount()
        {
            for (var i = 0; i < stripeCount; i++)
            {
                for (var j = 0; j < bufferSize; j++)
                {
                    buffer.TryAdd("1");
                }
            }

            var array = new string[bufferSize];
            buffer.DrainTo(array).Should().Be(bufferSize);
        }

        [Fact]
        public void WhenDrainBufferIsSmallerThanStripedBufferDrainReturnsBufferItemCount2()
        {
            for (var i = 0; i < stripeCount; i++)
            {
                for (var j = 0; j < bufferSize; j++)
                {
                    buffer.TryAdd("1");
                }
            }

            var array = new string[bufferSize + 4];
            buffer.DrainTo(array).Should().Be(bufferSize + 4);
        }

        [Fact]
        public void WhenBufferIsPartFullDrainReturnsItems()
        {
            for (var j = 0; j < bufferSize; j++)
            {
                buffer.TryAdd("1");
            }

            var array = new string[bufferSize * stripeCount];
            buffer.DrainTo(array).Should().Be(bufferSize);
        }

        [Fact]
        public void WhenBufferIsClearedDrainReturns0()
        {
            for (var i = 0; i < stripeCount; i++)
            {
                for (var j = 0; j < bufferSize; j++)
                {
                    buffer.TryAdd("1");
                }
            }

            buffer.Clear();

            var array = new string[bufferSize * stripeCount];
            buffer.DrainTo(array).Should().Be(0);
        }

        private static int GetAllocatedStripeCount(StripedMpscBuffer<string> buffer)
        {
            return GetBuffers(buffer).Length;
        }

        private static MpscBoundedBuffer<string>[] GetBuffers(StripedMpscBuffer<string> buffer)
        {
            var field = typeof(StripedMpscBuffer<string>).GetField("buffers", BindingFlags.NonPublic | BindingFlags.Instance);
            return (MpscBoundedBuffer<string>[])field.GetValue(buffer);
        }
    }
}

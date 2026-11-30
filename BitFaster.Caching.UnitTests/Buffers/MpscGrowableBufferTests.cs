// Includes adapted test scenarios from Caffeine's MpscGrowableArrayQueueTest.
// Copyright 2016 Ben Manes. All Rights Reserved.
// Modified for BitFaster's C# API, buffer lifecycle and contention semantics.
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     https://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BitFaster.Caching.Buffers;
using FluentAssertions;
using Xunit;

namespace BitFaster.Caching.UnitTests.Buffers
{
    public class MpscGrowableBufferTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        [Theory]
        [InlineData(1, 4, "initialCapacity")]
        [InlineData(2, 3, "maxCapacity")]
        [InlineData(8, 4, "maxCapacity")]
        [InlineData((1 << 30) + 1, 4, "initialCapacity")]
        [InlineData(2, (1 << 30) + 1, "maxCapacity")]
        public void ConstructorWithInvalidCapacitiesThrowsBeforeAllocating(int initialCapacity, int maxCapacity, string parameterName)
        {
            bool allocated = false;
            Action create = () => new MpscGrowableBuffer<string>(initialCapacity, maxCapacity, length =>
            {
                allocated = true;
                return new object[length];
            });

            create.Should().Throw<ArgumentOutOfRangeException>().WithParameterName(parameterName);
            allocated.Should().BeFalse();
        }

        [Theory]
        [InlineData(2, 4, 4)]
        [InlineData(3, 5, 8)]
        [InlineData(7, 5, 8)]
        [InlineData(4, 4, 4)]
        public void TryAddUpToRoundedMaximumCapacitySucceedsThenReportsFull(int initialCapacity, int maxCapacity, int expectedCapacity)
        {
            var queue = new MpscGrowableBuffer<string>(initialCapacity, maxCapacity);
            for (int i = 0; i < expectedCapacity; i++)
            {
                queue.TryAdd(i.ToString()).Should().Be(BufferStatus.Success);
            }

            queue.TryAdd("overflow").Should().Be(BufferStatus.Full);

            queue.Capacity.Should().Be(expectedCapacity);
            queue.Count.Should().Be(expectedCapacity);
            for (int i = 0; i < expectedCapacity; i++)
            {
                queue.TryTake(out var item).Should().Be(BufferStatus.Success);
                item.Should().Be(i.ToString());
            }
            queue.TryTake(out var missing).Should().Be(BufferStatus.Empty);
            missing.Should().BeNull();
            queue.Count.Should().Be(0);
        }

        [Fact]
        public void TryAddNullThrowsWithoutReservingAnItem()
        {
            var queue = new MpscGrowableBuffer<string>(2, 4);

            Action add = () => queue.TryAdd(null);

            add.Should().Throw<ArgumentNullException>().WithParameterName("item");
            queue.Count.Should().Be(0);
            queue.TryTake(out _).Should().Be(BufferStatus.Empty);
        }

        [Fact]
        public void TryAddWithLargestMaximumCapacityGrowsWithoutIntegerOverflow()
        {
            var queue = new MpscGrowableBuffer<string>(2, 1 << 30);
            for (int i = 0; i < 32; i++)
            {
                queue.TryAdd(i.ToString()).Should().Be(BufferStatus.Success);
            }

            queue.Count.Should().Be(32);
            for (int i = 0; i < 32; i++)
            {
                queue.TryTake(out var item).Should().Be(BufferStatus.Success);
                item.Should().Be(i.ToString());
            }
        }

        [Fact]
        public void TryTakeAcrossGrowthPreservesFifoAndReleasesOldBufferLinks()
        {
            var buffers = new List<object[]>();
            var queue = new MpscGrowableBuffer<object>(2, 32, length =>
            {
                var buffer = new object[length];
                buffers.Add(buffer);
                return buffer;
            });
            var items = Enumerable.Range(0, 32).Select(i => new object[] { i }).ToArray();
            foreach (var item in items)
            {
                queue.TryAdd(item).Should().Be(BufferStatus.Success);
            }
            buffers.Select(buffer => buffer.Length).Should().Equal(3, 5, 9, 17, 33);
            buffers[0][0].Should().BeSameAs(items[0]);

            foreach (var expected in items)
            {
                queue.TryTake(out var item).Should().Be(BufferStatus.Success);
                item.Should().BeSameAs(expected);
            }

            buffers.Should().OnlyContain(buffer => buffer[buffer.Length - 1] == null);
            buffers[buffers.Count - 1].Should().OnlyContain(item => item == null);
            foreach (var item in items)
            {
                buffers.SelectMany(buffer => buffer).Should().NotContain((object)item);
            }
            queue.Count.Should().Be(0);
        }

        [Fact]
        public void TryAddAfterConsumerProgressReusesInitialBufferWithoutGrowing()
        {
            int allocations = 0;
            var queue = new MpscGrowableBuffer<string>(2, 64, length =>
            {
                allocations++;
                return new object[length];
            });

            for (int i = 0; i < 1000; i++)
            {
                string expected = i.ToString();
                queue.TryAdd(expected).Should().Be(BufferStatus.Success);
                queue.TryTake(out var item).Should().Be(BufferStatus.Success);
                item.Should().Be(expected);
            }

            allocations.Should().Be(1);
        }

        [Fact]
        public void TryAddAfterReachingMaximumReusesFinalBuffer()
        {
            int allocations = 0;
            var queue = new MpscGrowableBuffer<string>(2, 16, length =>
            {
                allocations++;
                return new object[length];
            });

            for (int round = 0; round < 20; round++)
            {
                for (int i = 0; i < queue.Capacity; i++)
                {
                    queue.TryAdd(i.ToString()).Should().Be(BufferStatus.Success);
                }
                queue.TryAdd("overflow").Should().Be(BufferStatus.Full);
                for (int i = 0; i < queue.Capacity; i++)
                {
                    queue.TryTake(out var item).Should().Be(BufferStatus.Success);
                    item.Should().Be(i.ToString());
                }
            }

            allocations.Should().Be(4);
            queue.Count.Should().Be(0);
        }

        [Fact]
        public void TryAddAndTryTakeAfterWrappingAndGrowingPreserveFifo()
        {
            var queue = new MpscGrowableBuffer<string>(2, 32);
            for (int i = 0; i < 10; i++)
            {
                queue.TryAdd("wrap").Should().Be(BufferStatus.Success);
                queue.TryTake(out _).Should().Be(BufferStatus.Success);
            }

            var expected = new Queue<string>();
            var random = new Random(42);
            for (int i = 0; i < 10000; i++)
            {
                if (random.Next(3) > 0)
                {
                    string item = i.ToString();
                    var status = queue.TryAdd(item);
                    if (expected.Count == queue.Capacity)
                    {
                        status.Should().Be(BufferStatus.Full);
                    }
                    else
                    {
                        status.Should().Be(BufferStatus.Success);
                        expected.Enqueue(item);
                    }
                }
                else if (expected.Count == 0)
                {
                    queue.TryTake(out _).Should().Be(BufferStatus.Empty);
                }
                else
                {
                    queue.TryTake(out var item).Should().Be(BufferStatus.Success);
                    item.Should().Be(expected.Dequeue());
                }

                queue.Count.Should().Be(expected.Count);
            }

            while (expected.Count > 0)
            {
                queue.TryTake(out var item).Should().Be(BufferStatus.Success);
                item.Should().Be(expected.Dequeue());
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(3)]
        [InlineData(8)]
        [InlineData(12)]
        public void DrainToSegmentAcrossGrowthHonorsOffsetAndLength(int length)
        {
            var queue = CreateFullQueue();
            var output = Enumerable.Repeat("untouched", length + 4).ToArray();

            int drained = queue.DrainTo(new ArraySegment<string>(output, 2, length));

            drained.Should().Be(Math.Min(length, 8));
            output.Take(2).Should().OnlyContain(item => item == "untouched");
            output.Skip(2).Take(drained).Should().Equal(Enumerable.Range(0, drained).Select(i => i.ToString()));
            output.Skip(2 + drained).Should().OnlyContain(item => item == "untouched");
            queue.Count.Should().Be(8 - drained);
        }

        [Fact]
        public void DrainToDefaultSegmentDoesNotRemoveItems()
        {
            var queue = CreateFullQueue();

            queue.DrainTo(default(ArraySegment<string>)).Should().Be(0);

            queue.Count.Should().Be(8);
        }

#if NETCOREAPP3_0_OR_GREATER
        [Fact]
        public void DrainToSpanWithArrayItemsAcrossGrowthPreservesReferencesAndReleasesOldBufferLinks()
        {
            var buffers = new List<object[]>();
            var queue = new MpscGrowableBuffer<object>(2, 8, length =>
            {
                var buffer = new object[length];
                buffers.Add(buffer);
                return buffer;
            });
            var items = Enumerable.Range(0, 8).Select(i => new object[] { i }).ToArray();
            foreach (var item in items)
            {
                queue.TryAdd(item).Should().Be(BufferStatus.Success);
            }
            var output = new object[items.Length];

            queue.DrainTo(output.AsSpan()).Should().Be(items.Length);

            for (int i = 0; i < items.Length; i++)
            {
                output[i].Should().BeSameAs(items[i]);
                buffers.SelectMany(buffer => buffer).Should().NotContain((object)items[i]);
            }
            queue.Count.Should().Be(0);
            buffers.Should().OnlyContain(buffer => buffer[buffer.Length - 1] == null);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        [InlineData(8)]
        [InlineData(12)]
        public void DrainToSpanAcrossWrapAndGrowthPreservesFifo(int batchSize)
        {
            var queue = new MpscGrowableBuffer<string>(2, 8);
            var output = new string[batchSize];
            queue.TryAdd("advance the starting offset").Should().Be(BufferStatus.Success);
            queue.TryTake(out _).Should().Be(BufferStatus.Success);

            for (int round = 0; round < 3; round++)
            {
                var expected = Enumerable.Range(round * queue.Capacity, queue.Capacity)
                    .Select(i => i.ToString()).ToArray();
                foreach (var item in expected)
                {
                    queue.TryAdd(item).Should().Be(BufferStatus.Success);
                }

                var drainedItems = new List<string>();
                while (drainedItems.Count < expected.Length)
                {
                    int drained = queue.DrainTo(output.AsSpan());
                    drained.Should().Be(Math.Min(batchSize, expected.Length - drainedItems.Count));
                    drainedItems.AddRange(output.Take(drained));
                }

                drainedItems.Should().Equal(expected);
                queue.Count.Should().Be(0);
            }
        }

        [Fact]
        public async Task DrainToSpanWithUnpublishedReservationStopsAfterPublishedItemsAndCanResume()
        {
            using var allocationStarted = new ManualResetEventSlim();
            using var resumeAllocation = new ManualResetEventSlim();
            int allocations = 0;
            var queue = new MpscGrowableBuffer<string>(4, 8, length =>
            {
                if (Interlocked.Increment(ref allocations) == 2)
                {
                    allocationStarted.Set();
                    if (!resumeAllocation.Wait(Timeout))
                        throw new TimeoutException("Resize allocation was not released.");
                }
                return new object[length];
            });
            for (int i = 0; i < 3; i++)
            {
                queue.TryAdd(i.ToString()).Should().Be(BufferStatus.Success);
            }
            var output = Enumerable.Repeat("untouched", 8).ToArray();
            var producer = Task.Run(() => queue.TryAdd("3"));
            try
            {
                allocationStarted.Wait(Timeout).Should().BeTrue();

                queue.DrainTo(output.AsSpan()).Should().Be(3);

                output.Take(3).Should().Equal("0", "1", "2");
                output.Skip(3).Should().OnlyContain(item => item == "untouched");
                queue.DrainTo(output.AsSpan()).Should().Be(0);
            }
            finally
            {
                resumeAllocation.Set();
                (await producer).Should().Be(BufferStatus.Success);
            }

            queue.DrainTo(output.AsSpan()).Should().Be(1);
            output[0].Should().Be("3");
            queue.Count.Should().Be(0);
        }

        [Theory]
        [InlineData(1, 2, 1)]
        [InlineData(4, 2, 17)]
        [InlineData(4, 64, 128)]
        public async Task DrainToSpanWithConcurrentProducersPreservesEveryItemInProducerOrder(int producers, int initialCapacity, int batchSize)
        {
            const int itemsPerProducer = 2000;
            var queue = new MpscGrowableBuffer<Message>(initialCapacity, 64);
            var next = new int[producers];

            await RunProducersAndConsumer(producers + 1, (worker, token) =>
            {
                var spinner = new SpinWait();
                if (worker == producers)
                {
                    var output = new Message[batchSize];
                    int taken = 0;
                    while (taken < producers * itemsPerProducer)
                    {
                        token.ThrowIfCancellationRequested();
                        int drained = queue.DrainTo(output.AsSpan());
                        for (int i = 0; i < drained; i++)
                        {
                            var item = output[i];
                            Assert.Equal(next[item.Producer]++, item.Sequence);
                        }
                        taken += drained;

                        if (drained == 0)
                            spinner.SpinOnce();
                        else
                            spinner.Reset();
                    }
                }
                else
                {
                    for (int i = 0; i < itemsPerProducer; i++)
                    {
                        var item = new Message(worker, i);
                        while (true)
                        {
                            token.ThrowIfCancellationRequested();
                            if (queue.TryAdd(item) == BufferStatus.Success)
                                break;
                            spinner.SpinOnce();
                        }
                        spinner.Reset();
                    }
                }
            });

            next.Should().OnlyContain(count => count == itemsPerProducer);
            queue.Count.Should().Be(0);
            queue.TryTake(out _).Should().Be(BufferStatus.Empty);
        }
#endif

        [Fact]
        public void ClearAfterGrowthRemovesAllItemsAndAllowsReuse()
        {
            var queue = CreateFullQueue();

            queue.Clear();

            queue.Count.Should().Be(0);
            queue.TryTake(out _).Should().Be(BufferStatus.Empty);
            queue.TryAdd("after clear").Should().Be(BufferStatus.Success);
            queue.TryTake(out var item).Should().Be(BufferStatus.Success);
            item.Should().Be("after clear");
        }

        [Fact]
        public async Task TryAddAndTryTakeDuringResizeReportContentionWithoutBlocking()
        {
            using var allocationStarted = new ManualResetEventSlim();
            using var resumeAllocation = new ManualResetEventSlim();
            int allocations = 0;
            var queue = new MpscGrowableBuffer<string>(2, 8, length =>
            {
                if (Interlocked.Increment(ref allocations) == 2)
                {
                    allocationStarted.Set();
                    if (!resumeAllocation.Wait(Timeout))
                        throw new TimeoutException("Resize allocation was not released.");
                }
                return new object[length];
            });
            queue.TryAdd("first").Should().Be(BufferStatus.Success);
            var producer = Task.Run(() => queue.TryAdd("second"));
            try
            {
                allocationStarted.Wait(Timeout).Should().BeTrue();
                queue.TryAdd("competing").Should().Be(BufferStatus.Contended);
                queue.Count.Should().Be(1);
                queue.TryTake(out var first).Should().Be(BufferStatus.Success);
                first.Should().Be("first");
                queue.TryTake(out _).Should().Be(BufferStatus.Contended);
                queue.DrainTo(new ArraySegment<string>(new string[1])).Should().Be(0);
            }
            finally
            {
                resumeAllocation.Set();
                (await producer).Should().Be(BufferStatus.Success);
            }

            queue.TryTake(out var second).Should().Be(BufferStatus.Success);
            second.Should().Be("second");
            queue.TryTake(out _).Should().Be(BufferStatus.Empty);
        }

        [Fact]
        public void TryAddAfterResizeAllocationFailureCanRetryWithoutLosingItems()
        {
            bool failAllocation = false;
            var queue = new MpscGrowableBuffer<string>(2, 8, length =>
                failAllocation ? throw new OutOfMemoryException("Simulated allocation failure.") : new object[length]);
            queue.TryAdd("first").Should().Be(BufferStatus.Success);
            failAllocation = true;

            Action add = () => queue.TryAdd("second");

            add.Should().Throw<OutOfMemoryException>();
            queue.Count.Should().Be(1);
            failAllocation = false;
            queue.TryAdd("second").Should().Be(BufferStatus.Success);
            queue.TryTake(out var first).Should().Be(BufferStatus.Success);
            first.Should().Be("first");
            queue.TryTake(out var second).Should().Be(BufferStatus.Success);
            second.Should().Be("second");
            queue.TryTake(out _).Should().Be(BufferStatus.Empty);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(4)]
        public async Task TryAddFromMultipleProducersFillsWithoutExceedingCapacity(int producers)
        {
            var queue = new MpscGrowableBuffer<Message>(2, 128);
            var accepted = new int[producers];

            await RunProducersAndConsumer(producers, (producer, token) =>
            {
                var spinner = new SpinWait();
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var status = queue.TryAdd(new Message(producer, accepted[producer]));
                    if (status == BufferStatus.Full)
                        return;
                    if (status == BufferStatus.Success)
                        accepted[producer]++;
                    else
                        spinner.SpinOnce();
                }
            });

            accepted.Sum().Should().Be(queue.Capacity);
            queue.Count.Should().Be(queue.Capacity);
            var next = new int[producers];
            while (queue.TryTake(out var item) == BufferStatus.Success)
            {
                item.Sequence.Should().Be(next[item.Producer]++);
            }
            next.Should().Equal(accepted);
        }

        [Theory]
        [InlineData(1, 2)]
        [InlineData(4, 2)]
        [InlineData(4, 64)]
        public async Task TryTakeWithConcurrentProducersPreservesEveryItemInProducerOrder(int producers, int initialCapacity)
        {
            const int itemsPerProducer = 2000;
            var queue = new MpscGrowableBuffer<Message>(initialCapacity, 64);
            var next = new int[producers];

            await RunProducersAndConsumer(producers + 1, (worker, token) =>
            {
                var spinner = new SpinWait();
                if (worker == producers)
                {
                    int taken = 0;
                    while (taken < producers * itemsPerProducer)
                    {
                        token.ThrowIfCancellationRequested();
                        if (queue.TryTake(out var item) == BufferStatus.Success)
                        {
                            Assert.Equal(next[item.Producer]++, item.Sequence);
                            taken++;
                            spinner.Reset();
                        }
                        else
                        {
                            spinner.SpinOnce();
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < itemsPerProducer; i++)
                    {
                        var item = new Message(worker, i);
                        while (true)
                        {
                            token.ThrowIfCancellationRequested();
                            if (queue.TryAdd(item) == BufferStatus.Success)
                                break;
                            spinner.SpinOnce();
                        }
                        Assert.InRange(queue.Count, 0, queue.Capacity);
                        spinner.Reset();
                    }
                }
            });

            next.Should().OnlyContain(count => count == itemsPerProducer);
            queue.Count.Should().Be(0);
            queue.TryTake(out _).Should().Be(BufferStatus.Empty);
        }

        private static MpscGrowableBuffer<string> CreateFullQueue()
        {
            var queue = new MpscGrowableBuffer<string>(2, 8);
            for (int i = 0; i < 8; i++)
            {
                queue.TryAdd(i.ToString()).Should().Be(BufferStatus.Success);
            }
            return queue;
        }

        private static async Task RunProducersAndConsumer(int workers, Action<int, CancellationToken> action)
        {
            using var cancellation = new CancellationTokenSource(Timeout);
            await Threaded.Run(workers, worker =>
            {
                try
                {
                    action(worker, cancellation.Token);
                }
                catch
                {
                    cancellation.Cancel();
                    throw;
                }
            });
        }

        private sealed class Message
        {
            internal Message(int producer, int sequence)
            {
                Producer = producer;
                Sequence = sequence;
            }

            internal int Producer { get; }
            internal int Sequence { get; }
        }
    }
}

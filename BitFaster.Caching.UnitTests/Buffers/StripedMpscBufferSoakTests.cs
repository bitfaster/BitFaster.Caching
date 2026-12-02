using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using BitFaster.Caching.Buffers;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace BitFaster.Caching.UnitTests.Buffers
{
    [Collection("Soak")]
    public class StripedMpscBufferSoakTests
    {
        // Calibrated for roughly 5-10 seconds of repeated workload per target framework.
#if NETFRAMEWORK
        private const int GrowthSoakIterations = 80;
#else
        private const int GrowthSoakIterations = 40;
#endif
        private readonly ITestOutputHelper testOutputHelper;

        public StripedMpscBufferSoakTests(ITestOutputHelper testOutputHelper)
        {
            this.testOutputHelper = testOutputHelper;
        }

        [Theory]
        [Repeat(GrowthSoakIterations)]
        public async Task TryAddWithConcurrentProducersGrowsWithinMaximumWithoutLosingItems(int iteration)
        {
            this.testOutputHelper.WriteLine($"Iteration {iteration}");

            const int bufferSize = 16;
            const int maxStripeCount = 8;
            const int producers = 8;
            const int itemsPerProducer = 10_000;
            var growable = new StripedMpscBuffer<string>(1, maxStripeCount, bufferSize);
            var expected = Enumerable.Range(0, producers * itemsPerProducer).Select(i => i.ToString()).ToArray();
            var received = new string[expected.Length];
            var buffersField = typeof(StripedMpscBuffer<string>).GetField("buffers", BindingFlags.NonPublic | BindingFlags.Instance);
            var growMethod = typeof(StripedMpscBuffer<string>).GetMethod("TryGrow", BindingFlags.NonPublic | BindingFlags.Instance);

            for (var producer = 0; producer < producers; producer++)
            {
                growable.TryAdd(expected[producer * itemsPerProducer]).Should().Be(BufferStatus.Success);
            }

            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // Resize with queued items while every worker is parked, rather than relying on CAS collisions.
            using var start = new Barrier(producers + 1, _ =>
            {
                growMethod.Invoke(growable, new[] { buffersField.GetValue(growable) });
                ((Array)buffersField.GetValue(growable)).Length.Should().Be(2);
                growable.Count.Should().Be(producers);
            });

            var tasks = Enumerable.Range(0, producers + 1).Select(worker => Task.Factory.StartNew(() =>
            {
                try
                {
                    start.SignalAndWait(cancellation.Token);
                    var spinner = new SpinWait();
                    if (worker == 0)
                    {
                        var output = new string[31];
                        var count = 0;
                        while (count < received.Length)
                        {
                            cancellation.Token.ThrowIfCancellationRequested();
                            var drained = growable.DrainTo(output);
                            Array.Copy(output, 0, received, count, drained);
                            count += drained;
                            if (drained == 0)
                                spinner.SpinOnce();
                            else
                                spinner.Reset();
                        }
                    }
                    else
                    {
                        var offset = (worker - 1) * itemsPerProducer;
                        for (var i = offset + 1; i < offset + itemsPerProducer; i++)
                        {
                            while (growable.TryAdd(expected[i]) != BufferStatus.Success)
                            {
                                cancellation.Token.ThrowIfCancellationRequested();
                                spinner.SpinOnce();
                            }
                            spinner.Reset();
                        }
                    }
                }
                catch
                {
                    cancellation.Cancel();
                    throw;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

            await Task.WhenAll(tasks);

            Array.Sort(received, StringComparer.Ordinal);
            Array.Sort(expected, StringComparer.Ordinal);
            received.Should().Equal(expected);
            growable.Count.Should().Be(0);
            var allocatedStripeCount = ((Array)buffersField.GetValue(growable)).Length;
            allocatedStripeCount.Should().BeInRange(2, maxStripeCount);
            growable.Capacity.Should().Be(maxStripeCount * bufferSize);
        }
    }
}

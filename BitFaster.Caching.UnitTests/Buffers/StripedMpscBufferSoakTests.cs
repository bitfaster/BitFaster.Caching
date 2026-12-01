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
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var start = new Barrier(producers + 1);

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
                        for (var i = offset; i < offset + itemsPerProducer; i++)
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
            var field = typeof(StripedMpscBuffer<string>).GetField("buffers", BindingFlags.NonPublic | BindingFlags.Instance);
            var allocatedStripeCount = ((Array)field.GetValue(growable)).Length;
            allocatedStripeCount.Should().BeInRange(1, maxStripeCount);
            growable.Capacity.Should().Be(maxStripeCount * bufferSize);
            if (Environment.ProcessorCount > 1)
            {
                allocatedStripeCount.Should().BeGreaterThan(1);
            }
        }
    }
}

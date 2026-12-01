using System;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Environments;
using BenchmarkDotNet.Jobs;
using BitFaster.Caching.Buffers;

namespace BitFaster.Caching.Benchmarks
{
    [Config(typeof(DrainConfig))]
    [MemoryDiagnoser(displayGenColumns: false)]
    [HideColumns("Job", "Median", "RatioSD", "Alloc Ratio")]
    public class MpscBufferDrainBenchmarks
    {
        private const int InitialCapacity = 4;

        // Amortize timing overhead while keeping all refilling outside the measured invocation.
        private const int BatchSize = 262_144;

        private MpscBoundedBuffer<string>[] boundedBuffers;
        private MpscGrowableBuffer<string>[] growableBuffers;
        private string[] output;
        private int lastDrainedCount;

        [Params(128)]
        public int BufferSize { get; set; }

        [GlobalSetup(Target = nameof(BoundedDrainTo))]
        public void SetupBounded()
        {
            output = new string[BufferSize];
            boundedBuffers = new MpscBoundedBuffer<string>[BatchSize];
            for (int i = 0; i < BatchSize; i++)
            {
                boundedBuffers[i] = new MpscBoundedBuffer<string>(BufferSize);
            }
        }

        [GlobalSetup(Target = nameof(GrowableDrainTo))]
        public void SetupGrowable()
        {
            output = new string[BufferSize];
            growableBuffers = new MpscGrowableBuffer<string>[BatchSize];
            for (int i = 0; i < BatchSize; i++)
            {
                var growable = new MpscGrowableBuffer<string>(InitialCapacity, BufferSize);
                Fill(growable);

                // Retire the linked growth buffers so measurement uses the final 128-slot array.
                growable.Clear();
                growableBuffers[i] = growable;
            }
        }

        [IterationSetup(Target = nameof(BoundedDrainTo))]
        public void FillBounded()
        {
            lastDrainedCount = -1;
            foreach (var buffer in boundedBuffers)
            {
                Fill(buffer);
            }
        }

        [IterationSetup(Target = nameof(GrowableDrainTo))]
        public void FillGrowable()
        {
            lastDrainedCount = -1;
            foreach (var buffer in growableBuffers)
            {
                Fill(buffer);
            }
        }

        [Benchmark(Baseline = true, OperationsPerInvoke = BatchSize)]
        public int BoundedDrainTo()
        {
#if NET
            var destination = output.AsSpan();
#else
            var destination = new ArraySegment<string>(output);
#endif
            int drained = 0;
            foreach (var buffer in boundedBuffers)
            {
                drained += buffer.DrainTo(destination);
            }

            lastDrainedCount = drained;
            return drained;
        }

        [Benchmark(OperationsPerInvoke = BatchSize)]
        public int GrowableDrainTo()
        {
#if NET
            var destination = output.AsSpan();
#else
            var destination = new ArraySegment<string>(output);
#endif
            int drained = 0;
            foreach (var buffer in growableBuffers)
            {
                drained += buffer.DrainTo(destination);
            }

            lastDrainedCount = drained;
            return drained;
        }

        [IterationCleanup]
        public void VerifyDrainCount()
        {
            // Setup/cleanup can also run alone while BenchmarkDotNet prepares the workload.
            if (lastDrainedCount != -1 && lastDrainedCount != BatchSize * BufferSize)
            {
                throw new InvalidOperationException("Every buffer must drain exactly BufferSize items.");
            }
        }

        private void Fill(MpscBoundedBuffer<string> buffer)
        {
            buffer.Clear();
            for (int i = 0; i < BufferSize; i++)
            {
                if (buffer.TryAdd(string.Empty) != BufferStatus.Success)
                {
                    throw new InvalidOperationException("The bounded buffer could not be filled.");
                }
            }
        }

        private void Fill(MpscGrowableBuffer<string> buffer)
        {
            buffer.Clear();
            for (int i = 0; i < BufferSize; i++)
            {
                if (buffer.TryAdd(string.Empty) != BufferStatus.Success)
                {
                    throw new InvalidOperationException("The growable buffer could not be filled.");
                }
            }
        }

        private sealed class DrainConfig : ManualConfig
        {
            public DrainConfig()
            {
                AddJob(Job.Default.WithPowerPlan(PowerPlan.UserPowerPlan).AsMutator());
            }
        }
    }
}

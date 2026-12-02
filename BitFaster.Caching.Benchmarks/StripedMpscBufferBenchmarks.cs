using System;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Environments;
using BenchmarkDotNet.Jobs;
using BitFaster.Caching.Buffers;

namespace BitFaster.Caching.Benchmarks
{
    [Config(typeof(BufferConfig))]
    [MemoryDiagnoser(displayGenColumns: false)]
    public class StripedMpscBufferBenchmarks
    {
        private const int BufferSize = 128;
        private const int BatchSize = 16_384;

        private StripedMpscBuffer<string>[] buffers;
        private string[] output;

        [Params(1, 8)]
        public int StripeCount { get; set; }

        [Params(false, true)]
        public bool Growable { get; set; }

        [GlobalSetup(Targets = new[] { nameof(TryAdd), nameof(DrainTo), nameof(DrainToEmpty) })]
        public void Setup()
        {
            output = new string[StripeCount * BufferSize];
            buffers = new StripedMpscBuffer<string>[BatchSize];
            for (int i = 0; i < buffers.Length; i++)
            {
                buffers[i] = Growable
                    ? new StripedMpscBuffer<string>(StripeCount, StripeCount * 4, BufferSize)
                    : new StripedMpscBuffer<string>(StripeCount, BufferSize);
            }
        }

        [GlobalSetup(Target = nameof(TryAddFull))]
        public void SetupFull()
        {
            Setup();
            FillStripes();
        }

        [IterationSetup(Target = nameof(TryAdd))]
        public void Clear()
        {
            foreach (var buffer in buffers)
            {
                buffer.Clear();
            }
        }

        [IterationSetup(Target = nameof(DrainTo))]
        public void Fill()
        {
            Clear();
            foreach (var buffer in buffers)
            {
                for (int i = 0; i < BufferSize; i++)
                {
                    if (buffer.TryAdd(string.Empty) != BufferStatus.Success)
                    {
                        throw new InvalidOperationException("The buffer could not be filled.");
                    }
                }
            }
        }

        private void FillStripes()
        {
            Clear();
            foreach (var buffer in buffers)
            {
                while (buffer.TryAdd(string.Empty) == BufferStatus.Success)
                {
                }
            }
        }

        [Benchmark(OperationsPerInvoke = BatchSize * BufferSize)]
        public BufferStatus TryAdd()
        {
            var result = BufferStatus.Empty;
            foreach (var buffer in buffers)
            {
                for (int i = 0; i < BufferSize; i++)
                {
                    result = buffer.TryAdd(string.Empty);
                }
            }

            return result;
        }

        [Benchmark(OperationsPerInvoke = BatchSize * BufferSize)]
        public BufferStatus TryAddFull()
        {
            return TryAdd();
        }

        [Benchmark(OperationsPerInvoke = BatchSize)]
        public int DrainTo()
        {
            int drained = 0;
            foreach (var buffer in buffers)
            {
#if NET
                drained += buffer.DrainTo(output.AsSpan());
#else
                drained += buffer.DrainTo(output);
#endif
            }

            return drained;
        }

        [Benchmark(OperationsPerInvoke = BatchSize)]
        public int DrainToEmpty()
        {
            return DrainTo();
        }

        private sealed class BufferConfig : ManualConfig
        {
            public BufferConfig()
            {
                AddJob(Job.Default.WithPowerPlan(PowerPlan.UserPowerPlan).AsMutator());
            }
        }
    }
}

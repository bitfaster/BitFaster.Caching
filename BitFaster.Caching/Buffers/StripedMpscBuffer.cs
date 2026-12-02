using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

namespace BitFaster.Caching.Buffers
{
    /// <summary>
    /// Provides a striped bounded buffer. Add operations use thread ID to index into
    /// the underlying array of buffers, and if TryAdd is contended the thread ID is 
    /// rehashed to select a different buffer to retry up to 3 times. Using this approach
    /// writes scale linearly with number of concurrent threads.
    /// </summary>
    [DebuggerDisplay("Count = {Count}/{Capacity}")]
    public sealed class StripedMpscBuffer<T> where T : class
    {
        const int MaxAttempts = 3;

        private readonly int maxStripeCount;
        private MpscBoundedBuffer<T>[] buffers;
        private int buffersBusy;

        /// <summary>
        /// Initializes a new instance of the StripedMpscBuffer class with the specified stripe count and buffer size.
        /// </summary>
        /// <param name="stripeCount">The stripe count.</param>
        /// <param name="bufferSize">The buffer size.</param>
        public StripedMpscBuffer(int stripeCount, int bufferSize)
        {
            maxStripeCount = stripeCount;
            buffers = new MpscBoundedBuffer<T>[stripeCount];

            for (var i = 0; i < stripeCount; i++)
            {
                buffers[i] = new MpscBoundedBuffer<T>(bufferSize);
            }
        }

        /// <summary>
        /// Initializes a buffer that doubles its stripe count under contention, up to the specified maximum.
        /// Stripe counts are rounded up to powers of two.
        /// </summary>
        /// <param name="initialStripeCount">The initial stripe count, between 1 and 2^30.</param>
        /// <param name="maxStripeCount">The maximum stripe count, whose rounded value must not be less than the rounded initial count.</param>
        /// <param name="bufferSize">The size of each stripe.</param>
        /// <exception cref="ArgumentOutOfRangeException">A stripe count is outside its supported range.</exception>
        public StripedMpscBuffer(int initialStripeCount, int maxStripeCount, int bufferSize)
            : this(ValidateStripeCounts(initialStripeCount, maxStripeCount), bufferSize)
        {
            this.maxStripeCount = BitOps.CeilingPowerOfTwo(maxStripeCount);
        }

        private static int ValidateStripeCounts(int initialStripeCount, int maxStripeCount)
        {
            if (initialStripeCount < 1 || initialStripeCount > 1 << 30)
                Throw.ArgOutOfRange(nameof(initialStripeCount));

            if (maxStripeCount < 1 || maxStripeCount > 1 << 30)
                Throw.ArgOutOfRange(nameof(maxStripeCount));

            initialStripeCount = BitOps.CeilingPowerOfTwo(initialStripeCount);
            if (initialStripeCount > BitOps.CeilingPowerOfTwo(maxStripeCount))
                Throw.ArgOutOfRange(nameof(maxStripeCount));

            return initialStripeCount;
        }

        /// <summary>
        /// Gets the number of items contained in the buffer.
        /// </summary>
        public int Count => Volatile.Read(ref buffers).Sum(b => b.Count);

        /// <summary>
        /// Gets the maximum capacity, including stripes that have not yet been allocated.
        /// </summary>
        public int Capacity
        {
            get
            {
                var buffers = Volatile.Read(ref this.buffers);
                return maxStripeCount * buffers[0].Capacity;
            }
        }

        /// <summary>
        /// Drains the buffer into the specified array.
        /// </summary>
        /// <param name="outputBuffer">The output buffer</param>
        /// <returns>The number of items written to the output buffer.</returns>
        /// <remarks>
        /// Thread safe for single try take/drain + multiple try add.
        /// </remarks>
#if NETSTANDARD2_0
        public int DrainTo(T[] outputBuffer)
#else
        public int DrainTo(T[] outputBuffer)
        { 
            return DrainTo(outputBuffer.AsSpan());
        }

        /// <summary>
        /// Drains the buffer into the specified span.
        /// </summary>
        /// <param name="outputBuffer">The output buffer</param>
        /// <returns>The number of items written to the output buffer.</returns>
        /// <remarks>
        /// Thread safe for single try take/drain + multiple try add.
        /// </remarks>
        public int DrainTo(Span<T> outputBuffer)
#endif
        {
            var buffers = Volatile.Read(ref this.buffers);
            var count = 0;

            for (var i = 0; i < buffers.Length; i++)
            {
#if NETSTANDARD2_0
                if (count == outputBuffer.Length)
                {
                    break;
                }

                var segment = outputBuffer.Slice(count, outputBuffer.Length - count);
                count += buffers[i].DrainTo(segment);
#else
                if (outputBuffer.IsEmpty)
                {
                    break;
                }

                var drained = buffers[i].DrainTo(outputBuffer);
                outputBuffer = outputBuffer.Slice(drained);
                count += drained;
#endif
            }

            return count;
        }

        /// <summary>
        /// Tries to add the specified item.
        /// </summary>
        /// <param name="item">The item to be added.</param>
        /// <returns>A BufferStatus value indicating whether the operation succeeded.</returns>
        /// <remarks>
        /// Thread safe.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public BufferStatus TryAdd(T item)
        {
            var z = BitOps.Mix64((ulong)Environment.CurrentManagedThreadId);
            var buffers = Volatile.Read(ref this.buffers);
            var result = buffers[(uint)z & (uint)(buffers.Length - 1)].TryAdd(item);

            return result == BufferStatus.Success ? result : TryAddSlow(item, buffers, z, result);
        }

        private BufferStatus TryAddSlow(T item, MpscBoundedBuffer<T>[] buffers, ulong z, BufferStatus result)
        {
            var inc = (int)(z >> 32) | 1;
            var h = (int)z;
            var mask = buffers.Length - 1;
            var collide = result == BufferStatus.Contended;

            for (var i = 1; i < MaxAttempts; i++)
            {
                h += inc;
                result = buffers[(uint)h & (uint)mask].TryAdd(item);

                if (result == BufferStatus.Success)
                {
                    return result;
                }

                if (result == BufferStatus.Contended)
                {
                    if (collide)
                    {
                        TryGrow(buffers);
                    }

                    collide = true;
                    buffers = Volatile.Read(ref this.buffers);
                    mask = buffers.Length - 1;
                }
                else
                {
                    collide = false;
                }
            }

            return result;
        }

        private void TryGrow(MpscBoundedBuffer<T>[] buffers)
        {
            if (buffers.Length >= maxStripeCount ||
                buffers != Volatile.Read(ref this.buffers) ||
                Volatile.Read(ref buffersBusy) != 0 ||
                Interlocked.CompareExchange(ref buffersBusy, 1, 0) != 0)
            {
                return;
            }

            try
            {
                if (buffers != this.buffers)
                {
                    return;
                }

                var expanded = new MpscBoundedBuffer<T>[buffers.Length << 1];
                Array.Copy(buffers, expanded, buffers.Length);
                var bufferSize = buffers[0].Capacity;
                for (var i = buffers.Length; i < expanded.Length; i++)
                {
                    expanded[i] = new MpscBoundedBuffer<T>(bufferSize);
                }

                // Retain every existing stripe so producers can finish using an older snapshot.
                Volatile.Write(ref this.buffers, expanded);
            }
            finally
            {
                Volatile.Write(ref buffersBusy, 0);
            }
        }

        /// <summary>
        /// Removes all values from the buffer.
        /// </summary>
        /// <remarks>
        /// Clear must be called from the single consumer thread.
        /// </remarks>
        public void Clear()
        {
            var buffers = Volatile.Read(ref this.buffers);
            for (var i = 0; i < buffers.Length; i++)
            {
                buffers[i].Clear();
            }
        }
    }
}

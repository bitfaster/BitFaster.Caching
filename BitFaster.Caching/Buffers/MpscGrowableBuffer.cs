// Adapted from Caffeine's MpscGrowableArrayQueue, derived from JCTools 2.0
// by Nitsan Wakart and contributors. Modified for C#, BitFaster padding
// and BufferStatus semantics.
// https://github.com/ben-manes/caffeine/blob/212864f9a45a6521653dc16165d1c0d016d10e04/caffeine/src/main/java/com/github/benmanes/caffeine/cache/MpscGrowableArrayQueue.java
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using BitFaster.Caching.Counters;

namespace BitFaster.Caching.Buffers
{
    /// <summary>
    /// A multi-producer, single-consumer queue that grows to a bounded capacity
    /// by linking progressively larger arrays without copying queued items.
    /// </summary>
    /// <remarks>
    /// Multiple threads may add items and read Count concurrently. Taking, draining
    /// and clearing must be performed by a single consumer. Null items are not supported.
    /// </remarks>
    [DebuggerDisplay("Count = {Count}/{Capacity}")]
    public sealed class MpscGrowableBuffer<T> where T : class
    {
        private const int MaximumCapacity = 1 << 30;
        private static readonly object Jump = new();

        private readonly long maxQueueCapacity;
        private readonly Func<int, object?[]>? bufferFactory;

        // Mutable padded counters must not be readonly.
        private PaddedLong producerIndex;
        private PaddedLong consumerIndex;
        private PaddedLong producerLimit;

        private object?[] producerBuffer;
        private object?[] consumerBuffer;
        private long producerMask;
        private long consumerMask;

        /// <summary>
        /// Initializes a queue with initial and maximum capacities rounded up to powers of two.
        /// </summary>
        /// <param name="initialCapacity">The initial capacity, between 2 and 2^30.</param>
        /// <param name="maxCapacity">The maximum capacity, between 4 and 2^30, whose rounded value must not be less than the rounded initial capacity.</param>
        /// <exception cref="ArgumentOutOfRangeException">A capacity is outside its supported range.</exception>
        public MpscGrowableBuffer(int initialCapacity, int maxCapacity)
            : this(initialCapacity, maxCapacity, null)
        {
        }

        internal MpscGrowableBuffer(int initialCapacity, int maxCapacity, Func<int, object?[]>? bufferFactory)
        {
            if (initialCapacity < 2 || initialCapacity > MaximumCapacity)
                Throw.ArgOutOfRange(nameof(initialCapacity));

            if (maxCapacity < 4 || maxCapacity > MaximumCapacity)
                Throw.ArgOutOfRange(nameof(maxCapacity));

            initialCapacity = BitOps.CeilingPowerOfTwo(initialCapacity);
            maxCapacity = BitOps.CeilingPowerOfTwo(maxCapacity);
            if (initialCapacity > maxCapacity)
                Throw.ArgOutOfRange(nameof(maxCapacity));

            this.maxQueueCapacity = (long)maxCapacity << 1;
            this.bufferFactory = bufferFactory;
            this.producerBuffer = this.consumerBuffer = AllocateBuffer(initialCapacity + 1);
            this.producerMask = this.consumerMask = (initialCapacity - 1L) << 1;
            this.producerLimit.value = this.producerMask;
        }

        /// <summary>
        /// Gets the maximum number of items the queue can hold.
        /// </summary>
        public int Capacity => (int)(this.maxQueueCapacity >> 1);

        /// <summary>
        /// Gets a snapshot of the number of reserved items in the queue.
        /// </summary>
        /// <remarks>
        /// The result may include items that producers have not yet published.
        /// </remarks>
        public int Count
        {
            get
            {
                var spinner = new SpinWait();
                long after = this.consumerIndex.VolatileRead();
                while (true)
                {
                    long before = after;
                    long tail = this.producerIndex.VolatileRead();
                    after = this.consumerIndex.VolatileRead();
                    if (before == after)
                    {
                        return (int)((tail - after) >> 1);
                    }

                    spinner.SpinOnce();
                }
            }
        }

        /// <summary>
        /// Tries to add an item, growing the queue if necessary.
        /// </summary>
        /// <param name="item">The non-null item to add.</param>
        /// <returns>Success, Full, or Contended if another producer won the reservation or is resizing.</returns>
        /// <exception cref="ArgumentNullException">The item is null.</exception>
        public BufferStatus TryAdd(T item)
        {
            if (item is null)
                Throw.ArgNull(ExceptionArgument.item);

            // Read limit before index. A successful index CAS validates the captured buffer and mask.
            long limit = this.producerLimit.VolatileRead();
            long index = this.producerIndex.VolatileRead();
            if ((index & 1) != 0)
            {
                return BufferStatus.Contended;
            }

            long mask = this.producerMask;
            var buffer = this.producerBuffer;
            if (limit <= index)
            {
                switch (TryAddSlowPath(mask, index, limit))
                {
                    case SlowPathResult.Retry:
                        return BufferStatus.Contended;
                    case SlowPathResult.Full:
                        return BufferStatus.Full;
                    case SlowPathResult.Resize:
                        Resize(buffer, mask, index, item);
                        return BufferStatus.Success;
                }
            }

            if (!this.producerIndex.CompareAndSwap(index, index + 2))
            {
                return BufferStatus.Contended;
            }

            Volatile.Write(ref buffer[GetOffset(index, mask)], item);
            return BufferStatus.Success;
        }

        private SlowPathResult TryAddSlowPath(long mask, long index, long limit)
        {
            long head = this.consumerIndex.VolatileRead();
            // Smaller buffers reserve a slot for Jump. The final buffer uses every data slot.
            long bufferCapacity = mask + 2 == this.maxQueueCapacity ? this.maxQueueCapacity : mask;
            if (head + bufferCapacity > index)
            {
                return this.producerLimit.CompareAndSwap(limit, head + bufferCapacity)
                    ? SlowPathResult.Continue
                    : SlowPathResult.Retry;
            }

            if (this.maxQueueCapacity - (index - head) <= 0)
            {
                return SlowPathResult.Full;
            }

            // Indices advance by two; the low bit exclusively claims a resize.
            return this.producerIndex.CompareAndSwap(index, index + 1)
                ? SlowPathResult.Resize
                : SlowPathResult.Retry;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Resize(object?[] oldBuffer, long oldMask, long index, T item)
        {
            Debug.Assert(oldBuffer.Length - 1 < Capacity);
            int newLength = 2 * (oldBuffer.Length - 1) + 1;
            object?[] newBuffer;
            try
            {
                newBuffer = AllocateBuffer(newLength);
            }
            catch
            {
                // Allocation failure must not strand other producers behind an odd index.
                Volatile.Write(ref this.producerIndex.value, index);
                throw;
            }

            long newMask = (newLength - 2L) << 1;
            this.producerBuffer = newBuffer;
            this.producerMask = newMask;

            Volatile.Write(ref newBuffer[GetOffset(index, newMask)], item);
            Volatile.Write(ref oldBuffer[oldBuffer.Length - 1], newBuffer);

            long available = this.maxQueueCapacity - (index - this.consumerIndex.VolatileRead());
            Debug.Assert(available > 0);
            Volatile.Write(ref this.producerLimit.value, index + Math.Min(newMask, available));

            // Publish producer state before releasing the consumer's link to the new buffer.
            Volatile.Write(ref this.producerIndex.value, index + 2);
            Volatile.Write(ref oldBuffer[GetOffset(index, oldMask)], Jump);
        }

        /// <summary>
        /// Tries to remove the oldest item.
        /// </summary>
        /// <param name="item">The removed item, or null if no item was removed.</param>
        /// <returns>Success, Empty, or Contended if the next reserved item is not yet published.</returns>
        /// <remarks>Must be called by the single consumer.</remarks>
        public BufferStatus TryTake([MaybeNull] out T item)
        {
            var buffer = this.consumerBuffer;
            long index = this.consumerIndex.value;
            int offset = GetOffset(index, this.consumerMask);
            object? value = Volatile.Read(ref buffer[offset]);
            if (value is null)
            {
                item = default;
                return index == this.producerIndex.VolatileRead() ? BufferStatus.Empty : BufferStatus.Contended;
            }

            if (ReferenceEquals(value, Jump))
            {
                buffer = MoveToNextBuffer();
                offset = GetOffset(index, this.consumerMask);
                value = Volatile.Read(ref buffer[offset]);
                Debug.Assert(value != null);
            }

            Volatile.Write(ref buffer[offset], null);
            Volatile.Write(ref this.consumerIndex.value, index + 2);
            item = (T)value!;
            return BufferStatus.Success;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private object?[] MoveToNextBuffer()
        {
            var buffer = this.consumerBuffer;
            var nextBuffer = (object?[])Volatile.Read(ref buffer[buffer.Length - 1])!;
            Volatile.Write(ref buffer[buffer.Length - 1], null);
            this.consumerBuffer = nextBuffer;
            this.consumerMask = (nextBuffer.Length - 2L) << 1;
            return nextBuffer;
        }

        /// <summary>
        /// Drains available items into the specified array segment in FIFO order.
        /// </summary>
        /// <param name="output">The destination segment.</param>
        /// <returns>The number of items written.</returns>
        /// <remarks>Must be called by the single consumer. Stops at an unpublished reservation.</remarks>
        public int DrainTo(ArraySegment<T> output)
        {
#if NETSTANDARD2_0
            int count = 0;
            while (count < output.Count && TryTake(out var item) == BufferStatus.Success)
            {
                output.Array![output.Offset + count++] = item!;
            }
            return count;
#else
            return DrainTo(output.AsSpan());
#endif
        }

#if !NETSTANDARD2_0
        /// <summary>
        /// Drains available items into the specified span in FIFO order.
        /// </summary>
        /// <param name="output">The destination span.</param>
        /// <returns>The number of items written.</returns>
        /// <remarks>Must be called by the single consumer. Stops at an unpublished reservation.</remarks>
        public int DrainTo(Span<T> output)
        {
            long index = this.consumerIndex.value;
            object jump = Jump;
            int count = 0;

            while (count < output.Length)
            {
                var buffer = this.consumerBuffer.AsSpan();
                // Equal-length contiguous slices let the JIT eliminate both inner-loop bounds checks.
                int offset = GetOffset(index, this.consumerMask);
                int length = Math.Min(buffer.Length - 1 - offset, output.Length - count);
                var source = buffer.Slice(offset, length);
                var destination = output.Slice(count, length);
                int drained = 0;

                for (; drained < source.Length; drained++)
                {
                    ref object? slot = ref source[drained];
                    object? value = Volatile.Read(ref slot);
                    if (value is null)
                    {
                        return count + drained;
                    }

                    if (ReferenceEquals(value, jump))
                    {
                        break;
                    }

                    Volatile.Write(ref slot, null);
                    index += 2;
                    Volatile.Write(ref this.consumerIndex.value, index);

                    // The link slot is excluded and Jump was checked, so only T values remain.
                    Debug.Assert(value is T);
                    destination[drained] = Unsafe.As<T>(value);
                }

                count += drained;
                if (drained < source.Length)
                {
                    // Jump interrupted the slice; follow the link without consuming an item.
                    MoveToNextBuffer();
                }
            }

            return count;
        }
#endif

        /// <summary>
        /// Removes all items from the queue.
        /// </summary>
        /// <remarks>Must be called by the single consumer.</remarks>
        public void Clear()
        {
            var spinner = new SpinWait();
            while (true)
            {
                var status = TryTake(out _);
                if (status == BufferStatus.Empty)
                {
                    return;
                }

                if (status == BufferStatus.Contended)
                {
                    spinner.SpinOnce();
                }
                else
                {
                    spinner.Reset();
                }
            }
        }

        private object?[] AllocateBuffer(int length)
        {
            return this.bufferFactory is null ? new object?[length] : this.bufferFactory(length);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int GetOffset(long index, long mask)
        {
            return (int)((index & mask) >> 1);
        }

        private enum SlowPathResult
        {
            Continue,
            Retry,
            Full,
            Resize
        }
    }
}

namespace BitFaster.Caching
{
    /// <summary>
    /// Represents a cache policy bounded by total entry weight.
    /// </summary>
    public interface IWeightedBoundedPolicy
    {
        /// <summary>
        /// Gets the maximum total weight that can be stored in the cache.
        /// </summary>
        long Capacity { get; }

        /// <summary>
        /// Trim entries from the cache.
        /// </summary>
        /// <param name="weightToTrim">The requested weight to remove.</param>
        /// <remarks>
        /// Currently delegates to item-count trimming rather than weight-based trimming.
        /// Requests greater than <see cref="int.MaxValue"/> are clamped to that value.
        /// </remarks>
        /// <exception cref="System.ArgumentOutOfRangeException">The requested weight is negative.</exception>
        void Trim(long weightToTrim);

        /// <summary>
        /// Gets the stored weight of an entry without recording a cache access.
        /// </summary>
        /// <typeparam name="K">The type of the key.</typeparam>
        /// <param name="key">The key of the entry.</param>
        /// <param name="weight">The entry's weight, or zero if the key is not found.</param>
        /// <returns>True if the key exists; otherwise, false.</returns>
        bool TryGetWeight<K>(K key, out int weight);
    }
}

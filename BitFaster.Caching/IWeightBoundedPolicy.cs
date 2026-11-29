namespace BitFaster.Caching
{
    /// <summary>
    /// Represents a cache policy bounded by total entry weight.
    /// </summary>
    public interface IWeightBoundedPolicy
    {
        /// <summary>
        /// Gets the maximum total weight that can be stored in the cache.
        /// </summary>
        long Capacity { get; }

        /// <summary>
        /// Trim entries until at least the specified weight has been removed.
        /// </summary>
        /// <param name="weightToTrim">The requested weight to remove.</param>
        /// <remarks>
        /// Zero-weight entries are retained. If the requested weight exceeds the available
        /// weight, all positive-weight entries are removed.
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

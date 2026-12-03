namespace SortLib.Models
{
    /// <summary>
    /// Value-type entry used by the configurable algorithms to avoid one heap allocation per item.
    /// </summary>
    internal readonly record struct SortEntry<T>(T Item, object? Key, int Index);
}

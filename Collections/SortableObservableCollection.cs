using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using SortLib.Interfaces;
using SortLib.Models;
using SortLib.Services;

namespace SortLib.Collections;

/// <summary>
/// An observable collection that keeps its items ordered by configurable, multi-key rules.
/// Derived collections provide a typed enum selector and a default sort key.
/// </summary>
/// <typeparam name="TItem">The reference type stored in the collection.</typeparam>
/// <typeparam name="TParameter">Enum identifying sortable properties of the item.</typeparam>
/// <typeparam name="TRule">The strongly typed sort rule exposed to consumers.</typeparam>
public abstract class SortableObservableCollection<TItem, TParameter, TRule> : ObservableCollection<TItem>, IDisposable
    where TItem : class, INotifyPropertyChanged
    where TParameter : struct, Enum
    where TRule : SortRule<TParameter>, new()
{
    private readonly Func<TItem, TParameter, object?> keySelector;
    private readonly TParameter defaultSortParametr;
    private readonly object itemsSync = new();
    private readonly HashSet<TRule> observedRules = new(ReferenceEqualityComparer.Instance);
    private bool isApplyingSort;
    private bool isDisposed;

    /// <summary>
    /// Gets the ordered list of sort rules. The first rule is the primary key.
    /// </summary>
    public ObservableCollection<TRule> SortRules { get; } = [];

    /// <summary>
    /// Gets whether source mutations should synchronously re-sort the collection.
    /// </summary>
    protected virtual bool AutoSortOnMutation => true;

    /// <summary>
    /// Captures a consistent source snapshot for background processing.
    /// </summary>
    protected TItem[] CaptureItemsSnapshot()
    {
        lock (itemsSync) return this.ToArray();
    }

    /// <summary>
    /// Sorts an exclusively owned snapshot array without allocating another item array.
    /// </summary>
    protected TItem[] SortSnapshotInPlace(TItem[] items, IEnumerable<ISortRule<TParameter>> rules, CancellationToken cancellationToken)
    {
        SortEngine.SortInPlace(items, rules, keySelector, defaultSortParametr, cancellationToken);

        return items;
    }
    
    /// <summary>
    /// Sorts an independent item snapshot and returns it as a new list.
    /// </summary>
    /// <param name="items">The items to sort.</param>
    /// <param name="rules">The active sort rules.</param>
    /// <param name="cancellationToken">Cancels sorting when the request becomes obsolete.</param>
    protected List<TItem> SortSnapshot(IEnumerable<TItem> items, IEnumerable<ISortRule<TParameter>> rules, CancellationToken cancellationToken)
        => items.Sort(rules, keySelector, defaultSortParametr, cancellationToken);

    /// <summary>
    /// Adds a sequence of items and publishes one collection Reset notification.
    /// </summary>
    /// <param name="items">The items to append.</param>
    public void AddRange(IEnumerable<TItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        TItem[] batch = items.ToArray();

        if (batch.Length == 0) return;

        lock (itemsSync)
        {
            foreach (TItem item in batch)
            {
                ArgumentNullException.ThrowIfNull(item);

                if (!isDisposed) item.PropertyChanged += ItemOnPropertyChanged;

                Items.Add(item);
            }

            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    /// <summary>
    /// Initializes an empty observable collection with its key selector and default sort field.
    /// </summary>
    /// <param name="keySelector">Extracts the key for an item and sort parameter.</param>
    /// <param name="defaultSortParametr">The field used when no explicit sort rule exists.</param>
    protected SortableObservableCollection(Func<TItem, TParameter, object?> keySelector, TParameter defaultSortParametr)
    {
        this.keySelector = keySelector ?? throw new ArgumentNullException(nameof(keySelector));
        this.defaultSortParametr = defaultSortParametr;

        SortRules.CollectionChanged += SortRulesOnCollectionChanged;
    }

    /// <summary>
    /// Initializes the collection from items, then applies the default sort.
    /// </summary>
    protected SortableObservableCollection(
        IEnumerable<TItem> items, Func<TItem, TParameter, object?> keySelector, TParameter defaultSortParametr) 
        : this(keySelector, defaultSortParametr)
    {
        ArgumentNullException.ThrowIfNull(items);

        foreach (TItem item in items)
        {
            ArgumentNullException.ThrowIfNull(item);

            Items.Add(item);

            item.PropertyChanged += ItemOnPropertyChanged;
        }

        if (AutoSortOnMutation) ApplySort();
    }

    /// <summary>
    /// Releases item and sort-rule event subscriptions owned by this collection.
    /// The collection remains readable but no longer reacts to changes.
    /// </summary>
    public virtual void Dispose()
    {
        if (isDisposed) return;

        isDisposed = true;
        SortRules.CollectionChanged -= SortRulesOnCollectionChanged;

        foreach (TRule rule in observedRules) rule.PropertyChanged -= SortRuleOnPropertyChanged;

        observedRules.Clear();

        foreach (TItem item in this) item.PropertyChanged -= ItemOnPropertyChanged;

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Reapplies sorting after a property used by a custom key selector changed indirectly.
    /// Item property changes and sort-rule changes are observed automatically.
    /// </summary>
    public void RefreshSort()
    {
        if (AutoSortOnMutation) ApplySort(notifyReset: true);
        else OnSortRulesChanged();
    }

    /// <inheritdoc />
    protected override void InsertItem(int index, TItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        lock (itemsSync) { if (!isDisposed) item.PropertyChanged += ItemOnPropertyChanged; base.InsertItem(index, item); }
    }

    /// <inheritdoc />
    protected override void SetItem(int index, TItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        lock (itemsSync) { this[index].PropertyChanged -= ItemOnPropertyChanged; if (!isDisposed) item.PropertyChanged += ItemOnPropertyChanged; base.SetItem(index, item); }
    }

    /// <inheritdoc />
    protected override void RemoveItem(int index)
    {
        lock (itemsSync) { this[index].PropertyChanged -= ItemOnPropertyChanged; base.RemoveItem(index); }
    }

    /// <inheritdoc />
    protected override void ClearItems()
    {
        TItem[] removed;

        lock (itemsSync)
        {
            removed = this.ToArray();

            base.ClearItems();
        }

        _ = Task.Run(() =>
        {
            foreach (TItem item in removed) item.PropertyChanged -= ItemOnPropertyChanged;
        });
    }

    /// <inheritdoc />
    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnCollectionChanged(e);

        if (!isApplyingSort && !isDisposed && AutoSortOnMutation) ApplySort();
    }

    private void SortRulesOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (TRule rule in observedRules) rule.PropertyChanged -= SortRuleOnPropertyChanged;

        observedRules.Clear();

        foreach (TRule rule in SortRules)
        {
            if (observedRules.Add(rule)) rule.PropertyChanged += SortRuleOnPropertyChanged;
        }

        if (AutoSortOnMutation) ApplySort();

        OnSortRulesChanged();
    }

    private void SortRuleOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (AutoSortOnMutation) ApplySort();

        OnSortRulesChanged();
    }

    private void ItemOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (isDisposed || sender is not TItem item) return;
        if (AutoSortOnMutation && IsSortPropertyChanged(e)) ApplySort(notifyReset: true);

        OnItemPropertyChanged(e);
        OnObservedItemPropertyChanged(item, e);
    }

    /// <summary>
    /// Determines whether the changed item property is used by the active sort rules.
    /// By default the property name must match the sort-parameter enum member name.
    /// Override this method when a selector maps an enum member to a differently named or
    /// computed property. An empty property name conservatively triggers a full sort.
    /// </summary>
    protected virtual bool IsSortPropertyChanged(PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)) return true;

        IEnumerable<TParameter> parameters = SortRules.Count == 0
            ? [defaultSortParametr]
            : SortRules.Select(rule => rule.SortParametr);

        return parameters.Any(parameter => string.Equals(parameter.ToString(), e.PropertyName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Indicates that the collection is currently emitting collection-change events
    /// caused by an internal sort operation.
    /// </summary>
    protected bool IsApplyingSort => isApplyingSort;

    /// <summary>
    /// Called once after an observed item changes, after its sort order has been updated.
    /// </summary>
    protected virtual void OnItemPropertyChanged(PropertyChangedEventArgs e) { }

    /// <summary>Called after an observed item changes, providing the changed item and notification.</summary>
    /// <param name="item">The changed source item.</param>
    /// <param name="e">The item property notification.</param>
    protected virtual void OnObservedItemPropertyChanged(TItem item, PropertyChangedEventArgs e) { }

    /// <summary>
    /// Called once after the sort-rule collection changes and the source order is updated.
    /// </summary>
    protected virtual void OnSortRulesChanged() { }

    private void ApplySort(bool notifyReset = false)
    {
        if (isDisposed || isApplyingSort) return;
        if (Count < 2)
        {
            if (notifyReset) base.OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));

            return;
        }

        TItem[] sorted = SortSnapshotInPlace(CaptureItemsSnapshot(), SortRules.Cast<ISortRule<TParameter>>(), CancellationToken.None);
        bool changed = false;

        for (int i = 0; i < sorted.Length; i++)
        {
            if (!ReferenceEquals(this[i], sorted[i]))
            {
                changed = true; 

                break;
            }
        }

        if (!changed && !notifyReset) return;

        isApplyingSort = true;

        try
        {
            lock (itemsSync)
            {
                Items.Clear();

                for (int index = 0; index < sorted.Length; index++) Items.Add(sorted[index]);

                OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            }
        }
        finally 
        { 
            isApplyingSort = false; 
        }
    }

    private int IndexOfReference(TItem item, int startIndex)
    {
        for (int index = startIndex; index < Count; index++)
        {
            if (ReferenceEquals(this[index], item)) return index;
        }

        return -1;
    }
}

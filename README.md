# SortLib

A .NET sorting library with selectable algorithms and stable multi-key ordering.

## Supported algorithms

- `Auto` — selects an algorithm by input size.
- `Bubble`
- `Selection`
- `Insertion`
- `Quick`
- `Merge`
- `Heap`

Each rule defines a strongly typed enum key (`SortParametr`), `SortType` (`Ascending` or `Descending`) and `SortKind`. Rules are supplied from primary to secondary. The engine applies them from the least significant key to the primary key. Equal keys retain their previous order, including when a developer explicitly chooses an algorithm that is normally unstable.

## Automatic selection

`SortKind.Auto` is the default. The current thresholds are:

| Input size | Algorithm | Implementation |
|---|---|---|
| 0–16 items | Insertion sort | In-place insertion over precomputed key entries |
| 17–512 items | Merge sort | Stable O(n log n) merge sort |
| 513+ items | .NET `Array.Sort` | Runtime introspective sort with original-index tie-breaking |

The benchmark harness compares integer keys, string keys and two-key sorting, using deterministic inputs, 50 warm-up operations and 21 repeated samples. Algorithms are measured in a deterministic shuffled order per scenario to reduce systematic execution-order bias. It was run on .NET 10.0.15 / Windows 10.0.26300.0 on 3 December 2026. The `Array.Sort` baseline uses equivalent key extraction, comparison semantics, cancellation polling, stable index tie-breaking and transactional copy costs. Results show no universal winner: Auto is competitive with merge through much of the medium range and improves some larger string/multi-key cases, while merge can still be faster for individual numeric sizes just above the 512 boundary. The 16/512 thresholds are therefore a local compromise, not a device-independent optimum. Comparer cost, key types, duplicate distribution, CPU, runtime version and background load can change the crossover. The full run is saved at `TestProjects/SortLib.Benchmarks/Results/Benchmark-2026-12-03.txt`; focused 31-sample runs at 512, 513 and 1024 items are stored beside it. Rerun `TestProjects/SortLib.Benchmarks` on target hardware before changing the thresholds.

The Auto path precomputes each selected key once per item and rule. Runtime sorting is made stable by comparing the original position when keys are equal. Cancellation is checked during key extraction and comparisons. The caller's array is only updated after a successful sort, so cancellation does not expose a partially reordered buffer.

Explicitly selected algorithms are honored for every collection size. The library is UI- and model-independent; consumers provide a selector that maps an item and enum key to a comparable value.

## Example

```csharp
public enum PersonSortParametr
{
    LastName,
    FirstName,
    Age
}

var rules = new[]
{
    new SortRule<PersonSortParametr>(PersonSortParametr.LastName, SortType.Ascending),
    new SortRule<PersonSortParametr>(PersonSortParametr.FirstName, SortType.Ascending, SortKind.Merge),
    new SortRule<PersonSortParametr>(PersonSortParametr.Age, SortType.Descending, SortKind.Heap)
};

List<Person> sorted = people.Sort(
    rules,
    (person, parameter) => parameter switch
    {
        PersonSortParametr.LastName => person.LastName,
        PersonSortParametr.FirstName => person.FirstName,
        PersonSortParametr.Age => person.Age,
        _ => null
    },
    PersonSortParametr.LastName);
```

When no rules are supplied, the consumer-provided default key is sorted ascending with `Auto`.

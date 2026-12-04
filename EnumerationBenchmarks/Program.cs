// Copyright (c) Vladimir Sadov. All rights reserved.
//
// This file is distributed under the MIT License. See LICENSE.md for details.

using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using System.Globalization;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
var summary = BenchmarkRunner.Run<EnumerationBenchmarks>();
return summary.Reports.Length == 12 && summary.Reports.All(report => report.Success) ? 0 : 1;

[MemoryDiagnoser]
public class EnumerationBenchmarks
{
    [Params(1_000, 100_000)]
    public int Count { get; set; }

    [Params(1, 4)]
    public int CapacityMultiplier { get; set; }

    private NonBlocking.ConcurrentDictionary<int, int> integers;
    private NonBlocking.ConcurrentDictionary<string, int> strings;
    private NonBlocking.ConcurrentDictionary<(string, int), int> boxed;

    [GlobalSetup]
    public void Setup()
    {
        int capacity = Count * CapacityMultiplier;
        integers = new(1, capacity);
        strings = new(1, capacity);
        boxed = new(1, capacity);

        for (int i = 0; i < Count; i++)
        {
            string key = i.ToString(CultureInfo.InvariantCulture);
            integers[i] = i;
            strings[key] = i;
            boxed[(key, i)] = i;
        }

        // Complete any pending copying and check the quiescent input outside measurement.
        long expected = (long)Count * (Count - 1) / 2;
        if (integers.Count != Count || strings.Count != Count || boxed.Count != Count ||
            EnumerateInteger() != expected || EnumerateString() != expected || EnumerateBoxed() != expected)
        {
            throw new InvalidOperationException("Unexpected benchmark input.");
        }
    }

    [Benchmark]
    public long EnumerateInteger() => Sum(integers);

    [Benchmark]
    public long EnumerateString() => Sum(strings);

    [Benchmark]
    public long EnumerateBoxed() => Sum(boxed);

    private static long Sum<TKey>(NonBlocking.ConcurrentDictionary<TKey, int> dictionary)
    {
        long sum = 0;
        foreach (var pair in dictionary)
        {
            sum += pair.Value;
        }

        return sum;
    }
}

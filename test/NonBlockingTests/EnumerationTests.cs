// Copyright (c) Vladimir Sadov. All rights reserved.
//
// This file is distributed under the MIT License. See LICENSE.md for details.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Xunit;

namespace NonBlockingTests
{
    public class EnumerationTests
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        [Fact]
        public static void EnumerationSkipsKeyRemovedAfterCopy()
        {
            var d = new NonBlocking.ConcurrentDictionary<int, object>();
            var removedValue = new object();
            var retainedValue = new object();
            d[0] = removedValue;
            d[1] = retainedValue;
            d[2] = null;

            // Capture the original table without visiting any of its keys.
            using var enumerator = d.GetEnumerator();
            object oldTable = FindField(d.GetType(), "_table").GetValue(d);
            ResizeAndCopy(d, oldTable);
            Assert.True(d.TryRemove(0, out object removed));
            Assert.Same(removedValue, removed);
            Assert.False(d.ContainsKey(0));

            var seen = new Dictionary<int, object>();
            while (enumerator.MoveNext())
            {
                var pair = enumerator.Current;
                Assert.NotEqual(0, pair.Key);
                seen.Add(pair.Key, pair.Value);
            }

            Assert.Equal(2, seen.Count);
            Assert.Same(retainedValue, seen[1]);
            Assert.Null(seen[2]);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public static void EnumerationSkipsRetiredReferenceSlot(bool resize)
            => CheckRetiredSlot("a", "b", resize);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public static void EnumerationSkipsRetiredBoxedSlot(bool resize)
            => CheckRetiredSlot(("a", 1), ("b", 2), resize);

        // Model the state after a delayed same-hash writer claimed the cleared key field
        // of a retired slot. B already exists in another slot, so following the retired
        // slot as a forwarding entry would enumerate B twice.
        private static void CheckRetiredSlot<TKey>(TKey a, TKey b, bool resize)
        {
            var d = new NonBlocking.ConcurrentDictionary<TKey, object>(new CollisionComparer<TKey>());
            var valueA = new object();
            var valueB = new object();

            // Keep the actual asynchronous sweeper from racing the constructed state.
            FindField(d.GetType(), "_sweepRequests").SetValue(d, 1);
            d[a] = valueA;
            d[b] = valueB;
            object table = FindField(d.GetType(), "_table").GetValue(d);
            var entries = (Array)FindField(table.GetType(), "_entries").GetValue(table);
            Assert.Null(FindField(table.GetType(), "_newTable").GetValue(table));

            int indexA = -1;
            object storedB = null;
            for (int i = 0; i < entries.Length; i++)
            {
                object entry = entries.GetValue(i);
                Type type = entry.GetType();
                object value = type.GetField("value", Any).GetValue(entry);
                if (ReferenceEquals(value, valueA))
                {
                    indexA = i;
                }
                else if (ReferenceEquals(value, valueB))
                {
                    storedB = type.GetField("key", Any).GetValue(entry);
                }
            }

            Assert.True(indexA >= 0);
            Assert.NotNull(storedB);
            Assert.True(d.TryRemove(a, out _));

            object retired = entries.GetValue(indexA);
            Type entryType = retired.GetType();
            entryType.GetField("value", Any).SetValue(retired, FindField(table.GetType(), "TOMBPRIME").GetValue(null));
            entryType.GetField("hash", Any).SetValue(retired, FindField(table.GetType(), "SPECIAL_HASH_BITS").GetValue(null));
            entryType.GetField("key", Any).SetValue(retired, storedB);
            entries.SetValue(retired, indexA);
            FindField(table.GetType(), "_copyDone").SetValue(table, 1);

            using var enumerator = d.GetEnumerator();
            if (resize)
            {
                ResizeAndCopy(d, table);
            }

            Assert.True(enumerator.MoveNext());
            Assert.Equal(b, enumerator.Current.Key);
            Assert.Same(valueB, enumerator.Current.Value);
            Assert.False(enumerator.MoveNext());
        }

        [Fact]
        public static void EnumerationPreservesReferenceKeyValueAssociationDuringSweeping()
            => CheckAssociationDuringSweeping("a", "b");

        [Fact]
        public static void EnumerationPreservesBoxedKeyValueAssociationDuringSweeping()
            => CheckAssociationDuringSweeping(("a", 1), ("b", 2));

        private static void CheckAssociationDuringSweeping<TKey>(TKey a, TKey b)
        {
            var d = new NonBlocking.ConcurrentDictionary<TKey, object>(new CollisionComparer<TKey>());
            var valueA = new object();
            var valueB = new object();
            d[a] = valueA;
            d[b] = valueB;

            using var stop = new CancellationTokenSource();
            using var start = new ManualResetEventSlim();
            var writers = new[]
            {
                new Thread(() => Churn(a, valueA)),
                new Thread(() => Churn(b, valueB)),
            };

            foreach (var writer in writers)
            {
                writer.Start();
            }

            int pairs = 0;
            int enumerations = 0;
            start.Set();
            try
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
                do
                {
                    foreach (var pair in d)
                    {
                        if (EqualityComparer<TKey>.Default.Equals(pair.Key, a))
                        {
                            Assert.Same(valueA, pair.Value);
                        }
                        else
                        {
                            Assert.Equal(b, pair.Key);
                            Assert.Same(valueB, pair.Value);
                        }

                        pairs++;
                    }

                    // Encourage actual sweeping rather than relying on allocation pressure.
                    if (++enumerations % 32 == 0)
                    {
                        GC.Collect();
                    }
                }
                while (DateTime.UtcNow < deadline);
            }
            finally
            {
                stop.Cancel();
                foreach (var writer in writers)
                {
                    writer.Join();
                }
            }

            Assert.True(pairs > 0, "no live pairs were observed");

            void Churn(TKey key, object value)
            {
                start.Wait();
                while (!stop.IsCancellationRequested)
                {
                    d.TryRemove(key, out _);
                    d.TryAdd(key, value);
                }
            }
        }

        private sealed class CollisionComparer<TKey> : IEqualityComparer<TKey>
        {
            public bool Equals(TKey x, TKey y) => EqualityComparer<TKey>.Default.Equals(x, y);

            public int GetHashCode(TKey obj) => 1;
        }

        // Use the real resize/copy algorithm, without depending on the load-factor heuristic
        // or scheduling of assisting writers. This follows the reflection approach used by
        // SweptSlotTests for otherwise timing-dependent states.
        private static void ResizeAndCopy<TKey>(NonBlocking.ConcurrentDictionary<TKey, object> d, object table)
        {
            FindMethod(table.GetType(), "Resize").Invoke(table, new object[] { false });
            FindMethod(table.GetType(), "HelpCopy").Invoke(table, new object[] { true });
            Assert.NotNull(FindField(table.GetType(), "_newTable").GetValue(table));
            Assert.NotSame(table, FindField(d.GetType(), "_table").GetValue(d));
        }

        private static FieldInfo FindField(Type type, string name)
        {
            for (; type != null; type = type.BaseType)
            {
                FieldInfo field = type.GetField(name, Any | BindingFlags.DeclaredOnly);
                if (field != null)
                {
                    return field;
                }
            }

            throw new MissingFieldException(name);
        }

        private static MethodInfo FindMethod(Type type, string name)
        {
            for (; type != null; type = type.BaseType)
            {
                MethodInfo method = type.GetMethod(name, Any | BindingFlags.DeclaredOnly);
                if (method != null)
                {
                    return method;
                }
            }

            throw new MissingMethodException(name);
        }

        // Enumeration reads slots directly and resolves through a lookup only the slots that are
        // being copied or swept. A key whose slot was already copied to a newer table must still
        // be found there, so writers keep the table resizing while the enumerator runs: every
        // stable key must appear exactly once in every enumeration, with its own value.
        [Fact]
        public static void EnumerationDuringResizeYieldsEveryStableKeyOnce()
        {
            const int StableKeys = 1_000;
            var d = new NonBlocking.ConcurrentDictionary<string, string>();
            for (int i = 0; i < StableKeys; i++)
            {
                d["stable-" + i] = "v-" + i;
            }

            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var writers = new Thread[Math.Max(2, Environment.ProcessorCount)];
            for (int t = 0; t < writers.Length; t++)
            {
                int id = t;
                writers[t] = new Thread(() =>
                {
                    // Unique keys added and removed again keep the table growing and copying.
                    var window = new Queue<string>();
                    for (long n = 0; !stop.IsCancellationRequested; n++)
                    {
                        var key = "churn-" + id + "-" + n;
                        d.TryAdd(key, key);
                        window.Enqueue(key);
                        if (window.Count > 256)
                        {
                            d.TryRemove(window.Dequeue(), out _);
                        }
                    }
                });
                writers[t].Start();
            }

            int enumerations = 0;
            string problem = null;
            var seen = new HashSet<string>();
            while (!stop.IsCancellationRequested && problem == null)
            {
                seen.Clear();
                foreach (var kv in d)
                {
                    if (!kv.Key.StartsWith("stable-", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!seen.Add(kv.Key))
                    {
                        problem = $"{kv.Key} yielded twice in one enumeration";
                    }
                    else if (kv.Value != "v-" + kv.Key.Substring("stable-".Length))
                    {
                        problem = $"{kv.Key} enumerated with value {kv.Value}";
                    }
                }

                if (problem == null && seen.Count != StableKeys)
                {
                    problem = $"enumeration {enumerations} yielded {seen.Count} of {StableKeys} stable keys";
                }

                enumerations++;
            }

            stop.Cancel();
            foreach (var w in writers)
            {
                w.Join();
            }

            Assert.True(problem == null, problem);
            Assert.True(enumerations > 0, "no enumeration completed");
        }

        // Integer keys use 0 as the empty key, and a real key 0 is stored under a reserved hash. A
        // slot an insert has claimed but not yet given a key reads as key 0, so an enumerator that
        // resolves such a slot through a lookup yields the real key 0 a second time. Key 0 is in the
        // stable set while unique keys churn through a small window. Each round starts from a fresh
        // dictionary, because a young table resizes often and every resize copies its slots.
        [Fact]
        public static void EnumerationDuringChurnYieldsIntKeyZeroOnce()
            => CheckEnumerationDuringChurn(() => new NonBlocking.ConcurrentDictionary<int, long>(), n => (int)n);

        [Fact]
        public static void EnumerationDuringChurnYieldsLongKeyZeroOnce()
            => CheckEnumerationDuringChurn(() => new NonBlocking.ConcurrentDictionary<long, long>(), n => n);

        private static void CheckEnumerationDuringChurn<TKey>(Func<NonBlocking.ConcurrentDictionary<TKey, long>> create, Func<long, TKey> key)
        {
            const int StableKeys = 1_000;
            // Oversubscribed, so writers are preempted between claiming a slot and writing its key.
            int threads = Math.Max(4, 2 * Environment.ProcessorCount);
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
            string problem = null;
            int enumerations = 0;
            var seen = new HashSet<long>();

            for (int round = 0; problem == null && DateTime.UtcNow < deadline; round++)
            {
                var d = create();
                for (long k = 0; k < StableKeys; k++)
                {
                    d[key(k)] = Expected(k);
                }

                using var stop = new CancellationTokenSource();
                var writers = new Thread[threads];
                for (int t = 0; t < threads; t++)
                {
                    int id = t;
                    writers[t] = new Thread(() =>
                    {
                        var window = new Queue<TKey>();
                        for (long n = 0; !stop.IsCancellationRequested; n++)
                        {
                            long k = StableKeys + n * threads + id;
                            if (k > int.MaxValue)
                            {
                                break;
                            }

                            d.TryAdd(key(k), -k);
                            window.Enqueue(key(k));
                            if (window.Count > 64)
                            {
                                d.TryRemove(window.Dequeue(), out _);
                            }
                        }
                    });
                    writers[t].Start();
                }

                // The round's clock starts once every writer has been started, and each round
                // enumerates at least once, so slow thread startup cannot leave it unchecked.
                stop.CancelAfter(TimeSpan.FromMilliseconds(200));
                do
                {
                    seen.Clear();
                    foreach (var kv in d)
                    {
                        long k = Convert.ToInt64(kv.Key);
                        if (k >= StableKeys)
                        {
                            continue;
                        }

                        if (!seen.Add(k))
                        {
                            problem = $"round {round}: key {k} yielded twice in one enumeration";
                        }
                        else if (kv.Value != Expected(k))
                        {
                            problem = $"round {round}: key {k} enumerated with value {kv.Value}";
                        }
                    }

                    if (problem == null && seen.Count != StableKeys)
                    {
                        problem = $"round {round}: enumeration yielded {seen.Count} of {StableKeys} stable keys";
                    }

                    enumerations++;
                }
                while (!stop.IsCancellationRequested && problem == null);

                stop.Cancel();
                foreach (var w in writers)
                {
                    w.Join();
                }
            }

            Assert.True(problem == null, $"{typeof(TKey).Name} keys: {problem}");
            Assert.True(enumerations > 0, "no enumeration completed");

            static long Expected(long k) => k * 2 + 1;
        }
    }
}

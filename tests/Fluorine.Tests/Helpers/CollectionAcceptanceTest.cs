using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Xunit;

namespace Fluorine;

public abstract class CollectionAcceptanceTest : AcceptanceTest
{
    protected static readonly K k1 = new(1);

    protected static readonly K k1p = new(1);

    protected static readonly K k2 = new(2);

    protected static readonly K k3 = new(3);

    protected static void RunAnyThreadStress(bool set)
    {
        var sc = new ReactiveHashedSet<K>();
        var dc = new ReactiveHashedDictionary<K, string>();
        var errors = new Exception[8];
        var mirrors = new HashSet<int>[8];
        var values = new Dictionary<int, string>[8];
        var threads = new Thread[8];
        for (var i = 0; i < 8; i++)
        {
            var index = i;
            mirrors[index] = [];
            values[index] = new Dictionary<int, string>();
            threads[index] = new Thread(() =>
            {
                try
                {
                    var start = 1000 * index;
                    var rng = new Random(index + 1);
                    for (var n = 0; n < Harness.Stress; n++)
                    {
                        var id = start + rng.Next(100);
                        var key = new K(id);
                        if (set)
                        {
                            if (rng.Next(2) == 0)
                            {
                                if (sc.Add(key))
                                    mirrors[index].Add(id);
                            }
                            else
                            {
                                if (sc.Remove(key))
                                    mirrors[index].Remove(id);
                            }
                            var unusedCount = sc.Count;
                            var unusedValue = sc.Values;
                            var unusedContains = sc.Contains(key);
                        }
                        else
                        {
                            var op = rng.Next(3);
                            if (op == 0)
                            {
                                if (dc.Add(key, "v" + id))
                                {
                                    mirrors[index].Add(id);
                                    values[index][id] = "v" + id;
                                }
                            }
                            else if (op == 1)
                            {
                                var next = "s" + n;
                                if (dc.SetValue(key, next))
                                {
                                    mirrors[index].Add(id);
                                    values[index][id] = next;
                                }
                            }
                            else
                            {
                                if (dc.Remove(key))
                                {
                                    mirrors[index].Remove(id);
                                    values[index].Remove(id);
                                }
                            }
                            var unusedCount = dc.Count;
                            var unusedValue = dc.Entries;
                            var unusedContains = dc.ContainsKey(key);
                            string unused;
                            dc.TryGetValue(key, out unused);
                        }
                    }
                }
                catch (Exception ex)
                {
                    errors[index] = ex;
                }
            })
            {
                IsBackground = true
            };
            threads[index].Start();
        }
        foreach (var thread in threads)
            Assert.True(thread.Join(Harness.TimeoutMs * 4), "stress thread did not finish");
        foreach (var error in errors)
            Assert.Null(error);

        var total = 0;
        for (var i = 0; i < 8; i++)
        {
            var start = 1000 * i;
            for (var id = start; id < start + 100; id++)
            {
                var key = new K(id);
                var expected = mirrors[i].Contains(id);
                if (set)
                {
                    Assert.Equal(expected, sc.Contains(key));
                }
                else
                {
                    Assert.Equal(expected, dc.ContainsKey(key));
                    Assert.Equal(expected, dc.TryGetValue(key, out var v));
                    if (expected)
                        Assert.Equal(values[i][id], v);
                }
                if (expected)
                    total++;
            }
        }

        Assert.Equal(total, set ? sc.Count : dc.Count);
    }

    protected static void AssertAtomicClear(bool set)
    {
        var sc = new ReactiveHashedSet<K>();
        var dc = new ReactiveHashedDictionary<K, string>();
        var stop = 0;
        var mismatch = 0;
        var writer = new Thread(() =>
        {
            for (var n = 0; n < Harness.Stress; n++)
            {
                if (set)
                {
                    for (var i = 0; i < 10; i++)
                        sc.Add(new K(i));
                    sc.Clear();
                }
                else
                {
                    for (var i = 0; i < 10; i++)
                        dc[new K(i)] = "v" + i;
                    dc.Clear();
                }
            }
            Volatile.Write(ref stop, 1);
        });
        var reader = new Thread(() =>
        {
            while (Volatile.Read(ref stop) == 0)
            {
                if (set)
                {
                    var v = sc.Values;
                    var count = v.Count;
                    for (var i = 0; i < 10; i++)
                    {
                        var has = v.Contains(new K(i));
                        if (has != i < count)
                            Interlocked.Increment(ref mismatch);
                    }
                }
                else
                {
                    var v = dc.Entries;
                    var count = v.Count;
                    for (var i = 0; i < 10; i++)
                    {
                        var has = v.ContainsKey(new K(i));
                        if (has != i < count)
                            Interlocked.Increment(ref mismatch);
                    }
                }
            }
        });
        writer.IsBackground = true;
        reader.IsBackground = true;
        reader.Start();
        writer.Start();
        Assert.True(writer.Join(Harness.TimeoutMs * 4));
        Assert.True(reader.Join(Harness.TimeoutMs));
        Assert.Equal(0, mismatch);
    }

    protected static void PresenceAddRemove(Action<ReactiveHashedSet<K>> add)
    {
        var s = Harness.Create();
        var sc = new ReactiveHashedSet<K>();
        var n = 0;
        var seen = new List<bool>();
        new Reactor(s).Add(() => { seen.Add(sc.Contains(k1)); n++; });
        Harness.Barrier(s);
        add(sc);
        Harness.Barrier(s);
        sc.Remove(k1);
        Harness.Barrier(s);
        Assert.Equal(3, n);
        Assert.Equal([false, true, false], seen.ToArray());
    }

    protected static void PresenceAddRemoveDict(Action<ReactiveHashedDictionary<K, string>> add)
    {
        var s = Harness.Create();
        var dc = new ReactiveHashedDictionary<K, string>();
        var n = 0;
        var seen = new List<bool>();
        new Reactor(s).Add(() => { seen.Add(dc.ContainsKey(k1)); n++; });
        Harness.Barrier(s);
        add(dc);
        Harness.Barrier(s);
        dc.Remove(k1);
        Harness.Barrier(s);
        Assert.Equal(3, n);
        Assert.Equal([false, true, false], seen.ToArray());
    }

    protected static void AssertRose(ref int n, Action write, Scheduler s)
    {
        var before = n;
        write();
        Harness.Barrier(s);
        Assert.Equal(before + 1, n);
    }

    protected static void AssertThrowsUnwrapped(Exception expected, Action action)
    {
        var thrown = Record.Exception(action);
        Assert.Same(expected, thrown);
        Assert.IsNotType<ReactiveException>(thrown);
    }

    protected static void AssertArgNull(Action action)
    {
        var thrown = Record.Exception(action);
        Assert.IsType<ArgumentNullException>(thrown);
        Assert.IsNotType<ReactiveException>(thrown);
    }

    protected static void AssertFoundUntorn(bool found, Big value, ref int mismatch)
    {
        if (!found)
        {
            Interlocked.Increment(ref mismatch);
            return;
        }
        if (value.A != value.B || value.B != value.C || value.C != value.D)
            Interlocked.Increment(ref mismatch);
    }
        
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static WeakReference MakeSetVersion(out ReactiveHashedSet<K>.Version v1)
    {
        var c = new ReactiveHashedSet<K>();
        for (var i = 0; i < 100; i++)
            c.Add(new K(i));
        var v0 = c.Values;
        var wr = new WeakReference(v0);
        c.Add(new K(100));
        c.Remove(new K(0));
        v1 = (ReactiveHashedSet<K>.Version)c.Values;
        return wr;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static WeakReference MakeDictVersion(out ReactiveHashedDictionary<K, string>.Version v1)
    {
        var c = new ReactiveHashedDictionary<K, string>();
        for (var i = 0; i < 100; i++)
            c.Add(new K(i), "v" + i);
        var v0 = c.Entries;
        var wr = new WeakReference(v0);
        c.Add(new K(100), "x");
        c.Remove(new K(0));
        c[new K(1)] = "z";
        v1 = (ReactiveHashedDictionary<K, string>.Version)c.Entries;
        return wr;
    }

    protected static string SetTag(SetChange<K> change)
    {
        var item = change.Item == null ? "null" : change.Item.Id.ToString();
        var previous = change.Previous == null ? "null" : change.Previous.Id.ToString();
        return change.Kind + ":" + item + ":" + previous;
    }

    protected static string DictTag(DictChange<K, string> change)
    {
        var key = change.Key == null ? "null" : change.Key.Id.ToString();
        return change.Kind + ":" + key + ":" + change.Value + ":" + change.PreviousValue;
    }

    protected static string[] Tags<T>(T[] changes, Func<T, string> tag)
    {
        var tags = new string[changes.Length];
        for (var i = 0; i < changes.Length; i++)
            tags[i] = tag(changes[i]);
        return tags;
    }

    protected static void AssertSetTags(SetChange<K>[] actual, params string[] expected)
    {
        AssertMultiset(Tags(actual, SetTag), expected);
    }

    protected static void AssertDictTags(DictChange<K, string>[] actual, params string[] expected)
    {
        AssertMultiset(Tags(actual, DictTag), expected);
    }

    protected static void AssertMultiset(string[] actual, params string[] expected)
    {
        var left = (string[])actual.Clone();
        var right = (string[])expected.Clone();
        Array.Sort(left, StringComparer.Ordinal);
        Array.Sort(right, StringComparer.Ordinal);
        Assert.Equal(right, left);
    }

    public sealed class K(int id)
    {
        public readonly int Id = id;

        public override bool Equals(object obj)
        {
            var other = obj as K;
            return other != null && other.Id == Id;
        }

        public override int GetHashCode()
        {
            return Id;
        }
    }

    protected sealed class AccBoom(Exception thrown)
    {
        public override bool Equals(object obj)
        {
            throw thrown;
        }

        public override int GetHashCode()
        {
            return 0;
        }
    }

    protected struct Big(long value)
    {
        public long A = value;
        public long B = value;
        public long C = value;
        public long D = value;
    }
}
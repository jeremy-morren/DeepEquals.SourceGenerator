// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

// ReSharper disable UnusedMember.Global

namespace DeepEquals.SourceGeneration.Framework;

/// <summary>
/// Unordered multiset equality for sets and dictionaries under the library's own element equality. Both sides are
/// materialized and hashed once. When no fingerprint repeats, the entries are paired through a table and compared.
/// Otherwise both sides are sorted by <c>(hash, index)</c> and merged run by run, and entries inside a hash-collision
/// run are matched exactly by augmenting paths, so equality is symmetric and independent of enumeration order.
/// </summary>
public static class DeepEqualsUnordered
{
    // ----- public entry points ----------------------------------------------------------------------------------------

    /// <summary>Set equality for elements whose closure is cyclic; trials mark and roll back <paramref name="state"/>.</summary>
    public static bool SetEquals<T, TOps>(IEnumerable<T> x, IEnumerable<T> y, int count, int maxCollisionRun, ref DeepEqualsState state)
        where TOps : struct, IDeepEqualsElementOps<T>
        => EqualsCore<T, StatefulOps<T, TOps>, SetFill<T, StatefulOps<T, TOps>>>(x, y, count, maxCollisionRun, ref state, 0);

    /// <summary>Set equality for elements whose closure is wholly acyclic; no state, mark or rollback.</summary>
    public static bool SetEquals<T, TOps>(IEnumerable<T> x, IEnumerable<T> y, int count, int maxCollisionRun)
        where TOps : struct, IDeepEqualsStatelessElementOps<T>
    {
        DeepEqualsState none = default;
        return EqualsCore<T, StatelessOps<T, TOps>, SetFill<T, StatelessOps<T, TOps>>>(x, y, count, maxCollisionRun, ref none, 0);
    }

    /// <summary>Dictionary equality over key-value pairs whose closure is cyclic.</summary>
    public static bool DictionaryEquals<TKey, TValue, TOps>(IEnumerable<KeyValuePair<TKey, TValue>> x, IEnumerable<KeyValuePair<TKey, TValue>> y, int count, int maxCollisionRun, ref DeepEqualsState state)
        where TKey : notnull
        where TOps : struct, IDeepEqualsElementOps<KeyValuePair<TKey, TValue>>
        => EqualsCore<KeyValuePair<TKey, TValue>, StatefulOps<KeyValuePair<TKey, TValue>, TOps>, DictionaryFill<TKey, TValue, StatefulOps<KeyValuePair<TKey, TValue>, TOps>>>(x, y, count, maxCollisionRun, ref state, 0);

    /// <summary>Dictionary equality over key-value pairs whose closure is wholly acyclic.</summary>
    public static bool DictionaryEquals<TKey, TValue, TOps>(IEnumerable<KeyValuePair<TKey, TValue>> x, IEnumerable<KeyValuePair<TKey, TValue>> y, int count, int maxCollisionRun)
        where TKey : notnull
        where TOps : struct, IDeepEqualsStatelessElementOps<KeyValuePair<TKey, TValue>>
    {
        DeepEqualsState none = default;
        return EqualsCore<KeyValuePair<TKey, TValue>, StatelessOps<KeyValuePair<TKey, TValue>, TOps>, DictionaryFill<TKey, TValue, StatelessOps<KeyValuePair<TKey, TValue>, TOps>>>(x, y, count, maxCollisionRun, ref none, 0);
    }

    /// <summary>
    /// Set equality under <c>CycleHandling.Tree</c>: no state, and every element comparison and fingerprint runs at the
    /// caller's <paramref name="depth"/>, so a cycle through the set cannot restart its depth budget.
    /// </summary>
    public static bool SetEquals<T, TOps>(IEnumerable<T> x, IEnumerable<T> y, int count, int maxCollisionRun, int depth)
        where TOps : struct, IDeepEqualsDepthElementOps<T>
    {
        DeepEqualsState none = default;
        return EqualsCore<T, DepthOps<T, TOps>, SetFill<T, DepthOps<T, TOps>>>(x, y, count, maxCollisionRun, ref none, depth);
    }

    /// <summary>Dictionary equality under <c>CycleHandling.Tree</c>, at the caller's <paramref name="depth"/>.</summary>
    public static bool DictionaryEquals<TKey, TValue, TOps>(IEnumerable<KeyValuePair<TKey, TValue>> x, IEnumerable<KeyValuePair<TKey, TValue>> y, int count, int maxCollisionRun, int depth)
        where TKey : notnull
        where TOps : struct, IDeepEqualsDepthElementOps<KeyValuePair<TKey, TValue>>
    {
        DeepEqualsState none = default;
        return EqualsCore<KeyValuePair<TKey, TValue>, DepthOps<KeyValuePair<TKey, TValue>, TOps>, DictionaryFill<TKey, TValue, DepthOps<KeyValuePair<TKey, TValue>, TOps>>>(x, y, count, maxCollisionRun, ref none, depth);
    }

    // ----- ops adapters -----------------------------------------------------------------------------------------------

    private interface IUnorderedOps<in T>
    {
        bool IsStateful { get; }
        bool Equals(T x, T y, ref DeepEqualsState state, int depth);
        int GetHashCode(T x, int depth);
    }

    private readonly struct StatefulOps<T, TOps> : IUnorderedOps<T>
        where TOps : struct, IDeepEqualsElementOps<T>
    {
        public bool IsStateful => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(T x, T y, ref DeepEqualsState state, int depth) => default(TOps).Equals(x, y, ref state);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetHashCode(T x, int depth) => default(TOps).GetHashCode(x);
    }

    private readonly struct StatelessOps<T, TOps> : IUnorderedOps<T>
        where TOps : struct, IDeepEqualsStatelessElementOps<T>
    {
        public bool IsStateful => false;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(T x, T y, ref DeepEqualsState state, int depth) => default(TOps).Equals(x, y);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetHashCode(T x, int depth) => default(TOps).GetHashCode(x);
    }

    /// <summary>The Tree adapter: no state to mark or roll back, the caller's depth forwarded to every callback.</summary>
    private readonly struct DepthOps<T, TOps> : IUnorderedOps<T>
        where TOps : struct, IDeepEqualsDepthElementOps<T>
    {
        public bool IsStateful => false;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(T x, T y, ref DeepEqualsState state, int depth) => default(TOps).Equals(x, y, depth);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetHashCode(T x, int depth) => default(TOps).GetHashCode(x, depth);
    }

    // ----- materialization --------------------------------------------------------------------------------------------

    private static bool EqualsCore<T, TW, TFill>(IEnumerable<T> x, IEnumerable<T> y, int count, int maxCollisionRun, ref DeepEqualsState state, int depth)
        where TW : struct, IUnorderedOps<T>
        where TFill : struct, IFill<T>
    {
        if (x is null)
            throw new ArgumentNullException(nameof(x));
        if (y is null)
            throw new ArgumentNullException(nameof(y));

        ValidateArguments(count, maxCollisionRun);
        if (count == 0) return true;

        var entryPool = DeepEqualsPools<T>.Shared;
        var keyPool = DeepEqualsPools<long>.Shared;
        T[]? xs = null;
        long[]? xk = null;
        T[]? ys = null;
        long[]? yk = null;
        try
        {
            xs = entryPool.Rent(count);
            xk = keyPool.Rent(count);
            ys = entryPool.Rent(count);
            yk = keyPool.Rent(count);
            var xSum = default(TFill).Fill(x, xs, xk, count, depth);
            var ySum = default(TFill).Fill(y, ys, yk, count, depth);
            if (xSum != ySum) return false;

            return Match<T, TW>(xs, xk, ys, yk, count, maxCollisionRun, x.GetType(), ref state, depth);
        }
        finally
        {
            ReturnEntries(entryPool, xs);
            ReturnEntries(entryPool, ys);
            if (xk is not null) keyPool.Return(xk);
            if (yk is not null) keyPool.Return(yk);
        }
    }

    private static void ValidateArguments(int count, int maxCollisionRun)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count), count, "The advertised count cannot be negative.");

        if (maxCollisionRun < 1)
            throw new ArgumentOutOfRangeException(nameof(maxCollisionRun), maxCollisionRun, "The collision run cap must be at least 1.");
    }

    /// <summary>
    /// Materializes one side of a comparison: entries, packed <c>(hash, index)</c> keys, and the unchecked hash sum. A
    /// set or dictionary walks through its own struct enumerator, so no interface call per element.
    /// </summary>
    private interface IFill<T>
    {
        int Fill(IEnumerable<T> source, T[] entries, long[] keys, int count, int depth);
    }

    private readonly struct SetFill<T, TW> : IFill<T>
        where TW : struct, IUnorderedOps<T>
    {
        public int Fill(IEnumerable<T> source, T[] entries, long[] keys, int count, int depth)
        {
            var n = 0;
            var sum = 0;
            if (source is HashSet<T> set)
            {
                foreach (var element in set)
                    sum = unchecked(sum + Store<T, TW>(source, entries, keys, count, depth, element, n++));
            }
            else
            {
                foreach (var element in source)
                    sum = unchecked(sum + Store<T, TW>(source, entries, keys, count, depth, element, n++));
            }

            if (n != count) ThrowCountMismatch(source, count, tooMany: false);
            return sum;
        }
    }

    private readonly struct DictionaryFill<TKey, TValue, TW> : IFill<KeyValuePair<TKey, TValue>>
        where TKey : notnull
        where TW : struct, IUnorderedOps<KeyValuePair<TKey, TValue>>
    {
        public int Fill(IEnumerable<KeyValuePair<TKey, TValue>> source, KeyValuePair<TKey, TValue>[] entries, long[] keys, int count, int depth)
        {
            var n = 0;
            var sum = 0;
            if (source is Dictionary<TKey, TValue> dictionary)
            {
                foreach (var entry in dictionary)
                    sum = unchecked(sum + Store<KeyValuePair<TKey, TValue>, TW>(source, entries, keys, count, depth, entry, n++));
            }
            else
            {
                foreach (var entry in source)
                    sum = unchecked(sum + Store<KeyValuePair<TKey, TValue>, TW>(source, entries, keys, count, depth, entry, n++));
            }

            if (n != count) ThrowCountMismatch(source, count, tooMany: false);
            return sum;
        }
    }

    /// <summary>
    /// Stores the <paramref name="n"/>th entry of a side, with its packed key, and returns its fingerprint for the hash
    /// sum. The counters stay with the caller, by value: a loop counter passed by reference cannot live in a register.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Store<T, TW>(IEnumerable<T> source, T[] entries, long[] keys, int count, int depth, T element, int n)
        where TW : struct, IUnorderedOps<T>
    {
        if (n == count) ThrowCountMismatch(source, count, tooMany: true);
        var hash = default(TW).GetHashCode(element, depth);
        entries[n] = element;
        keys[n] = Pack(hash, n);
        return hash;
    }

    private static void ThrowCountMismatch(object source, int count, bool tooMany)
        => throw new InvalidOperationException(
            $"{source.GetType()} advertised a Count of {count} but enumerated {(tooMany ? "more" : "fewer")} entries. Collections must report their true count.");

    private static void ReturnEntries<T>(ArrayPool<T> pool, T[]? entries)
    {
        if (entries is not null)
        {
#if NETSTANDARD2_0
            pool.Return(entries, clearArray: true);
#else
            pool.Return(entries, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<T>());
#endif
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Pack(int hash, int index) => ((long)hash << 32) | (uint)index;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int HashOf(long key) => unchecked((int)(key >> 32));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int IndexOf(long key) => unchecked((int)key);

    // ----- matching ---------------------------------------------------------------------------------------------------

    private static bool Match<T, TW>(T[] xs, long[] xk, T[] ys, long[] yk, int count, int maxCollisionRun, Type collectionType, ref DeepEqualsState state, int depth)
        where TW : struct, IUnorderedOps<T>
    {
        // Fingerprints are nearly always distinct, and then each entry has one possible partner, found through a table
        // without sorting anything. The sort below is for the collections that hold one fingerprint twice.
        var paired = PairDistinct<T, TW>(xs, xk, ys, yk, count, ref state, depth);
        if (paired != Undecided)
            return paired == Paired;

        Array.Sort(xk, 0, count);
        Array.Sort(yk, 0, count);

        var i = 0;
        while (i < count)
        {
            var hash = HashOf(xk[i]);
            if (HashOf(yk[i]) != hash) return false;

            var xEnd = i + 1;
            while (xEnd < count && HashOf(xk[xEnd]) == hash) xEnd++;
            var yEnd = i + 1;
            while (yEnd < count && HashOf(yk[yEnd]) == hash) yEnd++;
            var k = xEnd - i;
            if (k != yEnd - i) return false;

            if (k == 1)
            {
                // The common case: one direct comparison decides. True keeps whatever pairs it entered; false is terminal.
                if (!default(TW).Equals(xs[IndexOf(xk[i])], ys[IndexOf(yk[i])], ref state, depth)) return false;
            }
            else
            {
                if (k > maxCollisionRun) throw new DeepEqualsComplexityException(collectionType, k, maxCollisionRun);

                if (!MatchRun<T, TW>(xs, xk, ys, yk, i, k, ref state, depth)) return false;
            }

            i = xEnd;
        }

        return true;
    }

    private const int Undecided = -1;
    private const int Unpaired = 0;
    private const int Paired = 1;

    /// <summary>Tables of at most this many slots live on the stack.</summary>
    private const int StackSlots = 128;

    /// <summary>A probe longer than this gives the comparison to the sorting path: a bound for inputs that cluster.</summary>
    private const int MaxProbe = 32;

    /// <summary>Slots are chosen by a multiply with a per-process odd constant, so no input is built to cluster.</summary>
    private static readonly uint s_slotMultiplier = unchecked((uint)DeepEqualsHashCode.RandomSeed()) | 1;

    /// <summary>
    /// Pairs the two sides when the first holds no fingerprint twice: an open-addressed table of its entries by
    /// fingerprint, at most half full, probed once by each entry of the second side in enumeration order. A slot holds
    /// an entry's index plus one, negated once it has its partner. A fingerprint the first side lacks, or one the
    /// second side holds twice, is a mismatch; a pair is compared as soon as it is found.
    /// </summary>
    /// <returns>
    /// <see cref="Paired"/> or <see cref="Unpaired"/>, the answer; or <see cref="Undecided"/> when the first side
    /// repeats a fingerprint or a probe ran long, before or after some pairs were compared. Comparing a pair again on
    /// the sorting path gives the same answer, so giving up late costs time only.
    /// </returns>
    private static int PairDistinct<T, TW>(T[] xs, long[] xk, T[] ys, long[] yk, int count, ref DeepEqualsState state, int depth)
        where TW : struct, IUnorderedOps<T>
    {
        if (count > 1 << 28)
            return Undecided;

        var capacity = 16;
        var shift = 28;
        while (capacity < count * 2)
        {
            capacity <<= 1;
            shift--;
        }

        var pool = DeepEqualsPools<int>.Shared;
        int[]? rented = null;
        try
        {
            // Stack memory arrives zeroed; a rented array holds whatever its last user left.
            var table = capacity <= StackSlots ? stackalloc int[capacity] : (rented = pool.Rent(capacity)).AsSpan(0, capacity);
            if (rented is not null)
                table.Clear();

            var mask = capacity - 1;
            var multiplier = s_slotMultiplier;

            for (var i = 0; i < count; i++)
            {
                var hash = HashOf(xk[i]);
                var slot = (int)(unchecked((uint)hash * multiplier) >> shift);
                for (var probes = 0; ; probes++)
                {
                    var entry = table[slot];
                    if (entry == 0)
                    {
                        table[slot] = i + 1;
                        break;
                    }

                    if (HashOf(xk[entry - 1]) == hash || probes == MaxProbe)
                        return Undecided;

                    slot = (slot + 1) & mask;
                }
            }

            for (var j = 0; j < count; j++)
            {
                var hash = HashOf(yk[j]);
                var slot = (int)(unchecked((uint)hash * multiplier) >> shift);
                for (var probes = 0; ; probes++)
                {
                    var entry = table[slot];
                    if (entry == 0)
                        return Unpaired;   // a fingerprint the first side does not hold

                    var index = entry > 0 ? entry - 1 : -entry - 1;
                    if (HashOf(xk[index]) == hash)
                    {
                        if (entry < 0)
                            return Unpaired;   // the second side holds it twice, the first once

                        table[slot] = -entry;
                        if (!default(TW).Equals(xs[index], ys[j], ref state, depth))
                            return Unpaired;

                        break;
                    }

                    if (probes == MaxProbe)
                        return Undecided;

                    slot = (slot + 1) & mask;
                }
            }

            return Paired;
        }
        finally
        {
            if (rented is not null) pool.Return(rented);
        }
    }

    /// <summary>Exact multiset matching inside one hash-collision run of length <paramref name="k"/> on both sides.</summary>
    private static bool MatchRun<T, TW>(T[] xs, long[] xk, T[] ys, long[] yk, int start, int k, ref DeepEqualsState state, int depth)
        where TW : struct, IUnorderedOps<T>
    {
        var bitPool = DeepEqualsPools<ulong>.Shared;
        var intPool = DeepEqualsPools<int>.Shared;
        ulong[]? matrix = null;
        int[]? workspace = null;
        try
        {
            var words = (k * k + 63) >> 6;
            matrix = bitPool.Rent(words);
            Array.Clear(matrix, 0, words);

            var stateful = default(TW).IsStateful;
            for (var a = 0; a < k; a++)
            {
                var xa = xs[IndexOf(xk[start + a])];
                for (var b = 0; b < k; b++)
                {
                    var yb = ys[IndexOf(yk[start + b])];
                    bool equal;
                    if (stateful)
                    {
                        // Every trial rolls back, whether it returned true or false, so no trial's assumptions leak into another.
                        var mark = state.Mark();
                        equal = default(TW).Equals(xa, yb, ref state, depth);
                        state.Rollback(mark);
                    }
                    else equal = default(TW).Equals(xa, yb, ref state, depth);

                    if (equal)
                    {
                        var bit = a * k + b;
                        matrix[bit >> 6] |= 1UL << (bit & 63);
                    }
                }
            }

            // Workspace layout: matchR [0, k), visited stamps [k, 2k), stack left [2k, 3k), stack next [3k, 4k), stack chosen [4k, 5k).
            workspace = intPool.Rent(5 * k);
            for (var r = 0; r < k; r++)
            {
                workspace[r] = -1;
                workspace[k + r] = 0;
            }

            for (var u = 0; u < k; u++)
            {
                if (!Augment(matrix, workspace, k, u, u + 1)) return false;
            }

            if (stateful)
            {
                // Commit: run each matched pair once more without rollback so its pairs land in the state.
                for (var r = 0; r < k; r++)
                {
                    var l = workspace[r];
                    if (!default(TW).Equals(xs[IndexOf(xk[start + l])], ys[IndexOf(yk[start + r])], ref state, depth))
                    {
                        return false;   // defensive: an unstable comparer changed its answer on commit
                    }
                }
            }

            return true;
        }
        finally
        {
            if (matrix is not null) bitPool.Return(matrix);
            if (workspace is not null) intPool.Return(workspace);
        }
    }

    /// <summary>Kuhn's augmenting-path search from left vertex <paramref name="root"/>, iterative over the rented stack.</summary>
    private static bool Augment(ulong[] matrix, int[] ws, int k, int root, int stamp)
    {
        var visited = k;
        var stackLeft = 2 * k;
        var stackNext = 3 * k;
        var stackChosen = 4 * k;

        var depth = 0;
        ws[stackLeft] = root;
        ws[stackNext] = 0;
        while (depth >= 0)
        {
            var v = ws[stackLeft + depth];
            var r = ws[stackNext + depth];
            var row = v * k;
            while (r < k && (!IsSet(matrix, row + r) || ws[visited + r] == stamp)) r++;

            if (r == k)
            {
                depth--;
                continue;
            }

            ws[visited + r] = stamp;
            ws[stackNext + depth] = r + 1;
            ws[stackChosen + depth] = r;
            var owner = ws[r];
            if (owner < 0)
            {
                for (var d = depth; d >= 0; d--) ws[ws[stackChosen + d]] = ws[stackLeft + d];

                return true;
            }

            depth++;
            ws[stackLeft + depth] = owner;
            ws[stackNext + depth] = 0;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSet(ulong[] matrix, int bit) => (matrix[bit >> 6] & (1UL << (bit & 63))) != 0;
}

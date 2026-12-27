// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

// ReSharper disable InconsistentNaming

// Absent from the netstandard2.1 asset, which serves netcoreapp3.x, and the net5.0 asset: System.IO.Hashing does not
// support those runtimes without a build warning. The generator probes for this type and keeps the per-element path
// where it is missing.
#if !NETSTANDARD2_1 && !NET5_0
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO.Hashing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DeepEquals.SourceGeneration.Framework;

/// <summary>
/// Sequences of bit-block elements: values whose equality is exactly the equality of their storage bytes, with no
/// references and no padding. Such a sequence is one contiguous block of bytes, so it compares with the runtime's
/// vectorized memory compare and hashes with seeded XxHash3 over those bytes, instead of one comparison and one hash
/// round per element.
/// </summary>
/// <remarks>
/// The hash of a bit-block sequence is defined as seeded XxHash3 over its bytes, folded to 32 bits, for every length
/// and every container shape, so an array, a list and a lazy sequence holding the same values hash alike. A shape
/// without a span is copied into a pooled buffer first. The result is never 0, which is reserved for null.
/// </remarks>
public static class DeepEqualsBlocks
{
    /// <summary>At most this many bytes are copied through the stack rather than a pooled array.</summary>
    private const int StackCopyBytes = 256;

    /// <summary>True when the runtime lays <typeparamref name="T"/> out in exactly <paramref name="size"/> bytes, the sum of its fields: no padding anywhere.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasSize<T>(int size) where T : unmanaged => Unsafe.SizeOf<T>() == size;

    // ----- Equality ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// At most this many bytes go to one memory compare or one hash call. A span holds up to <see cref="int.MaxValue"/>
    /// elements, so its bytes can pass what a span of bytes can hold; a longer block is taken in pieces of this size.
    /// </summary>
    internal const int MaxBlockBytes = 1 << 30;

    /// <summary>Bitwise equality of two sequences: equal lengths and equal bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool BlockEquals<T>(ReadOnlySpan<T> x, ReadOnlySpan<T> y) where T : unmanaged =>
        BlockEquals(x, y, MaxBlockBytes);

    /// <summary><see cref="BlockEquals{T}(ReadOnlySpan{T}, ReadOnlySpan{T})"/> with the piece size given, so tests reach the long path without 2 GB of data.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool BlockEquals<T>(ReadOnlySpan<T> x, ReadOnlySpan<T> y, int maxBytes) where T : unmanaged
    {
        if (x.Length != y.Length)
            return false;

        return x.Length <= maxBytes / Unsafe.SizeOf<T>()
            ? MemoryMarshal.AsBytes(x).SequenceEqual(MemoryMarshal.AsBytes(y))
            : LongBlockEquals(x, y, Math.Max(maxBytes / Unsafe.SizeOf<T>(), 1));
    }

    private static bool LongBlockEquals<T>(ReadOnlySpan<T> x, ReadOnlySpan<T> y, int elementsPerPiece) where T : unmanaged
    {
        while (x.Length > elementsPerPiece)
        {
            if (!MemoryMarshal.AsBytes(x.Slice(0, elementsPerPiece)).SequenceEqual(MemoryMarshal.AsBytes(y.Slice(0, elementsPerPiece))))
                return false;

            x = x.Slice(elementsPerPiece);
            y = y.Slice(elementsPerPiece);
        }

        return MemoryMarshal.AsBytes(x).SequenceEqual(MemoryMarshal.AsBytes(y));
    }

    /// <summary>At least this many elements before two lists without spans are copied to be compared.</summary>
    public const int CopyEqualsMinimumCount = 128;

    /// <summary>
    /// Bitwise equality of two sequences of <paramref name="count"/> bit-block elements each, at least one of which has
    /// no span: every side that has none but is a collection is copied in one block, and the blocks compare as bytes.
    /// Returns false, leaving the answer to the caller's element loop, when a side offers neither a span nor a
    /// collection of exactly <paramref name="count"/> elements that can be copied.
    /// </summary>
    public static bool TryCopyEquals<T>(IEnumerable<T> x, IEnumerable<T> y, int count, out bool equal) where T : unmanaged
    {
        equal = false;
        var pool = DeepEqualsPools<T>.Shared;
        T[]? xBuffer = null;
        T[]? yBuffer = null;
        try
        {
            if (!TryGetBlock(x, count, pool, ref xBuffer, out var xs) || !TryGetBlock(y, count, pool, ref yBuffer, out var ys))
                return false;

            equal = BlockEquals(xs, ys);
            return true;
        }
        finally
        {
            if (xBuffer is not null) pool.Return(xBuffer);
            if (yBuffer is not null) pool.Return(yBuffer);
        }
    }

    private static bool TryGetBlock<T>(IEnumerable<T> source, int count, System.Buffers.ArrayPool<T> pool, ref T[]? buffer, out ReadOnlySpan<T> block) where T : unmanaged
    {
        if (DeepEqualsCollections.TryGetSpan(source, out block))
            return block.Length == count;

        if (source is not ICollection<T> collection || collection.Count != count)
            return false;

        buffer = pool.Rent(Math.Max(count, 1));
        if (!TryCopy(collection, buffer))
            return false;

        block = new ReadOnlySpan<T>(buffer, 0, count);
        return true;
    }

    /// <summary>
    /// Copies a collection in one call. Returns false when it does not support that, as lists that compute their
    /// elements may not: their indexer or enumerator then supplies the elements, and the result is the same.
    /// </summary>
    private static bool TryCopy<T>(ICollection<T> collection, T[] buffer)
    {
        try
        {
            collection.CopyTo(buffer, 0);
            return true;
        }
        catch (Exception e) when (e is NotSupportedException or NotImplementedException)
        {
            return false;
        }
    }

    // ----- Hashing ----------------------------------------------------------------------------------------------------

    private static long s_seed = unchecked((long)DeepEqualsHashCode.RandomSeed());

    /// <summary>The per-process XxHash3 seed. Settable from the test assembly only, so hash tests are deterministic.</summary>
    internal static long Seed
    {
        get => s_seed;
        set => s_seed = value;
    }

    /// <summary>Seeded XxHash3 of a byte block, both halves folded to 32 bits; never 0.</summary>
    public static int HashBytes(ReadOnlySpan<byte> bytes)
    {
        return Fold(XxHash3.HashToUInt64(bytes, s_seed));
    }

    /// <summary>The hash of a span of bit-block elements.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int HashBlock<T>(ReadOnlySpan<T> items) where T : unmanaged => HashBlock(items, MaxBlockBytes);

    /// <summary><see cref="HashBlock{T}(ReadOnlySpan{T})"/> with the piece size given, so tests reach the long path without 2 GB of data.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int HashBlock<T>(ReadOnlySpan<T> items, int maxBytes) where T : unmanaged =>
        items.Length <= maxBytes / Unsafe.SizeOf<T>()
            ? HashBytes(MemoryMarshal.AsBytes(items))
            : LongHashBlock(items, Math.Max(maxBytes / Unsafe.SizeOf<T>(), 1));

    /// <summary>
    /// The same hash for a block longer than one span of bytes can hold: the streaming form of XxHash3 fed piece by
    /// piece, which returns what the one-shot form returns over the same bytes.
    /// </summary>
    private static int LongHashBlock<T>(ReadOnlySpan<T> items, int elementsPerPiece) where T : unmanaged
    {
        var stream = new XxHash3(s_seed);
        while (items.Length > elementsPerPiece)
        {
            stream.Append(MemoryMarshal.AsBytes(items.Slice(0, elementsPerPiece)));
            items = items.Slice(elementsPerPiece);
        }

        stream.Append(MemoryMarshal.AsBytes(items));
        return Fold(stream.GetCurrentHashAsUInt64());
    }

    private static int Fold(ulong hash)
    {
        var folded = unchecked((int)(hash ^ (hash >> 32)));
        return folded == 0 ? 1 : folded;
    }

    /// <summary>
    /// The hash of a read-only list of bit-block elements: its span when it has one; otherwise one bulk copy when it is
    /// also a collection, as nearly every list that is not an array is; otherwise a copy through its indexer, the only
    /// way left in, a short one through the stack with no pool traffic.
    /// </summary>
    public static int HashReadOnlyList<T>(IReadOnlyList<T> list) where T : unmanaged
    {
        if (DeepEqualsCollections.TryGetSpan(list, out var span))
            return HashBlock(span);

        if (list is ICollection<T> collection && TryHashCollection(collection, out var hash))
            return hash;

        var count = list.Count;
        if (count <= StackCopyBytes / Unsafe.SizeOf<T>())
        {
            Span<T> items = stackalloc T[count];
            for (var i = 0; i < count; i++)
                items[i] = list[i];

            return HashBlock((ReadOnlySpan<T>)items);
        }

        var pool = DeepEqualsPools<T>.Shared;
        var buffer = pool.Rent(count);
        try
        {
            for (var i = 0; i < count; i++)
                buffer[i] = list[i];

            return HashBlock(new ReadOnlySpan<T>(buffer, 0, count));
        }
        finally
        {
            pool.Return(buffer);   // unmanaged elements hold no references, so the pool needs no clearing
        }
    }

    /// <summary>
    /// The hash of a list of bit-block elements: its span when it has one, otherwise a copy through <c>CopyTo</c>,
    /// one bulk move into a pooled buffer, which beats an indexer walk even for a short list.
    /// </summary>
    public static int HashList<T>(IList<T> list) where T : unmanaged => HashEnumerable(list);

    /// <summary>
    /// The hash of a collection's elements in the order <c>CopyTo</c> writes them, which is the order it enumerates and
    /// indexes them: one interface call and, for the collections that wrap an array, one memory move, where an indexer
    /// or enumerator walk costs an interface call per element. Returns false for a collection that cannot be copied.
    /// </summary>
    private static bool TryHashCollection<T>(ICollection<T> collection, out int hash) where T : unmanaged
    {
        var count = collection.Count;
        if (count == 0)
        {
            // Nothing to copy, and a default ArraySegment<T>, which counts 0, throws when asked to.
            hash = HashBlock(ReadOnlySpan<T>.Empty);
            return true;
        }

        var pool = DeepEqualsPools<T>.Shared;
        var buffer = pool.Rent(count);
        try
        {
            var copied = TryCopy(collection, buffer);
            hash = copied ? HashBlock(new ReadOnlySpan<T>(buffer, 0, count)) : 0;
            return copied;
        }
        finally
        {
            pool.Return(buffer);
        }
    }

    /// <summary>
    /// The hash of any sequence of bit-block elements: its span when it has one, one bulk copy when it is a collection,
    /// otherwise the elements it enumerates, copied into a pooled buffer that grows as needed. For a sequence that is
    /// not a collection an advertised count only sizes the first buffer; the hash is of what the enumerator yields.
    /// </summary>
    [SuppressMessage("ReSharper", "PossibleMultipleEnumeration")]
    public static int HashEnumerable<T>(IEnumerable<T> items) where T : unmanaged
    {
        if (DeepEqualsCollections.TryGetSpan(items, out var span))
            return HashBlock(span);

        if (items is ICollection<T> collection && TryHashCollection(collection, out var hash))
            return hash;

        var capacity = items switch
        {
            ICollection<T> c => c.Count,
            IReadOnlyCollection<T> r => r.Count,
            _ => 16
        };
        var pool = DeepEqualsPools<T>.Shared;
        var buffer = pool.Rent(Math.Max(capacity, 1));
        var count = 0;
        try
        {
            foreach (var item in items)
            {
                if (count == buffer.Length)
                {
                    var larger = pool.Rent(checked(buffer.Length * 2));
                    Array.Copy(buffer, larger, count);
                    pool.Return(buffer);
                    buffer = larger;
                }

                buffer[count++] = item;
            }

            return HashBlock(new ReadOnlySpan<T>(buffer, 0, count));
        }
        finally
        {
            pool.Return(buffer);
        }
    }

}
#endif

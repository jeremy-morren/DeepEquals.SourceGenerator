// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

// netcoreapp3.1 resolves the netstandard2.1 asset and net5.0 the net5.0 asset, neither of which has block helpers, on purpose.
#if !NETCOREAPP3_1 && !NET5_0
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO.Hashing;
using System.Linq;
using System.Runtime.InteropServices;
using FluentAssertions;
using Xunit;

namespace DeepEquals.SourceGeneration.Framework.Tests;

public sealed class BlocksTests : IDisposable
{
    private readonly long _savedSeed = DeepEqualsBlocks.Seed;

    public void Dispose() => DeepEqualsBlocks.Seed = _savedSeed;

    public static readonly int[] Lengths = [0, 1, 3, 16, 17, 128, 129, 240, 241, 4096];

    [Fact]
    public void HashBytes_is_seeded_XxHash3_folded_to_32_bits()
    {
        var random = new Random(99);
        foreach (var seed in new[] { 0L, 7L, unchecked((long)0x9E3779B97F4A7C15UL) })
        {
            DeepEqualsBlocks.Seed = seed;
            foreach (var length in Lengths)
            {
                var bytes = new byte[length];
                random.NextBytes(bytes);
                var full = XxHash3.HashToUInt64(bytes, seed);
                var folded = unchecked((int)(full ^ (full >> 32)));
                DeepEqualsBlocks.HashBytes(bytes).Should().Be(folded == 0 ? 1 : folded, $"length {length}");
            }
        }

        var sample = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();
        DeepEqualsBlocks.Seed = 1;
        var one = DeepEqualsBlocks.HashBytes(sample);
        DeepEqualsBlocks.Seed = 2;
        DeepEqualsBlocks.HashBytes(sample).Should().NotBe(one, "the seed takes part");
    }

    /// <summary>An IReadOnlyList that is neither an array nor a List, so every copy path is taken.</summary>
    private sealed class Wrapper<T>(T[] items) : IReadOnlyList<T>, IList<T>
    {
        public T this[int index] { get => items[index]; set => throw new NotSupportedException(); }
        public int Count => items.Length;
        public bool IsReadOnly => true;
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void CopyTo(T[] array, int arrayIndex) => items.CopyTo(array, arrayIndex);
        public int IndexOf(T item) => throw new NotSupportedException();
        public void Insert(int index, T item) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
        public void Add(T item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Contains(T item) => throw new NotSupportedException();
        public bool Remove(T item) => throw new NotSupportedException();
    }

    /// <summary>A read-only list that is not a collection: the indexer is the only way in.</summary>
    private sealed class IndexOnly<T>(T[] items) : IReadOnlyList<T>
    {
        public T this[int index] => items[index];
        public int Count => items.Length;
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void AssertAllShapesAgree<T>(T[] items) where T : unmanaged
    {
        var expected = DeepEqualsBlocks.HashBlock<T>(items);
        DeepEqualsBlocks.HashBytes(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(items))).Should().Be(expected);

        var list = new List<T>(items);
        var wrapper = new Wrapper<T>(items);
        var lazy = items.Select(x => x);
        foreach (var (name, hash) in new (string, int)[]
                 {
                     ("array as read-only list", DeepEqualsBlocks.HashReadOnlyList<T>(items)),
                     ("List as read-only list", DeepEqualsBlocks.HashReadOnlyList<T>(list)),
                     ("wrapper as read-only list", DeepEqualsBlocks.HashReadOnlyList<T>(wrapper)),
                     ("indexer-only read-only list", DeepEqualsBlocks.HashReadOnlyList<T>(new IndexOnly<T>(items))),
                     ("read-only collection as read-only list", DeepEqualsBlocks.HashReadOnlyList<T>(new System.Collections.ObjectModel.ReadOnlyCollection<T>(list))),
                     ("read-only collection as enumerable", DeepEqualsBlocks.HashEnumerable<T>(new System.Collections.ObjectModel.ReadOnlyCollection<T>(list))),
                     ("linked list as enumerable", DeepEqualsBlocks.HashEnumerable<T>(new LinkedList<T>(items))),
                     ("queue as enumerable", DeepEqualsBlocks.HashEnumerable<T>(new Queue<T>(items))),
                     ("List as list", DeepEqualsBlocks.HashList<T>(list)),
                     ("wrapper as list", DeepEqualsBlocks.HashList<T>(wrapper)),
                     ("array as enumerable", DeepEqualsBlocks.HashEnumerable<T>(items)),
                     ("wrapper as enumerable", DeepEqualsBlocks.HashEnumerable<T>(wrapper)),
                     ("lazy enumerable", DeepEqualsBlocks.HashEnumerable(lazy)),
                 })
            hash.Should().Be(expected, $"{name} of {items.Length} {typeof(T).Name}");
    }

    [Fact]
    public void HashBlock_HashList_and_HashEnumerable_agree()
    {
        DeepEqualsBlocks.Seed = 42;
        var random = new Random(3);
        foreach (var length in Lengths)
        {
            AssertAllShapesAgree(Enumerable.Range(0, length).Select(_ => random.NextDouble()).ToArray());
            AssertAllShapesAgree(Enumerable.Range(0, length).Select(_ => Guid.NewGuid()).ToArray());
            AssertAllShapesAgree(Enumerable.Range(0, length).Select(i => i / 7m).ToArray());
            AssertAllShapesAgree(Enumerable.Range(0, length).Select(i => (byte)i).ToArray());
        }
    }

    /// <summary>A sequence that advertises a count it does not deliver.</summary>
    private sealed class Liar(int advertised, int[] actual) : IReadOnlyCollection<int>
    {
        public int Count => advertised;
        public IEnumerator<int> GetEnumerator() => ((IEnumerable<int>)actual).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void HashEnumerable_hashes_what_it_enumerates_whatever_the_count_says()
    {
        var actual = Enumerable.Range(0, 100).ToArray();
        var expected = DeepEqualsBlocks.HashBlock<int>(actual);
        DeepEqualsBlocks.HashEnumerable(new Liar(3, actual)).Should().Be(expected, "the count only sizes the first buffer, which grows");
        DeepEqualsBlocks.HashEnumerable(new Liar(1000, actual)).Should().Be(expected, "extra capacity is not hashed");
    }

    [Fact]
    public void HashEnumerable_returns_its_rented_buffer()
    {
        using var pools = new PoolScope();
        var growing = Enumerable.Range(0, 100).Select(i => i);   // no count, so the 16-slot buffer grows
        DeepEqualsBlocks.HashEnumerable(growing);
        pools.Ints.Outstanding.Should().Be(0);
        pools.Ints.Rents.Should().BeGreaterThan(1, "the buffer grew");

        IEnumerable<int> Throwing()
        {
            yield return 1;
            throw new InvalidOperationException("boom");
        }

        var act = () => DeepEqualsBlocks.HashEnumerable(Throwing());
        act.Should().Throw<InvalidOperationException>();
        pools.Ints.Outstanding.Should().Be(0, "a throwing enumerator still returns the buffer");

        DeepEqualsBlocks.HashList(new Wrapper<int>(Enumerable.Range(0, 50).ToArray()));
        DeepEqualsBlocks.HashReadOnlyList(new Wrapper<int>(Enumerable.Range(0, 500).ToArray()));
        pools.Ints.Outstanding.Should().Be(0);
    }

    [Fact]
    public void A_collection_is_hashed_through_one_copy_and_an_indexer_only_list_through_its_indexer()
    {
        using var pools = new PoolScope();
        var items = Enumerable.Range(0, 500).ToArray();
        var expected = DeepEqualsBlocks.HashBlock<int>(items);

        DeepEqualsBlocks.HashReadOnlyList(new System.Collections.ObjectModel.ReadOnlyCollection<int>(new List<int>(items))).Should().Be(expected);
        pools.Ints.Rents.Should().Be(1, "a collection is copied into one rented buffer");
        DeepEqualsBlocks.HashReadOnlyList(new IndexOnly<int>(items)).Should().Be(expected);
        DeepEqualsBlocks.HashReadOnlyList(new IndexOnly<int>(items.Take(8).ToArray())).Should().Be(DeepEqualsBlocks.HashBlock<int>(items.Take(8).ToArray()), "a short list goes through the stack");
        pools.Ints.Rents.Should().Be(2, "only the long indexer-only list rented");
        pools.Ints.Outstanding.Should().Be(0);
    }

    /// <summary>A list that computes its elements and supports no bulk copy, as virtualised lists do.</summary>
    private sealed class Uncopyable(int count, Exception refusal) : IReadOnlyList<int>, IList<int>
    {
        public int this[int index] { get => index * 7; set => throw new NotSupportedException(); }
        public int Count => count;
        public bool IsReadOnly => true;
        public void CopyTo(int[] array, int arrayIndex) => throw refusal;
        public IEnumerator<int> GetEnumerator() => Enumerable.Range(0, count).Select(i => i * 7).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public int IndexOf(int item) => throw new NotSupportedException();
        public bool Contains(int item) => throw new NotSupportedException();
        public void Insert(int index, int item) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
        public void Add(int item) => throw new NotSupportedException();
        public bool Remove(int item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(1000)]
    public void A_collection_that_cannot_be_copied_is_read_through_its_indexer_or_enumerator(int count)
    {
        using var pools = new PoolScope();
        var array = Enumerable.Range(0, count).Select(i => i * 7).ToArray();
        var expected = DeepEqualsBlocks.HashBlock<int>(array);
        foreach (var refusal in new Exception[] { new NotSupportedException(), new NotImplementedException() })
        {
            var list = new Uncopyable(count, refusal);
            DeepEqualsBlocks.HashReadOnlyList(list).Should().Be(expected);
            DeepEqualsBlocks.HashList(list).Should().Be(expected);
            DeepEqualsBlocks.HashEnumerable(list).Should().Be(expected);
            DeepEqualsBlocks.TryCopyEquals(list, array, count, out _).Should().BeFalse("the caller's element loop decides");
            DeepEqualsBlocks.TryCopyEquals(array, list, count, out _).Should().BeFalse("the caller's element loop decides");
        }
    }

    [Fact]
    public void A_failure_inside_a_supported_copy_still_reaches_the_caller()
    {
        using var pools = new PoolScope();
        var list = new Uncopyable(5, new FormatException());
        FluentActions.Invoking(() => DeepEqualsBlocks.HashReadOnlyList(list)).Should().Throw<FormatException>();
    }

    [Fact]
    public void A_default_array_segment_hashes_as_empty()
    {
        // It counts 0 elements, but its CopyTo throws because it has no array.
        var expected = DeepEqualsBlocks.HashBlock<int>(Array.Empty<int>());
        DeepEqualsBlocks.HashReadOnlyList<int>(default(ArraySegment<int>)).Should().Be(expected);
        DeepEqualsBlocks.HashList<int>(default(ArraySegment<int>)).Should().Be(expected);
        DeepEqualsBlocks.HashEnumerable<int>(default(ArraySegment<int>)).Should().Be(expected);
    }

    [Fact]
    public void TryCopyEquals_compares_any_mix_of_spans_and_collections_and_declines_the_rest()
    {
        using var pools = new PoolScope();
        var items = Enumerable.Range(0, 300).ToArray();
        var same = (int[])items.Clone();
        var different = (int[])items.Clone();
        different[299] = -1;

        IEnumerable<int>[] Shapes(int[] source) => [source, new List<int>(source), new System.Collections.ObjectModel.ReadOnlyCollection<int>(new List<int>(source)), new Wrapper<int>(source), new LinkedList<int>(source)];

        foreach (var x in Shapes(items))
        {
            foreach (var y in Shapes(same))
            {
                DeepEqualsBlocks.TryCopyEquals(x, y, 300, out var equal).Should().BeTrue($"{x.GetType().Name} and {y.GetType().Name} both offer a block");
                equal.Should().BeTrue("the rented buffers hold other bytes past the count, which are not compared");
            }

            foreach (var y in Shapes(different))
            {
                DeepEqualsBlocks.TryCopyEquals(x, y, 300, out var equal).Should().BeTrue();
                equal.Should().BeFalse("the last element differs");
            }
        }

        DeepEqualsBlocks.TryCopyEquals(new IndexOnly<int>(items), same, 300, out _).Should().BeFalse("an indexer-only list offers no block");
        DeepEqualsBlocks.TryCopyEquals(items, new IndexOnly<int>(same), 300, out _).Should().BeFalse();
        DeepEqualsBlocks.TryCopyEquals(items, items.Select(i => i), 300, out _).Should().BeFalse("a lazy sequence offers no block");
        DeepEqualsBlocks.TryCopyEquals(new LinkedList<int>(items), new LinkedList<int>(same.Take(299)), 300, out _).Should().BeFalse("a side with another count is left to the caller");
        DeepEqualsBlocks.TryCopyEquals(new LinkedList<int>(), new LinkedList<int>(), 0, out var empty).Should().BeTrue();
        empty.Should().BeTrue();
        pools.Ints.Outstanding.Should().Be(0, "every rented buffer went back, whatever the outcome");
    }

    [Fact]
    public void A_block_longer_than_one_piece_compares_and_hashes_like_a_short_one()
    {
        // The public methods take pieces of 2^30 bytes, which only a sequence above 2 GB of data would pass. The
        // internal overloads take the piece size, so a few hundred bytes cross it many times, at sizes that do and do
        // not divide the block and an element size that does not divide the piece.
        DeepEqualsBlocks.Seed = 12345;
        var random = new Random(7);
        foreach (var length in new[] { 0, 1, 7, 8, 9, 63, 64, 65, 300 })
        {
            var doubles = Enumerable.Range(0, length).Select(_ => random.NextDouble()).ToArray();
            var guids = Enumerable.Range(0, length).Select(_ => Guid.NewGuid()).ToArray();
            var triples = Enumerable.Range(0, length).Select(i => (i, i * 2, i * 3)).ToArray();
            foreach (var pieceBytes in new[] { 1, 8, 20, 64, 100, 1024, int.MaxValue })
            {
                DeepEqualsBlocks.HashBlock<double>(doubles, pieceBytes).Should().Be(DeepEqualsBlocks.HashBlock<double>(doubles), $"{length} doubles in pieces of {pieceBytes} bytes");
                DeepEqualsBlocks.HashBlock<Guid>(guids, pieceBytes).Should().Be(DeepEqualsBlocks.HashBlock<Guid>(guids));
                DeepEqualsBlocks.HashBlock<(int, int, int)>(triples, pieceBytes).Should().Be(DeepEqualsBlocks.HashBlock<(int, int, int)>(triples), "twelve-byte elements");

                DeepEqualsBlocks.BlockEquals<double>(doubles, (double[])doubles.Clone(), pieceBytes).Should().BeTrue();
                DeepEqualsBlocks.BlockEquals<(int, int, int)>(triples, ((int, int, int)[])triples.Clone(), pieceBytes).Should().BeTrue();
                for (var at = 0; at < length; at += Math.Max(1, length / 5))
                {
                    var other = (double[])doubles.Clone();
                    other[at] = -other[at] - 1;
                    DeepEqualsBlocks.BlockEquals<double>(doubles, other, pieceBytes).Should().BeFalse($"element {at} of {length} differs, pieces of {pieceBytes} bytes");
                }

                if (length > 0)
                {
                    var last = (double[])doubles.Clone();
                    last[length - 1] = -last[length - 1] - 1;
                    DeepEqualsBlocks.BlockEquals<double>(doubles, last, pieceBytes).Should().BeFalse("the last piece is compared");
                    DeepEqualsBlocks.BlockEquals<double>(doubles, doubles.Take(length - 1).ToArray(), pieceBytes).Should().BeFalse("lengths differ");
                }
            }
        }

        DeepEqualsBlocks.HashBlock<double>(ReadOnlySpan<double>.Empty, 1).Should().NotBe(0, "an empty block never hashes like null");
        (DeepEqualsBlocks.MaxBlockBytes / 16 * 16L).Should().BeLessThanOrEqualTo(int.MaxValue, "a piece of the widest leaf fits a span of bytes");
    }

    [Fact]
    public void BlockEquals_is_bitwise()
    {
        DeepEqualsBlocks.BlockEquals<double>(new[] { 1.0, 2.0 }, new[] { 1.0, 2.0 }).Should().BeTrue();
        DeepEqualsBlocks.BlockEquals<double>(new[] { 0.0 }, new[] { -0.0 }).Should().BeFalse("the sign of zero is a bit");
        DeepEqualsBlocks.BlockEquals<double>(new[] { double.NaN }, new[] { double.NaN }).Should().BeTrue("the same NaN payload is the same bits");
        var otherNaN = BitConverter.ToDouble(BitConverter.GetBytes(0x7FF8000000000001L), 0);
        DeepEqualsBlocks.BlockEquals<double>(new[] { double.NaN }, new[] { otherNaN }).Should().BeFalse("NaN payloads differ");
        // Through locals: Roslyn folds a decimal constant in an array initializer converted straight to a span, and
        // new[] { 1.50m } would reach the span as 1.5.
        decimal oneAndHalf = 1.5m, oneAndHalfScaled = 1.50m;
        DeepEqualsBlocks.BlockEquals<decimal>(new[] { oneAndHalf }, new[] { oneAndHalfScaled }).Should().BeFalse("the scale is part of the value");
        var utc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DeepEqualsBlocks.BlockEquals<DateTime>(new[] { utc }, new[] { new DateTime(utc.Ticks, DateTimeKind.Local) }).Should().BeFalse("the kind is part of the value");
        DeepEqualsBlocks.BlockEquals<int>(new[] { 1, 2 }, new[] { 1 }).Should().BeFalse("lengths differ");
        DeepEqualsBlocks.BlockEquals<int>(Array.Empty<int>(), Array.Empty<int>()).Should().BeTrue();
    }

    [Fact]
    public void Empty_block_hashes_nonzero()
    {
        foreach (var seed in new[] { 0L, 1L, -1L, long.MaxValue })
        {
            DeepEqualsBlocks.Seed = seed;
            DeepEqualsBlocks.HashBlock<int>(Array.Empty<int>()).Should().NotBe(0);
            DeepEqualsBlocks.HashEnumerable(Enumerable.Empty<int>()).Should().NotBe(0);
        }
    }

#pragma warning disable CS0649 // layout probes: the fields exist only to be measured
    private struct Padded
    {
        public int A;
        public long B;
    }

    private struct Tight
    {
        public int A;
        public int B;
        public long C;
    }
#pragma warning restore CS0649

    [Fact]
    public void HasSize_detects_padding()
    {
        DeepEqualsBlocks.HasSize<Tight>(16).Should().BeTrue();
        DeepEqualsBlocks.HasSize<Padded>(12).Should().BeFalse("four bytes of padding sit between the int and the long");
        DeepEqualsBlocks.HasSize<decimal>(16).Should().BeTrue();
        DeepEqualsBlocks.HasSize<Guid>(16).Should().BeTrue();
    }
}
#endif

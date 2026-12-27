// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

// net472 and netcoreapp2.2 resolve the netstandard2.0 asset, which has no SameBytes: System.Memory cannot make a span
// of bytes over a nullable.
#if !NET472 && !NETCOREAPP2_2
using System;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Xunit;

namespace DeepEquals.SourceGeneration.Framework.Tests;

/// <summary>
/// The byte pre-check answers true only for identical storage. With <c>cheapRule</c> it may also decline outright,
/// on a processor whose memory compare is no faster than an element loop, so those cases assert one direction only.
/// </summary>
public sealed class SameBytesTests
{
    private struct Padded
    {
        public int A;
        public long B;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(1000)]
    public void Identical_spans_are_the_same_bytes(int length)
    {
        var x = new int?[length];
        var y = new int?[length];
        for (var i = 0; i < length; i++)
            x[i] = y[i] = i % 3 == 0 ? null : i;

        DeepEqualsCollections.SameBytes<int?>(x, y, cheapRule: false).Should().BeTrue();
    }

    [Fact]
    public void A_difference_anywhere_is_seen()
    {
        foreach (var at in new[] { 0, 1, 499, 998, 999 })
        {
            var x = new Padded[1000];
            var y = new Padded[1000];
            x[at].A = y[at].A = at;
            y[at].B = 1;
            DeepEqualsCollections.SameBytes<Padded>(x, y, cheapRule: false).Should().BeFalse($"element {at} differs");
            DeepEqualsCollections.SameBytes<Padded>(x, y, cheapRule: true).Should().BeFalse();
        }
    }

    [Fact]
    public void Padding_and_an_unused_payload_are_bytes_too()
    {
        var x = new Padded[4];
        var y = new Padded[4];
        Unsafe.Add(ref Unsafe.As<Padded, int>(ref y[2]), 1) = 0x5A5A5A5A;   // the four bytes between A and B
        DeepEqualsCollections.SameBytes<Padded>(x, y, cheapRule: false).Should().BeFalse("equal values, different padding: the caller's loop decides");

        var a = new int?[2];
        var b = new int?[2];
        Unsafe.Add(ref Unsafe.As<int?, int>(ref b[1]), 1) = 7;   // a null whose payload is not zero
        b[1].HasValue.Should().BeFalse();
        DeepEqualsCollections.SameBytes<int?>(a, b, cheapRule: false).Should().BeFalse();
    }

    [Fact]
    public void Lengths_must_match_and_references_are_refused()
    {
        DeepEqualsCollections.SameBytes<int>(new int[3], new int[4], cheapRule: false).Should().BeFalse();
        DeepEqualsCollections.SameBytes<int>(new int[4], new int[3], cheapRule: false).Should().BeFalse();

        var strings = new[] { "a", "b" };
        DeepEqualsCollections.SameBytes<string>(strings, strings, cheapRule: false).Should().BeFalse("a type holding a reference is never read as bytes");
        var pairs = new (int, string)[2];
        DeepEqualsCollections.SameBytes<(int, string)>(pairs, pairs, cheapRule: false).Should().BeFalse();
    }

    [Fact]
    public void A_cheap_rule_never_turns_a_difference_into_equality()
    {
        var x = new long[64];
        var y = new long[64];
        y[63] = 1;
        DeepEqualsCollections.SameBytes<long>(x, y, cheapRule: true).Should().BeFalse();

        // Identical spans: true where the processor compares 32 bytes a step, declined elsewhere. Either is correct,
        // and whichever it is, it is the same answer every time in one process.
        DeepEqualsCollections.SameBytes<long>(x, x, cheapRule: true).Should().Be(DeepEqualsCollections.SameBytes<long>(y, y, cheapRule: true));
    }
}
#endif

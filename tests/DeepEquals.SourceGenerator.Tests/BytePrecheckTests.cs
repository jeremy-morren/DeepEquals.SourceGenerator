// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Xunit;

namespace DeepEquals.SourceGenerator.Tests;

/// <summary>
/// Two byte paths beside the bit-block one. A span of elements that are not bit blocks but whose identical bytes still
/// imply equal values (a nullable, a padded struct) is tested for identical bytes before its element loop, and the loop
/// still decides when the bytes differ. Two lists of bit blocks without spans are copied and compared as blocks.
/// </summary>
public sealed class BytePrecheckTests
{
    private const string Prelude =
        """
        using System;
        using System.Collections.Generic;
        using DeepEquals.SourceGeneration;
        namespace Tests;
        """;

    private static GeneratorRun Clean(string source, bool frameworkBlocks = true) => GeneratorHost.RunClean(Prelude + source, frameworkBlocks: frameworkBlocks);

    private static string SpanCore(string source, string element)
    {
        var start = source.IndexOf($"private static bool Equals_SpanOf{element}(", StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, $"a span core for {element} is emitted");
        return source.Substring(start, source.IndexOf("\n    }", start, StringComparison.Ordinal) - start);
    }

    [Theory]
    [InlineData("int?", "NullableOfInt32", "false")]
    [InlineData("decimal?", "NullableOfDecimal", "false")]
    [InlineData("Padded?", "NullableOfPadded", "false")]
    [InlineData("Padded", "Padded", "true")]
    [InlineData("Flagged", "Flagged", "true")]
    [InlineData("DateTimeOffset", "DateTimeOffset", "true")]
    [InlineData("string", "String", null)]
    [InlineData("Named", "Named", null)]
    [InlineData("Named?", "NullableOfNamed", null)]
    [InlineData("Simple", "Simple", null)]
    [InlineData("Labelled", "Labelled", null)]
    [InlineData("double", "Double", null)]
    [InlineData("bool", "Boolean", null)]
    public void The_pre_check_is_emitted_only_where_identical_bytes_imply_equality(string type, string shortName, string? cheapRule)
    {
        var run = Clean($$"""
                          public struct Padded { public int A; public long B; }
                          public struct Flagged { public long A; public bool B; public double? C; }
                          public struct Named { public int A; public string? Name; }
                          public struct Simple : IEquatable<Simple> { public double A; public bool Equals(Simple other) => A == other.A; }
                          public struct Label { public int Code; }
                          public struct Labelled { public int A; public Label L; }
                          public sealed class LabelComparer : IEqualityComparer<Label>
                          {
                              public bool Equals(Label a, Label b) => a.Code == b.Code;
                              public int GetHashCode(Label o) => o.Code;
                          }
                          public sealed class Holder { public {{type}}[]? Items; }
                          [GenerateDeepEquals(typeof(Holder))]
                          [SimpleType(typeof(Simple))]
                          [CustomEqualityComparer(typeof(LabelComparer))]
                          public partial class Ctx : DeepEqualsContextBase { }
                          """);

        var core = SpanCore(run.GeneratedSource, shortName);
        if (cheapRule is null)
            core.Should().NotContain("SameBytes", $"{type} holds a reference, has a rule of its own, or has a byte path already");
        else
        {
            core.Should().Contain($"if (_DeqCollections.SameBytes(xs, ys, {cheapRule}))");
            core.Should().Contain("for (int i = 0;", "the element loop still decides when the bytes differ");
        }
    }

    [Fact]
    public void Without_block_helpers_a_bit_block_span_still_gets_the_byte_test()
    {
        var run = Clean("""
                        public sealed class Holder { public double[]? Doubles; public Guid[]? Guids; }
                        [GenerateDeepEquals(typeof(Holder))]
                        public partial class Ctx : DeepEqualsContextBase { }
                        """, frameworkBlocks: false);

        SpanCore(run.GeneratedSource, "Double").Should().Contain("if (_DeqCollections.SameBytes(xs, ys, true))").And.Contain("for (int i = 0;");
        var doubles = run.Comparer("Ctx", "ArrayOfDouble");
        run.Equals(doubles, new[] { 1.0, double.NaN }, new[] { 1.0, double.NaN }).Should().BeTrue();
        run.Equals(doubles, new[] { 0.0 }, new[] { -0.0 }).Should().BeFalse("the sign of zero is a bit");
    }

    [Fact]
    public void Values_that_differ_only_in_unused_bytes_are_still_equal()
    {
        var run = Clean("""
                        public sealed class Holder { public int?[]? Maybe; public DateTimeOffset[]? Stamps; }
                        [GenerateDeepEquals(typeof(Holder))]
                        public partial class Ctx : DeepEqualsContextBase { }
                        """);

        var maybe = run.Comparer("Ctx", "ArrayOfNullableOfInt32");
        int?[] Values() => Enumerable.Range(0, 200).Select(i => i % 4 == 0 ? (int?)null : i).ToArray();
        var x = Values();
        var y = Values();
        run.Equals(maybe, x, y).Should().BeTrue("identical bytes");

        // A null whose payload bytes are not zero, and a value whose padding is not: equal under the rule, different bytes.
        Unsafe.Add(ref Unsafe.As<int?, int>(ref y[0]), 1) = 12345;
        Unsafe.Add(ref Unsafe.As<int?, byte>(ref y[1]), 2) = 0x5A;
        y[0].HasValue.Should().BeFalse();
        y[1].Should().Be(1);
        run.Equals(maybe, x, y).Should().BeTrue("the element loop decides when the bytes differ");
        run.Hash(maybe, x).Should().Be(run.Hash(maybe, y), "equal values hash equal whatever their unused bytes hold");

        y[199] = 7;
        run.Equals(maybe, x, y).Should().BeFalse("the last element differs");
        y = Values();
        y[4] = 0;
        run.Equals(maybe, x, y).Should().BeFalse("null is not zero");

        var stamps = run.Comparer("Ctx", "ArrayOfDateTimeOffset");
        var at = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Unspecified);
        DateTimeOffset[] Stamps(int hours) => Enumerable.Range(0, 50).Select(i => new DateTimeOffset(at.AddMinutes(i), TimeSpan.FromHours(hours))).ToArray();
        run.Equals(stamps, Stamps(2), Stamps(2)).Should().BeTrue();
        run.Equals(stamps, Stamps(2), Stamps(2).Select(s => s.ToOffset(TimeSpan.FromHours(3))).ToArray()).Should().BeFalse("the same instant at another offset is another value");
        var later = Stamps(2);
        later[49] = later[49].AddTicks(1);
        run.Equals(stamps, Stamps(2), later).Should().BeFalse();
        run.Hash(stamps, Stamps(2)).Should().Be(run.Hash(stamps, Stamps(2)));
    }

    [Fact]
    public void A_span_of_references_is_streamed_in_generated_code_from_dotnet_10_and_hashes_the_same_either_way()
    {
        var run = Clean("""
                        public sealed class Holder { public string[]? Names; public IReadOnlyList<string>? List; public int?[]? Maybe; }
                        [GenerateDeepEquals(typeof(Holder))]
                        public partial class Ctx : DeepEqualsContextBase { }
                        """);

        // The reference assemblies are the running framework's, so each test leg sees its own core library version.
        if (Environment.Version.Major >= 10)
        {
            run.GeneratedSource.Should().Contain("stream.Add(_DeqHashCode.Hash(items[i]));", "the generic stream calls a reference type's hash indirectly");
            Regex.Matches(run.GeneratedSource, "HashSpan<string,").Count.Should().Be(
                Regex.Matches(run.GeneratedSource, @"if \(\S*SizeOf<global::System\.IntPtr>\(\) == 4 && global::System\.OperatingSystem\.IsBrowser\(\)\)\s+return \S*HashSpan<string,").Count,
                "only a browser, whose interpreter runs the loop slower, keeps the generic stream");
        }
        else
        {
            run.GeneratedSource.Should().Contain("HashSpan<string,").And.NotContain("stream.Add(");
        }

        run.GeneratedSource.Should().Contain("HashSpan<int?,", "a value type's stream is specialized and stays generic");

        // Streaming, HashSpan and Combine are one stream: the array, the list view over it and a list that has no span agree.
        var names = Enumerable.Range(0, 37).Select(i => "name-" + i).ToArray();
        var arrays = run.Comparer("Ctx", "ArrayOfString");
        var lists = run.Comparer("Ctx", "IReadOnlyListOfString");
        var expected = run.Hash(arrays, names);
        run.Hash(lists, names).Should().Be(expected);
        run.Hash(lists, names.ToList()).Should().Be(expected);
        run.Hash(lists, new IndexOnly<string>(names)).Should().Be(expected, "the indexer walk is the same stream");
        run.Hash(arrays, Array.Empty<string>()).Should().NotBe(0);
        run.Hash(arrays, names.Reverse().ToArray()).Should().NotBe(expected, "order takes part");
    }

    [Fact]
    public void A_list_in_its_own_cycle_keeps_the_generic_stream_for_its_shallow_element_hashes()
    {
        var run = Clean("""
                        public sealed class Node { public int Value; public List<Node>? Children; }
                        [GenerateDeepEquals(typeof(Node))]
                        public partial class Ctx : DeepEqualsContextBase { }
                        """);

        var source = run.GeneratedSource;
        var start = source.IndexOf("private static int GetHashCode_ListOfNode(", StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0);
        var core = source.Substring(start, source.IndexOf("\n    }", start, StringComparison.Ordinal) - start);
        core.Should().Contain("HashSpan<global::Tests.Node,", "the element's level-1 hash is shallow, and the unrolled generic loop is the faster form for it");
        core.Should().NotContain("stream.Add(");
    }

    /// <summary>A read-only list that is not a collection: the indexer is the only way in.</summary>
    public sealed class IndexOnly<T>(T[] items) : IReadOnlyList<T>
    {
        public T this[int index] => items[index];
        public int Count => items.Length;
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData(20)]
    [InlineData(500)]
    public void Lists_without_spans_compare_and_hash_like_arrays_at_every_length(int count)
    {
        var run = Clean("""
                        public readonly record struct Point3(double X, double Y, double Z);
                        public sealed class Holder { public IReadOnlyList<double>? Doubles; public IList<double>? Mutable; public IReadOnlyList<Point3>? Points; }
                        [GenerateDeepEquals(typeof(Holder))]
                        public partial class Ctx : DeepEqualsContextBase { }
                        """);

        run.GeneratedSource.Should().Contain("count >= _DeqBlocks.CopyEqualsMinimumCount && _DeqBlocks.TryCopyEquals<double>(xi, yi, count, out bool copied)");
        run.GeneratedSource.Should().Contain("Point3_IsBitBlock && count >= _DeqBlocks.CopyEqualsMinimumCount && _DeqBlocks.TryCopyEquals<global::Tests.Point3>(");
        run.GeneratedSource.Should().Contain("return EqualsElements_IReadOnlyListOfDouble(xi, yi, count);", "a profile of long lists only must not mark the loop as never run");

        var items = Enumerable.Range(0, count).Select(i => i * 0.25).ToArray();
        items[count - 1] = 0.0;
        var negative = (double[])items.Clone();
        negative[count - 1] = -0.0;

        object[] Shapes(double[] source) => [source, new List<double>(source), new ReadOnlyCollection<double>(new List<double>(source)), new Collection<double>(new List<double>(source)), new IndexOnly<double>(source)];

        foreach (var comparerName in new[] { "IReadOnlyListOfDouble", "IListOfDouble" })
        {
            var comparer = run.Comparer("Ctx", comparerName);
            var shapes = Shapes(items).Where(s => comparerName == "IReadOnlyListOfDouble" || s is IList<double>).ToArray();
            var others = Shapes(negative).Where(s => comparerName == "IReadOnlyListOfDouble" || s is IList<double>).ToArray();
            foreach (var x in shapes)
            {
                run.Hash(comparer, x).Should().Be(run.Hash(comparer, items), $"{x.GetType().Name} hashes like the array");
                foreach (var y in shapes)
                    run.Equals(comparer, x, y).Should().BeTrue($"{x.GetType().Name} equals {y.GetType().Name}");
                foreach (var y in others)
                    run.Equals(comparer, x, y).Should().BeFalse($"the last element of {y.GetType().Name} differs in the sign of zero");
            }
        }
    }
}

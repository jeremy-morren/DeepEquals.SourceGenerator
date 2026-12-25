// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Xunit;
using static DeepEquals.SourceGenerator.Tests.TestMembers;

namespace DeepEquals.SourceGenerator.Tests;

/// <summary>
/// The 64-bit member, product and entry streams: what the emitter writes into them, and that an entry hash which is
/// summed is never a raw word.
/// </summary>
public sealed class HashStreamTests
{
    private const string Prelude =
        """
        using System;
        using System.Collections.Generic;
        using DeepEquals.SourceGeneration;
        namespace Tests;
        """;

    private static GeneratorRun Clean(string source) => GeneratorHost.RunClean(Prelude + source);

    private static string File(GeneratorRun run, string hintName) =>
        run.Result.Results.Single().GeneratedSources.Single(s => s.HintName == hintName).SourceText.ToString().Replace("\r\n", "\n");

    [Fact]
    public void Wide_leaves_are_whole_words_and_narrow_ones_travel_in_pairs()
    {
        var run = Clean("""
                        public sealed class Wide
                        {
                            public int A;
                            public int B;
                            public int C;
                            public long L;
                            public double D;
                            public DateTime T;
                            public Guid G;
                            public decimal M;
                        }

                        [GenerateDeepEquals(typeof(Wide))]
                        public partial class Ctx : DeepEqualsContextBase { }
                        """);

        var wide = File(run, "Tests.Ctx.Wide.g.cs");
        wide.Should().Contain("_DeqHashCode.Combine64(");
        wide.Should().Contain("_DeqHashCode.Pack(o.A, o.B)", "two 32-bit words share one 64-bit word");
        wide.Should().Contain("_DeqHashCode.Pack(o.C)", "an odd one is widened");
        wide.Should().Contain("unchecked((ulong)(long)o.L)").And.Contain("_DeqHelpers.DoubleBits(o.D)").And.Contain("_DeqHelpers.DateTimeBits(o.T)");
        wide.Should().Contain("_DeqHelpers.GuidBits(o.G, 0)").And.Contain("_DeqHelpers.GuidBits(o.G, 1)", "a field is read in place, two words");
        wide.Should().Contain("_DeqHelpers.DecimalBits(o.M, 0)").And.Contain("_DeqHelpers.DecimalBits(o.M, 1)");
        wide.Should().NotContain(">> 32", "no word is split into halves");

        var comparer = run.Comparer("Ctx", "Wide");
        object Make(decimal m, long l)
        {
            var o = run.New("Wide");
            Set(o, "A", 1); Set(o, "B", 2); Set(o, "C", 3); Set(o, "L", l); Set(o, "D", 1.5);
            Set(o, "T", new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc)); Set(o, "G", new Guid("00112233-4455-6677-8899-aabbccddeeff")); Set(o, "M", m);
            return o;
        }

        run.Hash(comparer, Make(1.5m, 7)).Should().Be(run.Hash(comparer, Make(1.5m, 7)));
        run.Equals(comparer, Make(1.5m, 7), Make(1.50m, 7)).Should().BeFalse("the scale is part of a decimal");
        // Every word takes part: each of these changes one field. Hashes are seeded per process, so allow chance one miss.
        var baseline = run.Hash(comparer, Make(1.5m, 7));
        new[] { Make(1.50m, 7), Make(1.5m, 8), Make(1.5m, 7L << 32), Make(-1.5m, 7) }
            .Count(o => run.Hash(comparer, o) != baseline).Should().BeGreaterThanOrEqualTo(3);
    }

    [Fact]
    public void A_stream_with_two_strings_calls_the_string_hash_out_of_line_and_one_string_stays_inlinable()
    {
        var run = Clean("""
                        public sealed class One { public string? Name; public int Age; }
                        public sealed class Two { public string? Name; public string? Email; public int Age; }
                        public sealed class Bag { public Dictionary<string, string>? Map; public HashSet<string>? Tags; }

                        [GenerateDeepEquals(typeof(One))]
                        [GenerateDeepEquals(typeof(Two))]
                        [GenerateDeepEquals(typeof(Bag))]
                        public partial class Ctx : DeepEqualsContextBase { }
                        """);

        var one = File(run, "Tests.Ctx.One.g.cs");
        one.Should().Contain("_DeqHashCode.Hash(o.Name)").And.NotContain("HashOutOfLine");

        var two = File(run, "Tests.Ctx.Two.g.cs");
        two.Should().Contain("_DeqHashCode.HashOutOfLine(o.Name)").And.Contain("_DeqHashCode.HashOutOfLine(o.Email)");
        two.Should().NotContain("_DeqHashCode.Hash(o.");

        // A string-to-string entry hashes two strings in one stream; a set of strings sums one seeded hash per element.
        var map = File(run, "Tests.Ctx.DictionaryOfStringAndString.g.cs");
        map.Should().Contain("_DeqHashCode.HashOutOfLine(e.Key)").And.Contain("_DeqHashCode.HashOutOfLine(e.Value)");
        File(run, "Tests.Ctx.HashSetOfString.g.cs").Should().Contain("sum + _DeqHashCode.Hash(e)", "a string's hash is already seeded");

        var comparer = run.Comparer("Ctx", "Two");
        var a = run.New("Two"); var b = run.New("Two");
        Set(a, "Name", "n"); Set(a, "Email", "e"); Set(b, "Name", "n"); Set(b, "Email", "e");
        run.Hash(comparer, a).Should().Be(run.Hash(comparer, b));
        Set(b, "Name", "e"); Set(b, "Email", "n");
        run.Hash(comparer, a).Should().NotBe(run.Hash(comparer, b), "the two strings are different words of the stream");
    }

    public enum Colour { Red, Green, Blue, Black, White }

    /// <summary>
    /// A set sums its element hashes. With the raw element as its hash, <c>{1, 4}</c> and <c>{2, 3}</c> sum alike under
    /// every seed; each element therefore goes through the seeded stream first.
    /// </summary>
    [Fact]
    public void Sets_of_single_word_elements_do_not_sum_raw_words()
    {
        var run = Clean("""
                        public enum Colour { Red, Green, Blue, Black, White }
                        public sealed class Sets
                        {
                            public HashSet<int>? Ints;
                            public HashSet<Colour>? Colours;
                            public HashSet<char>? Chars;
                            public HashSet<int?>? Optional;
                            public HashSet<object>? Boxed;
                        }

                        [GenerateDeepEquals(typeof(Sets))]
                        public partial class Ctx : DeepEqualsContextBase { }
                        """);

        File(run, "Tests.Ctx.HashSetOfInt32.g.cs").Should().Contain("sum + _DeqHashCode.Combine64(_DeqHashCode.Pack(e))");

        // Pairs {a, b} and {a + 1, b - 1} have equal raw sums. Hashes are seeded per process, so allow chance one miss.
        var ints = run.Comparer("Ctx", "HashSetOfInt32");
        Enumerable.Range(0, 200).Count(i => run.Hash(ints, new HashSet<int> { i, i + 3 }) == run.Hash(ints, new HashSet<int> { i + 1, i + 2 }))
            .Should().BeLessThanOrEqualTo(1, "a set of ints must not hash by the sum of its elements");
        run.Hash(ints, new HashSet<int> { 1, 4 }).Should().Be(run.Hash(ints, new HashSet<int> { 4, 1 }), "order still does not matter");
        run.Equals(ints, new HashSet<int> { 1, 4 }, new HashSet<int> { 4, 1 }).Should().BeTrue();

        var chars = run.Comparer("Ctx", "HashSetOfChar");
        Enumerable.Range('a', 20).Count(i => run.Hash(chars, new HashSet<char> { (char)i, (char)(i + 3) }) == run.Hash(chars, new HashSet<char> { (char)(i + 1), (char)(i + 2) }))
            .Should().BeLessThanOrEqualTo(1);

        var optional = run.Comparer("Ctx", "HashSetOfNullableOfInt32");
        Enumerable.Range(0, 200).Count(i => run.Hash(optional, new HashSet<int?> { i, i + 3 }) == run.Hash(optional, new HashSet<int?> { i + 1, i + 2 }))
            .Should().BeLessThanOrEqualTo(1);

        var boxed = run.Comparer("Ctx", "HashSetOfObject");
        Enumerable.Range(0, 200).Count(i => run.Hash(boxed, new HashSet<object> { i, i + 3 }) == run.Hash(boxed, new HashSet<object> { i + 1, i + 2 }))
            .Should().BeLessThanOrEqualTo(1, "a boxed int behind object is a raw word too");

        var colourType = run.Assembly!.GetTypes().Single(t => t.Name == "Colour");
        var colours = run.Comparer("Ctx", "HashSetOfColour");
        object ColourSet(params int[] values)
        {
            var set = Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(colourType))!;
            foreach (var value in values)
                set.GetType().GetMethod("Add")!.Invoke(set, [Enum.ToObject(colourType, value)]);
            return set;
        }

        run.Hash(colours, ColourSet(0, 3)).Should().NotBe(run.Hash(colours, ColourSet(1, 2)), "Red + Black must not hash like Green + Blue");
        run.Hash(colours, ColourSet(1, 4)).Should().NotBe(run.Hash(colours, ColourSet(2, 3)));
        run.Hash(colours, ColourSet(0, 3)).Should().Be(run.Hash(colours, ColourSet(3, 0)));
    }
}

// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using Xunit;

// ReSharper disable IntVariableOverflowInUncheckedContext

namespace DeepEquals.SourceGeneration.Framework.Tests;

/// <summary>
/// The 64-bit stream. In a 64-bit process it is a multiply-fold in the assets for .NET 5 and later and a multilinear sum
/// in the netstandard assets, which the older legs of this project resolve, and for a single word everywhere; in a
/// 32-bit process it is xxHash32 over the halves of each word.
/// </summary>
public sealed class Combine64Tests : IDisposable
{
    private readonly uint _savedSeed = DeepEqualsHashCode.Seed;
    private readonly ulong[] _savedSecrets = DeepEqualsHashCode.Secrets;

    public void Dispose()
    {
        DeepEqualsHashCode.Seed = _savedSeed;
        DeepEqualsHashCode.Secrets = _savedSecrets;
    }

    private static readonly MethodInfo[] Overloads = typeof(DeepEqualsHashCode).GetMethods().Where(m => m.Name == "Combine64").ToArray();

    private static int Combine64(ulong[] words) =>
        (int)Overloads.Single(m => m.GetParameters().Length == words.Length).Invoke(null, words.Cast<object>().ToArray())!;

    /// <summary>A fixed, full-width word sequence (SplitMix64), so every run sees the same inputs and secrets.</summary>
    private static ulong[] Sequence(ulong state, int count)
    {
        var values = new ulong[count];
        for (var i = 0; i < count; i++)
        {
            unchecked
            {
                state += 0x9E3779B97F4A7C15UL;
                var z = state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                values[i] = z ^ (z >> 31);
            }
        }

        return values;
    }

    [Fact]
    public void There_is_an_overload_for_every_arity_up_to_32()
    {
        Overloads.Select(m => m.GetParameters().Length).OrderBy(n => n).Should().Equal(Enumerable.Range(1, 32));
        Overloads.Should().OnlyContain(m => m.GetParameters().All(p => p.ParameterType == typeof(ulong)) && m.ReturnType == typeof(int));
    }

    [Fact]
    public void Pack_puts_the_first_word_in_the_low_half()
    {
        DeepEqualsHashCode.Pack(1, 2).Should().Be(0x0000_0002_0000_0001UL);
        DeepEqualsHashCode.Pack(-1, 0).Should().Be(0x0000_0000_FFFF_FFFFUL, "a negative word does not spill into its partner");
        DeepEqualsHashCode.Pack(0, -1).Should().Be(0xFFFF_FFFF_0000_0000UL);
        DeepEqualsHashCode.Pack(-1).Should().Be(0x0000_0000_FFFF_FFFFUL);
        DeepEqualsHashCode.Pack(7).Should().Be(DeepEqualsHashCode.Pack(7, 0));
    }

    /// <summary>The native stream written from its description, with the 128-bit product taken from <see cref="System.Numerics.BigInteger"/>.</summary>
    private static int Reference(ulong[] secrets, ulong[] words)
    {
        if (IntPtr.Size != 8)
            return ReferenceHalves(DeepEqualsHashCode.Seed, words);

        unchecked
        {
            var n = words.Length;
            var acc = secrets[0] + (ulong)n;
#if NET5_0_OR_GREATER
            var folds = n > 1;
#else
            var folds = false;
#endif
            if (folds)
            {
                for (var i = 0; i < n; i += 2)
                    acc += Fold(words[i] ^ secrets[i + 1], i + 1 < n ? words[i + 1] ^ secrets[i + 2] : secrets[i + 2]);
            }
            else
            {
                for (var i = 0; i < n; i++)
                    acc += (uint)words[i] * secrets[2 * i + 1] + (words[i] >> 32) * secrets[2 * i + 2];
            }

            acc ^= acc >> 37;
            acc *= 0x165667919E3779F9UL;
            acc ^= acc >> 32;
            return (int)acc;
        }

        static ulong Fold(ulong a, ulong b)
        {
            var product = new System.Numerics.BigInteger(a) * new System.Numerics.BigInteger(b);
            var low = (ulong)(product & ulong.MaxValue);
            var high = (ulong)(product >> 64);
            return high ^ low;
        }
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(0xDEADBEEFUL)]
    public void Combine64_matches_the_reference_for_every_arity(ulong secretSeed)
    {
        var secrets = Sequence(secretSeed, DeepEqualsHashCode.SecretCount);
        DeepEqualsHashCode.Secrets = secrets;
        DeepEqualsHashCode.Secrets.Should().Equal(secrets);
        for (var arity = 1; arity <= 32; arity++)
        {
            for (var trial = 0; trial < 20; trial++)
            {
                var words = Sequence((ulong)(arity * 1000 + trial), arity);
                Combine64(words).Should().Be(Reference(secrets, words), $"arity {arity} must be the native stream");
            }

            // Edge words: zero, all ones, and a word equal to its own secret, which zeroes that multiplicand.
            Combine64(new ulong[arity]).Should().Be(Reference(secrets, new ulong[arity]));
            var ones = Enumerable.Repeat(ulong.MaxValue, arity).ToArray();
            Combine64(ones).Should().Be(Reference(secrets, ones));
            var cancelling = Enumerable.Range(0, arity).Select(i => secrets[i + 1]).ToArray();
            Combine64(cancelling).Should().Be(Reference(secrets, cancelling));
        }
    }

    [Fact]
    public void The_process_secrets_are_odd_and_distinct()
    {
        // The real ones, as drawn at startup: saved before any test replaced them.
        _savedSecrets.Should().HaveCount(DeepEqualsHashCode.SecretCount);
        _savedSecrets.Should().OnlyContain(s => (s & 1) == 1, "a secret that multiplies an odd last word must not be zero");
        _savedSecrets.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Secrets_take_part_in_every_word()
    {
        if (IntPtr.Size != 8) return;   // xxHash32 there, over its own seed
        var words = Sequence(5, 32);
        var secrets = Sequence(6, DeepEqualsHashCode.SecretCount);
        DeepEqualsHashCode.Secrets = secrets;
        for (var arity = 1; arity <= 32; arity++)
        {
            var input = words.Take(arity).ToArray();
            var baseline = Combine64(input);
            // The start secret, then one per word and for an odd arity the multiplier of the last word, or one per half.
#if NET5_0_OR_GREATER
            var used = arity == 1 ? 2 : arity + arity % 2;
#else
            var used = 2 * arity;
#endif
            for (var s = 0; s <= used; s++)
            {
                var changed = (ulong[])secrets.Clone();
                changed[s] ^= 0x0000_0100_0000_0000UL;
                DeepEqualsHashCode.Secrets = changed;
                Combine64(input).Should().NotBe(baseline, $"secret {s} must reach the hash of {arity} words");
            }

            DeepEqualsHashCode.Secrets = secrets;
            Combine64(input).Should().Be(baseline);
        }
    }

    [Fact]
    public void Word_order_and_word_count_change_the_hash()
    {
        DeepEqualsHashCode.Secrets = Sequence(7, DeepEqualsHashCode.SecretCount);
        DeepEqualsHashCode.Combine64(1, 2).Should().NotBe(DeepEqualsHashCode.Combine64(2, 1));
        DeepEqualsHashCode.Combine64(1, 2, 3, 4).Should().NotBe(DeepEqualsHashCode.Combine64(3, 4, 1, 2), "each pair has its own secrets");
        DeepEqualsHashCode.Combine64(1).Should().NotBe(DeepEqualsHashCode.Combine64(1, 0), "the word count takes part");
        DeepEqualsHashCode.Combine64(1, 2).Should().NotBe(DeepEqualsHashCode.Combine64(1, 2, 0));
    }

    // ----- Quality over structured inputs, with fixed secrets: deterministic, not a timing ---------------------------------

    private static int Collisions(IEnumerable<int> hashes)
    {
        var seen = new HashSet<int>();
        var collisions = 0;
        foreach (var hash in hashes)
            if (!seen.Add(hash))
                collisions++;

        return collisions;
    }

    /// <summary>
    /// Structured inputs of the kind fields hold: counters, a grid of two small fields, values that differ only in
    /// their high bits, the bits of whole doubles, two packed 32-bit fields, a value beside its negation, the same
    /// value in both words. 2^20 inputs each, into 32 bits: a random function collides about 128 times.
    /// </summary>
    [Fact]
    public void Structured_inputs_collide_no_more_than_a_random_function_would()
    {
        DeepEqualsHashCode.Secrets = Sequence(11, DeepEqualsHashCode.SecretCount);
        const int n = 1 << 20;
        var shapes = new (string Name, Func<int, (ulong, ulong)> Words)[]
        {
            ("counter", i => ((ulong)i, 0UL)),
            ("grid", i => ((ulong)(i >> 10), (ulong)(i & 1023))),
            ("high bits", i => ((ulong)i << 44, 0UL)),
            ("doubles", i => ((ulong)BitConverter.DoubleToInt64Bits(i), 0UL)),
            ("packed", i => (DeepEqualsHashCode.Pack(i >> 10, i & 1023), 0UL)),
            ("negated", i => ((ulong)i, unchecked((ulong)-(long)i))),
            ("same", i => ((ulong)i, (ulong)i)),
        };

        foreach (var (name, words) in shapes)
        {
            Collisions(Enumerable.Range(0, n).Select(i => { var (a, b) = words(i); return DeepEqualsHashCode.Combine64(a ^ (b << 32 | b >> 32)); }))
                .Should().BeLessThan(200, $"one word, {name}");
            Collisions(Enumerable.Range(0, n).Select(i => { var (a, b) = words(i); return DeepEqualsHashCode.Combine64(a, b); }))
                .Should().BeLessThan(200, $"two words, {name}");
            Collisions(Enumerable.Range(0, n).Select(i => { var (a, b) = words(i); return DeepEqualsHashCode.Combine64(a, b, 0x0123456789ABCDEFUL); }))
                .Should().BeLessThan(200, $"three words, {name}");
            Collisions(Enumerable.Range(0, n).Select(i => { var (a, b) = words(i); return DeepEqualsHashCode.Combine64(0x0123456789ABCDEFUL, 42, a, b, 7); }))
                .Should().BeLessThan(200, $"five words, {name}");
        }

        // Both halves of the result spread: 65,536 counters fill about 41,427 of 65,536 sixteen-bit values.
        var first = Enumerable.Range(0, 65536).Select(i => DeepEqualsHashCode.Combine64((ulong)i)).ToArray();
        first.Select(h => h & 0xFFFF).Distinct().Count().Should().BeInRange(40900, 41950, "the low half");
        first.Select(h => (h >> 16) & 0xFFFF).Distinct().Count().Should().BeInRange(40900, 41950, "the high half");
    }

    /// <summary>
    /// Flipping any one input bit flips each output bit about half the time, from random words and from small counters
    /// alike. A sum without the closing avalanche fails this outright (some output bits never move), which is why the
    /// avalanche is part of the definition.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(7)]
    public void Every_input_bit_reaches_every_output_bit(int arity)
    {
        DeepEqualsHashCode.Secrets = Sequence(12, DeepEqualsHashCode.SecretCount);
        const int samples = 2048;
        var overload = Overloads.Single(m => m.GetParameters().Length == arity);
        var hash = (Func<ulong[], int>)(words => arity switch
        {
            1 => DeepEqualsHashCode.Combine64(words[0]),
            2 => DeepEqualsHashCode.Combine64(words[0], words[1]),
            3 => DeepEqualsHashCode.Combine64(words[0], words[1], words[2]),
            4 => DeepEqualsHashCode.Combine64(words[0], words[1], words[2], words[3]),
            _ => (int)overload.Invoke(null, words.Cast<object>().ToArray())!,
        });

        foreach (var structured in new[] { false, true })
        {
            var flips = new int[arity * 64, 32];
            for (var s = 0; s < samples; s++)
            {
                var words = structured ? Enumerable.Range(0, arity).Select(i => (ulong)(s + i * 1000)).ToArray() : Sequence((ulong)(s * 31 + arity), arity);
                var baseline = hash(words);
                for (var bit = 0; bit < arity * 64; bit++)
                {
                    words[bit / 64] ^= 1UL << (bit % 64);
                    var difference = hash(words) ^ baseline;
                    words[bit / 64] ^= 1UL << (bit % 64);
                    for (var o = 0; o < 32; o++)
                        flips[bit, o] += (difference >> o) & 1;
                }
            }

            var worst = 0.0;
            foreach (var count in flips)
                worst = Math.Max(worst, Math.Abs(count / (double)samples - 0.5));

            // 2,048 samples put an ideal function's worst cell near 0.045; a missing avalanche shows 0.4 to 0.5.
            worst.Should().BeLessThan(0.08, $"{arity} words, {(structured ? "small counters" : "random words")}");
        }
    }

    /// <summary>
    /// An unordered collection sums its entry hashes, so an entry hash must not be linear in its parts: two
    /// dictionaries that swap two values between two keys must not sum alike (FutureNotes 2.7). The entry hash is
    /// <c>Combine64(Pack(key, value))</c>.
    /// </summary>
    [Fact]
    public void Entry_sums_do_not_survive_swapping_values_between_keys()
    {
        DeepEqualsHashCode.Secrets = Sequence(13, DeepEqualsHashCode.SecretCount);
        static int Entry(int key, int value) => DeepEqualsHashCode.Combine64(DeepEqualsHashCode.Pack(key, value));

        var random = new Random(5);
        int small = 0, oneBit = 0, wide = 0;
        for (var trial = 0; trial < 1 << 20; trial++)
        {
            unchecked
            {
                int k1 = random.Next(4096), k2 = random.Next(4096), v1 = random.Next(4096), v2 = random.Next(4096);
                if (k1 != k2 && v1 != v2 && Entry(k1, v1) + Entry(k2, v2) == Entry(k1, v2) + Entry(k2, v1)) small++;

                int kb = random.Next(), vb = random.Next(), ka = kb ^ (1 << random.Next(32)), va = vb ^ (1 << random.Next(32));
                if (Entry(ka, va) + Entry(kb, vb) == Entry(ka, vb) + Entry(kb, va)) oneBit++;

                int x1 = random.Next() ^ (random.Next() << 1), x2 = random.Next() ^ (random.Next() << 1), y1 = random.Next() ^ (random.Next() << 1), y2 = random.Next() ^ (random.Next() << 1);
                if (x1 != x2 && y1 != y2 && Entry(x1, y1) + Entry(x2, y2) == Entry(x1, y2) + Entry(x2, y1)) wide++;
            }
        }

        // 2^20 trials against a chance of 2^-32 each: any survival at all means structure.
        small.Should().Be(0, "small keys and values");
        oneBit.Should().Be(0, "keys and values one bit apart");
        wide.Should().Be(0, "arbitrary keys and values");

        // As a matching fingerprint the entry hash collides like a random function over a grid of small keys and values.
        Collisions(Enumerable.Range(0, 1 << 20).Select(i => Entry(i >> 10, i & 1023))).Should().BeLessThan(200);
        // And sums of two entries over small dictionaries {a: b, c: d} do too.
        Collisions(Enumerable.Range(0, 1 << 20).Select(i => unchecked(Entry(i & 31, (i >> 10) & 31) + Entry(32 + ((i >> 5) & 31), (i >> 15) & 31)))).Should().BeLessThan(200);
    }
    /// <summary>An independent xxHash32 over 32-bit lanes, as in <see cref="HashCodeTests"/>.</summary>
    private static int ReferenceHalves(uint seed, ulong[] words) => Reference(seed, words.SelectMany(w => new[] { unchecked((uint)w), (uint)(w >> 32) }).ToArray());

    private static int Reference(uint seed, uint[] inputs)
    {
        const uint p1 = 2654435761U, p2 = 2246822519U, p3 = 3266489917U, p4 = 668265263U, p5 = 374761393U;
        uint Rol(uint v, int n) => (v << n) | (v >> (32 - n));
        unchecked
        {
            uint hash;
            var i = 0;
            if (inputs.Length >= 4)
            {
                uint v1 = seed + p1 + p2, v2 = seed + p2, v3 = seed, v4 = seed - p1;
                for (; i + 4 <= inputs.Length; i += 4)
                {
                    v1 = Rol(v1 + inputs[i] * p2, 13) * p1;
                    v2 = Rol(v2 + inputs[i + 1] * p2, 13) * p1;
                    v3 = Rol(v3 + inputs[i + 2] * p2, 13) * p1;
                    v4 = Rol(v4 + inputs[i + 3] * p2, 13) * p1;
                }

                hash = Rol(v1, 1) + Rol(v2, 7) + Rol(v3, 12) + Rol(v4, 18);
            }
            else hash = seed + p5;

            hash += (uint)inputs.Length * 4;
            for (; i < inputs.Length; i++) hash = Rol(hash + inputs[i] * p3, 17) * p4;

            hash ^= hash >> 15;
            hash *= p2;
            hash ^= hash >> 13;
            hash *= p3;
            hash ^= hash >> 16;
            return (int)hash;
        }
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0x9E3779B9u)]
    public void The_32_bit_process_form_is_xxHash32_over_the_halves_of_each_word(uint seed)
    {
        DeepEqualsHashCode.Seed = seed;
        var overloads = typeof(DeepEqualsHashCode).GetMethods(BindingFlags.Static | BindingFlags.NonPublic).Where(m => m.Name == "CombineHalves").ToDictionary(m => m.GetParameters().Length);
        overloads.Keys.OrderBy(n => n).Should().Equal(Enumerable.Range(1, 32));
        for (var arity = 1; arity <= 32; arity++)
        {
            for (var trial = 0; trial < 10; trial++)
            {
                var words = Sequence((ulong)(arity * 1000 + trial), arity);
                overloads[arity].Invoke(null, words.Cast<object>().ToArray()).Should().Be(ReferenceHalves(seed, words), $"arity {arity}");
            }
        }

        // So two packed 32-bit words hash exactly as the two-word Combine does.
        DeepEqualsHashCode.CombineHalves(DeepEqualsHashCode.Pack(3, -4)).Should().Be(DeepEqualsHashCode.Combine(3, -4));
    }
    [Fact]
    public void A_seed_word_from_a_guid_has_no_fixed_bit()
    {
        // The version and the variant of a GUID are six fixed bits; they must not reach the word.
        ulong everSet = 0, alwaysSet = ulong.MaxValue;
        for (var i = 0; i < 256; i++)
        {
            var word = DeepEqualsHashCode.GuidWord();
            everSet |= word;
            alwaysSet &= word;
        }

        everSet.Should().Be(ulong.MaxValue);
        alwaysSet.Should().Be(0);
    }
}

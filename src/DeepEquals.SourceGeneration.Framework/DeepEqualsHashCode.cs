// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
#if NETCOREAPP3_0_OR_GREATER
using System.Numerics;
#endif
#if NET5_0_OR_GREATER
using System.Runtime.Intrinsics.X86;
#endif

// ReSharper disable InconsistentNaming

namespace DeepEquals.SourceGeneration.Framework;

/// <summary>
/// Stateless value hashing for generated comparers. Two seeded streams: the xxHash32 stream that
/// <c>System.HashCode</c> uses, over 32-bit element hashes, for ordered collections (<c>Combine</c>, <c>HashSpan</c>,
/// <c>Streaming</c>, which agree with each other); and <c>Combine64</c> over 64-bit words, for the members of a value,
/// the parts of an entry and the leaves wider than 32 bits, whose definition follows what the process multiplies cheaply.
/// </summary>
public static partial class DeepEqualsHashCode
{
    private const uint Prime1 = 2654435761U;
    private const uint Prime2 = 2246822519U;
    private const uint Prime3 = 3266489917U;
    private const uint Prime4 = 668265263U;
    private const uint Prime5 = 374761393U;

    private static uint s_seed = unchecked((uint)RandomSeed());

    /// <summary>The per-process seed. Settable from the test assembly only, so hash tests are deterministic.</summary>
    internal static uint Seed
    {
        get => s_seed;
        set => s_seed = value;
    }

    /// <summary>One random word: every per-process hash seed starts here.</summary>
    internal static ulong RandomSeed() => RandomWords(1)[0];

    /// <summary>
    /// Random words from the operating system's cryptographic generator. Where the runtime has none (WASI before .NET 12),
    /// they come from <see cref="Guid.NewGuid"/>, which reads the source that seeds the runtime's own string hash there.
    /// </summary>
    private static ulong[] RandomWords(int count)
    {
        var words = new ulong[count];
        var bytes = new byte[count * sizeof(ulong)];
        try
        {
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        }
        catch (PlatformNotSupportedException)
        {
            for (var i = 0; i < words.Length; i++)
                words[i] = GuidWord();

            return words;
        }

        for (var i = 0; i < words.Length; i++)
            words[i] = BitConverter.ToUInt64(bytes, i * sizeof(ulong));

        return words;
    }

    /// <summary>
    /// The two halves of a new <see cref="Guid"/>, one xor the other: the six bits that mark its version and variant are
    /// fixed, and each lines up with a random bit of the other half.
    /// </summary>
    internal static ulong GuidWord()
    {
        var bytes = Guid.NewGuid().ToByteArray();
        return BitConverter.ToUInt64(bytes, 0) ^ BitConverter.ToUInt64(bytes, sizeof(ulong));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint RotateLeft(uint value, int offset)
    {
#if NETCOREAPP3_0_OR_GREATER
        return BitOperations.RotateLeft(value, offset);
#else
        return (value << offset) | (value >> (32 - offset));
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Round(uint hash, uint input) => RotateLeft(hash + input * Prime2, 13) * Prime1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint QueueRound(uint hash, uint queuedValue) => RotateLeft(hash + queuedValue * Prime3, 17) * Prime4;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MixState(uint v1, uint v2, uint v3, uint v4)
        => RotateLeft(v1, 1) + RotateLeft(v2, 7) + RotateLeft(v3, 12) + RotateLeft(v4, 18);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MixFinal(uint hash)
    {
        hash ^= hash >> 15;
        hash *= Prime2;
        hash ^= hash >> 13;
        hash *= Prime3;
        hash ^= hash >> 16;
        return hash;
    }

    /// <summary>Maps the raw hash of an empty input to a nonzero value so that empty never collides with null's 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int FinalizeEmptyZero(uint hash, int count) => count == 0 && hash == 0 ? 1 : unchecked((int)hash);

    // ----- The stream over 64-bit words ---------------------------------------------------------------------------------
    //
    // Combine64 (generated, DeepEqualsHashCode.Combine64.g.cs) starts from a secret and the word count, adds one term per
    // word or pair of words, and closes with XXH3's avalanche, whose low 32 bits are the result. The terms:
    //
    // - A 64-bit process on .NET 5 or later, two words or more: a multiply-fold. Each pair of words is xored with two
    //   secrets and multiplied to 128 bits, and the halves of the product are xored together. Every word meets its own
    //   secret before any multiply, so no input cancels another without knowing the secrets. The known weak point: a word
    //   equal to its secret makes that multiplicand zero and its partner drops out of the product, a one in 2^64 event per
    //   pair for inputs chosen without the secrets.
    // - A 64-bit process on an older runtime, and one word on any: a multilinear sum. Each 32-bit half is multiplied by its
    //   own 64-bit secret. A half and not the whole word: with odd secrets, adding 2^63 to two whole words would cancel.
    // - A 32-bit process: xxHash32 over the halves of each word (CombineHalves). A 64-bit multiply is several instructions
    //   there, and both forms above measured two to four times slower. A browser takes the multilinear sum all the same
    //   (CombineNarrow): WebAssembly has 32-bit pointers but a native 64-bit multiply.
    //
    // The process is told by sizeof(nint) and nothing else. That is a constant when the JIT reads the method, so the other
    // form is never looked at. Behind a property, IntPtr.Size included, it is a constant only once the getter is inlined:
    // by then the calls of the form not taken were inlined too, and had used up the inlining budget of the caller.
    //
    // The avalanche is what makes the sum non-linear in its terms, which a sum of entry hashes needs: with one xor-shift
    // and one high half in its place, two dictionaries that swap two values between two keys can hash alike.

#if NET5_0_OR_GREATER
    /// <summary>
    /// Whether <c>Math.BigMul</c> compiles to one multiply with both halves in registers. Before .NET 11 the x64 JIT
    /// writes the low half through a stack slot and reloads it, and <c>mulx</c> for the high half beside a plain multiply
    /// for the low one is faster.
    /// </summary>
    private static readonly bool s_directBigMul = Environment.Version.Major >= 11;

    /// <summary>The 128-bit product of two words, high half xor low half.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Fold(ulong a, ulong b)
    {
        unchecked
        {
            if (!s_directBigMul && Bmi2.X64.IsSupported)
                return Bmi2.X64.MultiplyNoFlags(a, b) ^ (a * b);

            var high = Math.BigMul(a, b, out var low);
            return high ^ low;
        }
    }
#endif

    /// <summary>XXH3's avalanche: every input bit reaches every output bit.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Avalanche(ulong hash)
    {
        unchecked
        {
            hash ^= hash >> 37;
            hash *= 0x165667919E3779F9UL;
            hash ^= hash >> 32;
            return hash;
        }
    }

    /// <summary>The secrets of the 64-bit stream; odd, so one that multiplies a word is never zero.</summary>
    private static ulong[] RandomSecrets()
    {
        var secrets = RandomWords(SecretCount);
        for (var i = 0; i < secrets.Length; i++)
            secrets[i] |= 1;

        return secrets;
    }

    /// <summary>The per-process secrets of the 64-bit stream. Settable from the test assembly only, so hash tests are deterministic.</summary>
    internal static ulong[] Secrets
    {
        get => LoadSecrets();
        set
        {
            if (value.Length != SecretCount)
                throw new ArgumentException("The 64-bit stream takes exactly " + SecretCount + " secrets.", nameof(value));

            s_k0 = value[0];
            StoreSecrets(value);
        }
    }

    /// <summary>Two 32-bit words of a stream as one 64-bit word, the first in the low half.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Pack(int low, int high) => unchecked((uint)low | ((ulong)(uint)high << 32));

    /// <summary>A 32-bit word of a stream with no partner, as a 64-bit word.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong Pack(int low) => unchecked((uint)low);

    // ----- Leaf hashes wider than 32 bits -----------------------------------------------------------------------------

    /// <summary>Seeded hash over all 64 bits. Never folds with xor, so collisions cannot be crafted from outside the process.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Hash(long value) => Combine64(unchecked((ulong)value));

    /// <summary>Seeded hash over all 64 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Hash(ulong value) => Combine64(value);

    /// <summary>Seeded hash over all sixteen bytes; <see cref="Guid.GetHashCode"/> ignores six of them.</summary>
    public static int Hash(Guid value) => Hash128(ref value);

    /// <summary>Seeded hash over all four words of a decimal's storage, matching <see cref="DeepEqualsHelpers.DecimalEquals"/>.</summary>
    public static int Hash(in decimal value) => Combine64(DeepEqualsHelpers.DecimalBits(in value, 0), DeepEqualsHelpers.DecimalBits(in value, 1));

#if NET7_0_OR_GREATER
    /// <summary>Seeded hash over both 64-bit words.</summary>
    public static int Hash(Int128 value) => Hash128(ref value);

    /// <summary>Seeded hash over both 64-bit words.</summary>
    public static int Hash(UInt128 value) => Hash128(ref value);
#endif

    /// <summary>The seeded hash of the two 64-bit storage words of a 16-byte value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Hash128<T>(ref T value) where T : unmanaged =>
        Combine64(DeepEqualsHelpers.Bits(ref value, 0), DeepEqualsHelpers.Bits(ref value, 1));

    /// <summary>
    /// Ordinal string hash: 0 for null, <see cref="string.GetHashCode()"/> where the runtime randomizes it, and a seeded
    /// Marvin implementation in the netstandard2.0 asset, where .NET Framework's non-randomized hash would let crafted keys
    /// hit the collision cap.
    /// </summary>
    /// <remarks>
    /// Not inlined in the assets that can run on .NET 10. Left to itself the .NET 10 JIT inlines this and
    /// <see cref="string.GetHashCode()"/> down to the Marvin loop, and a method that ends up holding two such loops,
    /// from one stream or from hash cores inlined into each other, runs them at about one and a half times the cost of
    /// two calls: two 12-character strings hash in 52 ns inlined and 35 ns called on a Skylake-SP core and 35 against 20
    /// on a Neoverse N2 (docs/Performance.md 1.13 on the performance branch). Which methods end up with two depends on what the JIT inlines on
    /// profile, so the call is unconditional; it costs about a nanosecond per string. .NET 8 and .NET 11 do not show
    /// the effect, and neither the netstandard assets, which .NET 10 never resolves, nor the .NET 11 asset has the call.
    /// </remarks>
#if NET5_0_OR_GREATER && !NET11_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe int Hash(string? value) =>
        sizeof(nint) == 4 && OperatingSystem.IsBrowser() ? value is null ? 0 : value.GetHashCode() : HashCalled(value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int HashCalled(string? value)
#else
    public static int Hash(string? value)
#endif
    {
        if (value is null) return 0;
#if NETSTANDARD2_0
        return Marvin(value);
#else
        return value.GetHashCode();
#endif
    }

    // ----- Variable-length input --------------------------------------------------------------------------------------

    /// <summary>
    /// Hashes a span of elements through <typeparamref name="TOps"/> as one xxHash32 stream, four elements per round with
    /// no per-element bookkeeping. Equal to <see cref="Streaming"/> fed the same hashes and to <c>Combine</c> for 1 to 32 elements.
    /// </summary>
    public static int HashSpan<T, TOps>(ReadOnlySpan<T> items)
        where TOps : struct, IDeepEqualsHashOps<T>
        => HashStream<T, PlainOps<T, TOps>>(items, 0);

    /// <summary>
    /// <see cref="HashSpan{T, TOps}(ReadOnlySpan{T})"/> under <c>CycleHandling.Tree</c>: every element is hashed at the
    /// caller's <paramref name="depth"/>. The same stream, so equal to <see cref="Streaming"/> fed the same hashes.
    /// </summary>
    public static int HashSpan<T, TOps>(ReadOnlySpan<T> items, int depth)
        where TOps : struct, IDeepEqualsDepthHashOps<T>
        => HashStream<T, DepthOps<T, TOps>>(items, depth);

    /// <summary>The element hash a span stream calls, with or without a depth: the adapters below erase the difference.</summary>
    private interface ISpanOps<in T>
    {
        int GetHashCode(T value, int depth);
    }

    private readonly struct PlainOps<T, TOps> : ISpanOps<T>
        where TOps : struct, IDeepEqualsHashOps<T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetHashCode(T value, int depth) => default(TOps).GetHashCode(value);
    }

    private readonly struct DepthOps<T, TOps> : ISpanOps<T>
        where TOps : struct, IDeepEqualsDepthHashOps<T>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetHashCode(T value, int depth) => default(TOps).GetHashCode(value, depth);
    }

    private static int HashStream<T, TW>(ReadOnlySpan<T> items, int depth)
        where TW : struct, ISpanOps<T>
    {
        unchecked
        {
            var seed = s_seed;
            var length = items.Length;
            uint hash;
            var i = 0;
            if (length >= 4)
            {
                var v1 = seed + Prime1 + Prime2;
                var v2 = seed + Prime2;
                var v3 = seed;
                var v4 = seed - Prime1;
                for (; i + 4 <= length; i += 4)
                {
                    v1 = Round(v1, (uint)default(TW).GetHashCode(items[i], depth));
                    v2 = Round(v2, (uint)default(TW).GetHashCode(items[i + 1], depth));
                    v3 = Round(v3, (uint)default(TW).GetHashCode(items[i + 2], depth));
                    v4 = Round(v4, (uint)default(TW).GetHashCode(items[i + 3], depth));
                }
                hash = MixState(v1, v2, v3, v4);
            }
            else hash = seed + Prime5;

            hash += (uint)length * 4;
            for (; i < length; i++) hash = QueueRound(hash, (uint)default(TW).GetHashCode(items[i], depth));

            return FinalizeEmptyZero(MixFinal(hash), length);
        }
    }

    /// <summary>
    /// Streaming form for indexer loops and enumerators: the same xxHash32 stream as the fixed-arity overloads, paying a
    /// position switch per <see cref="Add"/>. Declare as a local, add every element hash in order, then call <see cref="ToHashCode"/>.
    /// </summary>
    public ref struct Streaming
    {
        private uint _v1;
        private uint _v2;
        private uint _v3;
        private uint _v4;
        private uint _queue1;
        private uint _queue2;
        private uint _queue3;
        private uint _length;

        /// <summary>Adds one element hash to the stream.</summary>
        public void Add(int hash)
        {
            unchecked
            {
                var value = (uint)hash;
                var previousLength = _length++;
                var position = previousLength % 4;
                if (position == 0) _queue1 = value;
                else if (position == 1) _queue2 = value;
                else if (position == 2) _queue3 = value;
                else
                {
                    if (previousLength == 3)
                    {
                        var seed = s_seed;
                        _v1 = seed + Prime1 + Prime2;
                        _v2 = seed + Prime2;
                        _v3 = seed;
                        _v4 = seed - Prime1;
                    }

                    _v1 = Round(_v1, _queue1);
                    _v2 = Round(_v2, _queue2);
                    _v3 = Round(_v3, _queue3);
                    _v4 = Round(_v4, value);
                }
            }
        }

        /// <summary>Closes the stream. Empty input maps to a nonzero value.</summary>
        public int ToHashCode()
        {
            unchecked
            {
                var length = _length;
                var position = length % 4;
                var hash = length < 4 ? s_seed + Prime5 : MixState(_v1, _v2, _v3, _v4);
                hash += length * 4;
                if (position > 0)
                {
                    hash = QueueRound(hash, _queue1);
                    if (position > 1)
                    {
                        hash = QueueRound(hash, _queue2);
                        if (position > 2) hash = QueueRound(hash, _queue3);
                    }
                }

                return FinalizeEmptyZero(MixFinal(hash), (int)length);
            }
        }
    }
}

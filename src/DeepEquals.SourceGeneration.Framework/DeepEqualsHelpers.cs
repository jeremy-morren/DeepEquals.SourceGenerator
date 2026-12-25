// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Runtime.CompilerServices;

// ReSharper disable UnusedMember.Global

namespace DeepEquals.SourceGeneration.Framework;

/// <summary>Pinned shims around APIs whose overload sets vary by language or framework version, so generated code binds one stable form.</summary>
public static class DeepEqualsHelpers
{
    // ----- CycleHandling.Tree -------------------------------------------------------------------------------------------

    /// <summary>Throws the depth-bound failure; out of line, so a guard stays one compare and one branch.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowDepthExceeded(Type type, int maxDepth) => throw new DeepEqualsComplexityException(type, maxDepth);

    /// <summary>Throws the failure for a linked-list loop that came back to a node it had passed.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowCycle(Type type) => throw new DeepEqualsComplexityException(type);

    /// <summary>
    /// The depth guard as an expression, for the one place a guard sits inside one: a boxed value reached through a
    /// dispatch hash. Returns <paramref name="depth"/> plus one, or throws past <paramref name="maxDepth"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Descend(int depth, int maxDepth, Type type)
    {
        if (++depth > maxDepth)
            ThrowDepthExceeded(type, maxDepth);

        RuntimeHelpers.EnsureSufficientExecutionStack();
        return depth;
    }

    // ----- Raw bits -----------------------------------------------------------------------------------------------------
    //
    // Equality and hashing of a built-in leaf operate on its storage bits, never on a numeric conversion: a conversion
    // rounds, saturates, collapses NaN payloads and merges -0.0 with 0.0. Each shim below is the fastest reinterpretation
    // its asset has without unsafe code: a BitConverter intrinsic where the asset has one, otherwise Unsafe.As over a ref,
    // which the JIT also lowers to a register move.

    /// <summary>The four bytes of a <see cref="float"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint FloatBits(float value)
    {
#if NET6_0_OR_GREATER
        return BitConverter.SingleToUInt32Bits(value);
#elif NETSTANDARD2_1 || NET5_0
        return unchecked((uint)BitConverter.SingleToInt32Bits(value));
#else
        return Unsafe.As<float, uint>(ref value);
#endif
    }

    /// <summary>The eight bytes of a <see cref="double"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong DoubleBits(double value)
    {
#if NET6_0_OR_GREATER
        return BitConverter.DoubleToUInt64Bits(value);
#elif NETSTANDARD2_1 || NET5_0
        return unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
#else
        return Unsafe.As<double, ulong>(ref value);
#endif
    }

    /// <summary>
    /// The complete 64-bit storage of a <see cref="DateTime"/>: ticks, kind and the hidden ambiguous-daylight-saving state.
    /// </summary>
    /// <remarks>
    /// A deliberate dependency on the runtime layout, verified by tests on every supported runtime.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong DateTimeBits(DateTime value) => Unsafe.As<DateTime, ulong>(ref value);

    /// <summary>
    /// Bitwise equality of two decimals: the same 96-bit magnitude, scale and sign, so <c>1.0m</c> and <c>1.00m</c>
    /// differ. Two 64-bit compares over the struct's storage, the same test <c>decimal.GetBits</c> word by word makes.
    /// </summary>
    /// <remarks>Relies only on <c>sizeof(decimal) == 16</c> with no padding, which every runtime guarantees.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool DecimalEquals(in decimal x, in decimal y)
    {
        ref var a = ref Unsafe.As<decimal, ulong>(ref Unsafe.AsRef(in x));
        ref var b = ref Unsafe.As<decimal, ulong>(ref Unsafe.AsRef(in y));
        return a == b && Unsafe.Add(ref a, 1) == Unsafe.Add(ref b, 1);
    }

    /// <summary>One of the four 32-bit words of a decimal's storage, for hashing every bit the equality above compares.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int DecimalWord(in decimal value, int index) => Word(ref Unsafe.AsRef(in value), index);

    /// <summary>One of the four 32-bit words of a <see cref="Guid"/>; <see cref="Guid.GetHashCode"/> ignores six of its bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GuidWord(in Guid value, int index) => Word(ref Unsafe.AsRef(in value), index);

    /// <summary>
    /// One of the two 64-bit words of a decimal's storage, for the 64-bit hash stream. The first word is the flags and
    /// the high 32 bits of the magnitude, read as the two 32-bit fields the runtime stores them as and joined, so the read
    /// forwards from a decimal that was just written; one 64-bit read spanning the two stores would stall.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong DecimalBits(in decimal value, int index)
    {
        ref var words = ref Unsafe.As<decimal, uint>(ref Unsafe.AsRef(in value));
        return index == 0
            ? words | ((ulong)Unsafe.Add(ref words, 1) << 32)
            : Unsafe.Add(ref Unsafe.As<uint, ulong>(ref words), 1);
    }

    /// <summary>One of the two 64-bit words of a <see cref="Guid"/>; <see cref="Guid.GetHashCode"/> ignores six of its bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GuidBits(in Guid value, int index) => Bits(ref Unsafe.AsRef(in value), index);

    /// <summary>The 64-bit word at <paramref name="index"/> of a value's storage, read in place.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong Bits<T>(ref T value, int index) where T : unmanaged => Unsafe.Add(ref Unsafe.As<T, ulong>(ref value), index);

    /// <summary>The 32-bit word at <paramref name="index"/> of a value's storage, read in place.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Word<T>(ref T value, int index) where T : unmanaged => Unsafe.Add(ref Unsafe.As<T, int>(ref value), index);

    /// <summary>
    /// <c>x.Equals(y)</c> through the <see cref="IEquatable{T}"/> constraint: a constrained call,
    /// direct for a struct even when the implementation is explicit, and an interface call for a class.
    /// Exactly what <c>EqualityComparer&lt;T&gt;.Default</c> does for such a <typeparamref name="T"/> after its null checks,
    /// without the comparer lookup and virtual call, which matter on runtimes that do not devirtualize the default comparer.
    /// Callers have already applied the null rule.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool EquatableEquals<T>(T x, T y) where T : IEquatable<T> => x.Equals(y);

}

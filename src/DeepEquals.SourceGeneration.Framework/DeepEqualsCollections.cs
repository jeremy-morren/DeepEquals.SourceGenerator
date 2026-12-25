// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Collections.Generic;

#if !NETSTANDARD2_0
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#endif
#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
#elif !NETSTANDARD2_0
using System.Numerics;
#endif

namespace DeepEquals.SourceGeneration.Framework;

/// <summary>Span extraction for interface-typed collection views</summary>
public static class DeepEqualsCollections
{
    /// <summary>
    /// Yields the contents of an array, or of a <see cref="List{T}"/> where <c>CollectionsMarshal</c> exists, as a read-only
    /// span. A covariant array is accepted because reading a derived element as its base is always sound.
    /// </summary>
    public static bool TryGetSpan<T>(IEnumerable<T>? source, out ReadOnlySpan<T> span)
    {
        if (source is T[] array)
        {
            span = array;
            return true;
        }

#if NET5_0_OR_GREATER
        if (source is List<T> list)
        {
            span = CollectionsMarshal.AsSpan(list);
            return true;
        }
#endif

        span = default;
        return false;
    }

#if !NETSTANDARD2_0
    /// <summary>At most this many bytes go to one memory compare, so a span of any length can be compared.</summary>
    private const int CompareChunkBytes = 1 << 30;

    /// <summary>
    /// True when two spans of equal length hold the same bytes, padding included: a sufficient test of equality, never a
    /// necessary one, for elements that hold no reference and whose rule reads nothing but their own storage. The
    /// caller's element loop still decides when this returns false, since two equal values may differ in padding.
    /// </summary>
    /// <param name="x">The first span.</param>
    /// <param name="y">The second span.</param>
    /// <param name="cheapRule">
    /// The element rule is a few plain compares. One memory compare then pays only where the processor compares 32 bytes
    /// or more at a time; where it compares 16, as on ARM64, the element loop is as fast and the test is skipped.
    /// </param>
    /// <remarks>
    /// Unconstrained, because <c>MemoryMarshal.AsBytes</c> refuses a nullable by its <c>struct</c> constraint; a type
    /// holding a reference is refused here instead.
    /// </remarks>
    public static bool SameBytes<T>(ReadOnlySpan<T> x, ReadOnlySpan<T> y, bool cheapRule)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>() || x.Length != y.Length || (cheapRule && !WideCompare))
            return false;

        ref var a = ref Unsafe.As<T, byte>(ref MemoryMarshal.GetReference(x));
        ref var b = ref Unsafe.As<T, byte>(ref MemoryMarshal.GetReference(y));
        var remaining = (long)x.Length * Unsafe.SizeOf<T>();
        while (remaining > CompareChunkBytes)
        {
            if (!MemoryMarshal.CreateReadOnlySpan(ref a, CompareChunkBytes).SequenceEqual(MemoryMarshal.CreateReadOnlySpan(ref b, CompareChunkBytes)))
                return false;

            a = ref Unsafe.AddByteOffset(ref a, (IntPtr)CompareChunkBytes);
            b = ref Unsafe.AddByteOffset(ref b, (IntPtr)CompareChunkBytes);
            remaining -= CompareChunkBytes;
        }

        return MemoryMarshal.CreateReadOnlySpan(ref a, (int)remaining).SequenceEqual(MemoryMarshal.CreateReadOnlySpan(ref b, (int)remaining));
    }

    /// <summary>Whether the runtime's memory compare takes 32 bytes or more per step on this processor.</summary>
    private static bool WideCompare
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
#if NET8_0_OR_GREATER
        get => Vector256.IsHardwareAccelerated;
#else
        get => Vector.IsHardwareAccelerated && Vector<byte>.Count >= 32;
#endif
    }
#endif
}

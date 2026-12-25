# Performance experiments

A running record of three experiments started on 25 December 2026: what was tried, what it measured, and whether it
stuck. Entries are added as results come in, so a section can be incomplete and an early number can be superseded by a
later one; where that happens the later entry says so. [Future notes](FutureNotes.md) holds the earlier findings these
build on, in particular §2.1 (a 64-bit hash stream that was slower and was removed).

- [1. Hashing 64-bit words](#1-hashing-64-bit-words)
- [2. SIMD sweep](#2-simd-sweep)
- [3. System.HashCode](#3-systemhashcode)

**How the numbers are taken.** Nothing is timed on the development machine. Every number comes from Azure Batch nodes
running BenchmarkDotNet in process:

| Node | CPU | Instruction sets | OS | Runtimes |
|---|---|---|---|---|
| x64, two nodes | Intel Xeon Platinum 8171M (Skylake-SP) | AVX2, AVX-512 | Windows Server 2022 | .NET 10.0.16, 8.0.34, 6.0.36, .NET Framework 4.8 |
| x64, one node | Intel Xeon E5-2673 v4 (Broadwell) | AVX2 | Windows Server 2022 | the same |
| ARM64, one node | Neoverse N2 (Azure Cobalt 100) | NEON, AES, CRC32, SVE2 | Ubuntu 24.04 | .NET 10.0.16, 8.0.34, 6.0.36 |

These are 2-vCPU cloud machines, so numbers are compared only inside one run on one node, and a difference under about
5 to 10% is unresolved unless repeated. There is no AMD node: a conclusion that rests on Intel's instruction costs says
so. Each entry names the runtime and the CPU it was measured on.

## 1. Hashing 64-bit words

Whether the generated `GetHashCode` gets faster by consuming 64-bit words instead of 32-bit ones, by some route other
than the xxHash64 stream that Future notes §2.1 already rejected. Code on branch `perf/hash64`.

*No findings recorded yet.*

## 2. SIMD sweep

Every place in the framework and the generated code where a vector form could replace element-by-element work, on x64
and ARM64, including the xxHash32 stream in `DeepEqualsHashCode`. Code on branch `perf/simd`.

All numbers below are .NET 10.0.16 unless a row says otherwise, from a scratch probe (BenchmarkDotNet in process, 4
warmups and 8 iterations of 150 ms, variants side by side in one run). "Skylake" is the Xeon Platinum 8171M, "Broadwell"
the Xeon E5-2673 v4, "N2" the Neoverse N2. Sequence rows include about 8 ns of harness call per operation, the same for
every variant in a row. The probe and its payload zips are in `E:\Temp\deq-probes\simd`.

### 2.1 Where vectors are already reached, and where they are not

- `BlockEquals` is the runtime's `SequenceEqual` over bytes: AVX2 on both x64 nodes (AVX-512 is present on Skylake but
  the runtime does not prefer 512-bit vectors there), NEON on N2.
- The runtime's typed `SequenceEqual<T>` is a memory compare only for `bool`, `char`, the integers, `nint`, enums and
  `Rune` (and, from .NET 8, a tightly packed struct with no `Equals` of its own). For `Guid`, `decimal`, `DateTime`,
  `TimeSpan`, `double`, `DateTimeOffset` and `int?` it is a loop over `IEquatable<T>.Equals` (checked on .NET Core 3.1,
  6, 8 and 10). So `bool[]` and `nint[]`, which the generator sends there, are already vectorized, and nothing else is.
- XxHash3 (`System.IO.Hashing`) has vector code only in its `net7.0` and later builds, and only for inputs above 240
  bytes. The `net462`, `netstandard2.0` and 8.0.0 `net6.0` builds are scalar, so .NET Framework and .NET 6 hash every
  block with scalar code. No build has a 512-bit path.
- The netstandard2.1 and net5.0 assets have no `DeepEqualsBlocks`, so there even the equality of a `double[]` is an
  element loop, although the byte compare needs no package.
- `MemoryMarshal.AsBytes` multiplies the length checked: a bit-block sequence above 2 GB of data throws
  `OverflowException` in `BlockEquals` and `HashBlock`. Not fixed here.

### 2.2 The numerics aggregates in sequences: stuck

`Vector2/3/4`, `Quaternion`, `Plane`, `Matrix3x2`, `Matrix4x4`, `Complex`, `PointF`, `SizeF` and `RectangleF` were
compared and hashed component by component even in an array. They are their components and nothing else, so a sequence
of them is now a bit block under a runtime size check, like a source-declared struct. Equality of two arrays and the
hash of one, nanoseconds:

| Shape | Skylake: loop → block | Broadwell | N2 |
|---|---|---|---|
| `Vector3[]` x100 equals | 165 → 55 | 176 → 64 | pending |
| `Vector3[]` x1000 equals | 1,540 → 545 | 1,672 → 889 | pending |
| `Matrix4x4[]` x100 equals | 764 → 312 | 849 → 478 | pending |
| `Matrix4x4[]` x1000 equals | 8,041 → 5,667 | 8,690 → 4,593 | pending |
| `Vector3[]` x100 hash | 615 → 80 | 724 → 106 | pending |
| `Matrix4x4[]` x100 hash | 2,199 → 344 | 2,499 → 440 | pending |

### 2.3 Single values compared as bytes: stuck only for the widest, in place

One byte compare of a value's storage against the component chain, read in place (`/F`) and through a getter copy
(`/P`), nanoseconds per compare including about 1.5 ns of loop. "Seq" is `SequenceEqual` over a constant length, which
the .NET 8+ JIT unrolls into vector loads; "Vec" is an explicit `Vector128/256` compare.

| Value | Skylake: chain / Seq / Vec | N2: chain / Seq / Vec |
|---|---|---|
| `Matrix4x4`, in place | 8.50 / 3.50 / 2.22 | 4.84 / 3.09 / 2.24 |
| `Matrix4x4`, getter | 12.43 / 4.75 / 4.71 | 9.44 / 4.64 / 4.40 |
| 8 doubles, in place | 4.81 / 3.56 / 2.29 | 3.02 / 3.09 / 2.23 |
| `Vector4`, in place | 2.83 / 2.38 / 2.77 | 1.70 / 1.30 / 1.13 |
| `Vector3`, getter | 2.61 / 7.84 / 3.01 | 2.44 / 5.46 / 1.93 |
| 3 doubles, getter | 2.29 / 9.54 / 10.05 | 1.77 / 2.52 / 2.31 |
| `decimal`, in place | 1.75 / 2.34 / 2.83 | 1.12 / 1.30 / 1.13 |
| `Guid`, in place | 1.48 / 2.34 / 2.76 | 1.02 / 1.31 / 1.13 |

A 64-byte value gains two to four times on both architectures. Up to 16 bytes nothing is resolved. Through a getter a
byte compare can lose badly: the JIT copies a small struct field by field and a wider load from the copy does not
forward (3 doubles: 2.3 → 10 ns on Skylake), the stall of Future notes §2.2. Not yet integrated.

### 2.4 Sequences with padding or a nullable flag: a byte pre-check stuck; a vectorized prefix scan and a masked compare did not

Identical bytes imply equal values for any element that holds no reference and whose rule reads only its own storage,
so one memory compare can answer for two equal spans and the element loop decides only when it fails. Equal arrays of
100, nanoseconds:

| Elements | Skylake: loop → pre-check | Broadwell | N2 |
|---|---|---|---|
| `int?` | 289 → 48 | 160 → 40 | 76 → 44 |
| `struct { int; long; }` (4 bytes of padding) | 177 → 74 | 148 → 94 | 69 → 82 |
| the same, padding different in every element | 175 → 181 | 140 → 150 | 68 → 71 |

It wins everywhere for a nullable, whose rule branches. For a struct with a cheap rule it wins on x64 and loses 19% on
N2, where the NEON compare takes 16 bytes a step and the scalar loop is as fast; the framework helper therefore skips
the pre-check for such elements unless the runtime compares 32 bytes a step. A failed pre-check costs about 3%.
`CommonPrefixLength` to skip the equal prefix lost to the plain pre-check everywhere (N2, `int?` x100: 84 against 44)
and was dropped. A masked vector compare of `DateTimeOffset` (16 bytes, 10 of them value) ran at 89 ns per 100 on
Skylake against 260 for the loop, but depends on the type's private layout; the padding of a `DateTimeOffset[]` filled
by ordinary code differed between runs, so the pre-check is unreliable for it too. See 2.5 for what replaced both.

### 2.5 `DateTimeOffset`: the cost was the rule, not the loop (not SIMD): stuck

The generator compares `Ticks` and `Offset`. `Ticks` is the clock time, which the runtime computes and validates from
the stored UTC instant on every read. `UtcTicks` and `Offset` identify the same value and are plain reads.

| `DateTimeOffset[]` equals | Skylake: `Ticks` → `UtcTicks` | Broadwell |
|---|---|---|
| x1 | 9.0 → 5.8 | 7.6 → 6.1 |
| x100 | 377 → 123 | 243 → 137 |
| x1000 | 3,635 → 1,110 | 2,278 → 1,468 |

The hash gains 11 to 14% from the same change (x100: 1,195 → 1,065 on Skylake). N2 pending. Not yet integrated.

### 2.6 Lists that have no span: one `CopyTo` instead of an indexer walk: stuck

`HashReadOnlyList` copied through the indexer, one interface call per element. Nearly every list that is not an array
is also an `ICollection<T>`, whose `CopyTo` is one call and usually one memory move. `ReadOnlyCollection<double>`,
nanoseconds:

| Operation | Skylake: indexer → copy | Broadwell | N2 |
|---|---|---|---|
| hash x16 | 112 → 69 | 137 → 71 | 66 → 50 |
| hash x100 | 479 → 118 | 683 → 147 | 331 → 124 |
| hash x1000 | 4,085 → 557 | 5,918 → 723 | 2,702 → 832 |
| equals x16 | 77 → 182 | 66 → 217 | 41 → 128 |
| equals x100 | 429 → 228 | 354 → 249 | 208 → 181 |
| equals x1000 | 4,059 → 925 | 3,366 → 1,122 | 2,038 → 770 |

The hash takes the copy at every length. Equality rents two buffers, so it takes the copy only from 128 elements.
A list that implements `IReadOnlyList<T>` alone (the downstream `ReadOnlyListView`) has no bulk way in and stays as it
was: that is the 42 ns against 7 of Future notes §2.7, and it is interface dispatch, not a missing vector.

### 2.7 Short blocks: an inlined compare did not stick

`BlockEquals` over 1 to 64 doubles against an element loop and against an inlined overlapping-vector compare,
nanoseconds:

| Doubles | Skylake: block / loop / inlined | N2: block / loop / inlined |
|---|---|---|
| 1 | 9.6 / 5.7 / 9.8 | 4.2 / 3.7 / 3.8 |
| 4 | 8.0 / 8.9 / 11.3 | 4.7 / 4.8 / 5.3 |
| 16 | 12.9 / 18.0 / 16.3 | 8.2 / 9.0 / 7.7 |
| 64 | 21.4 / 42.1 / 26.8 | 22.6 / 26.0 / 23.8 |

The call costs about 4 ns on Skylake, which only a loop of one or two elements beats; the inlined form never beats the
call. On N2 the memory compare is barely ahead of the scalar loop at any of these lengths (13% at 64 doubles): the
bit-block equality path is an x64 win far more than an ARM64 one.

### 2.8 The xxHash32 stream in `DeepEqualsHashCode`

**Four lanes in one `Vector128<uint>`, same values as the scalar stream: did not stick on any of the three
processors.** A lane's rounds depend on each other, so the vector multiply's latency bounds the stream: add, rotate and
`pmulld` are about 13 cycles a round on Intel against 5 for the scalar chain (which the single multiplier port then
holds to 8 for four lanes), and 10 against 4 on N2. Measured, the words read straight from memory, the best case for
the vector:

| Input | Skylake: scalar / vector | Broadwell | N2 |
|---|---|---|---|
| 16 words (`Matrix4x4` in place), independent hashes | 17.1 / 18.5 | pending | 9.1 / 17.4 |
| the same, each hash feeding the next | 25.5 / 41.5 | pending | 13.0 / 23.8 |
| 4 words (`Guid`), independent | 7.1 / 8.4 | pending | 4.0 / 6.8 |
| 1,024 bytes as one stream | 242 / 336 | 272 / 379 | 113 / 229 |
| 8,192 bytes as one stream | 1,874 / 2,728 | 1,855 / 3,115 | 891 / 1,815 |

8,192 bytes is 512 rounds: 9.5 cycles a round scalar and 13.9 vector on Skylake, as the chain predicts. With the words
gathered from fields (`Combine` of 4, 8, 16 and 32 fields of an object) the vector form is slower still: 9.4 against
5.8 ns at 4 and 34.1 against 31.4 at 32 on Skylake, 6.9 against 4.0 and 36.7 against 14.4 on N2. With element hashes
that come from calls (`string[]` x100) it is level with a scalar loop written for strings (1,279 against 1,286 on
Skylake), because the string hash is the cost. No element type can do better than words already in memory, so no
`HashSpan` case pays.

**Eight lanes (`Vector256`, or two `Vector128` chains), a different function with different values:** 1,024 bytes in
185 ns on Skylake and 231 on Broadwell against 242 and 272 scalar, and 127 against 113 on N2: a 1.2 to 1.3 times gain on
x64, a loss on ARM64, and XxHash3 does the same block in 70, 93 and 94. Not proposed.

**`HashSpan` over a reference type does not inline its element hash (not SIMD).** The generic loop is shared code for
every reference type, so each element hash is an indirect call through a runtime lookup. `string[]` x100 on Skylake:
1,559 ns through `HashSpan`, 1,286 for the same loop written for strings, 1,219 through the `Streaming` struct in a
plain loop, 1,191 for the string hashes alone; on Broadwell 1,932, 1,443, 1,387 and 1,259. About 3 ns an element, 20 to
25% of the hash of a list of strings or objects. Value-type elements are not affected. Not yet integrated.

Still running: the finalizer and the per-entry `Combine` of unordered collections across several entries at once
(the one place a vector multiply's throughput, not its latency, counts), `Combine` at arities 5 to 7, 12 and 24, the
rotate as `vprold` and as shift-and-insert, and a buffered vector `Streaming`.

### 2.9 Other hashes for blocks and wide values: not adopted

Seeded block hashes at each length, nanoseconds (about 8 ns of harness in each):

| Bytes | Skylake: XxHash3 / AES rounds / scalar xxHash32 words / per-element (netstandard2.1 path) | N2 |
|---|---|---|
| 16 | 9.8 / 5.6 / 13.3 / 14.0 | 5.7 / 3.7 / 6.5 / 7.5 |
| 64 | 18.9 / 8.5 / 24.4 / 39.9 | 11.0 / 8.2 / 11.3 / 18.8 |
| 256 | 42.6 / 17.7 / 68.3 / 134.9 | 38.0 / 18.7 / 31.4 / 62.7 |
| 1,024 | 70.1 / 72.2 / 242 / 519 | 94.2 / 61.2 / 113 / 238 |
| 8,192 | 431 / 610 / 1,874 / 4,081 | 666 / 475 / 891 / 1,875 |

- **AES rounds** (`Aes.Encrypt` on x64, `AESE`+`AESMC` on ARM64; two rounds per 16-byte block absorbed, three to
  finish, keyed per process) beat XxHash3 below 1 KB on all three processors and above it on N2. As the hash of a single
  16-byte leaf they take 1.5 ns against 5.5 for the current four-word `Combine` on Skylake and 1.3 against 3.9 on N2.
  As a replacement for `Combine` over an object's fields they win on Skylake (16 fields: 8.8 against 17.0 ns) and lose
  on N2 (19.9 against 8.0), where packing scalars into vectors is expensive. It is a new hash function with a hardware
  requirement and a fallback that would hash differently: left as a decision for the owner.
- **XxHash3 on N2** is only 1.2 to 1.3 times faster than scalar xxHash32 over the words, where on x64 it is 3.5 to 4.3
  times: the bit-block hash path, like the equality path, is worth much less on ARM64.
- **XxHash3 for one wide value** (`Matrix4x4`, 64 bytes) against its 16-word `Combine`: 11.2 against 16.7 ns on
  Skylake, 9.0 against 7.6 on N2. Diverges, not adopted.
- **CRC32** instructions are linear, so collisions can be built without the seed: not considered for any observed hash.
- **SVE** on N2 has 128-bit vectors, the same width as NEON, and its API is experimental in .NET 10; a compare loop
  written with it ran 1.5 times slower than the runtime's NEON `SequenceEqual` (1,024 bytes: 71 against 45 ns).

### 2.10 Unordered matching: the sort is the cost (not SIMD)

`SetEquals` of two `HashSet<long>` through the general path: the fingerprint pass, the packed keys and the sorted walk
have nothing a vector helps, and `Array.Sort` of the two `long[]` key arrays is 18% of the comparison at 10 elements,
49% at 100 and 80% at 1,000 on Skylake (11%, 37% and 69% on N2). The runtime has no vectorized sort. A stable byte-wise
radix sort of the hash half is 1.8 times faster than `Array.Sort` at 1,000 keys and 4.3 times at 10,000 on Skylake, and
slower below about 500. Not integrated.

## 3. System.HashCode

Whether .NET's own `System.HashCode` can be made faster with SIMD, 64-bit operations, a different mixing function or
tighter code, measured on a copy of the runtime's source against modified variants. Prototype outside the repository,
in `E:\Temp\deq-probes\syshash`.

### 3.1 What the type's contract leaves open

Read from the source (`src/libraries/System.Private.CoreLib/src/System/HashCode.cs`), the runtime's `HashCodeTests` and
the runtime's own [security design document for the type](https://github.com/dotnet/runtime/blob/main/docs/design/security/System.HashCode.md).

- **The source is the same on the measured runtimes.** `HashCode.cs` is byte-identical at tags `v8.0.0` and `v10.0.0`.
  On `main` only `AddBytes` differs: it was rewritten from `ref byte` arithmetic to span slicing, with the same
  algorithm.
- **The algorithm may change.** The design document: stable output across runs is a non-goal, ".NET reserves the right
  to change the implementation of this type", including for "introduction of new algorithms". The seed is random per
  process so that nobody persists the values.
- **The goals** are, in its words, non-adversarial collision resistance, uniform distribution, good avalanching and
  high performance. Resilience against adversarial input is an explicit non-goal: no collision resistance and no
  secrecy of the seed are claimed, and the document itself derives 2^17 inputs to `Combine(a, b)` that collide
  whatever the seed is.
- **`Combine` must equal `Add` in a loop.** The design document calls `Combine` "an accelerator which performs the
  equivalent of calling [`Add`] in a loop", and `HashCode_Combine_Add_1` to `_8` assert it. A new mixing function has
  to be one function with a streaming form, not a separate one per arity.
- **`AddBytes` need not match `Add`.** Its documentation disclaims it. The tests require only that the same bytes give
  the same hash and that the buffer's alignment does not matter; one test reads the private `_length` field by
  reflection and says it must be updated if the implementation changes. A different function for bytes is allowed.
- **`Add<T>` and `Combine` hash `value.GetHashCode()`**, a 32-bit value per input (`HashCode_Add_HashCode` asserts
  `Add("Hello")` equals `Add("Hello".GetHashCode())`), so a 64-bit design still receives 32-bit inputs and has to pack
  them.
- The struct is eight `uint` fields, 32 bytes, mutable, with `Equals` and `GetHashCode` obsolete as errors. Nothing
  documents its size.

Earlier work upstream: [dotnet/corefx#25013](https://github.com/dotnet/corefx/pull/25013) is the original xxHash32
implementation (its author unrolled `Combine` by hand for speed);
[dotnet/runtime#70095](https://github.com/dotnet/runtime/pull/70095) made `AddBytes` feed 16-byte blocks straight
into the four lanes. A search found no proposal for a 64-bit or vector form of the type.

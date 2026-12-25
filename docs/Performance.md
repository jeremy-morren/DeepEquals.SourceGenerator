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
| x64, two nodes | Intel Xeon Platinum 8171M (Skylake-SP) | AVX2, AVX-512 | Windows Server 2022 | .NET 11.0.1, 10.0.16, 8.0.34, 6.0.36, .NET Framework 4.8 |
| x64, one node | Intel Xeon E5-2673 v4 (Broadwell) | AVX2 | Windows Server 2022 | the same |
| ARM64, one node | Neoverse N2 (Azure Cobalt 100) | NEON, AES, CRC32, SVE2 | Ubuntu 24.04 | .NET 11.0.1, 10.0.16, 8.0.34, 6.0.36 |

These are 2-vCPU cloud machines, so numbers are compared only inside one run on one node, and a difference under about
5 to 10% is unresolved unless repeated. There is no AMD node: a conclusion that rests on Intel's instruction costs says
so. Each entry names the runtime and the CPU it was measured on.

.NET 11 was added to the nodes partway through, so the earliest entries have no .NET 11 column. A .NET 11 number is
the `net10.0` build run on the .NET 11 runtime (`DOTNET_ROLL_FORWARD=LatestMajor`) unless the entry says the probe was
compiled for `net11.0`: the package has no `net11.0` asset, so that is what a .NET 11 consumer gets.

## 1. Hashing 64-bit words

Whether the generated `GetHashCode` gets faster by consuming 64-bit words instead of 32-bit ones, by some route other
than the xxHash64 stream that Future notes §2.1 already rejected. Code on branch `perf/hash64`.

**Status, 25 December.** Probe stage: nothing is integrated yet. The probe is a scratch BenchmarkDotNet project
(`E:\Temp\deq-probes\hash\probe1`), every variant beside the current stream in one process. `Gen` is the comparer the
generator emits today; `X32` is the same stream written by hand. Times are nanoseconds per hash unless a row says
otherwise. These numbers measure throughput: BenchmarkDotNet's calls are independent, so consecutive hashes overlap in
the processor. Latency runs are queued (§1.9).

### 1.1 A multiply-fold stream over 64-bit words

**What.** A different algorithm from xxHash64: each pair of 64-bit words is xored with two per-process secrets and
multiplied to 128 bits, the two halves of the product are xored together (the "mum" step of wyhash and XXH3's
17-to-128-byte routine), the folds of all pairs are summed, and one XXH3 avalanche closes the hash. One multiply per
two 64-bit words, every multiply independent of the others, no lanes to merge. Two 32-bit words pack into one 64-bit
word. Variants: `BigMul` takes the product from `Math.BigMul`; `mulx` takes the high half from
`Bmi2.X64.MultiplyNoFlags` and the low half from a second multiply; `inlined` marks every arity
`AggressiveInlining` instead of only the first three; `xxHash64` is the removed option's algorithm, as a reference.

.NET 10.0.16, Xeon Platinum 8171M (Skylake-SP), one run:

| Object | Current | BigMul | mulx | mulx, inlined | xxHash64 |
|---|---|---|---|---|---|
| 2 `int` | 1.81 | 2.53 | 2.51 | 2.56 | 3.27 |
| 3 `int` | 2.93 | 2.40 | 1.81 | 2.51 | 4.85 |
| 2 `long` | 4.51 | 2.02 | 1.68 | 1.62 | 5.11 |
| 12 `int` | 13.07 | 7.85 | 6.60 | 6.88 | 18.39 |
| 24 `int` | 25.52 | 16.41 | 15.06 | 12.94 | 26.05 |
| 12 `double` | 23.82 | 13.25 | 11.50 | 9.82 | 22.52 |
| 16 `long` | 30.17 | 17.24 | 14.54 | 12.73 | 26.75 |
| `Point3`, 3 doubles | 7.00 (`Gen` 12.95, §1.8) | 2.86 | 3.38 | 2.97 | 6.13 |
| 12 mixed (3 strings, 3 ints, 2 longs, double, decimal, DateTime, Guid) | 71.9 | 60.0 | 60.0 | 56.5 | 69.6 |
| 24 mixed | 145.5 | 115.2 | 111.1 | 108.0 | 127.7 |
| `Money` (decimal, string) | 23.67 | 20.86 | 21.16 | 21.05 | 25.70 |
| Customer (2 strings, int, long, Guid, DateTime, decimal, double) | 51.74 | 60.34 | 61.14 | 58.33 | 71.54 |

The Broadwell node (Xeon E5-2673 v4) agrees in the same run shape: 12 `int` 14.76 → 8.50 (mulx), 16 `long` 32.63 →
16.39, 12 `double` 25.92 → 11.97, Customer 59.62 → 71.42.

.NET 10.0.16, Neoverse N2 (ARM64), one run. `constants` holds the secrets in `static readonly` fields, which the JIT
folds into the code; `loaded` holds them in ordinary static fields:

| Object | Current | constants | loaded | xxHash64 |
|---|---|---|---|---|
| 2 `int` | 0.65 | 0.82 | 0.99 | 1.79 |
| 3 `int` | 0.92 | 1.04 | 1.19 | 2.64 |
| 2 `long` | 2.28 | 0.98 | 0.93 | 2.28 |
| 12 `int` | 4.88 | 4.58 | 3.58 | 9.07 |
| 24 `int` | 10.18 | 9.40 | 6.89 | 10.91 |
| 12 `double` | 9.94 | 8.11 | 6.16 | 9.58 |
| 16 `long` | 12.39 | 11.49 | 8.68 | 11.55 |
| `Point3` | 3.32 (`Gen` 5.69) | 2.19 | 1.69 | 3.42 |
| 12 mixed | 36.9 | 39.0 | 35.0 | 40.4 |
| 24 mixed | 74.4 | 71.6 | 67.5 | 69.6 |
| `Money` | 12.27 | 12.73 | 11.91 | 13.74 |
| Customer | 25.9 | 47.1 | 43.8 | 50.4 |

**Why it moves.** On these Intel cores every multiply goes through one port, and xxHash32 spends two multiplies per
32-bit word: 16 longs are 66 multiplies. The fold spends one widening multiply per two longs. On the N2, which
multiplies on two ports, the current stream is already close to two multiplies per cycle, so the gain is smaller, and
on ARM64 a 64-bit constant costs up to four instructions, which is why loading the secrets beats folding them in.
xxHash64 loses or draws on both architectures, as Future notes §2.1 found on x64.

**Outcome of the throughput runs: sticks for numeric and wide shapes, unresolved where string hashes dominate.**
Objects of numbers hash in 0.4 to 0.6 of the time on x64 and 0.4 to 0.75 on ARM64. Two or three `int` fields do not
gain in throughput (ARM64: 1.1 to 1.5 times slower, at the harness's floor). **Customer is 1.2 times slower on
Skylake, 1.35 on Broadwell and 1.7 on ARM64 with every 64-bit variant, xxHash64 included**, while the 12-field mixed
object, which holds the same field types, gains. §1.10 takes that apart: it is not the stream.

**Latency runs** (revised 25 December, later run). The same shapes with each hash feeding a field of the object the
next hash reads, 100 hashes per call, so the figure is the time from input to result plus one store-to-load forward
that every variant pays alike. Nanoseconds per hash, .NET 10.0.16, Skylake-SP, one run (`p3-net10.0.zip`,
`dotnet Probe.dll --filter '*WL_*'`):

| Object | `Gen` | `X32` | BigMul | BigMul, secrets loaded | mulx | mulx, inlined |
|---|---|---|---|---|---|---|
| 2 `int` | 11.05 | 10.87 | 6.98 | 6.94 | 6.34 | 6.42 |
| 3 `int` | 12.40 | 12.21 | 6.90 | 6.76 | 6.30 | 6.19 |
| 2 `long` | 12.13 | 12.42 | 6.69 | 7.03 | 6.04 | 6.35 |
| 12 `int` | 15.74 | 15.73 | 8.91 | 8.62 | 7.38 | 7.41 |
| 24 `int` | 26.72 | 26.65 | 14.80 | 14.29 | 13.49 | 12.77 |
| 12 `double` | 27.23 | 27.32 | 13.73 | 13.22 | 12.57 | 13.36 |
| 16 `long` | 31.25 | 31.12 | 18.25 | 16.65 | 15.68 | 15.65 |
| `Point3` | 28.47 | 21.09 | 11.94 | 12.19 | 11.40 | 11.45 |
| 12 mixed | 68.4 | 70.1 | 53.6 | 52.7 | 53.8 | 51.8 |
| 24 mixed | 136.8 | 143.7 | 111.7 | 115.1 | 107.1 | 102.9 |
| Customer | 52.2 | 52.5 | 39.0 | 42.3 | 38.3 | 38.0 |
| `Money` | 40.7 | 21.5 | 33.5 | 34.9 | 34.8 | 35.4 |

In latency every shape gains, the small ones included: two `int` fields take 6.3 ns from input to hash against 11.0,
because one multiply and an avalanche (about 13 cycles) replace two rounds and a finalization (about 22). Customer
gains 27% here, against the 20% loss in the throughput run. `Money` is the exception, and it is the decimal
store-forwarding stall of Future notes §2.1 again: the chain writes the decimal (`o.Amount = h`, stored as two 32-bit
fields and one 64-bit field) and the 64-bit variants then read its first eight bytes as one word, which spans the two
32-bit stores and cannot be forwarded. The hand-written 32-bit stream reads four 32-bit words and forwards. A decimal
that was stored long ago does not show it (§1.2). The fix to carry into any adoption: read a decimal's first word as
two 32-bit reads joined, the widths the runtime writes it at; §1.2 prices that at 0.4 ns.

### 1.2 Wide leaves as nested hashes

**What.** `Hash(long)` and the 16-byte leaves (`Guid`, `decimal`) as one fold instead of a `Combine` of two or four
32-bit words: `fold only` returns the folded product, `fold + avalanche` adds XXH3's avalanche. 100 hashes summed per
call, so nanoseconds per hash is the figure divided by 100. .NET 10.0.16, Skylake-SP:

| Leaf | Current | fold only (mulx) | fold + avalanche |
|---|---|---|---|
| `long`, 100 independent | 331.6 | 171.4 | 251.0 |
| `long`, 100 chained (latency) | 1,147 | 425.5 | 613.0 |
| `Guid`, in place | 584.7 | 211.2 | 290.2 |
| `decimal`, in place | 578.0 | 210.8 | 290.3 |
| `decimal` member, copied to a local first | 705.2 | 267.7 (two 64-bit reads), 312.3 (int, int, long reads) | |
| `decimal` member, read in place | 597.2 | 211.0 | |

**Outcome: sticks in the probe.** About half the time per leaf and 0.4 to 0.55 of the latency. `fold only` is not
adoptable (§1.6), so the usable figure is the avalanche column. Two 64-bit reads out of a copied decimal showed no
store-forwarding stall on .NET 10; .NET 8 is not measured yet.

### 1.3 Entry hashes of unordered collections

**What.** The per-entry `Combine(key, value)` of a dictionary as one multiply with the key and the value as the two
multiplicands, against the current two rounds and a finalization. Whole-dictionary hash of 100 entries, nanoseconds.
`polynomial` is the hand-written `key * -1521134295 + value`, the floor the downstream ratio is measured against.

| Dictionary, .NET 10.0.16 | Current | fold + avalanche | 64-bit product + avalanche | polynomial |
|---|---|---|---|---|
| `Dictionary<SkuId, int>`, Skylake-SP | 449.9 | 413.5 | 332.0 | 175.2 |
| `Dictionary<SkuId, int>`, Broadwell | 545.7 | 495.2 | not run | 206.5 |
| `Dictionary<string, decimal>`, Skylake-SP | 2,422 | 1,987 | | 1,859 (string hashes alone: 1,543) |

**Outcome: unresolved for the cheap-key dictionary, sticks for the decimal-valued one.** The `SkuId` loop is dominated
by enumeration (175 ns of the 450) and its variants move by tens of nanoseconds with code layout between runs, so the
8 to 26% is not yet separated from noise. The string-keyed dictionary gains 18% and lands within 7% of the
polynomial.

### 1.4 The ordered stream (`HashSpan`, `Streaming`): did not stick

Four element hashes per multiply, in one, two or four chains, against the current four xxHash32 lanes. 100 elements,
.NET 10.0.16, Skylake-SP: cheap elements 88.3 ns current against 105.4, 94.7 and 91.2; 100 strings 1,436 against
1,439. The four lanes over independent element hashes already cost under a nanosecond per element, and the element
hashes dominate. The ordered stream stays xxHash32.

### 1.5 A member stream hashed as bytes through the library's XxHash3: did not stick

`Point3`'s 24 bytes in place: 9.07 ns against 3.32 for the fixed-arity fold (and 12.95 generated today). 16 longs
copied to the stack: 25.6 against 17.2 (29.9 today). The library call and its length dispatch cost more than the
fixed-arity code saves. .NET 10.0.16, Skylake-SP.

### 1.6 Hash quality of the candidates

Not timings; run locally over this process's secrets. Avalanche is the largest deviation from one half, over every
input bit and output bit, of the chance that flipping one flips the other (4,096 samples; an ideal function shows
about 0.03).

| Function | Avalanche, random inputs | Avalanche, small counters | Collisions in 2^20 structured inputs (expected about 128) |
|---|---|---|---|
| fold, summed, XXH3 avalanche | 0.030 | 0.032 | 109 to 156 |
| fold, summed, no finalization | 0.03 to 0.39 | 0.39 to 0.50 | 108 to 156 |
| one fold of a `long`, no finalization | 0.37 | 0.50 | 109 to 126 |
| xxHash32 `Combine` (current) | 0.032 | 0.033 | 0 on counters |

A fold without a finalization fails avalanche outright: flipping one input bit changes the product by a fixed
multiple of the other multiplicand, so some output bits always or never flip. One more multiply (the avalanche) fixes
it; no variant without it is adoptable. For entries, the test is whether the sum of two entry hashes survives swapping
the two values (the reason Future notes §2.7 keeps a per-entry finalization): 2^24 trials each of small keys, keys one
bit apart and random keys. Key and value as the two multiplicands: 0 survivals with or without the avalanche. Key and
value packed into one word times a secret, no avalanche: 3 to 37 survivals. The low 64 bits of the product alone, no
avalanche: 274. Both of the last two are clean with the avalanche. The polynomial survives every swap.

### 1.7 What the JIT does with the multiply

- `Math.BigMul(ulong, ulong, out ulong)` on x64, .NET 8.0.34 and 10.0.16: `mulx` writes the low half through a
  pointer to a stack slot and the next instruction reloads it. `Bmi2.X64.MultiplyNoFlags(a, b) ^ (a * b)` compiles to
  `mulx` and `imul` with no memory: 4.3 ns against 4.8 per chained `long` hash, and the fastest column of §1.1.
- `static readonly ulong` secrets become immediates at Tier1. On x64 that is neutral against loading them; on ARM64
  it is a loss (16 longs: 11.49 ns folded in, 8.68 loaded).

### 1.8 Found on the way: a small struct's public hash nests a hash per member

The comparer class of a struct that is compared inline (at most four members, all read directly) writes its
`GetHashCode` as `Combine(Hash(x), Hash(y), Hash(z))`: one finished hash per wide member, then a hash of those. The
struct's own core, `GetHashCode_Point3`, puts the six words in one stream. `Point3`, .NET 10.0.16: 12.95 ns through
the comparer, 7.00 as one xxHash32 stream, 2.86 as one fold stream, and 5.24 for the record struct's own
`GetHashCode`. This is most of the 2.4 that Future notes §2.7 records for `record struct Point3`, and it is
independent of the 64-bit question.

### 1.9 Queued

.NET 8 and .NET Framework 4.8 runs of every shape (on .NET Framework a 128-bit product costs four multiplies), the
latency runs on Broadwell and ARM64, a 32-bit process, and a second run of the string diagnostics below.

### 1.10 Customer in the throughput runs: two string hashes in one core, not the stream

**What.** The 64-bit Customer core changed one thing at a time (`p3-net10.0.zip`, `dotnet Probe.dll --filter
'*CustDiag*'`). Every 64-bit row calls the same nine-word fold. Nanoseconds per hash, .NET 10.0.16:

| Variant | Broadwell, run 1 | Broadwell, run 2 | Neoverse N2 |
|---|---|---|---|
| `X32`, the current stream, 17 words | 57.77 | 58.13 | 25.70 |
| 64-bit, as §1.1 | 75.60 | 82.18 | 46.87 |
| the same, every field read into a local before the strings are hashed | 81.74 | 82.24 | 47.66 |
| the same, the string word last | 78.92 | 74.00 | 47.84 |
| the same, `Guid` and decimal copied to locals first | 78.45 | 74.18 | 46.96 |
| the same, the `Guid` read as four 32-bit words and packed | 50.68 | 52.76 | 28.14 |
| the same, `Guid` and decimal both read as 32-bit words and packed | 52.50 | 47.99 | 28.08 |
| the same without the `Guid` | 76.29 | 69.34 | 44.53 |
| the same without the decimal | 73.89 | 72.16 | 44.26 |
| the same without the strings (8 words) | 11.14 | 11.21 | 5.28 |
| `X32` without the strings (15 words) | 22.05 | 21.21 | 10.65 |
| the two strings alone, fold of one packed word | 70.16 | 67.01 | 37.39 |
| the two strings alone, fold of two words | 67.25 | 69.69 | 37.35 |
| the two strings alone, `Combine(h1, h2)` | 65.14 | 66.62 | 34.95 |
| one string alone, fold | 21.18 | 20.35 | 11.05 |
| one string alone, `Combine(h)` | 21.26 | 19.39 | 10.34 |

(The second x64 run was meant for a Skylake node and landed on the Broadwell one; a node preference is a hint.)

**What it shows.**

- Without the strings the 64-bit stream takes half the time of the 32-bit one on both architectures (11.1 against
  22.1 ns, 5.3 against 10.7), as §1.1 found for numeric objects.
- One 12-character string hashes in 21 ns on Broadwell and 10.5 on the N2. **Two of them in one method take 65 to 70
  and 35 to 37, more than three times one, with the current `Combine` as much as with the fold.** The whole current
  Customer stream, two strings and fifteen more words, takes less (58 and 25.7) than its two strings alone.
- Variants that differ only in how sixteen bytes of `Guid` are loaded land 25 ns apart, and removing the `Guid`
  leaves the slow figure. The same variants are fast or slow on Broadwell and on the N2, whose machine code has
  nothing in common, so it is not code alignment.

So the cost that moves is how far the two inlined Marvin loops (`string.GetHashCode` inlines into the core on
.NET 10; each is one serial chain of about 45 to 60 cycles) overlap with each other and with the next call's. In the
fast variants two strings cost about 1.4 times one; in the slow ones each runs alone and something adds a further
chain's worth of delay. What decides between the two is **not known**: the disassembly of a slow variant (ARM64 and
x64) shows two clean loops with no dependency between them and no branch on a hash value. A second diagnostic is
queued: the string hashes behind a call instead of inlined, the two hashes xored with no stream at all, string
lengths from 3 to 40, one string with the fields.

**Outcome: unresolved, and it is a property of this benchmark shape rather than of the 64-bit stream.** The
throughput figure for any object with two or more strings depends on this effect by more than the stream is worth
either way, so string-holding objects are judged on the latency run and on the downstream scenario suite once a
candidate is integrated.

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

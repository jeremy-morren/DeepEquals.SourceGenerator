# Performance experiments

A running record of three experiments started on 25 December 2026: what was tried, what it measured, and whether it
stuck. Entries are added as results come in, so a section can be incomplete and an early number can be superseded by a
later one; where that happens the later entry says so. [Future notes](FutureNotes.md) holds the earlier findings these
build on, in particular §2.1 (a 64-bit hash stream that was slower and was removed).

**Where the code is.** The branches named here are gone. Their commits are in the commit that holds this file, as
patches with the original commit IDs, so an ID quoted below is found by searching them:

| Branch | Patch | Applies to |
|---|---|---|
| `perf/hash64`, 9 commits | `docs/experiments/hash64.patch` | `2860971`; the result is `5ae95dc`. `0bc0e97` is its merge with `df516df`, without conflicts |
| `perf/simd`, 8 commits | `docs/experiments/simd.patch` | `df516df`; the result is `8b720f9` |
| `jit-lab` | none: now `downstream/tools/DeepEquals.JitLab` on `main` | |

To rebuild one, with `<commit>` the commit that holds this file: `git switch --detach df516df`, then
`git show <commit>:docs/experiments/simd.patch | git apply --index --whitespace=nowarn`. What `main` has today is the reworked
form of both (section 7).

- [1. Hashing 64-bit words](#1-hashing-64-bit-words)
- [2. SIMD sweep](#2-simd-sweep)
- [3. System.HashCode](#3-systemhashcode)
- [4. JIT lab](#4-jit-lab)
- [5. Oddities](#5-oddities)
- [6. WebAssembly](#6-webassembly)
- [7. What went to `main`](#7-what-went-to-main)

**For the outcome, start at section 7.** It lists what was merged, what was not, what got faster and what got slower.

**Read section 5 with the others.** It was written last and explains results the earlier sections left unexplained,
and in doing so it corrects some of their conclusions: the process-to-process spread of 4.3, the row of 4.7 that
appeared to lose 30%, the reading of `HashCode.AddBytes` at 15 and 16 bytes in 3.8 and 4.9, the two inlined string
hashes of 1.13, and how far to inline the fold in 1.16. Where an earlier section and section 5 disagree, section 5
stands; the earlier text is left as it was written. In particular, on the Skylake nodes the speed of a small loop
depends on where its code lands, so a ratio between two JITs or two builds there can be a ratio of placements.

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
than the xxHash64 stream that Future notes §2.1 already rejected. Code in `docs/experiments/hash64.patch`.

**Status, 25 December (final for this round).** The multiply-fold of §1.1 is integrated on `perf/hash64` and
confirmed end to end. Commits `61eae0c` to `5ae95dc`, then `0bc0e97`, a merge of `main` (its `net11.0` asset and
.NET 11 SDK); every test leg is green after the merge, the net11.0 legs included (§1.15).

| What | Outcome |
|---|---|
| A multiply-fold stream over 64-bit words for members, products and entries (`Combine64`), .NET 5 and later (§1.1, §1.15, §1.22) | **stuck**: downstream, the hashes built from decimals, 64-bit leaves and entries go from 1.2 to 1.5 times the hand-written hash to 0.9 to 1.1 on x64 (.NET 8, 10, 11) and 1.03 to 1.2 on ARM64; `record struct Point3` from 2.2 to 2.5 to 0.6 and 1.1 |
| Wide leaves as one fold (`Hash(long)`, `Hash(Guid)`, `Hash(decimal)`) (§1.2) | **stuck**, about half the time per leaf |
| The same fold in the netstandard assets, from four 32-bit multiplies (§1.12) | **did not stick**; those assets run xxHash32 over the halves of each word. Downstream on .NET Framework is within 10% either way, with two and three `int` streams slower in the probe (§1.21, §1.22): **open** |
| xxHash64, as a reference (§1.1, §1.16) | **did not stick**, on ARM64 and .NET 11 either |
| The ordered stream (`HashSpan`, `Streaming`) on the fold (§1.4) | **did not stick** |
| A member stream as bytes through the library's XxHash3 (§1.5) | **did not stick** |
| The string hash kept out of line below .NET 11 (§1.13, §1.18, §1.20) | **stuck** as a .NET 10 workaround: two inlined Marvin loops in one method cost 1.5 times two calls there, and not on .NET 8 or 11 |
| A small struct's comparer hashing one stream instead of a hash per member (§1.8) | **stuck** (part of the stream change) |
| Sets of one-word elements summed raw words (§1.19) | **fixed**, at 1.6 to 2.6 ns per element |
| `DateTimeOffset` sequences: one fold per element instead of three hashes (§1.20) | **stuck**, 3.1 to 3.6 times faster |
| The multilinear mixer of §3 for one-word streams, entries and .NET Framework (§1.21) | **unresolved lead**: faster for one word everywhere, fails the entry-sum test with its one-multiply finish |
| How far to inline the fold (§1.16) | **unresolved**; inlined up to 16 words |
| JIT candidates still present on .NET 11 (§1.14) | two: ARM64 64-bit constants, and the copy of an inlined by-value struct argument |

The probes are scratch BenchmarkDotNet projects (`D:\repos\deep-equals\scratch\hash\probe1` and `probe2`, with
their payload zips beside them and the downloaded results under `results\`), every variant beside the current stream
in one process. `Gen` is the generated comparer of the commit the probe was built on (the old stream up to §1.14, the
new one from the `p6` payload on); `X32` is the old stream written by hand. Times are nanoseconds per hash unless a
row says otherwise. The §1.1 tables measure throughput: BenchmarkDotNet's calls are independent, so consecutive
hashes overlap in the processor; the latency tables follow them. The subsections are in the order the work was done,
so an early one can be revised by a later one, and says so.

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

### 1.9 Not measured, and what is still open

- A 32-bit process (the fold needs a 64x64 multiply, which a 32-bit JIT expands), WebAssembly and AMD processors:
  not measured. The netstandard assets, which is what .NET Framework resolves in any bitness, do not use the fold.
- The .NET 6 asset on .NET 6 and the net5.0 asset: built and unit-tested with the fold, not timed.
- The remaining items are listed where they belong: the inlining threshold (§1.16), `Money` (§1.17), the ARM64
  constants candidate (§1.14).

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
candidate is integrated. §1.13 narrows it to the two inlined string hashes themselves.

### 1.11 The variants, exactly, and how to rerun them

Every table in §1.1 to §1.10 comes from one probe project, `D:\repos\deep-equals\scratch\hash\probe1` (generated families in
`Families.g.cs` from `gen.py`; leaf, entry and sequence benchmarks in `Extra.cs`; diagnostics in `Diag.cs` and
`Diag2.cs`; quality in `Quality.cs`). It references the framework and the generator of branch `perf/hash64` as
projects, so `Gen` is the real generated comparer. BenchmarkDotNet 0.15.8, in process, 8 warmup and 10 measured
iterations of 150 ms (the first run used 4 warmups of 100 ms, which left the first benchmark of some classes at
Tier0; those rows are not quoted). Payloads are the zipped build output, one per target framework:

| Payload | Contents |
|---|---|
| `p2-net10.0.zip` | the §1.1 throughput tables on x64 (`--filter '*W_*'`), §1.2 to §1.5 (`'*LeafLong*' '*Leaf128*' '*AsBytes*' '*EntrySku*' '*EntryStr*' '*Seq*'`) |
| `p1-net10.0.zip` | the §1.1 ARM64 table (same filters; shorter warmup, the N2 rows were stable to 0.02 ns) |
| `p3-net10.0.zip` | latency (`'*WL_*'`), Customer diagnostics (`'*CustDiag*'`) |
| `p4-net10.0.zip`, `p4-net8.0.zip`, `p4-net472.zip` | string diagnostics (`'*StrDiag*' '*StrLen*'`), §1.12 |
| `p5-*.zip` (probe2) | the candidate of §1.15 beside the survivors, also run on .NET 11 |

Command on the x64 nodes `dotnet Probe.dll --filter <globs>` (`.\Probe.exe` for `net472`), on ARM64 the same under
bash. Quality: `dotnet Probe.dll --quality` locally.

The mixing steps, with `S0`, `S1`, … 64-bit secrets drawn once per process from the operating system's generator:

```csharp
// The fold ("mum"): 64x64 -> 128, high half xor low half.
static ulong Mum(ulong a, ulong b) { ulong hi = Math.BigMul(a, b, out ulong lo); return hi ^ lo; }       // "BigMul"
static ulong MumX(ulong a, ulong b) => Bmi2.X64.MultiplyNoFlags(a, b) ^ (a * b);                          // "mulx"
static ulong Aval(ulong h) { h ^= h >> 37; h *= 0x165667919E3779F9; h ^= h >> 32; return h; }            // XXH3's avalanche

// "Sum", arity N (the main candidate): N words, one multiply per pair, all independent.
ulong acc = S0 + N * 0x9E3779B185EBCA87;
acc += Mum(w1 ^ S1, w2 ^ S2);
acc += Mum(w3 ^ S3, w4 ^ S4);                  // ... one line per pair, each word with its own secret
acc += Mum(wN ^ SN, S(N+1));                   // an odd last word times a secret
return (int)Aval(acc);                         // the avalanche ends in h ^= h >> 32, so the low half holds both

// Finalizer variants: none ("SumN": (int)(acc ^ (acc >> 32))), a second fold ("SumM": Mum(acc ^ S34, S35), halves
// xored), and "SumP", which adds the multiplicands to the fold as XXH3's 9-to-16-byte routine does:
//     x = w1 ^ S1; y = w2 ^ S2; acc += Mum(x, y) + RotateLeft(x, 32) + y;     so a zero multiplicand still counts.
// "Chain2" (wyhash's shape, two accumulators): a0 = Mum(w1 ^ S1, w2 ^ a0); a1 = Mum(w3 ^ S6, w4 ^ a1); ...
//     closed by Mum(a0 ^ S3, a1 ^ (S4 + N)), halves xored.
// "xxHash64": the standard algorithm over the words (four lanes and merge rounds from four words up), seed S0,
//     halves of the 64-bit result xored.

// Packing: two 32-bit words a, b travel as (uint)a | (ulong)(uint)b << 32; an odd one is zero-extended.
// 16-byte leaves (Guid, decimal) are two words read in place.
```

Measured against these in the same runs (.NET 10.0.16, Skylake-SP, all with the `BigMul` fold), and dropped:

| Object | `Sum` + avalanche | `SumM` | `SumP` | `Chain2` | `SumN` |
|---|---|---|---|---|---|
| 12 `int`, throughput | 7.85 | 9.25 | 8.73 | 8.43 | 7.15 |
| 12 `double`, throughput | 13.25 | 14.07 | 14.79 | 13.96 | 12.81 |
| 16 `long`, throughput | 17.24 | 19.08 | 19.35 | 17.07 | 17.17 |
| 12 `int`, latency | 8.91 | 11.26 | not run | 11.64 | not run |
| 12 `double`, latency | 13.73 | 20.92 | not run | 18.18 | not run |
| 16 `long`, latency | 18.25 | 23.07 | not run | 18.66 | not run |

A fold as the finalizer (`SumM`) costs 6 to 18% in throughput and 25 to 50% in latency over the avalanche; the
zero-multiplicand protection (`SumP`) costs about 11%; the chained form matches the sum in throughput and trails it in
latency, because its multiplies wait on each other; no finalization (`SumN`) saves up to 9% and fails avalanche
(§1.6).

### 1.12 .NET 8 and .NET Framework 4.8

.NET 8.0.34, Skylake-SP, throughput, one run (`p4-net8.0.zip`, `--filter '*W_*'`):

| Object | `Gen` | `X32` | BigMul | mulx | mulx, inlined | xxHash64 |
|---|---|---|---|---|---|---|
| 2 `int` | 1.81 | 1.77 | 1.81 | 2.20 | 2.20 | 3.04 |
| 3 `int` | 2.90 | 2.92 | 2.79 | 2.30 | 2.82 | 4.88 |
| 2 `long` | 4.53 | 4.50 | 1.99 | 1.62 | 1.69 | 4.30 |
| 12 `int` | 12.52 | 12.63 | 7.76 | 6.84 | 6.34 | 18.36 |
| 24 `int` | 25.42 | 25.54 | 15.52 | 13.17 | 12.99 | 24.58 |
| 12 `double` | 23.23 | 23.37 | 11.95 | 11.47 | 10.40 | 23.29 |
| 16 `long` | 30.26 | 30.08 | 17.14 | 13.66 | 13.51 | 26.15 |
| `Point3` | 12.83 | 9.19 | 4.88 | 5.23 | 4.64 | 7.62 |
| 12 mixed | 71.80 | 72.64 | 60.41 | 57.92 | 58.73 | 69.59 |
| 24 mixed | 141.5 | 146.0 | 115.1 | 111.5 | 107.2 | 125.3 |
| `Money` | 26.10 | 28.41 | 22.16 | 21.79 | 21.67 | 26.55 |
| Customer | 49.97 | 48.52 | 40.50 | 40.81 | 37.38 | 49.39 |

The numeric rows match .NET 10 to within a few percent: the two JITs compile the fold to the same instructions
(§1.14). **Customer gains 17 to 25% on .NET 8** where it lost 20% on .NET 10: .NET 8 does not put itself in the state
§1.10 describes.

.NET Framework 4.8 (4.8.4813, 64-bit RyuJIT), Broadwell, through the netstandard2.0 asset, one run (`p4-net472.zip`,
`.\Probe.exe --filter '*W_*'`). There is no widening multiply: `exact` builds the 128-bit product from four 32x32
multiplies with the carries; `wy32` is wyhash's 32-bit fold, the same four multiplies with two rotates and no carry
chain (`hh ^ rotl(hl, 32) ^ rotl(lh, 32) ^ ll`):

| Object | `Gen` | `X32` | exact | wy32 | wy32, inlined | xxHash64 |
|---|---|---|---|---|---|---|
| 2 `int` | 2.56 | 2.49 | 6.97 | 5.04 | 4.69 | 6.78 |
| 3 `int` | 4.05 | 3.73 | 7.58 | 6.68 | 6.60 | 7.85 |
| 2 `long` | 8.40 | 6.73 | 6.09 | 5.54 | 5.56 | 7.32 |
| 12 `int` | 16.78 | 16.15 | 21.28 | 17.58 | 18.68 | 23.05 |
| 24 `int` | 31.30 | 30.13 | 39.07 | 33.91 | 31.78 | 36.67 |
| 12 `double` | 37.87 | 35.66 | 36.01 | 31.44 | 30.29 | 34.13 |
| 16 `long` | 45.97 | 40.63 | 42.23 | 34.65 | 33.35 | 38.97 |
| `Point3` | 16.44 | 15.85 | 17.84 | 11.18 | 11.18 | 12.61 |
| 12 mixed | 113.7 | 110.9 | 97.8 | 87.5 | 86.1 | 94.4 |
| 24 mixed | 224.5 | 221.7 | 188.8 | 174.7 | 168.9 | 172.2 |
| `Money` | 43.19 | 49.45 | 46.51 | 59.80 | 43.53 | 44.02 |
| Customer | 88.59 | 85.06 | 75.60 | 63.23 | 62.30 | 68.67 |

**Outcome on .NET Framework: did not stick.** With four multiplies per fold the stream spends one multiply per
32-bit word against xxHash32's two, which is not enough to pay for the wider operations: narrow fields lose (2 `int`:
2 to 2.8 times slower, 12 `int`: 1.05 to 1.3), wide fields gain 15 to 30% only with the weaker `wy32` fold, and the
exact product draws. The netstandard assets keep xxHash32. (xxHash64 does better here than on .NET, as Future notes
§2.1 found; it still loses on narrow fields.) A 32-bit process is not measured.

### 1.13 Two string hashes in one method: inlined they cost three times one, called they cost two

**What.** The second diagnostic (`p4-net10.0.zip`, `--filter '*StrDiag*' '*StrLen*'`). `inlined` writes
`DeepEqualsHashCode.Hash(s)`, which the .NET 10 JIT inlines down to the Marvin loop; `called` puts the same call
behind a `[MethodImpl(NoInlining)]` helper. .NET 10.0.16, nanoseconds per call:

| Two strings of n characters, `Combine(h(a), h(b))` | one string, Skylake-SP | two inlined | two called | one string, N2 | two inlined | two called |
|---|---|---|---|---|---|---|
| n = 3 | 9.07 | 20.95 | 17.39 | 4.58 | 13.59 | 9.28 |
| n = 4 | 11.16 | 26.63 | 20.38 | 5.82 | 16.78 | 11.44 |
| n = 8 | 14.32 | 38.43 | 27.21 | 7.78 | 24.77 | 15.43 |
| n = 12 | 18.29 | 52.00 | 35.06 | 10.27 | 34.89 | 20.20 |
| n = 16 | 22.62 | 65.28 | 43.73 | 13.02 | 46.39 | 25.26 |
| n = 40 | 48.73 | 152.44 | 96.41 | 30.69 | 112.61 | 60.45 |

| Customer's fields, .NET 10.0.16 | Skylake-SP | N2 |
|---|---|---|
| `X32`, current stream | 51.75 | 25.72 |
| `Gen` | 49.96 | 27.21 |
| 64-bit fold, string word last, strings inlined | 62.69 | 48.00 |
| the same, fold inlined too | 62.59 | 47.86 |
| the same, each string hash in its own pair | 62.26 | 47.19 |
| **the same, strings called** | **46.39** | **28.99** |
| one string and the other fields, 64-bit | 31.48 | 16.90 |
| the two strings alone, `Combine`, inlined | 51.85 | 34.84 |
| the two strings alone, `Combine`, called | 35.32 | 20.14 |
| the two strings alone, xored (no stream), inlined | 46.10 | 30.32 |
| the two strings alone, xored, called | 31.71 | 18.37 |
| the same string twice, `Combine`, inlined | 51.56 | 34.45 |
| one string alone, inlined | 14.45 | 8.39 |
| one string alone, called | 14.41 | 8.36 |

**What it shows.** One string costs the same inlined or called. Two cost 1.9 to 2.0 times one when called, on both
processors and at every length, which is the two serial chains run one after the other. Inlined into one method they
cost 2.3 to 3.1 times one on Skylake-SP and 2.9 to 3.7 on the N2, and the excess grows with the length: at 40
characters it is 55 ns on Skylake-SP and 51 on the N2, more than a whole further string. The stream after the two
hashes is not involved: xoring the two hashes shows it, and hashing the same string twice shows it.

The disassembly taken inside the benchmark process (`DOTNET_JitDisasm`, same payload) shows the two inlined loops
are instruction for instruction the loop of the standalone method, with different registers and no dependency between
them: 27 instructions per eight bytes, one `dec`/`jne` at the bottom, the per-block chain `add, xor, rol, add, rol,
xor, rol, add, rol`. Nothing in the code explains a slower chain; the cause is in how the processor runs two such
loops back to back, and it is **not identified**. What is ruled out: code alignment (two architectures agree), the
stream that follows, the string contents, a dependency between the loops, a branch on a hash value. Not ruled out,
not measured: the predictor's handling of two short loops of equal trip count in one method (performance counters
are not available on these nodes).

**Consequences.**

- The §1.1 throughput loss on Customer is this effect, not the stream: with the string hashes called, the 64-bit
  Customer core is 10% faster than the current one on Skylake-SP (46.4 against 51.8) and 13% slower on the N2 (29.0
  against 25.7), where the current core, which also inlines both loops, happens to avoid the slow state.
- **It is in today's generated code**: `Combine(Hash(a), Hash(b))` over two inlined strings is exactly what a
  two-string class emits. Keeping the string hash out of line (one attribute on `DeepEqualsHashCode.Hash(string)`)
  would take a two-string hash from 52 to 35 ns on Skylake-SP and from 35 to 20 on the N2. Queued with the generated
  comparer itself on two- and eight-string classes before anything is changed.
- .NET 8 does not show it for Customer (§1.12).

**On .NET 11 the effect is gone** (revised, later run; `p4-net10.0.zip` with `Runtime = '11.0'`, Skylake-SP,
.NET 11.0.1):

| n characters | one string | two inlined | two called |
|---|---|---|---|
| 3 | 11.85 | 16.15 | 17.09 |
| 4 | 11.42 | 19.49 | 21.69 |
| 8 | 14.35 | 27.24 | 28.15 |
| 12 | 18.56 | 34.51 | 35.70 |
| 16 | 22.64 | 42.76 | 44.52 |
| 40 | 48.92 | 95.80 | 95.20 |

Two strings cost 1.9 to 2.0 times one whether inlined or called, and the inlined form is level or up to 10% ahead
at short lengths. The N2 on .NET 11.0.1 agrees (n = 3: 4.79, 9.11, 10.20; n = 12: 10.42, 20.05, 20.74; n = 40:
30.68, 60.11, 60.84), and so does **.NET 8.0.34** on Skylake-SP (`p4-net8.0.zip`; n = 3: 10.47, 18.88, 19.12;
n = 12: 18.44, 35.15, 35.91; n = 40: 48.57, 95.78, 95.40). **The slow state is .NET 10's alone**, on both
architectures. Customer's fields on .NET 11: current stream 48.57 ns, 64-bit with the strings inlined 41.30
(0.85), with the fold inlined too 38.74 (0.80), with the strings called 43.05.

**Outcome: stuck as a workaround for .NET 10.** `DeepEqualsHashCode.Hash(string)` is `NoInlining` in every asset
built for .NET 10 or earlier (commits `bb3a9e3`, `8cceaaa`); an asset built for .NET 11 leaves it to the JIT. With
the integrated stream and the generated comparer itself (`p6-net10.0.zip`, .NET 10.0.16, Skylake-SP; `called` is the
same stream by hand with the string hash behind a call, which is what the workaround makes the generated code do):

| Object | Generated, strings inlined | called | old stream, inlined | old stream, called |
|---|---|---|---|---|
| 2 strings | 48.35 | 33.12 | 48.38 | 33.22 |
| 8 strings | 133.6 | 116.8 | 141.9 | 121.8 |
| Customer | 59.05 | 41.45 | 51.68 | 52.45 |
| 12 mixed (3 strings) | 74.28 | 54.91 | 70.20 | 70.42 |
| 24 mixed (6 strings) | 109.5 | 104.3 | 136.6 | 136.1 |
| `Money` (1 string) | 20.39 | 19.13 | 22.42 | 21.96 |

One string is level; two or more gain 5 to 30%. The old stream gains on pure strings and not on Customer or the
mixed objects, where its own word order happened to avoid the slow state. The mechanism on .NET 10 stays
unidentified; since .NET 11 does not show it, it is not pursued as a runtime candidate (§1.14). The downstream
before and after of this change alone is in §1.17.

### 1.14 JIT and runtime candidates

Recorded for the owner; nothing has been filed. A candidate counts only if .NET 11.0.1 still shows it; both entries
below are measured on .NET 11.0.1. Two things that looked like candidates on .NET 10 are fixed or absent on .NET 11
and are listed after them only because they shape this repository's code.

**C. ARM64: a 64-bit constant is materialized with four instructions at every use; loading it is faster.**
Established on .NET 11.0.1, Neoverse N2 (`p5-net10.0.zip`, `Runtime = '11.0'`, `--filter '*W_Longs16*'
'*W_Ints24*'`, with `DOTNET_JitDisasm=C16`). Repro: a method that xors its arguments with many distinct
`static readonly ulong` values (Tier1 folds them to constants) against the same method reading ordinary `static
ulong` fields:

```csharp
static readonly ulong K1 = Random(), K2 = Random();   // ... 34 of them        static ulong S1, S2;   // the same values
static int HashK(ulong a, ulong b, ...) { ulong acc = K0; acc += Fold(a ^ K1, b ^ K2); ... }   // against a ^ S1, b ^ S2
```

Folded constants, .NET 11.0.1 ARM64, one pair of sixteen words (the method is 544 bytes):

```asm
movz    x8, #0xF7D4
movk    x8, #0x5526 LSL #16
movk    x8, #0x96F1 LSL #32
movk    x8, #0x13E9 LSL #48
eor     x0, x0, x8
movz    x8, #0xA24C
movk    x8, #0x486F LSL #16
movk    x8, #0x6931 LSL #32
movk    x8, #0xB164 LSL #48
eor     x1, x1, x8
umulh   x8, x0, x1
mul     x0, x0, x1
```

The same method loading its secrets (340 bytes): one address, then two secrets per instruction:

```asm
movz    x8, #0xB3E8
movk    x8, #0x22E4 LSL #16
movk    x8, #0xF111 LSL #32
ldp     x9, x10, [x8]
...
eor     x0, x0, x10
ldp     x10, x11, [x8, #0x10]
eor     x1, x1, x10
umulh   x10, x0, x1
mul     x0, x0, x1
```

| .NET 11.0.1, N2, ns per hash | constants folded | loaded |
|---|---|---|
| 16 `long` | 11.46 | 8.66 |
| 24 `int` | 9.41 | 6.85 |

and on .NET 10.0.16 the same (11.47 against 8.72, 9.41 against 6.87, 12 `double` 8.10 against 6.17). Expected: when
a method materializes many distinct 64-bit immediates that each need three or four instructions, the JIT could keep
them in a literal pool and load them (`ldr` literal, or `ldp` pairs as it already does for the statics), or leave a
folded `static readonly` as a load when folding makes the code longer. The cost here is 25 to 30% of the method.
Upstream: not searched beyond a first look. Confidence that it is real and present on .NET 11: high (two runtimes,
disassembly). That `main` has not changed it: unknown.

**D. An inlined by-value struct argument whose address is taken is copied to a fresh stack slot and read back in
pieces.** Established on .NET 11.0.1 and .NET 10.0.16, x64 (`p7-net10.0.zip`, `--filter '*MoneyDiag*'`). Repro, with
`readonly record struct MoneyR(decimal Amount, string Currency)`:

```csharp
[UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<Amount>k__BackingField")] static extern ref decimal Amt(ref MoneyR o);
static int Core(in MoneyR o) { ref decimal d = ref Amt(ref Unsafe.AsRef(in o)); return Hash(d, o.Currency); }
[MethodImpl(MethodImplOptions.AggressiveInlining)] static int ByValue(MoneyR o) => Core(in o);   // what IEqualityComparer<T>.GetHashCode(T) forces
int A() => ByValue(_field);      // copies
int B() => Core(in _field);      // reads the field where it is
```

.NET 11.0.1 x64, the start of `A` after inlining (`rcx` points at the caller's copy, which the callee owns under
the Windows x64 convention and never writes):

```asm
vxorps   xmm4, xmm4, xmm4
vmovdqa  xmmword ptr [rsp+0x30], xmm4      ; zero the new slot
mov      qword ptr [rsp+0x40], rax
vmovdqu  xmm0, xmmword ptr [rcx]           ; copy 24 bytes: 16 as a vector
vmovdqu  xmmword ptr [rsp+0x30], xmm0
mov      rdx, qword ptr [rcx+0x10]         ; and 8
mov      qword ptr [rsp+0x40], rdx
mov      ebx, dword ptr [rsp+0x38]         ; then read the decimal back out of the vector store, four bytes at a time
mov      esi, dword ptr [rsp+0x3C]
```

Expected: the reads go to `[rcx+8]`, `[rcx+0xC]`, `[rcx+0x10]` directly, as `B` does, since the argument is never
written. Nanoseconds per hash, Skylake-SP:

| Shape | .NET 10.0.16 | .NET 11.0.1 |
|---|---|---|
| by value, decimal read as 4 + 4 + 8 bytes (what the generator emits) | 12.25 | 14.15 |
| by value, decimal read as 8 + 8 bytes | 17.05 | 12.12 |
| by value, decimal copied to a local through the getter first | 11.49 | 11.63 |
| by reference, 4 + 4 + 8 | 10.43 | 11.05 |
| by reference, 8 + 8 | 10.24 | 10.91 |
| the decimal alone, by value, 4 + 4 + 8 | 2.04 | 1.92 |
| the decimal alone, by reference | 1.03 | 1.37 |
| the record struct's own `GetHashCode` | 15.81 | 16.41 |

The copy costs 1 to 3 ns of a 10 ns hash, and which read width is the slow one out of the copy flips between the
two runtimes (17.05 against 12.25 on .NET 10, 12.12 against 14.15 on .NET 11), which is what a store-forwarding
dependence on the copy's layout looks like. Upstream, found by a search and not verified beyond their titles and
summaries: [dotnet/runtime#133832](https://github.com/dotnet/runtime/issues/133832) (redundant struct-copy traffic
and initialization, with an unfavourable store-forwarding pattern in argument set-up),
[#133833](https://github.com/dotnet/runtime/pull/133833) and
[#133880](https://github.com/dotnet/runtime/pull/133880) (open pull requests on struct copies and promoted
arguments), and the long-standing [#76928](https://github.com/dotnet/runtime/issues/76928) (generalized struct
promotion). This looks like an instance of that family rather than a new finding; whether those pull requests
remove this exact copy is not checked. Confidence that it is real on .NET 11: high. Nothing in this repository
works around it: the comparer interface takes the struct by value, and the generated core already reads in place
once it has a reference.

**Absent on .NET 11, so not a candidate: two inlined string hashes.** On .NET 10 two `string.GetHashCode()` calls
inlined into one method take 2.3 to 3.7 times one where two calls take 2.0 (§1.13: about 14 cycles added to every
turn of an 11-cycle loop, on Skylake-SP and on the N2 alike, with loops that are instruction for instruction the
standalone one). On .NET 11.0.1 inlined and called are level. What changed between the two runtimes was not looked
for. Workaround in this repository for the .NET 10 and earlier assets: the string hash is kept out of line.

**Fixed in .NET 11, so not a candidate: `Math.BigMul`.** `Math.BigMul(ulong, ulong, out ulong)` on x64 in .NET 8.0.34 and 10.0.16 writes the low half through the address of the `out` local and reloads it:

```asm
lea      rcx, [rsp+0x10]
mulx     rax, r10, rax               ; high half to rax, low half to r10
mov      qword ptr [rcx], r10        ; stored through the address of the out local
mov      rcx, qword ptr [rsp+0x10]   ; and reloaded
xor      rax, rcx
```

.NET 11.0.1 compiles the same IL to `mul rdx:rax, rdx` then `xor rax, rdx` (seen locally; the change is most likely
[dotnet/runtime#117261](https://github.com/dotnet/runtime/pull/117261), not verified against the commit history).
Cost on .NET 10.0.16, Skylake-SP: one `long` hashed with the result feeding the next takes 4.79 ns through `BigMul`
and 4.26 through `Bmi2.X64.MultiplyNoFlags(a, b) ^ (a * b)`. The framework's fold therefore uses the `mulx`
spelling where BMI2 exists and the runtime is older than .NET 11, and `Math.BigMul` otherwise. ARM64 was never
affected (`umulh` and `mul`).

### 1.15 Integration on `perf/hash64`

Built from the results above; measured end to end in §1.17:

- `DeepEqualsHashCode.Combine64(ulong v1 … v32)`, generated by `eng/Generate-HashCodeCombine.ps1`. In the assets
  for .NET 5 and later it is the `Sum` stream of §1.11 with the avalanche; the fold is `mulx` and `imul` where BMI2
  exists and the runtime is older than .NET 11, `Math.BigMul` otherwise; the secrets are ordinary static fields
  (loaded, not folded in, for ARM64's sake), 34 of them, odd. In the netstandard assets the same overloads run
  xxHash32 over the two halves of each word, so .NET Framework keeps today's stream and today's speed.
- `Pack(int, int)` joins two 32-bit words; `DecimalBits` and `GuidBits` read the two words of a 16-byte leaf, a
  decimal's first word as two 32-bit reads (§1.1, the `Money` latency row).
- The emitter types each word of a member, product or entry stream as 32 or 64 bits and writes one `Combine64` call:
  a `long`, `double` or `DateTime` is one word read where it stands (no local), a `Guid` or decimal two, and 32-bit
  words pair up. One path for every asset. A small struct's comparer (§1.8) now puts 64-bit members in its stream
  directly. `Hash(long)`, `Hash(Guid)`, `Hash(decimal)` and the rest are one `Combine64`.
- Unchanged: `Combine(int…)`, `HashSpan` and `Streaming` (the ordered stream, §1.4), strings, bit blocks.

Commits on `perf/hash64`: `61eae0c` (the stream, the emitter, tests), `26fc7a6` (Implementation notes), `99268de`
(16-byte fields of an inlined struct read in place), `40ab782` (inlined up to sixteen words, see §1.16), `bb3a9e3`
and `8cceaaa` (the string hash out of line below .NET 11), `a0dbece` (notes), `a1d4f8d` (set elements finalized,
§1.19; a per-stream string rule that §1.22 withdrew), `5ae95dc` (the string hash out of line unconditionally below
.NET 11), `0bc0e97` (merge of `main`: the `net11.0` asset, the .NET 11 SDK pin, net11.0 test legs). After the merge
`dotnet test DeepEquals.SourceGenerator.slnx -c Release` under SDK 11.0.101 is green on every leg: framework tests
94 on net11.0, net10.0, net8.0 and net6.0, 87 on net5.0, 77 on netcoreapp3.1, 84 on netcoreapp2.2 and net472;
generator tests 218 on net11.0, net10.0 and net8.0; fixture tests 8 or 9 on eight runtimes. In the `net11.0` asset
the string hash is inlinable again and the fold is `Math.BigMul`; that asset has not been timed (every .NET 11
number in this section is the `net10.0` asset on the .NET 11 runtime). Tests after
`61eae0c` and again after `99268de`: `dotnet test DeepEquals.SourceGenerator.slnx -c Release`, every leg green:
framework tests 94 on net10.0, net8.0 and net6.0, 87 on net5.0, 77 on netcoreapp3.1, 84 on netcoreapp2.2 and net472;
generator tests 215 on net10.0 and net8.0; fixture tests 8 or 9 per leg on seven runtimes. Four existing assertions
were changed on purpose, because they pinned the old definition of a wide leaf's hash (`Hash(long)` as
`Combine(lo, hi)`, `Hash(decimal)` and `Hash(Guid)` as `Combine` of four words, and the text `_DeqHashCode.Combine(`
in a generated file); they now pin the new one. New tests (`Combine64Tests`): every arity against a reference written
with `BigInteger` products, under two secret sets, with zero, all-ones and secret-cancelling words; every secret
reaches the hash of every arity; word order and count matter; the quality checks of §1.6 with fixed secrets
(collisions among 2^20 structured inputs for one, two, three and five words under 200 against an expected 128;
avalanche within 0.08 for one, two, three, four and seven words from random words and from small counters; no entry
sum surviving a swap of values in 3 x 2^20 trials); and on the netstandard legs that `Combine64` is xxHash32 over
the halves.

### 1.16 The candidate as integrated, against the survivors

`probe2` (`p5-net10.0.zip`, `dotnet Probe.dll --filter '*W_*'`). `Cand` is the integrated design written by hand:
secrets loaded from static fields, the fold chosen as in §1.15, inlined up to 8 words; `CandNI` inlines only up to 3
words, `CandAI` every arity; `CandK` is `Cand` with the secrets as `static readonly` constants; `BigMul` and `mulx`
are §1.1's columns again (constants, inlined up to 3). Throughput, nanoseconds per hash.

.NET 10.0.16, Skylake-SP:

| Object | `Gen` | `X32` | BigMul | mulx | `Cand` | `CandNI` | `CandAI` | `CandK` | xxHash64 |
|---|---|---|---|---|---|---|---|---|---|
| 2 `int` | 1.79 | 1.79 | 2.55 | 2.22 | 1.26 | 1.02 | 1.33 | 2.56 | 3.19 |
| 3 `int` | 2.86 | 2.86 | 2.15 | 1.69 | 1.70 | 1.23 | 1.68 | 2.44 | 4.69 |
| 2 `long` | 4.39 | 4.40 | 1.93 | 1.61 | 0.93 | 0.92 | 1.28 | 1.34 | 3.92 |
| 12 `int` | 12.64 | 12.65 | 7.55 | 6.29 | 6.68 | 7.07 | 7.20 | 6.14 | 18.28 |
| 24 `int` | 25.58 | 25.42 | 15.88 | 14.90 | 13.41 | 13.39 | 13.96 | 15.30 | 26.22 |
| 12 `double` | 23.81 | 23.82 | 12.87 | 11.39 | 10.55 | 10.63 | 8.42 | 10.29 | 22.33 |
| 16 `long` | 30.01 | 30.12 | 17.96 | 13.57 | 14.96 | 14.96 | 13.02 | 14.35 | 25.21 |
| `Point3` | 12.95 | 6.98 | 3.31 | 3.00 | 2.07 | 2.00 | 2.00 | 2.97 | 6.09 |
| 12 mixed | 71.84 | 72.59 | 59.93 | 57.52 | 58.06 | 60.86 | 55.69 | 57.47 | 69.61 |
| 24 mixed | 139.4 | 146.8 | 115.9 | 111.2 | 112.5 | 112.6 | 106.8 | 110.9 | 125.3 |
| `Money` | 25.79 | 23.58 | 21.23 | 21.05 | 21.06 | 20.96 | 20.82 | 20.82 | 25.92 |
| Customer | 50.00 | 52.93 | 64.08 | 58.34 | 58.95 | 58.98 | 58.85 | 60.09 | 71.32 |
| 2 strings | 52.27 | 56.01 | 52.40 | 53.08 | 52.33 | 52.44 | 52.39 | 52.36 | 54.89 |
| 8 strings | 144.7 | 145.3 | 144.0 | 142.5 | 145.5 | 142.9 | 142.9 | 141.8 | 149.9 |

.NET 11.0.1 (the same `net10.0` build), Broadwell (requested for a Skylake node; the task landed here). `Gen` for
Customer was the first benchmark of the run and was still tiering up (126 ns); it is left out:

| Object | `Gen` | `X32` | BigMul | mulx | `Cand` | `CandNI` | `CandAI` | `CandK` | xxHash64 |
|---|---|---|---|---|---|---|---|---|---|
| 2 `int` | 2.27 | 2.38 | 2.67 | 2.73 | 2.08 | 2.20 | 1.95 | 2.34 | 4.04 |
| 3 `int` | 3.91 | 3.74 | 2.63 | 2.59 | 1.89 | 1.70 | 1.72 | 2.22 | 5.98 |
| 2 `long` | 5.31 | 5.30 | 1.85 | 2.38 | 1.49 | 1.59 | 1.54 | 1.88 | 5.73 |
| 12 `int` | 13.91 | 15.04 | 8.90 | 8.64 | 10.29 | 7.61 | 10.48 | 7.79 | 20.63 |
| 24 `int` | 31.13 | 30.33 | 16.46 | 16.34 | 14.56 | 14.59 | 18.72 | 17.07 | 32.24 |
| 12 `double` | 25.52 | 26.98 | 12.54 | 12.51 | 10.97 | 11.32 | 13.56 | 12.42 | 28.16 |
| 16 `long` | 33.43 | 33.36 | 16.27 | 16.72 | 14.64 | 14.34 | 13.75 | 16.15 | 33.91 |
| `Point3` | 14.80 | 8.11 | 3.81 | 3.78 | 2.62 | 2.39 | 3.59 | 3.71 | 7.31 |
| 12 mixed | 85.99 | 79.37 | 66.86 | 67.83 | 65.44 | 65.40 | 69.75 | 71.84 | 80.38 |
| 24 mixed | 158.3 | 168.0 | 130.4 | 127.9 | 129.3 | 127.1 | 119.9 | 129.2 | 149.8 |
| `Money` | 30.57 | 27.29 | 23.68 | 24.49 | 23.89 | 24.12 | 23.77 | 24.41 | 28.87 |
| Customer | | 58.78 | 49.90 | 48.12 | 48.37 | 48.96 | 46.44 | 46.93 | 58.25 |
| 2 strings | 41.14 | 41.77 | 40.79 | 41.28 | 40.07 | 40.45 | 39.99 | 42.72 | 45.48 |
| 8 strings | 159.3 | 155.4 | 152.2 | 153.7 | 144.7 | 141.4 | 146.4 | 144.8 | 152.1 |

.NET 10.0.16, Neoverse N2 (numeric shapes only; ARM64 time is short):

| Object | `Gen` | `X32` | BigMul (constants) | `Cand` | `CandNI` | `CandAI` | `CandK` | xxHash64 |
|---|---|---|---|---|---|---|---|---|
| 2 `int` | 0.64 | 0.60 | 0.89 | 1.04 | 1.05 | 1.02 | 0.89 | 1.62 |
| 3 `int` | 1.03 | 1.03 | 1.16 | 1.11 | 1.20 | 1.17 | 1.07 | 2.67 |
| 2 `long` | 2.30 | 2.35 | 1.01 | 0.97 | 0.94 | 0.94 | 0.90 | 2.30 |
| 12 `int` | 4.95 | 4.75 | 4.56 | 3.18 | 3.58 | 3.24 | 4.09 | 9.09 |
| 24 `int` | 10.18 | 10.24 | 9.36 | 6.87 | 6.86 | 5.84 | 9.41 | 10.96 |
| 12 `double` | 9.88 | 9.99 | 8.09 | 6.17 | 6.18 | 5.21 | 8.10 | 9.57 |
| 16 `long` | 12.34 | 12.46 | 11.47 | 8.72 | 8.56 | 7.86 | 11.47 | 11.43 |
| `Point3` | 5.12 | 3.28 | 2.21 | 1.81 | 1.71 | 1.73 | 2.30 | 3.52 |

**What these settle.**

- **Loaded secrets are at least as good as folded constants on x64 too**, and better for the smallest shapes on
  Skylake-SP (2 `int`: 1.26 against 2.56 ns; 2 `long`: 0.93 against 1.34; `Point3`: 2.07 against 2.97): a 64-bit
  immediate is a ten-byte instruction and a second micro-op before it can be xored, where a load folds into the xor.
  On the N2 loading wins from 12 words up (16 `long`: 8.72 against 11.47) and is level below. The integrated design
  loads them, which also keeps the secrets settable for tests.
- **.NET 11 does not need the `mulx` spelling**: `BigMul` and `mulx` are level there (16 `long`: 16.27 and 16.72;
  12 `double`: 12.54 and 12.51), where on .NET 10 `mulx` leads by 10 to 25%. `Cand` picks `Math.BigMul` on .NET 11
  and stays ahead of both, by loading its secrets.
- **Customer on .NET 11: every 64-bit variant is faster than the current stream** (48.4 against 58.8 ns, 0.82),
  and two strings take 41 ns against 52 on .NET 10 on a slower processor. The slow state of §1.13 does not show in
  this run on .NET 11; its own diagnostic on .NET 11 is queued.
- **Two strings in the generated comparer on .NET 10 are in the slow state**: 52.3 ns for two 12-character strings
  where two called hashes take 35 (§1.13), while eight strings take 144.7, 18 ns each, the cost of one alone. No
  stream changes either figure.
- **How far to inline is not settled.** Inlining 12 and 16 words instead of calling with the words on the stack
  gains 13 to 20% on Skylake-SP (.NET 10) and 10 to 15% on the N2 (.NET 10 and .NET 11: 16 `long` 7.81 against
  8.66, 24 `int` 5.85 against 6.85 on .NET 11). On the Broadwell node a repeat (`p5-net10.0.zip`,
  `--filter '*W_Doubles12*' '*W_Ints24*' '*W_Longs16*' '*W_Ints12*'`, both runtimes in turn) gives, for inlined up
  to 8 words / up to 3 / every arity:

  | Broadwell | .NET 10.0.16 | .NET 11.0.1 |
  |---|---|---|
  | 12 `int` (6 words) | 9.48 / 9.20 / 9.59 | 10.37 / 7.77 / 10.30 |
  | 24 `int` (12 words) | 16.11 / 15.67 / 17.10 | 15.12 / 14.81 / 18.65 |
  | 12 `double` (12 words) | 12.74 / 12.82 / 12.33 | 10.96 / 11.20 / 13.55 |
  | 16 `long` (16 words) | 17.41 / 17.13 / 15.18 | 15.29 / 16.10 / 13.97 |

  On .NET 10 Broadwell is indifferent. On .NET 11 Broadwell the inlined fold is 23 to 33% slower for 6 and 12 packed
  or double words in both runs and 9% faster for 16 longs; the inlined .NET 11 code is three `mul rdx:rax` with the
  words computed up front and nothing visibly wrong (229 bytes for 12 `int`), so the reason is not known and it has
  not been run on a Skylake node on .NET 11. The branch inlines up to 16 words (and the JIT inlines hot calls on
  profile whatever the attribute says, as the integrated build below shows); **unresolved**, and the downstream suite on .NET 11 (§1.18) is
  the check that matters.
- xxHash64 remains slower than or level with xxHash32 on all three, .NET 11 included.

**The integrated build measured the same way** (`p6-net10.0.zip`: the probe rebuilt on commit `99268de`, so `Gen` is
now the generated comparer on the new stream and `X32` is the old stream by hand). .NET 10.0.16, Skylake-SP,
throughput: 2 `int` 1.02 against 1.64 (old); 3 `int` 1.68 against 2.85; 2 `long` 1.22 against 4.40; 12 `int` 6.68
against 12.61; 24 `int` 13.92 against 27.53; 12 `double` 8.40 against 23.82; 16 `long` 12.69 against 29.85; `Point3`
1.96 against 6.75 (12.95 through the old comparer); 24 mixed 109.5 against 136.6. The generated code reaches the
best hand-written column on every numeric row; on 12 and 16 words it matches the fully inlined column although the
build inlined only up to 8, because the JIT inlines the hot call on profile. Rows with strings are in §1.13.

**Latency on ARM64** (`p6-net10.0.zip`, `--filter '*WL_Pair2*' '*WL_Ints3*' '*WL_Longs2*' '*WL_Ints12*'
'*WL_Point3*' '*WL_Customer*' '*WL_Longs16*'`), nanoseconds per hash with each hash feeding the next, .NET 10.0.16,
Neoverse N2:

| Object | old stream (`X32`) | generated, new stream | `Cand` | `CandAI` | `CandK` |
|---|---|---|---|---|---|
| 2 `int` | 4.96 | 4.18 | 4.16 | 4.16 | 4.14 |
| 3 `int` | 6.13 | 4.18 | 4.16 | 4.16 | 4.15 |
| 2 `long` | 6.60 | 3.85 | 3.85 | 3.85 | 3.87 |
| 12 `int` | 7.31 | 5.14 | 5.14 | 5.14 | 4.98 |
| 16 `long` | 17.86 | 7.02 | 10.49 | 9.26 | 13.69 |
| `Point3` | 11.90 | 7.29 | 7.26 | 7.26 | 7.14 |
| Customer | 27.07 | 22.03 | 23.91 | 22.38 | 26.00 |

So the two-`int` and three-`int` streams that lose throughput on the N2 (0.60 → 1.04 ns and 1.03 → 1.11, at the
harness's floor) gain latency (4.96 → 4.18 and 6.13 → 4.18): the time from the fields to the hash is what a
dictionary lookup waits for. One path for every shape is kept.

### 1.17 End to end: the downstream scenario suite, before and after

**What.** The repository's own benchmark, `EqualityBenchmarks`, `GetHashCode` category: the generated comparer
against the hand-written or record hash, over the shared scenarios, consuming the packed packages. `before` is
commit `2860971` (`main` when the branch was cut), `after` is `61eae0c`. Both builds are in one payload and run one
after the other in one task on one node (`ds1-net10.0.zip`; x64: `Push-Location before; dotnet
DeepEquals.Benchmarks.dll --filter '*EqualityBenchmarks*GetHashCode*'`, then the same in `after`). The suite's own
configuration: `ShortRun`, in process, 3 warmup and 3 measured iterations, so a difference under about 10% in one run
is not resolved. Nanoseconds: hand-written, then generated, then their ratio (below 1 the generated hash is faster).

.NET 10.0.16, Skylake-SP, one run:

| Scenario | Before: hand-written / generated (ratio) | After: hand-written / generated (ratio) |
|---|---|---|
| Customer (wide leaves) | 49.5 / 61.3 (1.24) | 49.6 / 54.5 (1.10) |
| Order (lists, maps, set, hierarchy) | 684.9 / 1,007.2 (1.47) | 707.4 / 706.9 (1.00) |
| `IReadOnlyList<OrderLine>` x100 | 2,140.7 / 3,262.5 (1.52) | 2,173.6 / 2,134.0 (0.98) |
| `Dictionary<string, decimal>` x100 | 1,482.9 / 1,841.2 (1.24) | 1,652.2 / 1,430.9 (0.87) |
| `Dictionary<SkuId, int>` x100 | 257.1 / 456.2 (1.77) | 256.3 / 387.0 (1.51) |
| Payload (object dispatch) | 153.1 / 216.2 (1.41) | 152.6 / 196.1 (1.29) |
| Shape (hierarchy dispatch) | 19.7 / 20.5 (1.04) | 18.3 / 16.7 (0.91) |
| record Invoice | 59.2 / 65.0 (1.10) | 59.1 / 60.7 (1.03) |
| record Person | 62.0 / 64.7 (1.04) | 62.2 / 54.2 (0.87) |
| `record struct Money` | 8.0 / 14.4 (1.80) | 8.0 / 13.5 (1.68) |
| `record struct Point3` | 6.7 / 13.7 (2.05) | 6.2 / 3.0 (0.49) |
| `double[]` x1000 (bit block) | 2,027.6 / 336.6 (0.17) | 2,029.0 / 336.8 (0.17) |
| `Point3[]` x1000 (bit-block struct) | 4,640.7 / 990.2 (0.21) | 4,811.5 / 1,002.3 (0.21) |
| TreeNode x585, Graph | 3,168.6 / 52.9 (0.02) | 3,146.3 / 52.3 (0.02) |
| TreeNode x585, Path | 3,154.1 / 54.2 (0.02) | 3,138.0 / 52.4 (0.02) |
| TreeNode x585, Tree | 3,157.5 / 10,508.3 (3.33) | 3,192.1 / 10,161.3 (3.18) |

.NET 10.0.16, Neoverse N2, one run:

| Scenario | Before | After |
|---|---|---|
| Customer (wide leaves) | 29.6 / 33.2 (1.12) | 28.7 / 31.9 (1.11) |
| Order (lists, maps, set, hierarchy) | 379.7 / 519.6 (1.37) | 373.7 / 425.4 (1.14) |
| `IReadOnlyList<OrderLine>` x100 | 1,251.8 / 1,524.7 (1.22) | 1,252.5 / 1,198.3 (0.96) |
| `Dictionary<string, decimal>` x100 | 815.2 / 1,062.8 (1.30) | 814.7 / 902.1 (1.11) |
| `Dictionary<SkuId, int>` x100 | 104.3 / 249.2 (2.39) | 104.3 / 262.9 (2.52) |
| Payload (object dispatch) | 91.4 / 132.2 (1.45) | 91.3 / 126.8 (1.39) |
| Shape (hierarchy dispatch) | 12.9 / 11.9 (0.92) | 13.0 / 10.4 (0.80) |
| record Invoice | 36.5 / 37.9 (1.04) | 36.8 / 37.7 (1.02) |
| record Person | 37.2 / 35.3 (0.95) | 37.3 / 31.6 (0.85) |
| `record struct Money` | 4.2 / 7.4 (1.77) | 4.0 / 6.7 (1.69) |
| `record struct Point3` | 2.5 / 6.1 (2.48) | 2.4 / 2.5 (1.03) |
| `double[]` x1000 (bit block) | 1,141.4 / 648.9 (0.57) | 1,141.2 / 650.4 (0.57) |
| `Point3[]` x1000 (bit-block struct) | 2,744.1 / 1,927.7 (0.70) | 2,743.2 / 1,929.1 (0.70) |
| TreeNode x585, Graph | 2,172.2 / 25.0 (0.01) | 2,165.5 / 28.3 (0.01) |
| TreeNode x585, Path | 2,169.7 / 25.0 (0.01) | 2,164.7 / 28.4 (0.01) |
| TreeNode x585, Tree | 2,165.4 / 7,399.2 (3.42) | 2,166.4 / 7,416.4 (3.42) |

**What moved, and why.**

- **The scenarios made of decimals, 64-bit leaves and entries**: `IReadOnlyList<OrderLine>` (two decimals, a
  `DateTimeOffset`, an int, a string and a `SkuId` per line: 15 words of 32 bits before, 8 of 64 now) 3,262 → 2,134 ns
  on Skylake-SP and 1,525 → 1,198 on the N2, from 1.52 and 1.22 of the hand-written hash to 0.98 and 0.96; Order
  1.47 → 1.00 and 1.37 → 1.14; `Dictionary<string, decimal>` 1.24 → 0.87 and 1.30 → 1.11.
- **`record struct Point3`** 13.7 → 3.0 ns on Skylake-SP (2.05 → 0.49 of the record's own hash) and 6.1 → 2.5 on the
  N2 (2.48 → 1.03): three doubles as three words of one stream, where the comparer used to finish a hash per double
  and then hash the three (§1.8).
- **Customer** 61.3 → 54.5 on Skylake-SP (1.24 → 1.10) and level on the N2: its two string hashes are most of it.
- **`Dictionary<SkuId, int>`** 456 → 387 on Skylake-SP (1.77 → 1.51) and 249 → 263 on the N2 (2.39 → 2.52): one
  fold and an avalanche per entry against two rounds and a finalization. On the N2 that is 5% slower in this run,
  the same direction as the two-`int` row of §1.16 (0.60 → 1.04 ns): three loads and three multiplies against six
  multiplies on a core with two multiply ports. One run; if it repeats, an entry or stream of two 32-bit words could
  stay on `Combine(int, int)` on ARM64, at the price of a second path.
- **Unmoved, as expected**: bit blocks (XxHash3), trees under Graph and Path (one level), Tree (dominated by the
  walk).
- **Still above 1 after**: `Money` 1.68 (13.5 against 8.0 ns; a decimal, a three-character string and the call),
  `Dictionary<SkuId, int>` 1.51 and 2.52, Payload 1.29 and 1.39 (the dispatch chain of Future notes §2.7), Customer
  1.10, Order on the N2 1.14, Tree 3.2 to 3.4.

**Outcome: stuck on .NET 10, x64 and ARM64**; §1.18 repeats it and adds .NET 11.

### 1.18 The downstream suite again: a second run, .NET 11, and the string change

**What.** One payload with three builds, run in turn in one task (`ds2-net10.0.zip`; `before` = `2860971`, `after` =
`61eae0c` as in §1.17, `after2` = `bb3a9e3`: the fold inlined up to 16 words, 16-byte fields of an inlined struct in
place, and **every** string hash behind a call). Generated nanoseconds and, in brackets, the ratio to the
hand-written hash of the same run.

.NET 10.0.16, Skylake-SP (a different node from §1.17):

| Scenario | before | after | after2 |
|---|---|---|---|
| Customer (wide leaves) | 60.0 (1.23) | 53.7 (1.10) | 50.7 (1.03) |
| Order | 985.4 (1.37) | 693.2 (1.03) | 732.6 (1.04) |
| `IReadOnlyList<OrderLine>` x100 | 3,191.2 (1.50) | 2,083.3 (0.97) | 2,201.4 (1.06) |
| `Dictionary<string, decimal>` x100 | 1,794.6 (1.18) | 1,394.9 (0.96) | 1,450.8 (0.93) |
| `Dictionary<SkuId, int>` x100 | 447.4 (1.78) | 378.3 (1.51) | 452.5 (1.81) |
| Payload | 208.0 (1.40) | 193.9 (1.25) | 192.1 (1.25) |
| Shape | 20.3 (1.14) | 15.7 (0.93) | 17.4 (0.95) |
| record Invoice | 64.1 (1.09) | 56.5 (1.04) | 52.9 (0.89) |
| record Person | 64.1 (1.04) | 52.6 (0.91) | 54.0 (0.87) |
| `record struct Money` | 14.1 (1.78) | 11.7 (1.59) | 13.6 (1.70) |
| `record struct Point3` | 13.5 (2.33) | 3.4 (0.53) | 3.1 (0.53) |

.NET 11.0.1 (the same `net10.0` builds), Skylake-SP:

| Scenario | before | after | after2 |
|---|---|---|---|
| Customer (wide leaves) | 61.7 (1.22) | 50.4 (1.02) | 51.3 (1.04) |
| Order | 987.8 (1.38) | 725.1 (1.01) | 757.3 (1.07) |
| `IReadOnlyList<OrderLine>` x100 | 3,213.8 (1.43) | 2,212.1 (1.00) | 2,254.4 (1.03) |
| `Dictionary<string, decimal>` x100 | 1,847.9 (1.30) | 1,400.5 (0.97) | 1,451.7 (1.01) |
| `Dictionary<SkuId, int>` x100 | 463.1 (1.81) | 406.7 (1.58) | 408.7 (1.60) |
| Payload | 228.6 (1.43) | 187.5 (1.14) | 196.1 (1.19) |
| Shape | 21.1 (1.13) | 16.9 (0.89) | 17.0 (0.93) |
| record Invoice | 62.8 (1.06) | 52.7 (0.88) | 56.2 (0.96) |
| record Person | 66.4 (1.06) | 55.0 (0.86) | 57.5 (0.88) |
| `record struct Money` | 14.2 (1.55) | 12.7 (1.41) | 12.7 (1.41) |
| `record struct Point3` | 14.8 (2.24) | 4.5 (0.57) | 3.0 (0.46) |

.NET 10.0.16, Neoverse N2 (`before` and `after2` only, for time; `after` is the §1.17 run):

| Scenario | before | after (§1.17) | after2 |
|---|---|---|---|
| Customer (wide leaves) | 33.3 (1.12) | 31.9 (1.11) | 31.4 (1.06) |
| Order | 520.6 (1.39) | 425.4 (1.14) | 452.5 (1.20) |
| `IReadOnlyList<OrderLine>` x100 | 1,525.1 (1.22) | 1,198.3 (0.96) | 1,289.9 (1.03) |
| `Dictionary<string, decimal>` x100 | 1,062.8 (1.31) | 902.1 (1.11) | 931.0 (1.14) |
| `Dictionary<SkuId, int>` x100 | 249.4 (2.39) | 262.9 (2.52) | 262.7 (2.52) |
| Payload | 131.8 (1.45) | 126.8 (1.39) | 130.4 (1.43) |
| Shape | 11.9 (0.93) | 10.4 (0.80) | 10.7 (0.84) |
| record Invoice | 38.1 (1.05) | 37.7 (1.02) | 31.5 (0.86) |
| record Person | 35.0 (0.95) | 31.6 (0.85) | 33.3 (0.89) |
| `record struct Money` | 7.5 (1.86) | 6.7 (1.69) | 7.4 (1.85) |
| `record struct Point3` | 6.1 (2.45) | 2.5 (1.03) | 2.6 (1.06) |

Bit blocks and trees are unchanged in every run and left out.

**What these settle.**

- **The stream change repeats.** `before` → `after` on a second Skylake node matches §1.17 row for row (Customer
  1.23 → 1.10, Order 1.37 → 1.03, the `OrderLine` list 1.50 → 0.97, `Point3` 2.33 → 0.53), and **.NET 11 shows the
  same gains** (1.22 → 1.02, 1.38 → 1.01, 1.43 → 1.00, 2.24 → 0.57): on .NET 11 Customer reaches the hand-written
  hash without any change to the strings.
- **Calling every string hash was the wrong granularity.** On .NET 10 it helps the objects with several strings
  (Customer 53.7 → 50.7, Invoice 56.5 → 52.9, and on the N2 Invoice 37.7 → 31.5) and costs the objects with one
  about a nanosecond per call: the `OrderLine` list 2,083 → 2,201 ns for 100 lines (N2: 1,198 → 1,290), `Money`
  11.7 → 13.6, Order 693 → 733. On .NET 11, which has no slow state to avoid, it is a small loss throughout (Order
  725 → 757, Invoice 52.7 → 56.2). The branch then called out of line **only in a stream that hashes two or more
  strings** (commit `a1d4f8d`, measured in §1.20) and §1.22 withdrew that in turn.
- **`Dictionary<SkuId, int>` is not resolved.** 447 → 378 → 452 ns across three builds whose entry code is identical
  between the last two, on one node, and 463 → 407 → 409 on .NET 11; on the N2 it is 249 → 263 in both runs. The
  x64 figure moves with code layout by as much as the change is worth; the N2 figure is a repeatable 5% loss.
- **`Money` stays near 1.6 to 1.8**: the by-value copy of §1.14 D and the three-character string's hash.

### 1.19 Sets of single-word elements summed raw words: fixed

**What.** Reported by the SIMD sweep and present on this branch too: a set whose element hash is one 32-bit word
(`HashSet<int>`, a set of enums, of `char`, of `int?`, of boxed ints behind `object`) added the raw word to the sum,
because `EntryHash` returned the single word as the entry hash. `{1, 4}` and `{2, 3}` then hash alike under every
seed, which is exactly what Future notes §2.7 keeps the per-entry finalization to prevent. On `perf/hash64` (commit
`a1d4f8d`) such an element now goes through the stream, `Combine64(Pack(e))`, like every other entry. Two cases stay
raw on purpose: a string element, whose hash is already seeded per process, and the matching fingerprint, which is
sorted and compared but never summed into a hash. Test: `HashStreamTests.Sets_of_single_word_elements_do_not_sum_raw_words`
(200 pairs `{i, i + 3}` against `{i + 1, i + 2}` for `int`, `int?` and boxed `int`, 20 for `char`, and enum sets;
at most one chance collision allowed, since the seed is per process).

**What the finalization costs** (`p8-net10.0.zip`, `dotnet Probe.dll --filter '*SetBench*'`; the probe is rebuilt on
`a1d4f8d`, so `generated` is the fixed comparer). Whole-set hash, nanoseconds:

| | .NET 10.0.16, Skylake-SP | .NET 11.0.1, Skylake-SP | .NET 10.0.16, N2 |
|---|---|---|---|
| `HashSet<int>` x100, raw sum (the defect) | 152.7 | 149.5 | 89.6 |
| `HashSet<int>` x100, generated: `Combine64(Pack(e))` per element | 349.5 | 411.8 | 251.0 |
| the same by hand | 347.3 | 405.7 | 250.2 |
| `HashSet<int>` x100, xxHash32 `Combine(e)` per element | 373.4 | 365.9 | 221.0 |
| `HashSet<Colour>` x5 (an enum), raw sum | 8.9 | 8.7 | 5.1 |
| `HashSet<Colour>` x5, generated | 22.4 | 22.8 | 15.5 |

The finalization costs 2.0 to 2.6 ns per element on Skylake-SP and 1.6 ns on the N2: a set of 100 ints goes from 150
to 350 or 410 ns, and from 90 to 250 on the N2. That is the price of not colliding by construction, and it is paid
only by sets whose elements are a single unseeded word. For this one-word case the old xxHash32 round is level with
the fold: 7% slower on .NET 10 x64, 10% faster on .NET 11 x64 and 12% faster on the N2 (one `mul`-pair and an
avalanche with three loaded secrets against four 32-bit multiplies by immediates). The branch uses the fold, for one
path; the same trade shows on `Dictionary<SkuId, int>` on the N2 (§1.18), and §1.21 compares a third option.

**Outcome: fixed (a defect against the stated design), at a measured cost.**

### 1.20 `DateTimeOffset` sequences, and the final build on the string shapes

**`DateTimeOffset[]`.** The SIMD sweep found its hash 6 to 8 times a hand loop, because each element finished three
hashes: `Combine(Hash(Ticks), Hash(Offset.Ticks))`. On this branch the element hash is one stream of two 64-bit
words, `Combine64(Ticks, Offset.Ticks)`, which the stream change gave for nothing (commit `61eae0c`). 100 elements
behind `IReadOnlyList<DateTimeOffset>`, nanoseconds (`p8-net10.0.zip`, `--filter '*SetBench*'`; `hand loop` is
`h * -1521134295 + e.GetHashCode()`):

| | .NET 10.0.16, Skylake-SP | .NET 11.0.1, Skylake-SP | .NET 10.0.16, N2 |
|---|---|---|---|
| before: three hashes per element | 1,452.4 | 1,429.7 | 763.9 |
| generated now: one fold per element | 434.3 | 400.8 | 247.8 |
| hand loop | 151.6 | 149.6 | 53.4 |

3.1 to 3.6 times faster than before; still 2.7 to 2.9 times the hand loop on x64 and 4.6 on the N2, which is one
seeded fold and avalanche per element feeding one xxHash32 round against the runtime's xor of two words. **Stuck.**

**The final build on shapes with strings** (same payload, `--filter '*W_Texts2*' '*W_Customer*' '*W_Mixed12*'
'*W_Money*'`; `generated` is `a1d4f8d`, which calls the string hash out of line only where a stream has two or
more strings). Throughput, nanoseconds per hash:

| Object | old stream by hand | new stream, strings inlined | new stream, strings called | generated (`a1d4f8d`) |
|---|---|---|---|---|
| .NET 10.0.16, Skylake-SP: 2 strings | 51.97 | 52.36 | 35.00 | 34.97 |
| Customer | 52.75 | 58.71 | 41.51 | 39.76 |
| 12 mixed (3 strings) | 71.79 | 58.00 | 58.06 | 57.73 |
| `Money` (1 string) | 23.59 | 21.61 | 20.94 | 21.54 |
| .NET 11.0.1, Skylake-SP: 2 strings | 35.55 | 33.35 | 35.56 | 34.74 |
| Customer | 52.13 | 40.09 | 41.47 | 39.28 |
| 12 mixed (3 strings) | 71.58 | 55.56 | 56.99 | 56.13 |
| `Money` (1 string) | 23.19 | 19.81 | 20.29 | 23.82 |
| .NET 10.0.16, N2: Customer | 25.58 | 43.75 | 24.84 | 23.67 |

With the selection in place the generated Customer hash is 0.75 of the old stream on Skylake-SP on both runtimes
(39.8 and 39.3 against 52.8 and 52.1 ns) and 0.93 on the N2, where the inlined form had been 1.7; two strings alone
take 35 ns on .NET 10 as on .NET 11. `Money` on .NET 11 is 4 ns slower generated than by hand in this run and level
on .NET 10; the by-value copy of §1.14 D is in that path and its cost moves between builds, so it is not chased
further here.

### 1.21 The multilinear mixer of §3 beside the fold

**What.** The System.HashCode study (§3) found a multilinear mixer, `ML`, ahead of its multiply-folds: every 32-bit
value times the odd 64-bit secret of its position, summed modulo 2^64, then `acc ^= acc >> 32` and the high half of
`acc * K`. It was measured there on 32-bit values and a different call shape, so it is put here beside the
integrated stream on this section's shapes (`probe2`, `p9-net10.0.zip`; filters in `p9-filters.txt` beside it).
Two forms, both with loaded secrets and inlined up to 8 words like `Cand`:

```csharp
// "ML": a 64-bit word enters as its two 32-bit halves, each with its own secret: two multiplies per word.
ulong acc = S0 + N;
acc += (ulong)(uint)w1 * S1 + (w1 >> 32) * S2;      // ... per word
acc ^= acc >> 32; return (int)((acc * 0x9E3779B97F4A7C15) >> 32);

// "MLW": the word multiplied whole, one multiply per word.
acc += w1 * S1;
```

**Quality first** (`dotnet Probe.dll --quality`, this process's secrets; the fold is the integrated stream):

| | fold | `ML` | `MLW` |
|---|---|---|---|
| avalanche, random words / small counters (ideal about 0.03) | 0.031 / 0.031 | 0.030 / 0.033 | 0.495 / 0.495 |
| collisions in 2^20 structured inputs (about 128 expected) | 105 to 150 | 111 to 142 | 0 to 143, and 0 on high-bit counters |
| of 4,096 two-word inputs, hash unchanged after flipping bit 63 of both words | 0 | 0 | 4,096 |
| `(x, y)` against `(-x, -y)` for 4,096 pairs of doubles | 0 | 0 | 4,096 |
| as an entry hash of two 32-bit words: sums surviving a swap of values, of 2^24 trials (small / one bit apart / random) | 0 / 0 / 0 | 0 / 1,566 / 0 | not run |

- **`MLW` is not usable on 64-bit words.** With odd secrets, adding 2^63 to two words adds `2^63 * (s1 + s2)`,
  which is 0 modulo 2^64: two doubles with both signs flipped, or two longs each moved by 2^63, collide under
  every seed. A multilinear sum is sound only when its inputs are narrower than its accumulator, so a 64-bit word
  must enter as two 32-bit halves, which is two multiplies per word.
- **`ML` passes everything a member stream needs, and fails as an entry hash.** Its sum is linear in its inputs and
  one xor-shift and one multiply do not hide that from a sum of entries: swapping the values of two keys one bit
  apart leaves the sum of the two entry hashes unchanged 1,566 times in 2^24, against 0 for the fold with its
  avalanche and for xxHash32. Future notes §2.7 requires exactly that property of an entry hash.

**Timing.** Nanoseconds per hash; `generated` is the integrated fold (the comparer of commit `a1d4f8d`), `old` the
xxHash32 stream by hand.

.NET 11.0.1, Skylake-SP:

| Object | latency: old | generated | `ML` | throughput: old | generated | `ML` |
|---|---|---|---|---|---|---|
| 2 `int` | 11.14 | 6.38 | 5.22 | 1.79 | 0.99 | 0.81 |
| 3 `int` | 13.13 | 6.51 | 6.08 | 2.86 | 1.27 | 1.40 |
| 2 `long` | 12.69 | 6.38 | 6.07 | 4.46 | 0.91 | 1.23 |
| `Point3` | 21.52 | 11.31 | 11.58 | 6.91 | 1.64 | 2.01 |
| 12 `int` | 15.79 | 7.56 | 11.03 | 12.66 | 7.00 | 7.72 |
| 24 `int` | 27.77 | 11.81 | 22.42 | 25.56 | 14.46 | 20.81 |
| 12 `double` | 27.87 | 12.43 | 17.62 | 23.80 | 10.08 | 16.89 |
| 16 `long` | 32.78 | 10.75 | 27.11 | 30.15 | 12.35 | 22.39 |

.NET 11.0.1, Neoverse N2:

| Object | latency: old | generated | `ML` | throughput: old | generated | `ML` |
|---|---|---|---|---|---|---|
| 2 `int` | 4.96 | 4.18 | 2.94 | 0.62 | 0.74 | 0.24 |
| 3 `int` | 6.13 | 4.18 | 3.60 | 1.00 | 0.83 | 0.82 |
| 2 `long` | 6.60 | 3.85 | 3.21 | 2.28 | 0.64 | 0.65 |
| `Point3` | 11.91 | 7.28 | 6.79 | 3.40 | 1.53 | 1.14 |
| 12 `int` | 7.31 | 5.01 | 6.16 | 4.73 | 3.05 | 3.07 |
| 24 `int` | 15.07 | 6.38 | 10.00 | 10.40 | 5.79 | 8.32 |
| 12 `double` | 13.90 | 7.48 | 10.64 | 9.97 | 5.05 | 8.19 |
| 16 `long` | 17.86 | 7.02 | 13.85 | 12.90 | 6.97 | 13.21 |

.NET 10.0.16, Broadwell, latency only (the throughput classes did not run in that task): 2 `int` 11.89 / 7.25 /
5.58 (old / generated / `ML`); 3 `int` 14.33 / 7.00 / 6.59; 2 `long` 13.88 / 7.16 / 6.71; 12 `int` 17.75 / 8.37 /
11.48; 24 `int` 33.01 / 14.71 / 22.53; 12 `double` 31.64 / 13.32 / 20.97; 16 `long` 37.65 / 13.61 / 27.90.

The entry hash of `Dictionary<SkuId, int>` x100, whole dictionary, nanoseconds (`polynomial` is the hand-written
floor):

| | old | generated (fold) | `ML` entry | polynomial |
|---|---|---|---|---|
| .NET 11.0.1, Skylake-SP | 456.8 | 405.0 | 334.6 | 186.8 |
| .NET 10.0.16, Broadwell | 557.6 | 461.1 | 323.4 | 210.8 |
| .NET 11.0.1, N2 | 249.8 | 267.6 | 197.1 | 102.5 |

.NET Framework 4.8 (64-bit), Broadwell, throughput (`p9-net472.zip`, `.\Probe.exe --filter '*W_Pair2*' '*W_Ints*'
'*W_Longs*' '*W_Doubles12*' '*W_Point3*'`). `generated` here is the netstandard2.0 asset, whose `Combine64` is
xxHash32 over the halves:

| Object | old | generated | `ML` | fold, exact four-multiply product |
|---|---|---|---|---|
| 2 `int` | 2.62 | 5.11 | 4.00 | 7.10 |
| 3 `int` | 3.69 | 8.37 | 4.14 | 7.69 |
| 2 `long` | 7.54 | 6.38 | 3.78 | 6.86 |
| `Point3` | 14.98 | 12.03 | 7.20 | 16.85 |
| 12 `int` | 17.66 | 19.63 | 13.79 | 21.33 |
| 24 `int` | 34.20 | 35.46 | 30.50 | 49.67 |
| 12 `double` | 36.52 | 35.97 | 27.63 | 42.98 |
| 16 `long` | 44.64 | 41.70 | 28.44 | 44.35 |

**Which wins where.**

- **One word (two 32-bit values): `ML`**, everywhere it was measured. Latency 0.82 of the fold on Skylake-SP, 0.77
  on Broadwell and 0.70 on the N2; throughput on the N2 a third of the fold and under half of xxHash32, which is
  the case where the fold lost throughput to xxHash32 (§1.16); and as the entry of `Dictionary<SkuId, int>` 0.83,
  0.70 and 0.74 of the fold, which turns the N2's 5 to 7% loss against the old stream into a 21% gain.
- **Two and three words: level on x64, `ML` 7 to 17% ahead in latency on the N2.**
- **Six words and more: the fold**, by 1.2 to 2.5 times in latency on both architectures: `ML` spends two multiplies
  per 64-bit word and one per `int` where the fold spends one widening multiply per four `int`s.
- **.NET Framework (64-bit): `ML` beats both the netstandard xxHash32 and the four-multiply fold from two longs
  up**, at 0.5 to 0.8 of the old stream (16 `long` 28.4 against 44.6 ns, `Point3` 7.2 against 15.0), because it needs
  only the 64-bit multiply that JIT has. It is 1.1 to 1.5 times slower than the old inlined rounds for two and
  three `int`s in this probe.
- **A regression of this branch shows in the same table**: on .NET Framework the generated hash of two and three
  `int` fields is 2.0 and 2.3 times slower than before (5.11 against 2.62 ns, 8.37 against 3.69). `Combine64(Pack(a,
  b))` does the same two rounds as `Combine(a, b)`, but three `int`s now travel as two 64-bit words, four halves
  with one of them zero, which takes the four-lane path in a call where three inlined rounds used to do. Larger
  shapes are within 11% either way and wide ones gain. The downstream suite on .NET Framework (§1.22) is the check.

**Does it change the design?** Not on the strength of this one run per machine, but it names the next step
exactly. The fold stays for streams of several words, where it is 1.2 to 2.5 times ahead. For a stream of one word
the multilinear form is the better mixer on every machine, and that is also the entry of a dictionary and the
element of a set, so it would have to be given a finalization that passes the swap test first: the one-multiply
finish measured here does not, and a second multiply may cost what it saves. For the netstandard assets on a 64-bit
.NET Framework process it would remove the small-shape regression and gain 20 to 50% on wide shapes; the same
study measured it 1.35 to 3.7 times slower than xxHash32 in a 32-bit process, so that asset would need both and a
switch on the pointer size. **Outcome: unresolved and not adopted; a measured lead for one-word streams and for
.NET Framework.** Not run: .NET 10 on Skylake-SP and on the N2, .NET 11 on Broadwell (the tables above are one run
each), and the multilinear entry with a stronger finish.

### 1.22 The final build end to end, and why the per-stream string rule was withdrawn

**The per-stream rule did not survive the suite.** `a1d4f8d` called the string hash out of line only in a stream
with two or more strings. On the downstream suite (`ds3-net10.0.zip`, `before` against that build, .NET 10.0.16,
Skylake-SP) Payload went from 212.6 ns before to **247.9** (1.41 → 1.63 of the hand-written hash; 192 to 196 in the
two earlier builds) and record Invoice to 59.9 (52.9 with every string called). Neither has a stream with two
strings: Payload's dictionary core hashes one string key and calls the `object` core, which hashes a string value;
Invoice inlines its `Money` and `Address` members. The two Marvin loops meet when the JIT inlines one hash core
into another on profile, which counting strings per stream cannot see and which differs from run to run. That is
also the likeliest reason Future notes §2.7 could not resolve Payload's hash on .NET 10. The branch therefore calls
the string hash out of line unconditionally in every asset built for .NET 10 or earlier (`5ae95dc`): about a
nanosecond per string, and no slow state.

**The final build** (`5ae95dc`; `ds4-net10.0.zip`, `ds4-net472.zip`, and `ds3-net8.0.zip` for .NET 8, which is
`a1d4f8d`, the same code for every scenario here but the string rule). Each task runs `before` (`2860971`) and the
build in turn on one node, `--filter '*EqualityBenchmarks*GetHashCode*'`, the suite's `ShortRun`. Generated
nanoseconds before → after, and the ratio to the hand-written hash of the same run before → after:

| Scenario | .NET 10.0.16, Skylake-SP | .NET 11.0.1, Skylake-SP | .NET 8.0.34, Skylake-SP | .NET 10.0.16, N2 |
|---|---|---|---|---|
| Customer (wide leaves) | 61.5 → 51.2 (1.25 → 1.05) | 57.6 → 51.1 (1.20 → 1.04) | 60.8 → 50.4 (1.21 → 1.01) | 33.0 → 31.3 (1.11 → 1.09) |
| Order | 998.2 → 730.3 (1.41 → 1.03) | 974.1 → 756.3 (1.41 → 1.07) | 1,082.2 → 803.1 (1.51 → 1.11) | 517.3 → 453.5 (1.37 → 1.20) |
| `IReadOnlyList<OrderLine>` x100 | 3,269.2 → 2,228.8 (1.43 → 1.04) | 3,118.5 → 2,226.0 (1.46 → 1.02) | 3,553.0 → 2,392.9 (1.45 → 1.00) | 1,524.7 → 1,290.0 (1.22 → 1.03) |
| `Dictionary<string, decimal>` x100 | 1,840.9 → 1,483.0 (1.18 → 0.90) | 1,793.1 → 1,564.8 (1.35 → 1.05) | 1,744.7 → 1,376.4 (1.16 → 0.91) | 1,064.7 → 930.0 (1.31 → 1.14) |
| `Dictionary<SkuId, int>` x100 | 452.0 → 386.7 (1.77 → 1.49) | 432.9 → 407.8 (1.83 → 1.60) | 444.7 → 395.9 (2.27 → 2.13) | 249.4 → 262.6 (2.39 → 2.52) |
| Payload (object dispatch) | 213.6 → 194.6 (1.39 → 1.24) | 219.3 → 199.1 (1.33 → 1.18) | 258.8 → 250.3 (1.31 → 1.33) | 131.4 → 130.1 (1.43 → 1.44) |
| Shape (hierarchy dispatch) | 20.4 → 16.9 (1.15 → 0.90) | 21.2 → 17.1 (1.19 → 0.88) | 20.9 → 18.2 (1.02 → 0.89) | 11.9 → 10.7 (0.92 → 0.83) |
| record Invoice | 65.2 → 53.1 (0.96 → 0.90) | 60.8 → 53.6 (1.05 → 0.92) | 55.9 → 50.5 (0.97 → 0.88) | 38.0 → 31.6 (1.05 → 0.87) |
| record Person | 65.0 → 54.6 (1.04 → 0.88) | 69.6 → 54.7 (1.10 → 0.89) | 62.3 → 50.6 (1.03 → 0.85) | 35.3 → 33.4 (0.96 → 0.90) |
| `record struct Money` | 16.6 → 14.5 (2.07 → 1.80) | 14.2 → 13.1 (1.57 → 1.45) | 17.8 → 11.8 (1.81 → 1.36) | 7.5 → 7.5 (1.86 → 1.81) |
| `record struct Point3` | 13.6 → 3.7 (2.34 → 0.60) | 13.6 → 3.7 (2.22 → 0.58) | 12.7 → 3.1 (2.12 → 0.63) | 6.1 → 2.6 (2.55 → 1.10) |

.NET Framework 4.8 (64-bit), Broadwell, through the netstandard2.0 asset, where the stream is still xxHash32 and
what changed is its shape (halves of 64-bit words, one stream for a small struct, no locals):

| Scenario | generated before → after | ratio before → after |
|---|---|---|
| Customer (wide leaves) | 106.1 → 98.0 | 0.70 → 0.59 |
| Order | 3,069.1 → 2,985.9 | 0.92 → 0.92 |
| `IReadOnlyList<OrderLine>` x100 | 8,678.1 → 7,960.8 | 0.82 → 0.74 |
| `Dictionary<string, decimal>` x100 | 5,591.5 → 5,739.1 | 1.06 → 1.10 |
| `Dictionary<SkuId, int>` x100 | 2,693.8 → 2,821.7 | 1.43 → 1.46 |
| Payload (object dispatch) | 563.7 → 612.3 | 1.94 → 2.07 |
| Shape (hierarchy dispatch) | 28.2 → 29.6 | 0.64 → 0.67 |
| record Invoice | 107.2 → 101.4 | 0.83 → 0.80 |
| record Person | 148.4 → 162.6 | 1.14 → 1.28 |
| `record struct Money` | 45.1 → 48.4 | 1.79 → 1.94 |
| `record struct Point3` | 18.6 → 12.2 | 1.49 → 0.96 |

Bit blocks and trees are unchanged on every runtime (within 3%) and left out.

**Reading it.**

- **x64, .NET 8, 10 and 11:** every scenario the stream touches improves or holds, in every run made (four on
  .NET 10 across two Skylake nodes, two on .NET 11, one on .NET 8). Customer, Order and the `OrderLine` list end
  between 1.00 and 1.11 of the hand-written hash from 1.2 to 1.5; `Dictionary<string, decimal>`, Shape, Invoice and
  Person end below it; `Point3` at 0.6 of the record's own hash from 2.2. Still above 1: `Dictionary<SkuId, int>`
  (1.5 to 2.1: a seeded non-linear entry against a multiply-add, less far than before), `Money` (1.4 to 1.8: §1.14 D
  and the string call), Payload (1.2 to 1.3: the dispatch chain).
- **ARM64, .NET 10:** the same direction with smaller steps, as the probe predicted for a core with two multiply
  ports: Order 1.37 → 1.20, the list 1.22 → 1.03, `Dictionary<string, decimal>` 1.31 → 1.14, Invoice 1.05 → 0.87,
  `Point3` 2.55 → 1.10. Customer, Payload and `Money` do not move. **`Dictionary<SkuId, int>` is 5% slower in all
  three ARM64 runs** (249 → 263 ns): the one measured loss on a supported runtime, and the case §1.21 has a lead for.
- **.NET Framework:** gains on Customer, the list and `Point3` (8 to 34%), and losses of 3 to 10% on Payload,
  Person, `Money` and the two dictionaries, in one `ShortRun` on the noisiest node, so each is under the suite's
  resolution on its own; together with the probe's two- and three-`int` rows (§1.21) they say the small streams got
  slower there. **Open**, and the owner's call: restore the old 32-bit emission for that asset (a second path in the
  emitter), take §1.21's multilinear form for 64-bit .NET Framework processes, or accept it.

**Outcome: stuck.**

## 2. SIMD sweep

Every place in the framework and the generated code where a vector form could replace element-by-element work, on x64
and ARM64, including the xxHash32 stream in `DeepEqualsHashCode`. Code in `docs/experiments/simd.patch`.

All numbers below are .NET 10.0.16 unless a row says otherwise, from a scratch probe (BenchmarkDotNet in process, 4
warmups and 8 iterations of 150 ms, variants side by side in one run). "Skylake" is the Xeon Platinum 8171M, "Broadwell"
the Xeon E5-2673 v4, "N2" the Neoverse N2. Sequence rows include about 8 ns of harness call per operation, the same for
every variant in a row. The probe and its payload zips are in `D:\repos\deep-equals\scratch\simd` (`Probe\` is the
project, `payloads\` its builds, `results\` the downloaded reports); a table is reproduced with
`dotnet Probe.dll --filter '*<class>*'`, the class named under each table, on the same node type. Each payload holds
every class of the earlier ones, and the early zips were deleted for disk space: `probe5-net10.0.zip` reproduces every
.NET 10 and .NET 11 table, `probe2-<tfm>.zip` the .NET 8, .NET 6 and .NET Framework ones.

**Integrated on `perf/simd`** (rebased onto `main` at `df516df`, which has the `net11.0` asset; all tests passing
on every target including the net11.0 legs; see 2.10b for the scenario suite): 2.2, the pre-check of 2.4, 2.5 and
2.6 in commit `e6d0e8a`; the reference-type stream of 2.8 in `e6d0e8a`, `b2dadfa` and `8b720f9`, for targets from
.NET 10 on; the sort-free pairing of 2.10a in `e485a41`; the fix for blocks above 2 GB (2.1) in `f60a3b2`.
`4ceade5` adds the benchmark class of 2.10b; `f59da1a` and `40beeb1` update `docs/Implementation.md`. Everything
else is probe-only. Commit hashes quoted further down are from before the rebase: `7cb9bed` is now `e6d0e8a`,
`1de5a19` is `b2dadfa`, `43c74ee` is `e485a41` and `3977cd8` is `40beeb1`.

### 2.1 Where vectors are already reached, and where they are not

- `BlockEquals` is the runtime's `SequenceEqual` over bytes: AVX2 on both x64 nodes (AVX-512 is present on Skylake but
  the runtime does not prefer 512-bit vectors there), NEON on N2.
- The runtime's typed `SequenceEqual<T>` is a memory compare only for `bool`, `char`, the integers, `nint`, enums and
  `Rune` (and, from .NET 8, a tightly packed struct with no `Equals` of its own). For `Guid`, `decimal`, `DateTime`,
  `TimeSpan`, `double`, `DateTimeOffset` and `int?` it is a loop over `IEquatable<T>.Equals` (checked on .NET Core 3.1,
  6, 8 and 10). So `bool[]` and `nint[]`, which the generator sends there, are already vectorized, and nothing else is.
- XxHash3 (`System.IO.Hashing`) has vector code only in its `net7.0` and later builds, and only for inputs above 240
  bytes. (Package versions here are those of the `main` the branch is based on: 10.0.12 for the net10.0, net8.0 and
  netstandard2.0 assets, 8.0.0 for net6.0. `main` has since moved net10.0, net11.0 and netstandard2.0 to 11.0.1; see
  2.11 for how that build differs.) The `net462`, `netstandard2.0` and 8.0.0 `net6.0` builds are scalar, so .NET Framework and .NET 6 hash every
  block with scalar code. No build has a 512-bit path.
- The netstandard2.1 and net5.0 assets have no `DeepEqualsBlocks`, so there even the equality of a `double[]` is an
  element loop, although the byte compare needs no package.
- `MemoryMarshal.AsBytes` multiplies the length checked: a bit-block sequence above 2 GB of data threw
  `OverflowException` in `BlockEquals` and `HashBlock`. Fixed on the branch: both take such a block in pieces of 2^30
  bytes, the compare piece by piece and the hash through the streaming form of XxHash3, which returns the one-shot
  value, so no hash changes. Verified through internal overloads that take the piece size, with pieces of 1 to 1,024
  bytes over blocks of 0 to 300 elements of 8, 12 and 16 bytes, on every test target and all three package versions;
  not run against an actual 2 GB array.

### 2.2 The numerics aggregates in sequences: stuck

`Vector2/3/4`, `Quaternion`, `Plane`, `Matrix3x2`, `Matrix4x4`, `Complex`, `PointF`, `SizeF` and `RectangleF` were
compared and hashed component by component even in an array. They are their components and nothing else, so a sequence
of them is now a bit block under a runtime size check, like a source-declared struct. Equality of two arrays and the
hash of one, nanoseconds:

| Shape | Skylake: loop → block | Broadwell | N2 |
|---|---|---|---|
| `Vector3[]` x4 equals | 12.7 → 6.3 | 13.8 → 6.9 | 7.3 → 4.7 |
| `Vector3[]` x16 equals | 29.3 → 9.5 | 33.5 → 10.3 | 19.4 → 9.7 |
| `Vector3[]` x100 equals | 165 → 55 | 176 → 64 | 104 → 45 |
| `Vector3[]` x1000 equals | 1,540 → 545 | 1,672 → 889 | 1,015 → 441 |
| `Matrix4x4[]` x4 equals | 35.4 → 12.8 | 37.3 → 13.1 | 17.8 → 11.8 |
| `Matrix4x4[]` x16 equals | 122 → 37 | 135 → 48 | 63 → 39 |
| `Matrix4x4[]` x100 equals | 764 → 312 | 849 → 478 | 429 → 235 |
| `Matrix4x4[]` x1000 equals | 8,041 → 5,667 | 8,690 → 4,593 | 4,355 → 2,490 |
| `Vector3[]` x4 hash | 35.1 → 13.8 | 41.4 → 17.4 | 21.2 → 10.6 |
| `Vector3[]` x100 hash | 615 → 80 | 724 → 106 | 358 → 114 |
| `Vector3[]` x1000 hash | 6,009 → 603 | 7,403 → 775 | 3,514 → 974 |
| `Matrix4x4[]` x100 hash | 2,199 → 344 | 2,499 → 440 | 1,082 → 528 |
| `Matrix4x4[]` x1000 hash | 21,712 → 3,132 | 25,324 → 4,304 | 10,779 → 5,233 |

"Loop" is the emitted component chain per element (`FloatBits(x[i].X) == FloatBits(y[i].X) && ...`, three compares for
a `Vector3`, sixteen for a `Matrix4x4`) and, for the hash, `HashSpan` with one `Combine` of the component words per
element; "block" is `BlockEquals` and `HashBlock`. Probe class `AggSeq`, payload `probe2`. Two 64,000-byte arrays do
not fit the first-level cache, which is why `Matrix4x4[]` x1000 gains least. Integrated: the model classifies a float
aggregate whose declared width equals its components as a bit block with a size check
(`Vector3_IsBitBlock = HasSize<Vector3>(12)`), a struct holding one inherits it, and every container shape follows
because the emitter already routes bit blocks uniformly.

### 2.3 Single values compared as bytes: stuck only for the widest, in place

One byte compare of a value's storage against the component chain, read in place (`/F`) and through a getter copy
(`/P`), nanoseconds per compare including about 1.5 ns of loop. "Seq" is `SequenceEqual` over a constant length, which
the .NET 8+ JIT unrolls into vector loads; "Vec" is an explicit `Vector128/256` compare.

| Value | Skylake: chain / Seq / Vec | Broadwell | N2 | Skylake, .NET 8 |
|---|---|---|---|---|
| `Matrix4x4` (64 bytes), in place | 8.50 / 3.50 / 2.22 | 10.12 / 3.47 / 3.42 | 4.84 / 3.09 / 2.24 | 9.03 / 2.07 / 2.57 |
| `Matrix4x4`, getter | 12.43 / 4.75 / 4.71 | 16.93 / 4.63 / 4.50 | 9.44 / 4.64 / 4.40 | 12.88 / 12.36 / 4.21 |
| 8 doubles (64 bytes), in place | 4.81 / 3.56 / 2.29 | 6.19 / 3.47 / 3.46 | 3.02 / 3.09 / 2.23 | |
| 8 doubles, getter | 6.83 / 4.88 / 4.78 | 7.00 / 4.69 / 4.83 | 4.72 / 4.56 / 4.29 | |
| 3 doubles (24 bytes), in place | 2.26 / 3.49 / 2.17 | 2.76 / 3.28 / 3.00 | 1.43 / 1.95 / 1.38 | 2.93 / 2.48 / 2.48 |
| 3 doubles, getter | 2.29 / 9.54 / 10.05 | 2.68 / 10.21 / 11.50 | 1.77 / 2.52 / 2.31 | 2.96 / 10.91 / 10.93 |
| `Vector4` (16 bytes), in place | 2.83 / 2.38 / 2.77 | 3.48 / 2.21 / 2.39 | 1.70 / 1.30 / 1.13 | |
| `Vector4`, getter | 3.16 / 2.03 / 1.99 | 3.67 / 2.11 / 2.59 | 2.47 / 1.30 / 1.28 | |
| `Vector3` (12 bytes), in place | 2.37 / 2.80 / 1.99 | 2.72 / 2.83 / 2.40 | 1.45 / 1.57 / 1.24 | |
| `Vector3`, getter | 2.61 / 7.84 / 3.01 | 3.21 / 10.04 / 3.60 | 2.44 / 5.46 / 1.93 | 2.93 / 8.52 / 3.12 |
| `decimal`, in place | 1.75 / 2.34 / 2.83 | 2.36 / 2.47 / 2.58 | 1.12 / 1.30 / 1.13 | |
| `decimal`, getter | 2.63 / 2.83 / 2.06 | 3.17 / 2.27 / 2.55 | 1.59 / 1.30 / 1.30 | |
| `Guid` (`==`), in place | 1.48 / 2.34 / 2.76 | 2.01 / 2.41 / 2.40 | 1.02 / 1.31 / 1.13 | 1.63 / 1.85 / 1.87 |

Probe class `ValueEq`, payload `probe1`. "Vec" by size: 12 bytes as one 64-bit and one 32-bit compare, 16 as one
`Vector128`, 24 as two overlapping `Vector128`, 64 as two `Vector256` where accelerated and four `Vector128` otherwise.

A 64-byte aggregate of floats gains 1.6 to 4.4 times in place on every processor and runtime measured, and 2 to 3.7
times through a getter except with `SequenceEqual` on .NET 8, which gains nothing there. Sixteen bytes gain a little;
below that nothing is resolved, and `Guid`'s own `==` is already the best form. The cost follows the component count
for the chain and the byte count for the compare, so a struct of eight doubles gains less than sixteen floats.

Through a getter a byte compare can lose four times over. The reason is in the code the JIT makes for
`SequenceEqual` over 24 bytes of a value returned by an inlined getter, the same on .NET 10 and .NET 11 (x64):

```
vmovdqu  xmm0, xmmword ptr [r9+0x20]      ; copy the struct out of the object: 16 bytes,
vmovdqu  xmmword ptr [rsp+0x40], xmm0
mov      r11, qword ptr [r9+0x30]         ; then 8 bytes
mov      qword ptr [rsp+0x50], r11
...                                       ; the same for the other operand
vmovups  xmm0, xmmword ptr [rsp+0x40]     ; bytes 0..15: forwarded from the first store
vmovups  xmm1, xmmword ptr [rsp+0x48]     ; bytes 8..23: spans both stores, cannot be forwarded
```

The second load waits for both stores to reach the cache: a store-forwarding stall per operand, about 7 ns here, the
mechanism of Future notes §2.2. The copy itself is not needed, since nothing writes between the read and the compare.
A 64-byte value is copied and compared in the same 32-byte pieces, so it forwards. Hence the rule a byte compare of a
single value would have to follow: only where both operands are read in place. Not integrated: the gain is confined
to `Matrix4x4` and other 64-byte aggregates, and each use site would need the size flag and the chain as its fallback.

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
The same on older runtimes, Broadwell .NET 6: `int?` 217 → 37, the padded struct 223 → 92; Skylake .NET Framework
4.8: 446 → 71 and 304 → 114, though the netstandard2.0 asset does not get the helper, since `System.Memory` cannot make
a span of bytes over a nullable. Other lengths, Skylake .NET 10: `int?` x4 14.7 → 8.4, x16 49 → 14, x1000 2,752 → 491;
the struct x4 12.4 → 10.4, x16 32 → 17, x1000 1,630 → 731. Probe class `PaddedSeq`, payload `probe1`.

Integrated as `DeepEqualsCollections.SameBytes(xs, ys, cheapRule)` ahead of the element loop of a span core. The model
marks a type `BytesImplyEqual` when it is an unmanaged leaf with a built-in rule, a nullable of one, or a struct of
them; a custom comparer, a `[SimpleType]` or any type whose own `Equals` decides never qualifies, because an `Equals`
that compares a double with `==` is false for a NaN against itself. The helper is unconstrained, since
`MemoryMarshal.AsBytes` refuses a nullable, refuses a type holding a reference at run time, and compares in chunks so
that a span above 2 GB of bytes does not overflow. On an asset without block helpers the same call gives a bit-block
span (`double[]`, `Guid[]`) its memory compare for the first time.

`CommonPrefixLength` to skip the equal prefix lost to the plain pre-check everywhere (N2, `int?` x100: 84 against 44)
and was dropped. A masked vector compare of `DateTimeOffset` (16 bytes, 10 of them value) ran at 89 ns per 100 on
Skylake against 260 for the loop, but depends on the type's private layout; the padding of a `DateTimeOffset[]` filled
by ordinary code differed between runs, so the pre-check is unreliable for it too. See 2.5 for what replaced both.

### 2.5 `DateTimeOffset`: the cost was the rule, not the loop (not SIMD): stuck

The generator compares `Ticks` and `Offset`. `Ticks` is the clock time, which the runtime computes and validates from
the stored UTC instant on every read. `UtcTicks` and `Offset` identify the same value and are plain reads.

| `DateTimeOffset[]` equals | Skylake: `Ticks`+`Offset` / `UtcTicks`+`Offset` / `UtcTicks`+`TotalOffsetMinutes` | Broadwell | N2 |
|---|---|---|---|
| x1 | 9.0 / 5.8 / 5.8 | 7.6 / 6.1 / 6.2 | 4.3 / 4.1 / 3.8 |
| x16 | 65 / 21 / 19 | 47 / 23 / 21 | 19.8 / 20.0 / 14.3 |
| x100 | 377 / 123 / 118 | 243 / 137 / 131 | 108 / 110 / 74 |
| x1000 | 3,635 / 1,110 / 1,090 | 2,278 / 1,468 / 1,436 | 1,069 / 1,075 / 718 |

On x64 the gain is `UtcTicks`; on N2 it is the offset, read as the whole minutes it is stored in (.NET 8 and later)
instead of built into a `TimeSpan`. The hash of 100 values with `UtcTicks` in place of `Ticks`: 1,195 → 1,065 on
Skylake, 1,445 → 1,267 on Broadwell, 546 → 521 on N2. On .NET Framework 4.8 the old rule costs 36 ns an element
(3,617 ns per 100 on Skylake); the new one was not measured there. Probe class `DtoRule`, payload `probe2`.
Integrated: `UtcTicks` and `TotalOffsetMinutes` where the target has it, `UtcTicks` and `Offset` elsewhere, for
equality and for the hash words.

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

On runtimes without vector XxHash3 the copy still wins, by less: Broadwell .NET 6 hash x100 1,064 → 450 and x1000
9,273 → 3,225, equals x1000 12,343 → 1,135; Skylake .NET Framework 4.8 hash x1000 8,828 → 3,016, equals x1000
12,091 → 838. A `List<double>` on .NET Framework has no span either (`CollectionsMarshal` is .NET 5), and gains the
same way: hash x1000 7,299 → 3,009. Probe class `ListCopy`, payload `probe1`.

Integrated: `HashReadOnlyList` and `HashEnumerable` copy any `ICollection<T>` through `CopyTo`, and the list-interface
equality core calls `DeepEqualsBlocks.TryCopyEquals` from `CopyEqualsMinimumCount` (128) elements. Not done: the
`List<T>` core on a target without `CollectionsMarshal`, which still loops (Framework, x1000: 2,838 ns against 838).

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
| 16 words (`Matrix4x4` in place), independent hashes | 17.1 / 18.5 | 18.5 / 24.8 | 9.1 / 17.4 |
| the same, each hash feeding the next | 25.5 / 41.5 | 28.5 / 46.2 | 13.0 / 23.8 |
| 6 words (three doubles), independent | 9.8 / 11.3 | 10.9 / 13.8 | 5.6 / 6.6 |
| 4 words (`Guid`), independent | 7.1 / 8.4 | 8.2 / 10.6 | 4.0 / 6.8 |
| 4 words, each hash feeding the next | 15.6 / 23.4 | 18.1 / 26.5 | 8.7 / 13.0 |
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
25% of the hash of a list of strings or objects; on N2 982, 705, 694 and 669, 29%. Value-type elements are not
affected. The disassembly of `HashStream<__Canon, PlainOps<__Canon, StrOps>>` shows one `call [reg]` per element
behind `CORINFO_HELP_RUNTIMEHANDLE_METHOD`, where the `double` instantiation has no call at all. Probe class
`HashSpanStr2`, payload `probe2`.

*Revised after the .NET 11 runs.* On .NET 11.0.1 the same build gives the opposite order, `string[]` x100:

| Form | Skylake .NET 10 | Skylake .NET 11 | N2 .NET 10 | N2 .NET 11 |
|---|---|---|---|---|
| generic `HashSpan` | 1,559 | 1,250 | 982 | 733 |
| the loop written for strings | 1,286 | 1,229 | 705 | 727 |
| `Streaming` in a plain loop | 1,219 | 1,552 | 694 | 774 |
| the string hashes alone | 1,191 | 1,125 | 669 | 673 |

.NET 11 no longer pays for the indirect element hash (compiled without tiering the shared method still holds the
lookup and the indirect call, so the gain comes with tiering and its profile), and the `Streaming` loop is slower
there than on .NET 10 by 11 to 29%. Broadwell on .NET 11 agrees: 1,412 generic, 1,380 written for strings, 1,790
`Streaming`, 1,315 the hashes alone. The final-tier code of the `Streaming` loop explains its side: on .NET 10 it is
823 bytes with no call, the string hash (Marvin) inlined into the loop and the whole stream state in registers; on
.NET 11 it is 530 bytes with a `call Marvin:ComputeHash32` per element, and the length and the queue are kept on the
stack around that call and reloaded each iteration. On .NET 8 the generic form is 7 to 9% above a
non-generic loop (Skylake 1,384 against 1,288, N2 903 against 831); the `Streaming` form was not measured there.
First integrated for .NET 10 targets only; *revised again in 2.10b*, where builds that target `net11.0` show the
generated loop ahead on .NET 11 too. As it stands a span of reference-type elements is hashed by a `Streaming` loop
in the generated core when the target's core library is version 10 or later, and through `HashSpan` below that; both
return the same value.

**`Combine` at every arity, words gathered from fields** (`Vector128.Create(o.F0, o.F1, o.F2, o.F3)` per round, then
the scalar tail), independent hashes / each feeding the next, nanoseconds. Probe classes `CombineWide` and
`CombineArity`, payloads `probe1` and `probe3`.

| Arity | Skylake: scalar | Skylake: vector | Broadwell: scalar | Broadwell: vector | N2: scalar | N2: vector |
|---|---|---|---|---|---|---|
| 4 | 5.8 / 17.3 | 9.4 / 24.6 | 6.9 / 19.1 | 12.3 / 26.4 | 4.0 / 9.5 | 6.9 / 16.5 |
| 5 | 6.9 / 19.4 | 11.1 / 27.3 | | | 4.5 / 10.9 | 7.2 / 18.1 |
| 6 | 7.9 / 21.1 | 12.3 / 29.1 | | | 4.8 / 11.7 | 7.4 / 19.4 |
| 7 | 9.0 / 23.7 | 13.7 / 30.9 | | | 5.2 / 12.9 | 7.9 / 20.6 |
| 8 | 8.6 / 22.1 | 13.1 / 30.5 | 10.8 / 23.6 | 15.0 / 33.3 | 5.1 / 10.8 | 11.5 / 21.2 |
| 12 | 13.2 / 28.5 | 16.4 / 35.9 | | | 6.3 / 13.6 | 15.8 / 25.2 |
| 16 | 17.0 / 28.4 | 18.3 / 41.0 | 19.5 / 32.7 | 22.9 / 44.9 | 8.0 / 14.4 | 19.7 / 29.4 |
| 24 | 24.2 / 36.7 | 25.4 / 52.4 | | | 11.4 / 17.4 | 28.3 / 38.8 |
| 32 | 31.4 / 44.4 | 34.1 / 60.2 | 36.2 / 52.5 | 42.4 / 68.8 | 14.4 / 21.2 | 36.7 / 47.2 |

Arities 1 to 3 have no lane round: only the serial tail and the finalizer, nothing to place in lanes. The vector form
loses at every arity on every processor, in both regimes. Did not stick.

**The rotate.** The JIT turns `(v << 13) | (v >>> 19)` into two shifts and an `or` (`vpslld`, `vpsrld`, `vpor` on
x64). Written as `Avx512F.VL.RotateLeft` (`vprold`) on Skylake and as shift-right then `AdvSimd.ShiftLeftAndInsert`
on N2, the stream of 2.8 gets 9 to 12% faster and still loses: 8,192 bytes in 2,278 ns against 2,604 for the shift-or
form and 1,816 scalar on Skylake; 1,664 against 1,815 and 891 on N2. Probe class `LaneRotate`, payload `probe3`.

**`Streaming` with a vector round.** A struct that keeps its queue in a `Vector128<uint>` (`WithElement` per `Add`)
and runs one vector round every fourth element, same values: 859 ns per 100 elements against 275 for the scalar
struct on Skylake, 500 against 98 on N2. Three to five times slower. Did not stick. Probe class `StreamingBuf`.

**Across independent hashes: the entries of a dictionary.** The hash of a dictionary sums `Combine(key, value)` over
its entries: two tail rounds and the finalizer per entry, six multiplies, and no entry depends on another, so here a
vector multiply's throughput counts and not its latency. Over two arrays of words, no dictionary, one entry per lane:

| Entries | Skylake: scalar / `Vector128` / `Vector256` | N2: scalar / `Vector128` |
|---|---|---|
| 3 | 15.5 / 13.1 / 16.0 | 7.7 / 8.8 |
| 8 | 31.8 / 19.5 / 16.4 | 15.2 / 12.0 |
| 16 | 58.6 / 34.7 / 24.2 | 27.2 / 22.3 |
| 100 | 345 / 200 / 112 | 156 / 129 |
| 1,000 | 3,253 / 1,984 / 1,020 | 1,548 / 1,273 |

Scalar is 3.3 ns an entry on Skylake, six multiplies through the one multiplier port; eight lanes are 1.0 ns. N2 has
two scalar multipliers and four lanes gain 1.2 times. Fed from a `Dictionary<int, int>` the picture changes
(nanoseconds; "enumerate" walks the dictionary and xors, the floor):

| Entries | Form | Skylake | Broadwell | N2 |
|---|---|---|---|---|
| 100 | enumerate only | 174 | 207 | 94 |
| 100 | scalar, as emitted today | 451 | 555 | 257 |
| 100 | words to two stack buffers of 16, vector over the buffers | 657 | 782 | 468 |
| 100 | buffers of 64 | 550 | 749 | 460 |
| 100 | buffers of 256 | 810 | 849 | 472 |
| 100 | four entries from the enumerator into `Vector128.Create`, no memory | 366 | 400 | 453 |
| 1,000 | scalar | 4,296 | 5,215 | 2,570 |
| 1,000 | buffers of 16 | 6,134 | 7,490 | 4,484 |
| 1,000 | four entries into `Vector128.Create` | 3,488 | 3,989 | 4,519 |
| 16 | scalar / four into `Vector128.Create` | 72.6 / 61.1 | 86.7 / 75.8 | 43.3 / 73.0 |
| 3 | scalar / four into `Vector128.Create` | 15.5 / 17.0 | 18.2 / 20.7 | 9.6 / 8.6 |

Buffering through memory loses everywhere: the words are stored four bytes at a time and loaded 32 at a time a few
instructions later, which does not forward. Building the vectors in registers from four enumerator steps gains 19% on
Skylake and 24 to 28% on Broadwell from 8 entries up, and loses 76% on N2, where moving scalars into vector registers
is expensive. With a string key the string hash is the cost and every batch form loses (x100: 1,901 scalar against
2,162 on Skylake). Values are identical to the scalar sum in every form. An x64-only gain for dictionaries whose key
and value hashes are both plain words: not integrated, since it needs a per-architecture path and an unrolled
enumerator in generated code. Probe class `EntryFinal`, payloads `probe3` and `probe4`.

**The rest of the file.** `Hash(long)` is a two-word tail and `Hash(Guid)`, `Hash(decimal)`, `Hash(Int128)` are the
four-word row above: a vector form has either nothing to put in lanes or loses. The `QueueRound` chain and `MixFinal`
are serial within one hash; only the across-entries form above reaches them. `FinalizeEmptyZero` is a compare. Marvin
(the netstandard2.0 string hash) threads two words of state through every four bytes with adds, xors and rotates and
no multiply: serial by construction, with no vector form of the same function. `System.Numerics.Vector<T>`, the only
vector type on .NET Framework, has no shift before .NET 7, so it can express neither the rotate nor the finalizer's
xor-shifts: nothing in this file can be written with it there.

**Answer for `DeepEqualsHashCode`:** no vector form of the same stream is faster than the scalar code on Skylake,
Broadwell or N2, at any arity or length, and the reason is the dependency between a lane's rounds. The one place a
vector helps is across the entries of an unordered collection, on x64 only.

**Found on the way, not SIMD:** a set whose element hash is a single word (`HashSet<int>`, a set of enums) sums the
raw words with no per-element finalization, so `{1, 4}` and `{2, 3}` hash alike under every seed
(`EntryHash` returns `words[0]` when there is one word). Not changed here.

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
- **XxHash3 without its vector code** is slower than the framework's own xxHash32 lanes run straight over the
  block's 32-bit words. Broadwell, .NET 6 (the 8.0.0 package's scalar `net6.0` build): 1,024 bytes in 405 ns against
  253, 8,192 in 3,024 against 1,805; at 16 and 64 bytes XxHash3 leads, 11.4 against 14.2 and 21.6 against 26.0.
  Skylake, .NET Framework 4.8 (the `net462` build): 447 against 291 and 2,756 against 1,682, and behind at every
  length from 8 bytes. Both are well ahead of the per-element path the netstandard2.1 and net5.0 assets take (694 and
  782 ns for 1,024 bytes). So on .NET 6, .NET 7 through the net6.0 asset's own dependency aside, and .NET Framework,
  the package is not buying speed above about 100 bytes, and a block hash without it would serve all four assets that
  lack vector XxHash3. A dependency decision for the owner; nothing changed.
- **`BlockEquals` on .NET Framework** has a fixed cost of about 20 ns in `System.Memory`'s `SequenceEqual`: one
  double compares in 27.6 ns against 7.5 for the loop, 16 in 32.0 against 22.7, and it leads only from about 32
  doubles (64: 44 against 73). On .NET 6 the call costs 10 ns and leads from 8 doubles.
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
slower below about 500; on N2 it is slower at 1,000 (7.2 µs against 6.2) and 4.3 times faster at 10,000. Not
integrated. Probe classes `UnorderedPhases` and `KeySort`.

### 2.10a The sort itself: sorting less, sorting faster, and not sorting: not sorting stuck

Asked after 2.10: can `Array.Sort` be vectorized? For this repository the sort has one job, grouping the entries of
two sides by a 32-bit fingerprint, so the candidates were measured on exactly that: two arrays of packed keys
(`hash << 32 | index`, the same hashes in another order) in, the number of paired entries out. Nanoseconds for both
sides together; "copy" is the cost of restoring the two unsorted arrays, included in every sorting column and not in
the table's. Probe class `Grouping`, payload `probe7-net10.0.zip`.

Skylake, .NET 10:

| Keys per side | copy | `Array.Sort(long[])` | `Array.Sort(uint[] keys, int[] items)` | insertion sort | radix, 4 byte passes | AVX-512 compress quicksort | table, no sort |
|---|---|---|---|---|---|---|---|
| 4 | 20 | 63 | 81 | 48 | | | 38 |
| 8 | 21 | 98 | 160 | 99 | | | 72 |
| 16 | 26 | 225 | 421 | 244 | | 332 | 196 |
| 32 | 31 | 428 | 849 | 701 | | 779 | 262 |
| 64 | 41 | 954 | 1,679 | 2,684 | 3,113 | 1,609 | 458 |
| 100 | 53 | 1,672 | 2,801 | 6,688 | 4,147 | 6,901 | 627 |
| 256 | 172 | 5,156 | 7,847 | | 11,858 | 8,132 | 1,939 |
| 1,000 | 371 | 91,065 | 93,074 | | 28,800 | 51,280 | 7,401 |
| 10,000 | 8,596 | 1,371,859 | 1,536,043 | | 280,745 | 803,411 | 136,564 |

Broadwell, .NET 11.0.1 (no AVX-512, so no compress column):

| Keys per side | copy | `Array.Sort(long[])` | keys and items | insertion sort | radix | table, no sort |
|---|---|---|---|---|---|---|
| 4 | 18 | 57 | 65 | 40 | | 50 |
| 8 | 20 | 103 | 119 | 88 | | 63 |
| 16 | 39 | 266 | 293 | 243 | | 122 |
| 32 | 36 | 496 | 690 | 771 | | 255 |
| 64 | 39 | 1,122 | 1,641 | 3,008 | 3,189 | 432 |
| 100 | 55 | 1,840 | 2,543 | 7,206 | 4,249 | 635 |
| 256 | 153 | 5,655 | 7,288 | | 8,340 | 1,848 |
| 1,000 | 527 | 93,153 | 86,001 | | 28,699 | 7,014 |
| 10,000 | 10,373 | 1,420,714 | 1,504,582 | | 369,167 | 144,729 |

N2, .NET 11.0.1:

| Keys per side | copy | `Array.Sort(long[])` | keys and items | insertion sort | radix | table, no sort |
|---|---|---|---|---|---|---|
| 4 | 9 | 26 | 32 | 20 | | 26 |
| 8 | 10 | 44 | 61 | 41 | | 34 |
| 16 | 13 | 125 | 148 | 116 | | 66 |
| 32 | 17 | 257 | 298 | 381 | | 112 |
| 64 | 24 | 550 | 642 | 1,366 | 1,787 | 234 |
| 100 | 34 | 954 | 1,084 | 3,207 | 2,268 | 367 |
| 256 | 66 | 2,766 | 3,263 | | 4,416 | 843 |
| 1,000 | 214 | 26,599 | 22,868 | | 14,770 | 3,296 |
| 10,000 | 2,609 | 620,430 | 667,195 | | 143,235 | 42,828 |

N2 agrees with x64: the table is behind the sort at 4 keys (26 against 16 net of the copy), level at 8, 1.7 to 3.2
times faster from 16 to 256, 8 times at 1,000 and 14 times at 10,000. The sort itself costs N2 about 13 ns a key at
1,000 where it costs the Xeons 45. Skylake on .NET 11.0.1 repeats its .NET 10 table: the sort 63, 108, 240, 522,
1,096, 1,992, 5,665, 89,613 and 1,467,133 ns from 4 to 10,000 keys, the table 33, 65, 138, 239, 421, 626, 1,653, 6,871
and 135,229, the compress quicksort 50,719 at 1,000 and 786,192 at 10,000.

1. **Sorting less** (the 32-bit hash as the key, the index as a separate item array): slower than sorting the packed
   64-bit keys at almost every size (0.9 to 2.0 times its time). A keyed sort moves two arrays; the packed key already is the layout
   that moves both in one word. Did not stick.
2. **Not sorting**: an open-addressed table of the first side's entries by fingerprint (slots are the entry index
   plus one in an `int[]` of at least twice the count, the slot chosen by a multiply with a per-process odd constant
   and a shift, linear probing), probed once by each entry of the second side; a matched slot is negated so a second
   hit is seen. It needs no copy, since nothing is reordered. Net of the copy it is level with the sort to 2.5 times
   faster from 8 to 64 keys, 2.6 to 3.0 times faster at 100 and 256, 10 to 13 times at 1,000 and 10,000, where the sort's unpredictable branches cost
   about 45 ns a key and a probe costs 3.5 to 7. At 4 keys it is level with the sort (38 against 43 net of the copy on
   Skylake, 50 against 39 on Broadwell). Stuck; see below.
3. **Small counts**: a plain insertion sort is level with or a little ahead of `Array.Sort` up to 16 keys and behind
   the table from 8. Vector
   sorting networks were not written: the table is ahead of the insertion sort at every count from 8 and needs no
   per-architecture code, so a faster small sort has nothing to win here.
4. **A vector quicksort**: a prototype that partitions eight keys at a time with two `vpcompressq`
   (`Avx512F.Compress`) into scratch buffers and finishes ranges of 24 keys or fewer with insertion sort, about 40
   lines, AVX-512 only. 1.7 to 1.8 times faster than `Array.Sort` at 1,000 and 10,000 keys, slower at 256 and below,
   and 2 to 11 times slower than the table. A tuned one (networks at the leaves, in-place partition) would do
   better; it would still be per-architecture code solving a problem the table removes. Did not stick here.
5. **Radix** (2.10): 3.2 to 4.9 times faster than `Array.Sort` from 1,000 keys, slower at 256 and below, 2 to 4
   times slower than the table at the sizes where it beats the sort.

**Integrated** (`perf/simd` commits `43c74ee` and `3977cd8`): `DeepEqualsUnordered.Match` first tries
`PairDistinct`. When the first side holds no fingerprint twice, each entry has one possible partner, the table finds
it, and the pair is compared at once in the second side's enumeration order. A fingerprint the first side lacks or
the second side repeats is a mismatch, as a run of unequal length was before. If the first side repeats a
fingerprint, or a probe passes 32 slots, it returns undecided and the sorting path runs unchanged; pairs already
compared are compared again with the same answers. The table is on the stack up to 64 entries and rented above.
One path for every asset and both architectures. The whole comparison, `SetEquals` of two `HashSet<long>` through
the general path (probe class `UnorderedPhases`, payloads `unordered-before-net10.0.zip` and
`unordered-after2-net10.0.zip`), Skylake, .NET 11.0.1, two tasks on the same processor model:

| Elements | before | after | fingerprint pass alone (both sides) |
|---|---|---|---|
| 4 | 460 | 460 | 55 |
| 10 | 647 | 604 | 128 |
| 16 | 845 | 752 | 201 |
| 64 | 2,481 | 1,959 | 783 |
| 100 | 3,907 | 2,896 | 1,240 |
| 1,000 | 108,222 | 28,553 | 12,114 |
| 10,000 | 1,606,456 | 318,076 | 121,087 |

Level at 4 elements, 1.1 times faster at 16, 1.3 at 64 and 100, 3.8 at 1,000 and 5.1 at 10,000. A first run of the
"after" build landed on Broadwell and agrees: 2,904 ns at 100 and 28,292 at 1,000, against 4,135 and 104,451 for the
old code there on .NET 10. What is left at 1,000 is the fingerprint pass and the comparisons.

The same on N2, .NET 11.0.1 (before → after): 4 elements 299 → 296, 10: 397 → 353, 16: 505 → 424, 64: 1,388 → 1,009,
100: 2,078 → 1,416, 1,000: 35,041 → 13,037, 10,000: 727,851 → 146,495. Level at 4, 1.5 times faster at 100, 2.7 at
1,000 and 5.0 at 10,000: the same shape as x64, with a smaller gain at 1,000 because the sort was cheaper there.

**For the runtime.** `Array.Sort<long>` on .NET 11.0.1 is `GenericArraySortHelper<long>.IntroSort` with
`PickPivotAndPartition` and `InsertionSort`: scalar introsort (insertion sort for 16 elements or fewer, heap sort
as the depth fallback), 334, 221 and 76 bytes of code with no vector register in any of them (compiled with ReadyToRun
off to see them). The .NET 12 daily was not examined. The runtime does contain a vectorized sort: the garbage
collector's `vxsort` (`src/coreclr/gc/vxsort`, added by [dotnet/runtime#37159](https://github.com/dotnet/runtime/pull/37159)),
native code with AVX2 and AVX-512 variants used for the mark list, with an ARM64 NEON port proposed in
[#110692](https://github.com/dotnet/runtime/pull/110692) and several fixes for out-of-bounds reads and a wrong
instruction-set target since ([#75224](https://github.com/dotnet/runtime/issues/75224),
[#134881](https://github.com/dotnet/runtime/pull/134881), [#138578](https://github.com/dotnet/runtime/pull/138578)).
It is C++ inside the GC, reached only above several thousand elements, and not callable from `Array.Sort`. A quick
search found no open proposal to vectorize `Array.Sort` or `Span.Sort` themselves; that is one search, not proof.
What the prototype says about the gain: a first, untuned AVX-512 compress partition already gives 1.7 to 1.8 times
on 1,000 to 10,000 `long` keys and loses below 500, so a managed vector sort would need tuned small-array networks
to matter at the sizes most arrays have; published vector sorts reach several times more than this prototype on
large inputs, and `int` keys would gain more than `long` (sixteen lanes against eight), keyed sorts less. The
change is large: a new sort per element width and per instruction set (AVX2 has no compress and needs a
permutation table, NEON likewise), kept bit-for-bit compatible with the unstable order `Array.Sort` produces today
only in the sense that any unstable order is allowed. A managed prototype inside CoreLib could be measured in the
lab at `D:\repos\deep-equals` if this is pursued; it was not attempted here.

### 2.10b The branch against `main` on the downstream scenarios

The downstream suite, `EqualityBenchmarks` plus a `SequenceBenchmarks` class added on the branch for the shapes
this sweep touched (BenchmarkDotNet `ShortRun` in process; payloads `before1-net10.0.zip`, built from `main`'s
packages, and `after1-net10.0.zip`, the branch before the unordered change; filter
`'*EqualityBenchmarks*' '*SequenceBenchmarks*'`). Generated time in nanoseconds, with the generated-over-hand-written
ratio in brackets, .NET 10:

| Scenario | Skylake: before → after | N2: before → after |
|---|---|---|
| `DateTimeOffset[]` x1000 equals | 2,441 (0.86) → 482 (0.17) | 1,045 (1.04) → 654 (0.65) |
| `int?[]` x1000 equals | 1,016 (0.42) → 257 (0.11) | 656 (0.65) → 302 (0.30) |
| `Reading[]` x1000 equals (`struct { int; long; }`) | 1,226 → 484 | 654 → 654 (pre-check skipped on ARM64 by design) |
| `Vector3[]` x1000 equals | 1,622 (0.72) → 772 (0.35) | 949 (0.42) → 464 (0.20) |
| `Vector3[]` x1000 hash | 6,527 (0.99) → 493 (0.07) | 3,509 (0.84) → 971 (0.23) |
| `Matrix4x4[]` x100 equals | 741 (1.12) → 192 (0.30) | 337 (0.64) → 245 (0.46) |
| `Matrix4x4[]` x100 hash | 2,062 (0.46) → 282 (0.06) | 1,056 (0.40) → 528 (0.20) |
| `ReadOnlyCollection<double>` x1000 equals | 4,085 (0.30) → 986 (0.09) | 1,936 (0.31) → 628 (0.10) |
| `ReadOnlyCollection<double>` x1000 hash | 4,460 (0.43) → 550 (0.06) | 2,754 (0.59) → 808 (0.17) |
| `ReadOnlyCollection<double>` x16 equals | 77 (0.31) → 138 (0.65) | 36 (0.32) → 77 (0.70) |
| `ReadOnlyCollection<double>` x16 hash | 103 (0.55) → 108 (0.61) | 59 (0.71) → 52 (0.62) |
| `string[]` x100 hash | 1,193 (0.54) → 1,129 (0.59) | 690 (0.68) → 593 (0.58) |
| `IReadOnlyList<OrderLine>` x100 equals | 974 (0.47) → 1,033 (0.51) | 574 (0.72) → 524 (0.65) |
| `DateTimeOffset[]` x1000 hash | 13,027 (7.97) → 12,366 (7.54) | 5,785 (6.47) → 5,314 (5.95) |
| TreeNode x585 (Tree) hash, which walks `List<TreeNode>` | 10,551 (2.64) → 8,869 (2.81) | 7,359 (3.42) → 5,768 (2.67) |
| TreeNode x585 (Path) equals | 13,857 (2.90) → 16,103 (3.31) | 9,512 (3.26) → 9,435 (3.23) |

Every other scenario of the shared suite moved by less than the run-to-run spread on both processors (Customer,
Order, both dictionaries, Payload, Shape, TreeNode under Graph and Tree equality, the records, `double[]`,
`Point3[]`). The Tree hash gains 16 to 22% from the reference-element stream of 2.8. TreeNode equality under Path
read 16% slower on Skylake in this pair of runs and was noise: a second pair on the same processor gave 14,416 before
and 13,993 after, and N2 is flat. The second Skylake pair agrees with the first on every row above
(`DateTimeOffset[]` 2,435 → 617, `int?[]` 970 → 233, `string[]` hash 1,192 → 1,052, Tree hash 10,517 → 9,104).

Two rows need a note.

- **The 16-element list is slower in this run and is not slower in itself.** Both `ReadOnlyCollection<double>`
  scenarios go through one generated method, and BenchmarkDotNet ran the 1,000-element one first. With the copy path
  in place that run never enters the element loop, so the loop was compiled at the final tier without a profile:
  two plain interface calls per element, where the profile of a run that does loop gives guarded devirtualization
  and inlines the indexer. Seen in the final-tier code of the method warmed each way, on this machine without
  timing: warmed on 16 elements it has the same devirtualized loop before and after the change (1,277 and 1,348
  bytes); warmed on 1,000 it is 5,570 bytes with `IReadOnlyList<double>.get_Item` called twice per element. A process
  that compares long lists first and short ones later through one comparer pays that, about 4 ns an element here.
  Confirmed on Batch: the 16-element scenario run alone with the final build takes 76.1 ns on Skylake, against 76.3
  before the change (filter `'*SequenceBenchmarks*Equals*x16*'`, payload `after2-net10.0.zip`).
- **The hash of a `DateTimeOffset[]` is 6 to 8 times the hand-written loop** before and after: each element is
  `Combine(Hash(ticks), Hash(offset))`, three finalizations. That belongs to section 1.2, not to a vector.

The final build (with the unordered change, payload `after2-net10.0.zip`) on .NET 11.0.1 ran on Broadwell, so its
times are not comparable with the Skylake columns; its generated-over-hand-written ratios are: `DateTimeOffset[]`
equals 0.31, `int?[]` 0.17, `Vector3[]` equals 0.16 and hash 0.09, `Matrix4x4[]` equals 0.25 and hash 0.03,
`ReadOnlyCollection<double>` x1000 equals 0.07 and hash 0.07, `string[]` hash 0.58, TreeNode under Path 3.04 against
3.22 for `main` on the same processor on .NET 10. No scenario of the shared suite is worse than on `main`.

The final build on Skylake, .NET 10, against the same `main` run as above: `DateTimeOffset[]` equals 2,435 → 612,
`int?[]` 970 → 314, `Reading[]` 1,223 → 611, `Vector3[]` equals 1,626 → 758 and hash 6,507 → 496,
`ReadOnlyCollection<double>` x1000 equals 4,116 → 1,000 and hash 4,061 → 524, Order 599 → 582, Payload 279 → 264,
TreeNode under Path 14,416 → 13,856. In that run the hash of `Dictionary<SkuId,int>` read 527 ns against 443 and the
hash of `int?[]` 1,880 against 1,539; the two earlier runs of the branch read 456 and 452, and 1,545 and 1,678, and
neither hash is touched by anything on the branch, so both are taken as spread and are not resolved further.

N2 on .NET 11.0.1, `main` against the branch before the unordered change (the `net10.0` builds run by
roll-forward), generated nanoseconds: `DateTimeOffset[]` equals 1,071 → 654, `int?[]` 654 → 302, `Vector3[]` equals
948 → 464 and hash 3,381 → 973, `Matrix4x4[]` equals 335 → 245 and hash 1,051 → 528, `ReadOnlyCollection<double>`
x1000 equals 1,919 → 629 and hash 2,640 → 807, `Reading[]` 654 → 654, `string[]` hash 728 → 665, TreeNode (Tree) hash
7,509 → 5,759, TreeNode under Path 9,203 → 9,204, and every other shared scenario within 4%. The 16-element list reads
35.9 → 78.3 in the full run, the same ordering artifact, and 35.6 when that scenario runs alone with the final build
on .NET 10. N2 confirms every row of the table above on both runtimes.

The `string[]` and Tree hash rows matter for 2.8: these builds target `net10.0`, so they contain the `Streaming`
loop for reference elements, and on .NET 11 they are still ahead of `main`'s generic `HashSpan` by 9 and 23% on N2.
That is the generated code itself, and it disagrees with the probe of 2.8, where the hand-written `Streaming` loop
lost on .NET 11.

*Settled with builds that target `net11.0`*, one emitting `HashSpan` for reference elements and one the `Streaming`
loop, on .NET 11.0.1 (payloads `gateA-net11.0.zip` and `gateB-net11.0.zip`, filter on the `GetHashCode` rows below;
both x64 tasks landed on Broadwell), generated nanoseconds, `HashSpan` → loop:

| Scenario | Broadwell | N2 |
|---|---|---|
| TreeNode x585 (Tree) hash | 11,565 → 9,013 | 7,507 → 5,750 |
| `string[]` x100 hash | 1,300 → 1,367 | 731 → 664 |
| `IReadOnlyList<OrderLine>` x100 hash | 3,493 → 3,515 | 1,573 → 1,623 |
| Order hash | 1,067 → 1,122 | 534 → 543 |
| TreeNode x585 (Graph) hash, a shallow hash of eight children | 60.8 → 59.4 | 24.6 → 29.2 |

The loop is 22 to 23% ahead where the element hash is a real call into another core, on both processors; a list
of strings is 9% ahead on N2 and 5% behind on Broadwell, unresolved; the rest is level. So the gate of 2.8 was wrong
to stop at .NET 10: the probe's `Streaming` loop lost on .NET 11 because the string hash stopped being inlined into
that particular loop, which the generated code never relied on. The last row is the one loss, on N2 on both
runtimes (25.0 → 29.4 on .NET 10): a container whose element is in its own cycle hashes its elements shallowly, a
count or a few words, and for so cheap an element hash the unrolled generic loop is the better form. Integrated:
the loop is emitted for targets whose core library is version 10 or later, except for a container whose element
is in its own cycle.

### 2.11 JIT and runtime candidates

Places where the runtime or the JIT does worse than it could, found while measuring the above. Each is stated with
how sure the observation is and what a quick search of dotnet/runtime turned up; nothing was posted there. An entry
stays here only if the problem is still present on .NET 11.0.1.

Fixed in .NET 11 and so not a candidate: the shared generic stream that called a reference type's element hash through
a runtime lookup (2.8), which matters to this repository on .NET 10 only; and `Guid` and `Int128` spans in
`SequenceEqual<T>`, which .NET 11 compares as bytes.

1. **A struct returned by an inlined getter is copied to the stack before a constant-length `SequenceEqual`, and the
   unrolled compare then reads the copy with loads that overlap two stores** (the listing in 2.3). Two candidates in
   one: the copy is avoidable, and where it is kept the unrolled compare could use loads that match the stores. Cost
   7 ns per compare of a 24-byte struct on Skylake and Broadwell. .NET 8, 10 and 11.0.1, x64 (on .NET 11.0.1: 2.4 ns
   for the component chain against 10.1 for the byte compare on Skylake, 2.9 against 10.8 on Broadwell); on N2 the same
   shape costs 0.5 ns. Minimal method, with `P` an auto-property of a struct of three doubles on a class:
   `static bool Same(in S x, in S y) => MemoryMarshal.AsBytes(new ReadOnlySpan<S>(in x)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<S>(in y)));`
   inlined into `static bool Eq(C a, C b) => Same(a.P, b.P);` (the probe's `Bits.SeqEqual` and `Run.P`).
   Expected: compare straight from the two objects, or at least loads of 16 and 8 bytes that match the stores.
   No upstream issue was searched for this one. Certain as an observation.
2. **`(v << n) | (v >>> (32 - n))` on `Vector128<uint>` is not recognized as a rotate.** x64 with AVX-512VL gets
   `vpslld`, `vpsrld`, `vpor` instead of `vprold`; ARM64 gets `shl`, `ushr`, `orr` instead of `shl` + `sri` (or
   `ushr` + `sli`). The hand-written forms are 9 to 12% faster in a loop whose body is add, rotate, multiply. The
   N2 listing, identical on .NET 10 and .NET 11.0.1:

   ```
   mul     v19.4s, v19.4s, v17.4s
   add     v16.4s, v16.4s, v19.4s
   shl     v19.4s, v16.4s, #13
   ushr    v16.4s, v16.4s, #19
   orr     v16.4s, v19.4s, v16.4s
   mul     v16.4s, v16.4s, v18.4s
   ```

   The Skylake listing, with EVEX encoding available (`X64 + VEX + EVEX`), identical on .NET 10 and .NET 11.0.1:

   ```
   vpmulld  xmm3, xmm1, xmmword ptr [rax+4*rdx]
   vpaddd   xmm0, xmm3, xmm0
   vpslld   xmm3, xmm0, 13
   vpsrld   xmm0, xmm0, 19
   vpor     xmm0, xmm0, xmm3
   vpmulld  xmm0, xmm0, xmm2
   ```

   Expected: `vprold xmm0, xmm0, 13` there, and `shl` + `sri` (or `ushr` + `sli`) on ARM64. Measured cost on .NET 11,
   Skylake, 8,192 bytes through this loop: 2,725 ns as written against 2,454 with `Avx512F.VL.RotateLeft`. Minimal
   method: `static Vector128<uint> Rol(Vector128<uint> v) => (v << 13) | (v >>> 19);`. No upstream issue about
   recognizing a vector rotate was found. Certain as an observation on both architectures.
3. **`MemoryExtensions.SequenceEqual<T>` still takes the `IEquatable<T>` loop for `DateTime`, `TimeSpan`, `DateOnly`
   and `TimeOnly` on .NET 11.0.1**, whose `Equals` is exactly a comparison of their bytes
   (`RuntimeHelpers.IsBitwiseEquatable<T>` answers false for them; it answers true for `Guid` and `Int128` since
   [dotnet/runtime#130644](https://github.com/dotnet/runtime/pull/130644)).
   [#130723](https://github.com/dotnet/runtime/pull/130723) proposes generalizing the test to value types whose
   `Equals` is field by field, which would cover them; its state was not checked. Probably nothing left to send.
4. **`DateTimeOffset.Ticks` and `Offset` are expensive reads** (2.5): comparing two values through them costs 3 times
   the stored fields on x64, and 36 ns on .NET Framework. Not a defect so much as a trap; `EqualsExact` goes the same
   way.
5. **`System.IO.Hashing` 11.0.1 ships `net10.0`, `net11.0`, `net462` and `netstandard2.0` builds only.** The first
   two hold `Vector128`, `Vector256` and now `Vector512` code; the other two are scalar, and a .NET 8 or .NET 9
   consumer of 11.0.1 resolves the scalar `netstandard2.0` build (10.0.12 had vector `net8.0` and `net9.0` builds and
   no `Vector512`). Scalar XxHash3 loses to a plain xxHash32 loop from about 100 bytes (2.9). The 240-byte boundary
   below which no build uses vectors is the algorithm's own. A packaging matter more than a code one. Timed on
   Skylake, .NET 11.0.1, the 11.0.1 `net10.0` build is the same as 10.0.12's at every length (16 bytes 10.1 ns against
   10.1, 64: 15.2 / 14.3, 256: 43.0 / 42.4, 1,024: 71.1 / 70.8, 8,192: 428 / 426), and with
   `DOTNET_PreferredVectorBitWidth=512`, which makes `Vector512.IsHardwareAccelerated` true there, it does not move
   (8,192 bytes: 428 ns): the 512-bit code brings nothing on this processor. Payload `probe6-h11-net10.0.zip`,
   filter `*BlockHash*Xxh3*`.
6. **`Array.Sort` of primitive keys is a scalar introsort on .NET 11.0.1**, while the runtime ships a vectorized sort
   inside the GC only. Large; the analysis, the prototype numbers and the upstream links are in 2.10a.
7. **The experimental SVE API changed between .NET 10 and .NET 11**: a `net10.0` build calling
   `Sve.CreateWhileLessThanMask8Bit(int, int)` throws `MissingMethodException` on .NET 11.0.1. Expected of an
   experimental API, and a reason not to ship code on it.

### 2.12 .NET 11

The `net10.0` probe build run on .NET 11.0.1 by roll-forward, as a `net10.0` consumer on .NET 11 runs. One run per
processor: Skylake, Broadwell and N2 for the value and stream classes, Skylake for the block classes.

- **The constant-length `SequenceEqual` in place now matches the explicit vector compare** on Skylake: `Matrix4x4`
  3.74 → 2.46 ns (explicit 2.39), 8 doubles 3.70 → 2.46, `Vector3` 2.92 → 2.15, `Guid` 2.50 → 1.65. On N2 it moves
  less: `Matrix4x4` 3.09 → 2.79 (explicit 2.22). A hand-written vector compare of a single value has nothing left to
  offer on x64 under .NET 11.
- **The getter-copy stall is unchanged**: 3 doubles through a getter 10.1 ns on Skylake on both runtimes, `Vector3`
  8.5; on N2 `Vector3` 5.5 → 6.4.
- **The shared generic stream is fixed and `Streaming` is slower** (table in 2.8).
- **Unchanged within noise**: the `DateTimeOffset` rules (Skylake x100: 377 / 136 / 119; N2: 108 / 110 / 74), the
  vector lane stream and its rotate (Skylake 8,192 bytes: 2,725 shift-or, 2,454 `vprold`, 1,871 scalar), and the
  dictionary entry forms (Skylake x100: scalar 464, four entries into `Vector128.Create` 370).
- **The experimental SVE surface changed**: the `net10.0` build's `Sve.CreateWhileLessThanMask8Bit(int, int)` is
  missing on .NET 11.0.1, so that probe case is skipped there.
- `RuntimeHelpers.IsBitwiseEquatable<T>` is now true for `Guid` and `Int128`.
- **The element loop over `int?` is 2.2 times faster** on Skylake (x100: 289 → 130 ns), so the byte pre-check of 2.4
  gains less there: 130 → 68 in this run against 289 → 48 on .NET 10. The padded struct is unchanged (178 → 74).
- **Blocks are unchanged**: `BlockEquals` of 1, 4, 16 and 64 doubles 7.6, 6.7, 10.7 and 25.8 ns (9.6, 8.0, 12.9, 21.4
  on .NET 10); XxHash3 from the 10.0.12 package 10.1, 14.3, 42.4, 70.8 and 426 ns at 16, 64, 256, 1,024 and 8,192
  bytes; the aggregate sequences of 2.2 (`Vector3[]` x100 equals 178 → 58, hash 618 → 79).
- The 64-bit multiply fold used as a reference line got faster (1,024 bytes: 200 → 148 ns), which belongs to
  section 1.

## 3. System.HashCode

Whether .NET's own `System.HashCode` can be made faster with SIMD, 64-bit operations, a different mixing function or
tighter code, measured on a copy of the runtime's source against modified variants. Prototype outside the repository,
in `D:\repos\deep-equals\scratch\syshash` (probe project, payload zips, disassembly, quality output and downloaded
results).

### 3.0 Where this stands

Everything is measured against the real type on .NET 11.0.1 (§3.1); ratios are time against it in the same run.

| What | Hash values | Result on .NET 11 | Verdict |
|---|---|---|---|
| `AddBytes`: hold the four lanes in locals in the block loop (§3.8) | same | N2: half the time from 32 bytes up. Broadwell: 0.80 at 1,024 bytes, 0.76 at 4,096. Skylake: 0.87 to 0.88. The same in the .NET 11 file's span style | **stuck**; a four-line library change, being measured inside a CoreLib build in §4.9 |
| `AddBytes` below 16 bytes on x64: the private `Add(int)` is called, not inlined, in the shipped type (§3.8) | same | the same source compiled with profile data is 15 to 40% faster at 4 to 15 bytes on Skylake and Broadwell; no gap on N2 | **stuck as a candidate for x64**; needs a CoreLib build to measure |
| Callers: `AddBytes(MemoryMarshal.AsBytes(span))` in place of an `Add` loop over a primitive collection (§3.7) | same | 2.2 to 2.4 times faster on Skylake today; 7 to 17% on N2 today, 2.2 to 2.6 times with the lanes in locals | **stuck**; needs no runtime change |
| `Combine` and `Add`: a multilinear 64-bit mixer, `ML`, in place of xxHash32 (§3.6, §3.7) | change | `Combine` in the latency shape 0.52 to 0.61 (Skylake), 0.54 to 0.58 (Broadwell), 0.65 to 0.70 (N2); `Add` loop 0.47 (Skylake), 0.74 to 0.80 (N2); passes the quality checks. End to end: 17 to 27% on integer keys, nothing measurable on keys with a string | **stuck** as the best mixer found, for 64-bit targets only: in a 32-bit process it is 1.35 to 3.7 times slower than xxHash32, which would stay there behind `TARGET_64BIT`. An algorithm change the contract permits; the stream's gain needs .NET 11's JIT |
| `AddBytes`: a function built for bytes (§3.8) | change | 3 to 11 times faster at 4 KB, level to 5 times from 16 to 256 bytes | **stuck as a finding**; which function is open |
| `Combine`: `AggressiveInlining` (§3.6) | same | NativeAOT: 13 to 26% in the throughput shape, nothing in the latency shape. With the JIT's default PGO: nothing | **win too small** on its own |
| `MumF1` (multiply-fold, 4 values per 128-bit product) | change | `Combine` latency 0.61 to 0.79; as a stream slower than xxHash32 on N2 | superseded by `ML` |
| `NH`, `MumW2` | change | pass quality; slower than `ML` | superseded |
| xxHash64 | change | slower than xxHash32 almost everywhere | **did not stick** |
| Vector lanes (`Combine` and `AddBytes`) | same | 1.2 to 2.9 times slower | **did not stick** |
| AES rounds for `Combine` | change | slower than `ML` everywhere; 1.3 to 6.9 times slower than xxHash32 on N2; needs three rounds and a fallback | **did not stick** |
| CRC32 | change | fastest, and fails every quality check | **blocked by the type's goals** |
| One multiply-fold alone (`MumW1`, `MumA`), a one-multiply finalizer on xxHash32 (`XxFin1`), two AES rounds | change | fail avalanche or collide | **did not stick** |
| `Add` bookkeeping rewrites with the same values (`CopyAI`, `CopyQ`) | same | nothing, or 2.2 to 2.9 times slower on N2 | **did not stick** |

JIT candidates on .NET 11 (§3.9), x64 only: a value carried round a loop is kept on the stack when the loop holds
`mul` or `mulx` (a factor of 2.2 to 2.7 on a minimal loop, 23 to 41% on a byte hash; the open upstream pull request
in that area does not fix it, and §4.6 has a patch); 64-bit constants are rebuilt at every use inside loops (a
factor of 2.8 on a minimal loop, 5 to 40% on the 64-bit `Combine` variants in a loop; an open upstream issue).
Flattening of addition trees was measured and costs nothing here. The .NET 11 rewrite of `AddBytes` cost its block
loop 5 to 10% on x64, which holding the lanes in locals recovers.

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

**.NET 11 is the baseline.** `HashCode.cs` at tags `v11.0.0` and `v11.0.1` is byte-identical to `main`, and `v8.0.34`
and `v10.0.16` are byte-identical to `v8.0.0`. So there are two versions of the source: the .NET 8 and 10 one, and the
.NET 11 one, which differs only in `AddBytes` (span slicing and `BitConverter.ToInt32` in place of `ref byte`
arithmetic; same values). Everything below is judged against the real type on .NET 11.0.1; .NET 10 and .NET 8 are
beside it for history.

### 3.2 How it is measured, and whether the copy can stand in for the real type

The probe (`D:\repos\deep-equals\scratch\syshash\Probe`, targets `net10.0` and `net8.0`) holds:

- **`Sys`**: the real `System.HashCode`, called directly.
- **`Copy`**: `HashCodeCopy`, the `v10.0.0` file with three edits: the type's name, the seed (below), the two resource
  strings. Its `AddBytesMain` method is `main`'s `AddBytes`, verbatim, so both versions of the source are present on
  every runtime.
- the variants of §3.4.

The copy's seed is the running process's real seed, read from `System.HashCode`'s private `s_seed` by reflection into a
`static readonly` field, so the JIT folds it to a constant exactly as it does in the runtime, and the copy can be
checked value for value. `Probe.dll --check` asserts, on each runtime, that `HashCodeCopy.Combine` of 1 to 8 values,
`Add` loops, `AddBytes` and `AddBytesMain` of 0 to 300 bytes after 0 to 5 queued values all return exactly what
`System.HashCode` returns; it passes on .NET 8.0.34, 10.0.16 and 11.0.1.

**The copy performs like the real type.** The tier-1 machine code of a `Combine` loop is the same for both (§3.3),
and every run below has `Sys` and `Copy` side by side; on Neoverse N2 they agree to the third digit (`Combine` of
1 to 8 `int`, .NET 11: 1.03 / 1.03, 1.38 / 1.38, 1.67 / 1.67, 2.77 / 2.77, 3.15 / 3.15, 3.46 / 3.46, 3.91 / 3.92,
4.23 / 4.23 ns). Where the two differ in a table the cause is named there.

**Two call shapes** for `Combine` of `int`, because they stress different things:

- *throughput* (`CombT1` to `CombT8`): `for (i = 0; i < 1024; i++) s += Combine(d[i], ..., d[i + n - 1])`. Calls are
  independent, so the processor overlaps them; the time is bound by instruction count and multiplier ports.
- *latency* (`CombL1`, `L2`, `L4`, `L8`): `j = h & 1023; h = Combine(d[j], ..., d[j + n - 1])`. Each call's inputs are
  read at an index taken from the previous hash, as a `Dictionary` lookup reads a bucket at an index taken from the
  hash; the time is the dependency chain through the hash plus one load.

Times are nanoseconds per `Combine` call. Typed inputs (`long`, `double`, `Guid`, `decimal`, `string`, an eight-member
mix), `Add` loops of 8, 64 and 1,000 values, and `AddBytes` of 4 to 4,096 bytes are separate classes.

**A measurement trap, found and fixed.** In the first runs the first benchmarks of a process were measured while the
runtime was still promoting code to tier 1: the seven iterations of one `Add` loop ranged from 39 to 227 ns. The
in-process toolchain keeps jitting new code, which keeps postponing tier-1 promotion. From payload `p3` on, each
class's setup calls all of its benchmark methods for three rounds with pauses before BenchmarkDotNet measures any
(`Warm.cs`). Tables below come from `p3` or later unless they say otherwise.

### 3.3 What the .NET 11 JIT already makes of the type: "same algorithm, better code"

Read from `DOTNET_JitDisasm` on .NET 11.0.1, x64, tier 1.

**`Combine` is already as good as xxHash32 allows.** `HashCode.Combine<int, int>` is fully inlined into its caller
(no call, no box, no dispatch for `value?.GetHashCode() ?? 0`), the seed is a constant, and `MixEmptyState() + 8`
folds into one immediate. The whole of `s += HashCode.Combine(d[i], d[i + 1])`:

```asm
mov      r10d, edx
imul     r10d, dword ptr [rax+4*r10+0x10], 0xC2B2AE3D   ; hc1 * Prime3
add      r10d, 0xB5C13D18                                ; + (seed + Prime5 + 8)
rol      r10d, 17
imul     r10d, r10d, 0x27D4EB2F                          ; * Prime4
inc      edx
cmp      edx, r8d
jae      RNGCHKFAIL
mov      r9d, edx
imul     r9d, dword ptr [rax+4*r9+0x10], 0xC2B2AE3D      ; hc2 * Prime3
add      r10d, r9d
rol      r10d, 17
imul     r10d, r10d, 0x27D4EB2F
mov      r9d, r10d ; shr r9d, 15 ; xor r9d, r10d
imul     r10d, r9d, 0x85EBCA77                           ; MixFinal
mov      r9d, r10d ; shr r9d, 13 ; xor r9d, r10d
imul     r10d, r9d, 0xC2B2AE3D
mov      r9d, r10d ; shr r9d, 16 ; xor r9d, r10d
add      ecx, r9d
```

Six multiplies and nothing to remove. The same holds at 8 values (18 multiplies, all inlined) and on .NET 10 and
.NET 8. Adding `AggressiveInlining` to `Combine` (`CopyInl`) changed nothing on Skylake or N2 (.NET 10, `p1`: every
arity within 1% of `Copy` except two noisy cells; the same on .NET 11 in `p5`), because with its default dynamic PGO
the JIT inlines a hot `Combine` already. **Did not stick: nothing to gain where there is profile data.** Without
profile data (`DOTNET_TieredPGO=0`, NativeAOT) `Combine` is a call; §3.6 measures that case.

**An `Add` loop is already held in registers.** `var hc = new HashCode(); foreach (int v in d) hc.Add(v); return
hc.ToHashCode();` compiles, at tier 1 with the default dynamic PGO, to one loop with `Add<T>` and the private
`Add(int)` inlined and all eight fields of the struct in registers (`_v1`..`_v4` in `eax`, `edx`, `r8d`, `r10d`; the
queue in `r9d`, `r11d`, `ebx`; `_length` in `esi`/`r14d`); the four `Round`s run every fourth iteration. What is left
is the queue's position test, three compare-and-branch pairs per value. So there is no missed struct promotion on
.NET 11 (nor on .NET 10). §3.7 has the timings, including two rewrites of the bookkeeping that did not help.

**`AddBytes` is the one place where the C# costs something** (a library matter, not a JIT one). The block loop reads
and writes the four lanes through `this`, and the JIT cannot keep them in registers because the span being hashed may
alias the struct. .NET 10's loop, per 16 bytes:

```asm
mov      edx, dword ptr [rbx]            ; _v1
imul     eax, dword ptr [rdi], 0x85EBCA77
add      edx, eax
rol      edx, 13
imul     edx, edx, 0x9E3779B1
mov      dword ptr [rbx], edx            ; _v1 again: a store the next iteration loads
...                                      ; the same for _v2, _v3, _v4
add      dword ptr [rbx+0x1C], 4         ; _length
add      rdi, 16
```

Each lane's dependency chain is add, rotate, multiply (5 cycles on Intel) plus a store-to-load forward (about 4 to 5
more). §3.8 measures holding the lanes in locals.

### 3.4 The variants

All take the same inputs as `Combine`: the 32-bit `GetHashCode()` of each value, `h1..hn`. `Pk(a, b)` is
`a | (ulong)b << 32`. Words: `w0 = Pk(h1, h2)`, `w1 = Pk(h3, h4)`, a missing value is 0. `Mum(a, b)` is multiply-fold:
the 128-bit product of two 64-bit words, high half xor low half (x64 `mulx` + `imul`, ARM64 `umulh` + `mul`).
`Fold(h) = (int)(h ^ (h >> 32))`. Secrets `K0..K3` are 64 random bits each per process (`K1..K3` odd);
`Ln = K1 + n * K2` carries the number of values; `Q0..Q7` are 32-bit secrets. Each variant has a `Combine` for 1 to 8
values generated by `gen.py`; the ones that went furthest also have a streaming struct whose `Add`...`ToHashCode`
equals their `Combine` (checked by `--check`), as the contract requires.

| Variant | Values change | Definition |
|---|---|---|
| `CopyInl` | no | The copy with `AggressiveInlining` on `Combine`. |
| `V128` | no | xxHash32's four lanes in one `Vector128<uint>` for 4 or more values: `acc = RotL(acc + in * Prime2, 13) * Prime1`, lanes extracted for the scalar `MixState`. |
| `XxFin1` | yes | xxHash32 with `MixFinal` replaced by one 64-bit multiply: `Fold(hash * K1)`. |
| `XxH64` | yes | xxHash64 over the words (reference): under 4 words `h = K0 + P5 + 4n`, a tail round per word; 4 words use the four lanes and the four merge rounds; xxHash64's avalanche; low 32 bits. |
| `MumW1` | yes | Each block of 4 values but the last: `S = Mum(w0 ^ S, w1 ^ K1)`, `S` starting at `K0`. Last block: `Fold(Mum(w0 ^ S, w1 ^ Ln))`. One multiply-fold for up to 4 values, two for up to 8. |
| `MumW1B` | yes | `MumW1` with `Mum` written as `Math.BigMul(a, b, out lo)`. |
| `MumA` | yes | One word per multiply-fold against a secret: `S = Mum(w ^ S, K1)`, last `Fold(Mum(w ^ S, Ln))`. |
| `MumW2` | yes | `MumW1`'s blocks; last block as rapidhash and wyhash finish: `a = w0 ^ S; b = w1 ^ K1; (hi, lo) = a * b; Fold(Mum(lo ^ K2 ^ n, hi ^ K1))`. Two multiplies deep at any size. |
| `MumF1` | yes | `MumW1`'s blocks; last block `h = Mum(w0 ^ S, w1 ^ Ln); return (int)((h * K3) >> 32)`. One multiply-fold and one plain multiply. |
| `NH` | yes | One 32x32 to 64-bit multiply per pair of values, as UMAC's NH and XXH3's accumulator do, on one 64-bit accumulator: `acc = Ln; acc += (ulong)(h1 ^ Q0) * (h2 ^ Q1) + Pk(h2, h1);` likewise `(h3, h4)` with `Q2, Q3` and so on; then `acc ^= acc >> 32; return (int)((acc * K3) >> 32)`. Adding the pair itself keeps a pair distinguishable when one factor is zero. Needs no 128-bit product, so the same code suits 32-bit targets. Streaming: the accumulator is scrambled (`acc = (acc ^ acc >> 31) * K1`) before every ninth value. |
| `ML` | yes | Multilinear: every value is multiplied by the 64-bit odd secret of its position and the products are summed: `acc = Ln + h1 * M0 + h2 * M1 + ... + h8 * M7` modulo 2^64; then `acc ^= acc >> 32; return (int)((acc * K3) >> 32)`. `M0..M7` are eight more secrets. Streaming: `_acc += (uint)value * M[n & 7]`, the accumulator scrambled (`acc = (acc ^ acc >> 31) * K1`) before every ninth value, `Ln` added in `ToHashCode`; the state is one `ulong` and a count. |
| `ML32` | yes | `ML` with 31-bit odd secrets (`Q0..Q7`), so that each product is an exact 32x32 to 64-bit multiply and x64 can take the secret as an immediate of `imul`. |
| `Aes` | yes | Up to 4 values as one 128-bit block: `x = block ^ KV0; x = AESENC(x, KV1 ^ n); x = AESENC(x, KV2)`, low 32 bits. 5 to 8 values: one more round absorbing the second block. ARM64: `AESE` with a zero key, `AESMC`, xor key. |
| `Aes3` | yes | `Aes` with a third closing round. |
| `Crc` | yes | `c = seed + n; c = crc32c(c, word)` per word (hardware CRC32C), returned as is. A speed ceiling, not a candidate. |

### 3.5 Hash quality

`Probe.dll --quality`, deterministic and not a timing, run for three sets of secrets (`PROBE_SEED=1`, `2`, `3`;
xxHash32 runs with the process's real random seed). For each structured input set: full 32-bit collisions (a random
function gives about 128 over 2^20 inputs), and chi-squared per degree of freedom of the bucket counts for the hash
modulo a prime near the set's size (`Dictionary`), its low bits and its high bits (1.0 is a uniform spread).
Avalanche: over 20,000 random inputs, flip each input bit and record how often each output bit flips; the bias is the
distance from one half (the noise floor of this sample is about 0.003 mean, 0.015 worst).

Collisions, range over the three seeds:

| Input set (inputs) | xxHash32 | MumW1 | MumW2 | MumF1 | NH | XxH64 | Aes3 | Crc |
|---|---|---|---|---|---|---|---|---|
| 1 value, 0..2^20 (1,048,576) | 0 | 111 to 128 | 137 to 148 | 113 to 145 | 117 to 134 | 120 to 128 | 92 to 176 | 0 |
| 1 value, multiples of 4096 (1,048,576) | 0 | 118 to 144 | 126 to 138 | 116 to 148 | 144 to 145 | 102 to 130 | 112 to 160 | 0 |
| 2 values, grid 0..1023 x 0..1023 (1,048,576) | 0 | 172 to 209 | 121 to 133 | 101 to 142 | 120 to 152 | 134 to 151 | 128 to 160 | 0 |
| 2 values, grid in the top 10 bits (1,048,576) | 0 | 194 to 204 | 108 to 141 | 103 to 136 | 126 to 132 | 124 to 130 | 140 to 180 | 0 |
| 2 values, a*0x10001 and -b (1,048,576) | 0 | 124 to 130 | 111 to 151 | 131 to 136 | 119 to 130 | 122 to 130 | 124 to 156 | 0 |
| 3 values, i, i+1, i+2 (1,048,576) | 0 | 113 to 127 | 115 to 142 | 117 to 142 | 118 to 145 | 111 to 124 | 128 to 140 | 0 |
| 4 values, grid 0..31 each (1,048,576) | 30 to 209 | 183 to 226 | 121 to 143 | 117 to 139 | 125 to 158 | 108 to 143 | 64 to 128 | 0 |
| 5 values, only the second varies (1,048,576) | 0 | 130 to 145 | 117 to 134 | 123 to 134 | 112 to 147 | 129 to 143 | 120 to 137 | 0 |
| 8 values, only the last varies (1,048,576) | 0 | 112 to 142 | 136 to 149 | 120 to 131 | 120 to 138 | 139 to 150 | 124 to 156 | 0 |
| 8 values, aaaabbbb grid (1,048,576) | 28 to 30 | 116 to 129 | 112 to 132 | 128 to 147 | 119 to 133 | 107 to 124 | 107 to 134 | 0 |
| 2 values, at most two bits set (2,081) | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| 4 values, every arrangement of 8 special values (4,096) | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| arity 1 to 8, zero padded (32,768) | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |

Bucket spread, lowest to highest chi-squared per degree of freedom over the ten sets of 2^20 inputs and three seeds:

| Buckets | xxHash32 | MumW1 | MumW2 | MumF1 | NH | XxH64 | Aes3 | Crc |
|---|---|---|---|---|---|---|---|---|
| hash mod prime | 0.998 to 1.003 | 0.996 to 1.005 | 0.997 to 1.002 | 0.997 to 1.003 | 0.996 to 1.022 | 0.998 to 1.003 | 0.997 to 1.003 | 0.928 to 1.131 |
| low 20 bits | 0.997 to 1.002 | 0.982 to 1.079 | 0.997 to 1.002 | 0.997 to 1.002 | 0.998 to 1.003 | 0.997 to 1.003 | 0.998 to 1.003 | 0.000 to 3.000 |
| high 20 bits | 0.996 to 1.003 | 0.981 to 1.079 | 0.998 to 1.002 | 0.997 to 1.002 | 0.998 to 1.003 | 0.997 to 1.002 | 0.998 to 1.002 | 0.000 to 2.994 |

Avalanche, mean bias / worst bias, the worse of the three seeds:

| Values | xxHash32 | MumW1 | MumW2 | MumF1 | NH | XxH64 | Aes3 | Crc |
|---|---|---|---|---|---|---|---|---|
| 1 | 0.0029 / 0.014 | 0.1441 / 0.475 | 0.0029 / 0.016 | 0.0029 / 0.013 | 0.0030 / 0.016 | 0.0028 / 0.013 | 0.0028 / 0.017 | 0.5000 / 0.500 |
| 2 | 0.0029 / 0.014 | 0.1640 / 0.474 | 0.0028 / 0.013 | 0.0031 / 0.026 | 0.0029 / 0.014 | 0.0028 / 0.014 | 0.0028 / 0.013 | 0.5000 / 0.500 |
| 3 | 0.0028 / 0.014 | 0.0029 / 0.055 | 0.0029 / 0.015 | 0.0029 / 0.014 | 0.0029 / 0.014 | 0.0028 / 0.014 | 0.0028 / 0.014 | 0.5000 / 0.500 |
| 4 | 0.0029 / 0.014 | 0.0029 / 0.013 | 0.0029 / 0.013 | 0.0029 / 0.014 | 0.0028 / 0.013 | 0.0028 / 0.013 | 0.0029 / 0.016 | 0.5000 / 0.500 |
| 5 | 0.0029 / 0.014 | 0.0297 / 0.481 | 0.0029 / 0.015 | 0.0028 / 0.016 | 0.0028 / 0.019 | 0.0028 / 0.016 | 0.0029 / 0.015 | 0.5000 / 0.500 |
| 8 | 0.0028 / 0.014 | 0.0028 / 0.014 | 0.0028 / 0.013 | 0.0028 / 0.015 | 0.0029 / 0.016 | 0.0028 / 0.015 | 0.0029 / 0.014 | 0.5000 / 0.500 |

What this decides:

- **`MumW2`, `MumF1`, `NH`, `XxH64` and `Aes3` are indistinguishable from a random function** on every set, and their
  avalanche is at the noise floor, as xxHash32's is. They pass.
- **`ML`, added after these tables were made, passes the same checks** (output in `quality\ml-seed1.txt` to
  `ml-seed3.txt`): 93 to 149 collisions on nine of the ten sets of 2^20 inputs, none on the three small sets,
  chi-squared per degree of freedom 0.991 to 1.003 by every bucketing, avalanche mean bias 0.0028 to 0.0030 with a
  worst pair of 0.011 to 0.022 over the three seeds. On the tenth set, two values varying only in their top 10 bits,
  it gave 175, 265 and 66 collisions on the three seeds: a sum of multiples of two secrets is a lattice, so on grid
  inputs the count swings more from seed to seed than a random function's would (xxHash32 does the same on the
  4-value grid, 30 to 209). The spread into buckets is unaffected, and 265 collisions in a million keys is noise to
  a hash table. **`ML32` is weaker**: two seeds are at the noise floor, the third leaves one
  input bit with a bias of 0.05 to 0.075 at every size (`quality\ml32-seed2.txt`). Its 31-bit secrets spread a
  flipped bit over half as many accumulator bits.
- **xxHash32 is a bijection of any single value**, so it has no collisions at all where one value varies; the 64-bit
  variants behave like a random 32-bit function there (about 128 collisions per million keys). That is a real
  difference, and a small one: a table of a million entries has far more bucket collisions than that either way.
  xxHash32 is not uniformly better: on the 4-value grid it gave 30, 53 and 209 collisions on three seeds.
- **`MumW1` fails the type's avalanche goal** whenever the last block holds 1 or 2 values (1, 2 and 5 values above):
  a multiply by a constant leaves some output bits almost never or almost always flipping (worst bias 0.47), and on
  small grids it collides 1.5 times as often as a random function. One multiply-fold is not enough for one word.
  `MumA` has the same defect at every size. **Did not stick.**
- **`XxFin1` fails** the same way (mean bias 0.04 to 0.08, worst 0.44): one multiply cannot replace `MixFinal`.
  **Did not stick.**
- **Two AES rounds are not enough when 32 bits are taken out** (`Aes`): 786,432 collisions on the 2-value grids. The
  low 32 bits after two rounds depend on the input through only four bytes of the state after round one, each mixing
  four input bytes, so inputs that differ in bytes feeding the same one collapse. A third round removes it (`Aes3`).
- **`Crc` fails by construction**: CRC is linear, so no output bit depends on an input bit with probability one half
  (bias 0.5 everywhere), bucket spreads are either perfect or 3 times too uneven, and the seed only xors a constant
  into the result, so two inputs that collide under one seed collide under every seed.
- Five other finalizers were tried in the quality check alone (`Quality.cs`, `ExpR1`, `ExpR2`, `ExpX2`, `ExpNHa`,
  `ExpNHd`: a rotated copy of the word as second multiplicand; two plain multiplies; NH without the xor-shift; NH
  finished by a multiply-fold). All left a worst bias of 0.36 to 0.5 at some size and went no further.

Known weak points of what passes, stated plainly. Multiply-fold returns 0 when either multiplicand is 0: an input word
equal to a 64-bit secret, 2^-64 per input and not constructible without the secret. `NH` has the same shape at 32 bits
(a value equal to its `Q` secret zeroes its pair's product, 2^-32 per value), which is why the pair itself is added to
the accumulator. None of these claims resistance to an adversary, and nor does the type (§3.1).

### 3.6 `Combine` of 1 to 8 `int`

Nanoseconds per call on .NET 11.0.1; in brackets the ratio to `Sys`, the real type, in the same run. Payload `p5` on
Skylake, `p4` on Broadwell and N2 (the same variants; `p5` added inlined forms).

**Latency shape** (each call's inputs depend on the previous hash).

Xeon Platinum 8171M (Skylake-SP):

| Values | Sys | Copy | MumF1 | ML | NH | MumW2 | XxH64 | Aes3 | V128 | Crc |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 10.23 | 10.16 (0.99) | 6.45 (0.63) | 6.24 (0.61) | 7.14 (0.70) | 8.00 (0.78) | 10.62 (1.04) | 10.24 (1.00) |  | 3.52 (0.34) |
| 2 | 12.14 | 12.11 (1.00) | 7.65 (0.63) | 7.05 (0.58) | 7.46 (0.61) | 9.37 (0.77) | 13.48 (1.11) | 10.74 (0.88) |  | 4.72 (0.39) |
| 4 | 13.49 | 13.73 (1.02) | 8.85 (0.66) | 7.90 (0.59) | 8.81 (0.65) | 10.22 (0.76) | 16.14 (1.20) | 10.60 (0.79) | 22.43 (1.66) | 6.36 (0.47) |
| 8 | 18.01 | 18.11 (1.01) | 11.54 (0.64) | 9.36 (0.52) | 10.68 (0.59) | 12.83 (0.71) | 24.55 (1.36) | 13.52 (0.75) | 27.18 (1.51) | 9.84 (0.55) |

Xeon E5-2673 v4 (Broadwell):

| Values | Sys | Copy | MumF1 | ML | NH | MumW2 | XxH64 | Aes3 | V128 | Crc |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 11.83 | 12.10 (1.02) | 7.27 (0.61) | 6.79 (0.57) | 8.07 (0.68) | 9.57 (0.81) | 11.98 (1.01) | 14.32 (1.21) |  | 3.89 (0.33) |
| 2 | 13.57 | 14.11 (1.04) | 8.40 (0.62) | 7.90 (0.58) | 8.18 (0.60) | 10.74 (0.79) | 15.33 (1.13) | 15.00 (1.11) |  | 5.13 (0.38) |
| 4 | 15.40 | 15.35 (1.00) | 9.77 (0.63) | 8.63 (0.56) | 9.93 (0.64) | 11.77 (0.76) | 17.98 (1.17) | 15.78 (1.02) | 26.55 (1.72) | 7.04 (0.46) |
| 8 | 19.92 | 19.97 (1.00) | 12.67 (0.64) | 10.73 (0.54) | 12.13 (0.61) | 14.68 (0.74) | 28.09 (1.41) | 19.01 (0.95) | 33.27 (1.67) | 11.71 (0.59) |

Neoverse N2:

| Values | Sys | Copy | MumF1 | ML | NH | MumW2 | XxH64 | Aes3 | V128 | Crc |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 4.99 | 4.99 (1.00) | 3.88 (0.78) | 3.22 (0.65) | 4.12 (0.83) | 5.07 (1.02) | 5.59 (1.12) | 9.44 (1.89) |  | 2.04 (0.41) |
| 2 | 5.88 | 5.88 (1.00) | 4.62 (0.79) | 4.12 (0.70) | 4.42 (0.75) | 5.64 (0.96) | 7.06 (1.20) | 9.43 (1.60) |  | 2.64 (0.45) |
| 4 | 7.49 | 7.49 (1.00) | 4.90 (0.65) | 5.04 (0.67) | 5.34 (0.71) | 5.83 (0.78) | 8.28 (1.11) | 9.54 (1.27) | 15.03 (2.01) | 3.03 (0.40) |
| 8 | 9.04 | 8.98 (0.99) | 6.50 (0.72) | 6.19 (0.68) | 7.19 (0.80) | 7.48 (0.83) | 11.76 (1.30) | 11.79 (1.30) | 18.66 (2.06) | 3.76 (0.42) |

**Throughput shape** (independent calls).

Xeon Platinum 8171M (Skylake-SP):

| Values | Sys | Copy | MumF1 | ML | NH | MumW2 | XxH64 | Aes3 | V128 | Crc |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 2.23 | 2.24 (1.00) | 1.96 (0.88) | 1.62 (0.73) | 1.99 (0.89) | 2.77 (1.24) | 3.16 (1.42) | 2.35 (1.05) |  | 0.60 (0.27) |
| 2 | 3.86 | 3.83 (0.99) | 2.30 (0.60) | 3.01 (0.78) | 2.29 (0.59) | 2.98 (0.77) | 3.81 (0.99) | 1.87 (0.48) |  | 1.16 (0.30) |
| 3 | 4.12 | 4.36 (1.06) | 2.73 (0.66) | 2.94 (0.71) | 3.88 (0.94) | 3.83 (0.93) | 6.48 (1.57) | 2.05 (0.50) |  | 1.58 (0.38) |
| 4 | 5.83 | 6.01 (1.03) | 4.19 (0.72) | 5.71 (0.98) | 5.20 (0.89) | 5.28 (0.91) | 7.39 (1.27) | 2.29 (0.39) | 8.10 (1.39) | 3.08 (0.53) |
| 5 | 7.24 | 7.15 (0.99) | 5.61 (0.77) | 4.34 (0.60) | 6.32 (0.87) | 6.03 (0.83) | 8.63 (1.19) | 5.10 (0.70) |  | 3.95 (0.55) |
| 6 | 8.00 | 8.12 (1.01) | 5.91 (0.74) | 5.24 (0.66) | 7.23 (0.90) | 7.21 (0.90) | 9.65 (1.21) | 5.26 (0.66) |  | 4.85 (0.61) |
| 7 | 9.22 | 9.21 (1.00) | 6.45 (0.70) | 5.64 (0.61) | 8.86 (0.96) | 7.24 (0.79) | 10.86 (1.18) | 5.24 (0.57) |  | 5.24 (0.57) |
| 8 | 9.80 | 9.77 (1.00) | 7.25 (0.74) | 6.46 (0.66) | 7.25 (0.74) | 7.25 (0.74) | 15.30 (1.56) | 5.24 (0.53) | 11.31 (1.15) | 6.46 (0.66) |

Xeon E5-2673 v4 (Broadwell; `Sys` at 4 values is an outlier, `Copy` is the baseline to read there):

| Values | Sys | Copy | MumF1 | ML | NH | MumW2 | XxH64 | Aes3 | V128 | Crc |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 2.83 | 2.76 (0.98) | 1.88 (0.66) | 1.78 (0.63) | 2.15 (0.76) | 2.79 (0.99) | 3.41 (1.21) | 5.15 (1.82) |  | 0.67 (0.24) |
| 2 | 3.55 | 3.68 (1.04) | 2.64 (0.74) | 2.40 (0.68) | 2.70 (0.76) | 3.61 (1.02) | 4.85 (1.37) | 4.45 (1.25) |  | 1.36 (0.38) |
| 3 | 4.82 | 4.79 (0.99) | 3.11 (0.64) | 3.19 (0.66) | 4.23 (0.88) | 4.17 (0.87) | 6.70 (1.39) | 4.40 (0.91) |  | 2.22 (0.46) |
| 4 | 9.00 | 7.24 (0.80) | 4.04 (0.45) | 3.99 (0.44) | 4.46 (0.50) | 4.91 (0.54) | 7.19 (0.80) | 3.15 (0.35) | 10.75 (1.19) | 2.66 (0.30) |
| 5 | 7.95 | 8.30 (1.04) | 5.63 (0.71) | 4.70 (0.59) | 5.77 (0.73) | 6.69 (0.84) | 9.78 (1.23) | 7.69 (0.97) |  | 3.64 (0.46) |
| 6 | 9.82 | 9.64 (0.98) | 5.86 (0.60) | 5.37 (0.55) | 7.19 (0.73) | 7.31 (0.74) | 10.61 (1.08) | 7.35 (0.75) |  | 4.48 (0.46) |
| 7 | 11.01 | 11.25 (1.02) | 6.29 (0.57) | 6.10 (0.55) | 8.11 (0.74) | 7.65 (0.69) | 11.67 (1.06) | 6.28 (0.57) |  | 4.78 (0.43) |
| 8 | 10.76 | 10.88 (1.01) | 7.87 (0.73) | 9.11 (0.85) | 8.87 (0.82) | 7.75 (0.72) | 17.10 (1.59) | 5.86 (0.54) | 15.62 (1.45) | 5.34 (0.50) |

Neoverse N2:

| Values | Sys | Copy | MumF1 | ML | NH | MumW2 | XxH64 | Aes3 | V128 | Crc |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 1.03 | 1.03 (1.00) | 1.03 (1.00) | 0.70 (0.68) | 1.01 (0.98) | 1.53 (1.49) | 1.23 (1.19) | 7.07 (6.88) |  | 0.38 (0.37) |
| 2 | 1.38 | 1.38 (1.00) | 1.22 (0.88) | 0.93 (0.67) | 1.18 (0.85) | 1.64 (1.19) | 1.63 (1.18) | 7.26 (5.27) |  | 0.58 (0.42) |
| 3 | 1.67 | 1.67 (1.00) | 1.57 (0.94) | 1.19 (0.71) | 1.62 (0.97) | 1.93 (1.16) | 2.35 (1.41) | 7.19 (4.31) |  | 0.84 (0.50) |
| 4 | 2.77 | 2.77 (1.00) | 1.79 (0.65) | 1.48 (0.54) | 1.88 (0.68) | 2.23 (0.80) | 2.71 (0.98) | 7.00 (2.53) | 7.91 (2.86) | 1.30 (0.47) |
| 5 | 3.16 | 3.15 (1.00) | 2.40 (0.76) | 1.78 (0.56) | 2.38 (0.76) | 2.92 (0.92) | 3.26 (1.03) | 9.26 (2.93) |  | 1.56 (0.49) |
| 6 | 3.46 | 3.46 (1.00) | 2.57 (0.74) | 1.79 (0.52) | 2.66 (0.77) | 3.10 (0.90) | 3.57 (1.03) | 9.23 (2.67) |  | 1.85 (0.53) |
| 7 | 3.91 | 3.91 (1.00) | 2.75 (0.70) | 2.07 (0.53) | 2.98 (0.76) | 3.24 (0.83) | 4.20 (1.07) | 9.27 (2.37) |  | 2.07 (0.53) |
| 8 | 4.23 | 4.23 (1.00) | 2.92 (0.69) | 2.37 (0.56) | 3.26 (0.77) | 3.42 (0.81) | 6.22 (1.47) | 9.16 (2.16) | 11.95 (2.82) | 2.32 (0.55) |

What the three machines agree on:

- **Two 64-bit forms beat xxHash32 at every size, in both shapes, on all three processors, and pass the quality
  checks: `ML` and `MumF1`.**

  | Time against `Sys`, range over 1 to 8 values | Skylake | Broadwell | N2 |
  |---|---|---|---|
  | `ML`, latency | 0.52 to 0.61 | 0.54 to 0.58 | 0.65 to 0.70 |
  | `ML`, throughput | 0.60 to 0.98 | 0.55 to 0.85 | 0.52 to 0.71 |
  | `MumF1`, latency | 0.63 to 0.66 | 0.61 to 0.64 | 0.65 to 0.79 |
  | `MumF1`, throughput | 0.60 to 0.88 | 0.56 to 0.74 | 0.65 to 1.00 |

  (Broadwell's 4-value throughput row is taken against `Copy`.)

  **Both stick.** The mechanism is multiplies on the critical path. xxHash32's `Combine(a, b)` chains `imul`, add,
  `rol`, `imul`, add, `rol`, `imul` and then `MixFinal`'s two multiplies and three xor-shifts: five multiplies and
  about 22 cycles deep on Intel, six multiplies in all; at 8 values it executes 18. `ML` multiplies every value by its
  own secret in parallel, adds, and finishes with one xor-shift and one multiply: two multiplies deep at any size, 3
  multiplies for 2 values and 9 for 8. `MumF1` packs two values per word and four per multiply-fold: one `mulx`/`imul`
  pair and one `imul` for up to 4 values, about 10 cycles deep.
- **`ML` is the better of the two**: ahead in the latency shape on both Intel machines at every size, ahead or level
  on N2 (17% ahead at 1 value, 3% behind at 4), and far ahead in an `Add` loop (§3.7). It is also the simplest
  (`acc += value * secret`), and it is the textbook multilinear family: for two different inputs of the same length
  the 64-bit sums collide with probability at most 2^-32 over the choice of secrets, since a difference `d` in one
  value, with `d` under 2^32, collides only if `secret * d` equals a fixed value modulo 2^64. xxHash32 has no such
  bound, and the runtime's own design document derives inputs that collide under every seed (§3.1). Its one soft
  spot here is the throughput shape at 2 to 4 values on Skylake (0.71 to 0.98), where each secret is a 10-byte
  immediate the JIT rebuilds in place (§3.9.3).
- **`ML32`, the same with 31-bit secrets, is level with `ML` in the latency shape and faster in the throughput shape
  from 4 values on x64**, where each multiply then takes its secret as an immediate. Broadwell, .NET 11.0.1, payload
  `p6` (task `A11-ml32`), `ML` / `ML32` against `Sys`: latency 0.64 / 0.60, 0.58 / 0.56, 0.61 / 0.60, 0.54 / 0.54 at
  1, 2, 4 and 8 values; throughput 0.59 / 0.60, 0.68 / 0.62, 0.63 / 0.64, 0.61 / 0.52, 0.55 / 0.50, 0.59 / 0.47,
  0.57 / 0.46, 0.87 / 0.51 at 1 to 8. As a stream it was 10 to 14% slower than `ML` in the same run. Its avalanche is
  weaker on some seeds (§3.5). **Open: a tuning choice, not a different design**; it is the cheaper answer to
  §3.9.3 if the JIT keeps rebuilding 64-bit constants.
- **`NH` is close in the latency shape** (0.59 to 0.70 on Intel, 0.71 to 0.83 on N2) and uneven in the throughput
  shape (0.59 to 0.96 on Skylake). `ML` does the same job with less. **Superseded by `ML`.**
- **`MumW2` passes quality but gives half the gain** (latency 0.71 to 0.81 on Intel, 0.78 to 1.02 on N2), and loses
  in the throughput shape at 1 value on Skylake and at 1 to 3 values on N2: its second multiply-fold costs more than
  `MumF1`'s plain multiply. **Superseded by `MumF1`.**
- **xxHash64 loses** to xxHash32 almost everywhere (up to 59% slower), for the reasons Future notes §2.1 lists.
  **Did not stick.**
- **Vectorizing xxHash32's lanes loses badly**: 1.2 to 1.7 times the scalar time on Intel, 2 to 2.9 times on N2.
  The values have to cross from general registers into a vector and back, and the lane's dependency chain then runs
  through a vector multiply (`vpmulld`, 10 cycles on Intel against 3 for `imul`; 4 against 2 on N2). The Intel half of
  that rests on Intel's `vpmulld`; there was no AMD machine. **Did not stick.**
- **AES is not a `Combine` mixer.** With the third round that quality requires it is faster than xxHash32 in the
  throughput shape on Skylake (0.39 to 0.70 from 2 values), level or slower in the latency shape at 1 value on both
  Intel machines (1.00 and 1.21), slower than `ML` everywhere in the latency shape, and 1.3 to 6.9 times slower than xxHash32
  on N2, where moving four values into a vector register and the result back costs more than the rounds save. It
  would also need a second algorithm where AES instructions are missing. **Did not stick for `Combine`.**
- **`Crc` is the ceiling, not a candidate** (§3.5): 0.33 to 0.59 of xxHash32 in the latency shape. `ML` at 8 values
  is already level with it on Intel (0.52 against 0.55 on Skylake, 0.54 against 0.59 on Broadwell).

**Typed inputs: what the mixer is worth end to end.** The same call with `long`, `double`, `Guid`, `decimal`,
`string` and an eight-member mix (string, int, long, DateTime, Guid, decimal, double, bool), throughput shape, .NET
11.0.1, Skylake, payload `p4`. `HashesOnly` is the members' own `GetHashCode` calls xored together: the floor under
any mixer.

| Shape | Sys | Copy | MumF1 | ML | NH | MumW2 | Aes3 | XxH64 | HashesOnly |
|---|---|---|---|---|---|---|---|---|---|
| Decimal2 | 14.83 | 15.41 (1.04) | 14.18 (0.96) | 14.90 (1.00) | 14.90 (1.00) | 15.95 (1.08) | 14.27 (0.96) |  |  |
| Double3 | 7.19 | 7.70 (1.07) | 6.90 (0.96) | 8.51 (1.18) | 7.71 (1.07) | 7.32 (1.02) | 6.90 (0.96) | 10.12 (1.41) |  |
| Guid2 | 5.68 | 5.69 (1.00) | 5.31 (0.93) | 4.87 (0.86) | 4.29 (0.76) | 5.46 (0.96) | 4.54 (0.80) |  |  |
| Long2 | 3.58 | 3.60 (1.00) | 2.87 (0.80) | 2.98 (0.83) | 3.07 (0.86) | 4.87 (1.36) | 2.85 (0.80) | 4.88 (1.36) |  |
| Record8 | 42.35 | 42.44 (1.00) | 39.87 (0.94) | 40.03 (0.95) | 40.56 (0.96) | 40.35 (0.95) | 38.78 (0.92) |  | 35.02 (0.83) |
| String2 | 56.32 | 56.47 (1.00) | 55.16 (0.98) | 54.88 (0.97) | 54.73 (0.97) | 56.12 (1.00) | 55.36 (0.98) |  | 48.22 (0.86) |

The same on Neoverse N2, payload `p4`:

| Shape | Sys | Copy | MumF1 | ML | NH | MumW2 | Aes3 | XxH64 | HashesOnly |
|---|---|---|---|---|---|---|---|---|---|
| Decimal2 | 7.30 | 7.30 (1.00) | 7.73 (1.06) | 7.72 (1.06) | 7.58 (1.04) | 8.27 (1.13) | 8.09 (1.11) |  |  |
| Double3 | 3.65 | 3.65 (1.00) | 3.46 (0.95) | 3.27 (0.90) | 3.60 (0.99) | 3.93 (1.08) | 4.42 (1.21) | 4.57 (1.25) |  |
| Guid2 | 4.14 | 4.14 (1.00) | 4.08 (0.98) | 4.06 (0.98) | 4.19 (1.01) | 4.20 (1.01) | 4.49 (1.08) |  |  |
| Long2 | 1.60 | 1.60 (1.00) | 1.45 (0.90) | 1.17 (0.73) | 1.45 (0.91) | 1.94 (1.21) | 7.05 (4.40) | 1.98 (1.23) |  |
| Record8 | 26.66 | 26.95 (1.01) | 25.90 (0.97) | 27.97 (1.05) | 27.25 (1.02) | 26.04 (0.98) | 25.02 (0.94) |  | 22.33 (0.84) |
| String2 | 33.45 | 33.38 (1.00) | 34.06 (1.02) | 33.82 (1.01) | 33.67 (1.01) | 34.88 (1.04) | 33.35 (1.00) |  | 28.65 (0.86) |

On Skylake two `long`s gain 17 to 20% and two `Guid`s 7 to 24%; with `decimal` or `double` members it is inside the
noise; the eight-member record gains 5 to 6% and two strings 2 to 3%, because the members' own hashing is 83 to 86%
of the call. On N2 only the integer keys move (two `long`s: `ML` 27%, `MumF1` 10%; three `double`s: `ML` 10%); the
record and the strings are within 5% either way, which is noise. A better mixer is visible on keys made of integers
and identifiers and invisible on keys that contain a string.

**Without profile data `Combine` is a call, and that is a separate, smaller matter.** Every number above has the
JIT's dynamic PGO, which inlines `Combine` into a hot caller. With `DOTNET_TieredPGO=0` the tier-1 code calls
`HashCode.Combine<int>(int)` even for one value, and NativeAOT does the same (its map file lists
`HashCode.Combine<Int32>`, `<Int32, Int32>` and the 4-value instantiation as separate bodies, while a copy with
`AggressiveInlining` on `Combine` leaves none). Measured, .NET 11.0.1, Skylake:

| NativeAOT, win-x64, stopwatch harness (`Aot` project), ns per call | `System.HashCode` | The same code with `AggressiveInlining` |
|---|---|---|
| 1 value, throughput | 3.79 | 2.84 |
| 2 values, throughput | 4.70 | 3.48 |
| 4 values, throughput | 8.03 | 7.01 |
| 2 values, latency | 13.26 | 13.26 |
| 4 values, latency | 15.97 | 15.67 |

Under the JIT with `DOTNET_TieredPGO=0` (payload `p5`, task `P11-nopgo`), throughput shape:

| Values | Sys | Copy | CopyInl | MumF1 | MumF1Inl | ML | MLInl |
|---|---|---|---|---|---|---|---|
| 1 | 2.51 | 2.51 (1.00) | 2.26 (0.90) | 2.83 (1.13) | 2.02 (0.81) | 2.43 (0.97) | 2.42 (0.96) |
| 2 | 3.29 | 3.30 (1.00) | 3.63 (1.10) | 3.65 (1.11) | 2.43 (0.74) | 4.04 (1.23) | 2.83 (0.86) |
| 3 | 4.31 | 6.28 (1.46) | 5.21 (1.21) | 3.66 (0.85) | 2.85 (0.66) | 4.04 (0.94) | 3.23 (0.75) |
| 4 | 6.11 | 6.12 (1.00) | 5.96 (0.97) | 4.06 (0.66) | 4.46 (0.73) | 5.28 (0.86) | 5.64 (0.92) |
| 5 | 7.49 | 7.52 (1.00) | 7.30 (0.97) | 7.25 (0.97) | 5.64 (0.75) | 8.06 (1.08) | 4.45 (0.59) |
| 6 | 8.73 | 8.76 (1.00) | 8.15 (0.93) | 8.06 (0.92) | 6.05 (0.69) | 9.27 (1.06) | 5.27 (0.60) |
| 7 | 9.71 | 9.75 (1.00) | 9.31 (0.96) | 8.49 (0.87) | 6.45 (0.66) | 9.66 (0.99) | 5.65 (0.58) |
| 8 | 10.92 | 10.89 (1.00) | 9.79 (0.90) | 7.68 (0.70) | 7.25 (0.66) | 8.90 (0.81) | 6.45 (0.59) |

Inlining buys 13 to 26% in the throughput shape under NativeAOT, nothing in the latency shape, and between nothing
and 10% under the JIT without PGO (the 2- and 3-value rows are noise: `Copy`, the same code as `Sys`, reads 1.46
there). **A small win in one configuration**; the original pull request records the maintainers' wish to use
`AggressiveInlining` sparingly on these overloads ([dotnet/coreclr#14863](https://github.com/dotnet/coreclr/pull/14863)).
It matters more to a cheaper mixer: without PGO `MumF1` as a call is 13% slower than xxHash32 at 1 value and 19%
faster when inlined, and `ML` goes from 0.81 to 1.23 as a call to 0.58 to 0.96 inlined. A change of mixer would
have to bring the attribute with it, at least for the small arities.

**In a 32-bit process every 64-bit form loses, so xxHash32 has to stay there.** The probe published self-contained
for `win-x86` on .NET 11.0.1 (`net11.0`, payload `p6-x86-net11.zip`; the BenchmarkDotNet header reads X86), Xeon
E5-2673 v4 (Broadwell). Latency shape:

| Values | Sys | Copy | MumF1 | ML | ML32 | NH | MumW2 | XxH64 | Aes3 |
|---|---|---|---|---|---|---|---|---|---|
| 1 | 11.44 | 11.59 (1.01) | 21.71 (1.90) | 15.40 (1.35) | 11.49 (1.00) | 12.76 (1.11) | 28.94 (2.53) | 30.10 (2.63) | 14.19 (1.24) |
| 2 | 12.87 | 13.66 (1.06) | 21.70 (1.69) | 18.05 (1.40) | 12.71 (0.99) | 12.59 (0.98) | 28.86 (2.24) | 36.30 (2.82) | 14.49 (1.13) |
| 4 | 17.10 | 16.96 (0.99) | 24.33 (1.42) | 26.46 (1.55) | 14.46 (0.85) | 16.16 (0.95) | 34.18 (2.00) | 50.76 (2.97) | 15.98 (0.93) |
| 8 | 19.93 | 20.62 (1.03) | 38.69 (1.94) | 43.20 (2.17) | 18.80 (0.94) | 18.39 (0.92) | 48.33 (2.42) | 116.9 (5.87) | 20.24 (1.02) |

Throughput shape:

| Values | Sys | Copy | MumF1 | ML | ML32 | NH | MumW2 | XxH64 | Aes3 |
|---|---|---|---|---|---|---|---|---|---|
| 1 | 3.03 | 3.04 (1.00) | 19.83 (6.54) | 10.43 (3.44) | 6.87 (2.26) | 7.24 (2.39) | 27.61 (9.10) | 24.39 (8.04) | 5.46 (1.80) |
| 2 | 5.26 | 5.20 (0.99) | 20.96 (3.98) | 17.32 (3.29) | 9.89 (1.88) | 9.46 (1.80) | 28.91 (5.49) | 31.52 (5.99) | 5.26 (1.00) |
| 4 | 9.13 | 8.96 (0.98) | 24.12 (2.64) | 27.96 (3.06) | 12.99 (1.42) | 13.01 (1.42) | 34.07 (3.73) | 48.31 (5.29) | 6.33 (0.69) |
| 8 | 12.37 | 12.39 (1.00) | 39.68 (3.21) | 45.16 (3.65) | 16.85 (1.36) | 16.69 (1.35) | 50.09 (4.05) | 120.1 (9.71) | 8.25 (0.67) |

`Add` loop:

| Values | Sys | Copy | CopyAI | CopyQ | Mum | NH | ML | ML32 | SysBytes | CopyBytesLocals | MumBytes |
|---|---|---|---|---|---|---|---|---|---|---|---|
| 8 | 47.07 | 44.72 (0.95) | 34.54 (0.73) | 44.91 (0.95) | 89.62 (1.90) | 58.63 (1.25) | 87.81 (1.87) | 53.22 (1.13) | 19.85 (0.42) | 26.57 (0.56) | 74.08 (1.57) |
| 64 | 328.3 | 343.4 (1.05) | 214.4 (0.65) | 299.9 (0.91) | 587.5 (1.79) | 453.5 (1.38) | 593.3 (1.81) | 386.6 (1.18) | 88.04 (0.27) | 87.32 (0.27) | 310.2 (0.94) |
| 1000 | 4,957 | 5,097 (1.03) | 2,911 (0.59) | 4,256 (0.86) | 8,614 (1.74) | 6,494 (1.31) | 9,072 (1.83) | 5,909 (1.19) | 1,112 (0.22) | 1,108 (0.22) | 4,208 (0.85) |

`ML` is 1.35 to 2.2 times slower than xxHash32 in the latency shape and 3.1 to 3.7 times in the throughput shape;
`MumF1`, whose 128-bit product becomes a software routine, 1.4 to 6.5 times. A 64-bit multiply by a 64-bit secret is
three 32-bit multiplies and a carry chain, and x86-32 has seven usable registers. `ML32` and `NH`, whose products are
one native 32x32 to 64-bit `mul`, reach parity in the latency shape (0.85 to 1.00 and 0.92 to 1.11) and are still
1.4 to 2.4 times slower in the throughput shape; as streams they are 13 to 38% slower. **No 64-bit form sticks on
32-bit.** A change of mixer is therefore for 64-bit targets only, with xxHash32 kept for the others; CoreLib is
compiled per bitness (`TARGET_64BIT`), so that is a compile-time choice and costs no branch, but it is two
algorithms in one type. Two things on the 32-bit side with the values unchanged: `AddBytes` over the same memory is
3.7 to 4.5 times faster than the `Add` loop from 64 values (0.22 to 0.27), and `CopyAI`, the copy with
`AggressiveInlining` on `Add`, is 27 to 41% faster than the real type there, which it is not on x64 or ARM64.

**.NET 10 and .NET 8, for history.** `Combine` in the latency shape; payload `p7` (Broadwell, .NET 10.0.16) and `p6`
(N2, .NET 10.0.16 and 8.0.34).

Broadwell, .NET 10:

| Values | Sys | Copy | MumF1 | ML | NH | XxH64 |
|---|---|---|---|---|---|---|
| 1 | 10.99 | 11.51 (1.05) | 7.21 (0.66) | 6.95 (0.63) | 7.94 (0.72) | 11.22 (1.02) |
| 2 | 13.63 | 13.46 (0.99) | 8.88 (0.65) | 8.11 (0.59) | 8.86 (0.65) | 15.10 (1.11) |
| 4 | 15.81 | 14.84 (0.94) | 10.02 (0.63) | 8.83 (0.56) | 9.60 (0.61) | 18.00 (1.14) |
| 8 | 20.04 | 19.65 (0.98) | 12.48 (0.62) | 10.67 (0.53) | 11.90 (0.59) | 27.42 (1.37) |

N2, .NET 10:

| Values | Sys | Copy | MumF1 | ML | NH | XxH64 |
|---|---|---|---|---|---|---|
| 1 | 4.99 | 4.99 (1.00) | 3.88 (0.78) | 3.22 (0.65) | 4.12 (0.83) | 5.58 (1.12) |
| 2 | 5.88 | 5.88 (1.00) | 4.41 (0.75) | 4.11 (0.70) | 4.42 (0.75) | 7.07 (1.20) |
| 4 | 7.50 | 7.50 (1.00) | 4.90 (0.65) | 5.05 (0.67) | 5.34 (0.71) | 8.28 (1.10) |
| 8 | 9.04 | 9.06 (1.00) | 6.49 (0.72) | 6.20 (0.69) | 7.19 (0.79) | 11.76 (1.30) |

N2, .NET 8:

| Values | Sys | Copy | MumF1 | ML | NH | XxH64 |
|---|---|---|---|---|---|---|
| 1 | 6.47 | 6.47 (1.00) | 5.38 (0.83) | 4.70 (0.73) | 5.60 (0.87) | 7.07 (1.09) |
| 2 | 7.69 | 7.36 (0.96) | 5.99 (0.78) | 5.59 (0.73) | 5.89 (0.77) | 8.54 (1.11) |
| 4 | 8.88 | 8.89 (1.00) | 6.46 (0.73) | 6.48 (0.73) | 6.68 (0.75) | 10.02 (1.13) |
| 8 | 10.54 | 10.56 (1.00) | 8.06 (0.76) | 7.66 (0.73) | 8.08 (0.77) | 13.92 (1.32) |

The `Combine` picture does not depend on the runtime: `ML` is 0.53 to 0.63 of xxHash32 on Broadwell and 0.65 to
0.70 on N2 under .NET 10, as under .NET 11, and 0.73 on N2 under .NET 8. On Broadwell under .NET 8.0.34 (payload
`p7-net8.0.zip`, task `H8`) it is 0.60 to 0.66 (8.60, 9.57, 10.67 and 13.74 ns against 14.33, 14.58, 16.83 and 21.11),
`MumF1` 0.61 to 0.73, and `AddBytes` with the lanes in locals 0.75 to 0.83 from 128 bytes. The `Add` loop does
depend on the runtime (§3.7).



### 3.7 `Add` in a loop

`var hc = new HashCode(); foreach (int v in array) hc.Add(v); return hc.ToHashCode();`, the pattern a hand-written
`GetHashCode` uses for a collection. Nanoseconds per whole hash.

| Variant | Values change | What it is |
|---|---|---|
| `Sys`, `Copy` | | The real type and its copy. |
| `CopyAI` | no | The copy with `AggressiveInlining` on `Add<T>`, `Add(int)` and `ToHashCode`. |
| `CopyQ` | no | The copy's `Add(int)` with one branch: `if (position != 3) { Unsafe.Add(ref _queue1, position) = val; return; }`. |
| `Mum`, `MumAI` | yes | `MumF1` as a stream: up to four values wait in two 64-bit words, the fifth folds them into the state with one multiply-fold. Four fields, 28 bytes. `MumAI` adds `AggressiveInlining`. |
| `NH` | yes | `NH` as a stream: a value waits for its partner, each pair is one multiply into a 64-bit accumulator. 16 bytes. |
| `ML`, `MLAI` | yes | The multilinear form as a stream: `_acc += (uint)value * M[n & 7]` per value, the accumulator scrambled before every ninth. 12 bytes of state. |
| `SysBytes` | no | The same array through the real `AddBytes(MemoryMarshal.AsBytes(array))`, which gives exactly the hash the `Add` loop gives: both feed the same 32-bit words to the same lanes and queue. |
| `CopyBytesLocals` | no | The same through `AddBytesLocals` (§3.8). |
| `MumBytes` | yes | The same through the wyhash-shaped byte function. |

**.NET 11.0.1, Xeon Platinum 8171M (Skylake-SP), payload `p4`:**

| Values | Sys | Copy | CopyAI | CopyQ | Mum | MumAI | NH | ML | MLAI | SysBytes | CopyBytesLocals | MumBytes |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 8 | 27.70 | 25.62 (0.92) | 27.04 (0.98) | 27.88 (1.01) | 19.25 (0.69) | 21.17 (0.76) | 20.98 (0.76) | 13.14 (0.47) | 13.07 (0.47) | 18.39 (0.66) | 17.46 (0.63) | 12.18 (0.44) |
| 64 | 179.6 | 149.3 (0.83) | 167.7 (0.93) | 173.5 (0.97) | 147.8 (0.82) | 133.8 (0.75) | 130.6 (0.73) | 86.46 (0.48) | 88.20 (0.49) | 80.39 (0.45) | 66.01 (0.37) | 29.60 (0.16) |
| 1000 | 2,735 | 2,230 (0.82) | 2,488 (0.91) | 2,522 (0.92) | 2,028 (0.74) | 2,014 (0.74) | 1,961 (0.72) | 1,319 (0.48) | 1,323 (0.48) | 1,130 (0.41) | 827.9 (0.30) | 343.1 (0.13) |

**.NET 11.0.1, Neoverse N2, payload `p4`:**

| Values | Sys | Copy | CopyAI | CopyQ | Mum | MumAI | NH | ML | MLAI | SysBytes | CopyBytesLocals | MumBytes |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 8 | 10.40 | 10.40 (1.00) | 10.14 (0.98) | 29.89 (2.87) | 9.89 (0.95) | 9.61 (0.92) | 10.46 (1.01) | 7.79 (0.75) | 7.78 (0.75) | 18.47 (1.78) | 10.07 (0.97) | 7.86 (0.76) |
| 64 | 64.68 | 65.06 (1.01) | 64.10 (0.99) | 156.1 (2.41) | 72.76 (1.12) | 69.70 (1.08) | 73.24 (1.13) | 48.06 (0.74) | 48.07 (0.74) | 60.03 (0.93) | 29.54 (0.46) | 21.16 (0.33) |
| 1000 | 903.4 | 902.8 (1.00) | 879.9 (0.97) | 2,009 (2.22) | 1,029 (1.14) | 986.2 (1.09) | 1,039 (1.15) | 725.9 (0.80) | 725.5 (0.80) | 750.5 (0.83) | 356.5 (0.39) | 231.7 (0.26) |

- **On Skylake the loop costs 2.2 to 2.7 ns per value, about three times what the mixing needs; on N2 0.9 ns.**
  xxHash32 spends two multiplies per value, 2 cycles on Intel's one multiplier port; the Skylake loop takes 5 to 7.
  The rest is the queue: load, increment, mask, up to three compare-and-branch pairs and a taken jump per value, a
  dozen instructions for each `Add` before any mixing (§3.3 shows the loop). The JIT has already inlined everything
  and holds the struct in registers, so there is nothing left to remove without changing what `Add` does.
- **Rewriting the bookkeeping with the same hash values did nothing, or harm.** On Skylake `CopyAI` and `CopyQ` land
  between `Sys` and `Copy`, which are the same machine code and differ by 8 to 18% in that run: that is the alignment
  noise of this branchy loop on that machine, and the resolution of its table. On N2, where `Sys` and `Copy` agree to
  1%, `CopyAI` is level and `CopyQ` is 2.2 to 2.9 times slower: addressing the queue slot by position takes the
  struct's address, and the JIT then keeps the whole struct in memory. **Did not stick.** ("Whether buffering more
  than four values changes anything": xxHash32 has to run its four rounds every fourth value whatever is buffered, so
  only the branch pattern could change, and that is what these two variants changed.)
- **A stream with less bookkeeping is faster on all three: `ML`.** One multiply and one add per value and one test
  (`n & 7`): 0.47 to 0.48 of `Sys` on Skylake at every length, 0.55 to 0.60 on Broadwell (payload `p6`, task
  `A11-ml32`: 15.7, 101.5 and 1,493 ns against 28.4, 168.7 and 2,582), 0.74 to 0.80 on N2. **Sticks, on .NET 11.**
- **That win needs .NET 11's JIT.** On .NET 10 the same `ML` stream runs from 22% faster than xxHash32 (8 values)
  to 20% slower (1,000) on Broadwell and 1.4 to 2.7 times slower on N2 (2,350 ns against 871 at 1,000 values; payloads `p7` and `p6`), and on
  .NET 8 on N2 it is 0.66 at 8 values and 1.18 at 1,000. The .NET 10 listing shows why
  (`disasm\addloop-ml-net10.txt` against `addloop-ml-net11.txt`): .NET 10 keeps the two-field struct on the stack
  and loads and stores the accumulator and the count on every iteration; .NET 11 holds both in registers. History,
  since .NET 11 is the baseline, but it means the stream's result rests on struct promotion and not only on the
  arithmetic. On .NET 8 the real type's own loop is not promoted either: 1,992 ns for 1,000 values on N2 against 871
  on .NET 10.
- **In a 32-bit process the 64-bit streams lose** (§3.6: `ML` 1.8 times slower, `ML32` 13 to 19%).
- **`Mum` and `NH` as streams do not survive N2.** They still queue values; on Skylake they gain 18 to 31%, on N2
  they are level at 8 values and 8 to 15% slower than xxHash32 at 64 and 1,000. **Did not stick as streams**, which
  also settles `MumF1` against `ML`: the contract makes `Combine` and the stream one function (§3.1).
- **Hashing the same memory with `AddBytes` gives the same result faster, today, on x64**: 2.2 to 2.4 times faster
  than the `Add` loop on Skylake from 64 values (`SysBytes`, 0.41 to 0.45). On N2 it is only 7 to 17% faster, and
  slower at 8 values, because the shipped block loop keeps its lanes in memory (§3.8); with the lanes in locals it is
  2.2 to 2.6 times faster than the `Add` loop there and 2.7 to 3.3 times on Skylake. A collection of a blittable
  primitive type should go through `AddBytes(MemoryMarshal.AsBytes(span))`, not an `Add` loop. A byte function
  reaches 0.13 on Skylake and 0.26 on N2.

### 3.8 `AddBytes`

`var hc = new HashCode(); hc.AddBytes(span); return hc.ToHashCode();`, nanoseconds per whole hash.

| Variant | Values change | What it is |
|---|---|---|
| `Sys` | | The real type: on .NET 11 the span-slicing source. |
| `Copy` | no | The .NET 8 and 10 source (`ref byte` arithmetic), compiled by the runtime under test. |
| `Main` | no | The .NET 11 source, as a copy. |
| `Locals` | no | `Copy` with `_v1`..`_v4` read into four locals before the block loop and written back after it, and `_length` advanced once. |
| `LocalsT` | only when the length is not a multiple of 4 | `Locals`, with the last 1 to 3 bytes packed into one value together with their count, instead of one `Add` per byte. |
| `V128` | no | The four lanes as one `Vector128<uint>`: `acc = RotL(acc + load * Prime2, 13) * Prime1` per 16 bytes (`vprold` where AVX-512 is present). |
| `Xxh3` | yes | The whole span through `System.IO.Hashing.XxHash3.HashToUInt64(span, seed)`; the 64-bit result enters the xxHash32 state as two `Add`s. |
| `Wy` | yes | The whole span through a wyhash-shaped function written for the probe (16 bytes per multiply-fold, three accumulators over 48-byte blocks, wyhash's handling of 1 to 16 bytes and its two-multiply finish), result added as two values. `WyB` writes the multiply-fold with `Math.BigMul`, `WyL` gives the block loop three fresh locals, `WyK` takes the seed from a constant instead of an argument (§3.9 explains why that matters). |
| `Aes` | yes | The whole span through AES rounds: one round per 16-byte block, four lanes over 64-byte blocks, two closing rounds, 64 bits out, added as two values. |

**.NET 11.0.1, Xeon E5-2673 v4 (Broadwell), payload `p4`** (a second run of the same benchmarks on the same
processor, payload `p3`, agrees within 5% from 64 bytes up; its files are in `results\p3\C11-skylake`):

| Bytes | Sys | Copy | Main | Locals | LocalsT | V128 | Xxh3 | Wy | WyB | WyL | WyK | Aes |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 4 | 12.16 | 10.71 (0.88) | 10.37 (0.85) | 9.28 (0.76) | 9.51 (0.78) | 9.28 (0.76) | 12.27 (1.01) | 18.31 (1.51) | 13.59 (1.12) | 18.59 (1.53) | 14.63 (1.20) | 14.59 (1.20) |
| 8 | 17.60 | 12.28 (0.70) | 13.04 (0.74) | 13.76 (0.78) | 12.50 (0.71) | 13.95 (0.79) | 12.10 (0.69) | 14.85 (0.84) | 13.27 (0.75) | 14.82 (0.84) | 15.12 (0.86) | 15.32 (0.87) |
| 15 | 40.87 | 24.61 (0.60) | 24.17 (0.59) | 24.65 (0.60) | 20.32 (0.50) | 26.50 (0.65) | 12.69 (0.31) | 14.78 (0.36) | 13.59 (0.33) | 14.86 (0.36) | 14.62 (0.36) | 15.24 (0.37) |
| 16 | 14.57 | 15.35 (1.05) | 14.69 (1.01) | 15.64 (1.07) | 16.16 (1.11) | 26.97 (1.85) | 11.75 (0.81) | 14.17 (0.97) | 13.07 (0.90) | 15.26 (1.05) | 15.33 (1.05) | 12.71 (0.87) |
| 24 | 21.61 | 20.70 (0.96) | 21.33 (0.99) | 21.17 (0.98) | 20.30 (0.94) | 34.70 (1.61) | 13.90 (0.64) | 17.95 (0.83) | 13.36 (0.62) | 14.39 (0.67) | 14.31 (0.66) | 13.99 (0.65) |
| 32 | 19.90 | 19.43 (0.98) | 20.89 (1.05) | 19.98 (1.00) | 18.84 (0.95) | 32.51 (1.63) | 14.12 (0.71) | 14.91 (0.75) | 13.29 (0.67) | 15.38 (0.77) | 14.82 (0.74) | 14.07 (0.71) |
| 64 | 28.79 | 28.13 (0.98) | 30.57 (1.06) | 27.83 (0.97) | 27.33 (0.95) | 44.27 (1.54) | 16.84 (0.58) | 18.38 (0.64) | 16.24 (0.56) | 20.17 (0.70) | 18.51 (0.64) | 15.48 (0.54) |
| 128 | 46.39 | 45.01 (0.97) | 52.70 (1.14) | 44.10 (0.95) | 43.38 (0.94) | 70.80 (1.53) | 24.78 (0.53) | 25.03 (0.54) | 21.76 (0.47) | 25.62 (0.55) | 23.73 (0.51) | 18.05 (0.39) |
| 256 | 88.78 | 81.18 (0.91) | 151.3 (1.70) | 82.22 (0.93) | 80.93 (0.91) | 127.8 (1.44) | 56.47 (0.64) | 35.93 (0.40) | 35.09 (0.40) | 36.53 (0.41) | 33.86 (0.38) | 20.91 (0.24) |
| 1024 | 306.4 | 295.4 (0.96) | 320.6 (1.05) | 244.9 (0.80) | 259.1 (0.85) | 426.7 (1.39) | 88.51 (0.29) | 113.6 (0.37) | 105.9 (0.35) | 110.8 (0.36) | 84.80 (0.28) | 51.01 (0.17) |
| 4096 | 1,182 | 1,113 (0.94) | 1,162 (0.98) | 892.9 (0.76) | 915.7 (0.77) | 1,626 (1.38) | 261.9 (0.22) | 414.1 (0.35) | 429.0 (0.36) | 427.5 (0.36) | 303.4 (0.26) | 208.2 (0.18) |

**.NET 11.0.1, Neoverse N2, payload `p3`:**

| Bytes | Sys | Copy | Main | Locals | LocalsT | V128 | Xxh3 | Wy | WyB | WyL | WyK | Aes |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 4 | 9.72 | 10.47 (1.08) | 10.40 (1.07) | 9.69 (1.00) | 10.33 (1.06) | 9.93 (1.02) | 6.95 (0.71) | 6.97 (0.72) | 7.00 (0.72) | 7.01 (0.72) | 6.98 (0.72) | 6.92 (0.71) |
| 8 | 13.98 | 13.70 (0.98) | 13.23 (0.95) | 13.13 (0.94) | 13.67 (0.98) | 13.26 (0.95) | 6.94 (0.50) | 6.99 (0.50) | 6.97 (0.50) | 7.02 (0.50) | 7.00 (0.50) | 6.89 (0.49) |
| 15 | 20.43 | 23.65 (1.16) | 23.51 (1.15) | 23.31 (1.14) | 14.36 (0.70) | 23.32 (1.14) | 6.90 (0.34) | 7.00 (0.34) | 6.98 (0.34) | 6.99 (0.34) | 7.00 (0.34) | 6.97 (0.34) |
| 16 | 14.94 | 15.88 (1.06) | 14.96 (1.00) | 8.58 (0.57) | 9.18 (0.61) | 12.95 (0.87) | 6.99 (0.47) | 6.97 (0.47) | 6.97 (0.47) | 6.96 (0.47) | 7.00 (0.47) | 5.76 (0.39) |
| 24 | 17.36 | 18.13 (1.04) | 17.62 (1.02) | 14.93 (0.86) | 15.57 (0.90) | 15.31 (0.88) | 9.16 (0.53) | 7.64 (0.44) | 7.65 (0.44) | 7.64 (0.44) | 7.62 (0.44) | 6.09 (0.35) |
| 32 | 17.81 | 17.74 (1.00) | 18.44 (1.04) | 9.18 (0.52) | 9.34 (0.52) | 12.86 (0.72) | 9.17 (0.51) | 7.64 (0.43) | 7.65 (0.43) | 7.64 (0.43) | 7.61 (0.43) | 6.30 (0.35) |
| 64 | 24.48 | 24.60 (1.01) | 24.55 (1.00) | 12.08 (0.49) | 12.32 (0.50) | 13.26 (0.54) | 12.34 (0.50) | 10.43 (0.43) | 10.44 (0.43) | 10.43 (0.43) | 10.50 (0.43) | 8.42 (0.34) |
| 128 | 36.15 | 36.78 (1.02) | 36.32 (1.00) | 18.58 (0.51) | 18.72 (0.52) | 20.35 (0.56) | 19.09 (0.53) | 14.51 (0.40) | 14.51 (0.40) | 14.50 (0.40) | 14.60 (0.40) | 9.12 (0.25) |
| 256 | 59.58 | 60.65 (1.02) | 59.92 (1.01) | 29.41 (0.49) | 29.31 (0.49) | 43.40 (0.73) | 40.64 (0.68) | 22.10 (0.37) | 22.10 (0.37) | 22.11 (0.37) | 21.91 (0.37) | 10.65 (0.18) |
| 1024 | 202.2 | 208.9 (1.03) | 202.2 (1.00) | 97.23 (0.48) | 96.22 (0.48) | 209.1 (1.03) | 96.91 (0.48) | 65.59 (0.32) | 65.58 (0.32) | 65.60 (0.32) | 65.63 (0.32) | 22.56 (0.11) |
| 4096 | 767.4 | 776.6 (1.01) | 767.7 (1.00) | 367.6 (0.48) | 364.7 (0.48) | 888.5 (1.16) | 340.2 (0.44) | 238.2 (0.31) | 238.1 (0.31) | 238.2 (0.31) | 238.0 (0.31) | 68.13 (0.09) |

**.NET 11.0.1, Xeon Platinum 8171M (Skylake-SP), payload `p7`.** `MainLocals` is new in this payload: the .NET 11
source (span slicing) with the four lanes in locals, the form a change to today's file would take.

| Bytes | Sys | Copy | Main | Locals | MainLocals | LocalsT | V128 | Xxh3 | Wy | WyB | WyL | WyK | Aes |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 4 | 10.67 | 7.88 (0.74) | 9.26 (0.87) | 9.04 (0.85) | 10.28 (0.96) | 8.44 (0.79) | 9.23 (0.86) | 10.15 (0.95) | 12.28 (1.15) | 10.82 (1.01) | 12.41 (1.16) | 12.17 (1.14) | 11.89 (1.11) |
| 8 | 14.88 | 11.12 (0.75) | 12.27 (0.82) | 12.05 (0.81) | 13.06 (0.88) | 11.35 (0.76) | 13.12 (0.88) | 10.09 (0.68) | 12.26 (0.82) | 10.84 (0.73) | 12.35 (0.83) | 12.19 (0.82) | 11.85 (0.80) |
| 15 | 35.49 | 22.78 (0.64) | 26.49 (0.75) | 24.42 (0.69) | 25.25 (0.71) | 19.07 (0.54) | 25.76 (0.73) | 9.71 (0.27) | 12.30 (0.35) | 11.81 (0.33) | 13.19 (0.37) | 12.17 (0.34) | 11.83 (0.33) |
| 16 | 14.56 | 13.24 (0.91) | 13.05 (0.90) | 13.83 (0.95) | 14.30 (0.98) | 13.72 (0.94) | 23.31 (1.60) | 9.72 (0.67) | 12.25 (0.84) | 10.85 (0.74) | 13.21 (0.91) | 12.19 (0.84) | 9.34 (0.64) |
| 24 | 22.24 | 17.05 (0.77) | 17.94 (0.81) | 17.54 (0.79) | 18.40 (0.83) | 18.91 (0.85) | 27.41 (1.23) | 11.90 (0.54) | 13.82 (0.62) | 10.88 (0.49) | 12.46 (0.56) | 13.31 (0.60) | 10.32 (0.46) |
| 32 | 18.25 | 17.27 (0.95) | 16.92 (0.93) | 16.82 (0.92) | 16.59 (0.91) | 16.77 (0.92) | 28.59 (1.57) | 11.90 (0.65) | 13.77 (0.75) | 11.01 (0.60) | 12.48 (0.68) | 12.42 (0.68) | 10.19 (0.56) |
| 64 | 25.49 | 24.32 (0.95) | 24.57 (0.96) | 22.81 (0.89) | 22.42 (0.88) | 22.92 (0.90) | 38.12 (1.50) | 14.49 (0.57) | 15.53 (0.61) | 14.17 (0.56) | 18.04 (0.71) | 15.39 (0.60) | 12.38 (0.49) |
| 128 | 40.29 | 38.38 (0.95) | 38.88 (0.97) | 42.50 (1.06) | 39.15 (0.97) | 42.38 (1.05) | 57.69 (1.43) | 20.91 (0.52) | 21.11 (0.52) | 18.71 (0.46) | 21.44 (0.53) | 20.40 (0.51) | 13.34 (0.33) |
| 256 | 70.55 | 65.01 (0.92) | 68.83 (0.98) | 65.01 (0.92) | 64.59 (0.92) | 64.83 (0.92) | 96.46 (1.37) | 45.17 (0.64) | 31.46 (0.45) | 29.28 (0.41) | 31.74 (0.45) | 29.08 (0.41) | 15.38 (0.22) |
| 1024 | 251.7 | 226.3 (0.90) | 242.6 (0.96) | 219.4 (0.87) | 219.2 (0.87) | 218.9 (0.87) | 327.7 (1.30) | 71.86 (0.29) | 92.67 (0.37) | 87.95 (0.35) | 92.72 (0.37) | 75.21 (0.30) | 35.00 (0.14) |
| 4096 | 963.4 | 865.7 (0.90) | 948.4 (0.98) | 843.9 (0.88) | 843.9 (0.88) | 843.8 (0.88) | 1,252 (1.30) | 194.8 (0.20) | 343.7 (0.36) | 334.9 (0.35) | 344.5 (0.36) | 256.9 (0.27) | 107.7 (0.11) |

N2 with the same payload (`p7`), the two forms of the change side by side:

| Bytes | Sys | Main | Locals | MainLocals |
|---|---|---|---|---|
| 4 | 11.02 | 10.33 (0.94) | 10.32 (0.94) | 10.37 (0.94) |
| 8 | 14.09 | 13.27 (0.94) | 13.51 (0.96) | 13.31 (0.94) |
| 15 | 20.28 | 23.46 (1.16) | 21.12 (1.04) | 23.63 (1.17) |
| 16 | 15.79 | 15.87 (1.00) | 8.91 (0.56) | 8.70 (0.55) |
| 24 | 17.86 | 18.34 (1.03) | 15.32 (0.86) | 15.05 (0.84) |
| 32 | 18.62 | 18.55 (1.00) | 9.64 (0.52) | 9.62 (0.52) |
| 64 | 24.59 | 24.53 (1.00) | 12.39 (0.50) | 12.98 (0.53) |
| 128 | 36.08 | 36.08 (1.00) | 18.37 (0.51) | 20.29 (0.56) |
| 256 | 59.68 | 59.70 (1.00) | 29.41 (0.49) | 33.89 (0.57) |
| 1024 | 202.0 | 202.1 (1.00) | 96.38 (0.48) | 115.5 (0.57) |
| 4096 | 768.1 | 768.3 (1.00) | 363.9 (0.47) | 439.3 (0.57) |

- **Holding the lanes in locals is the change that pays everywhere, with identical hash values** (`Locals`). N2: half
  the time from 32 bytes up (0.48 to 0.52), 0.57 at 16 bytes. Broadwell: 0.80 at 1,024 bytes and 0.76 at 4,096, 0.93
  to 1.07 from 16 to 256. Skylake: 0.87 to 0.88 at 1,024 and 4,096 bytes. Written in the .NET 11 file's own style
  (`MainLocals`) it is the same on Skylake (0.87, 0.88) and a little less on N2 (0.52 to 0.57 from 32 bytes against
  0.47 to 0.52 for the `ref` form). It removes the store-to-load forward from each lane's chain (§3.3), which is a larger share of the chain
  on N2, where the multiply is 2 cycles, than on Intel, where it is 3 and the single multiplier port binds first.
  It is a four-line change to `AddBytes`. **Sticks.**
- **Vectorizing the lanes loses.** Broadwell: 1.4 to 1.9 times the scalar time from 16 bytes up. Per 16 bytes the
  vector lane is add, rotate, `vpmulld` in series, about 13 cycles on Intel against 5 for the scalar lane, and the
  four scalar lanes already run in parallel. N2: it beats the shipped loop from 16 to 256 bytes (0.54 to 0.88), only
  because it too keeps the state out of memory, and is slower than `Locals` at every size and slower than the shipped
  loop at 1,024 and 4,096 bytes (1.03, 1.16). The Intel result rests on Intel's `vpmulld` (two multiplier uops, 10
  cycles); AMD's is faster and was not measured. **Did not stick.**
- **A function built for bytes is 3 to 11 times faster on long inputs; from 16 to 256 bytes it is 2 to 5 times
  faster on N2 and between level (16 bytes) and 4 times faster (256 bytes) on Broadwell.**
  At 4,096 bytes: `Xxh3` 0.22 (Broadwell) and 0.44 (N2); the wyhash shape, plain 64-bit scalar code, 0.26 to 0.36
  and 0.31; AES rounds 0.18 and 0.09. At 64 bytes: 0.58, 0.64, 0.54 on Broadwell and 0.50, 0.43, 0.34 on N2. The
  contract allows a different function here (§3.1). At 4 bytes they are up to 50% slower than `Sys` on Broadwell and
  28% faster on N2, so a real change would keep the current path for the shortest spans on x64. **Sticks as a
  finding; which function, and the short-span threshold, are open.** Of the three, the wyhash shape needs no vector
  or AES instructions and no second code path, `XxHash3` exists in `System.IO.Hashing` but not in CoreLib, and AES
  would need a fallback.
- **The last 1 to 3 bytes each cost a whole `Add`.** 15 bytes take 24 to 41 ns on Broadwell and 20 to 24 on N2 where
  16 take 15. Packing them into one value (`LocalsT`) takes 18% off at 15 bytes against `Locals` on Broadwell and 38%
  on N2; the byte functions take 63 to 69% off.
- **On x64 the real type is slower than its own source below 16 bytes**: `Sys` 12.2, 17.6 and 40.9 ns at 4, 8 and 15
  bytes on Broadwell against 10.4, 13.0 and 24.2 for `Main`, the same source compiled in the probe. From 16 bytes
  they agree. The same gap appeared on .NET 10 and on Skylake in the earlier runs, and again in a Skylake run made to
  explain it (`p4`, task `D11-diag`: 11.0, 15.9 and 37.5 ns against 7.7, 11.1 and 22.6 for `Copy`), and in the Skylake table above (10.7,
  14.9, 35.5 against 9.3, 12.3, 26.5 for `Main`). **Resolved: the
  private `Add(int)` is not inlined into the real `AddBytes`.** That run recorded the JIT's work on the node
  (`DOTNET_JitDisasmSummary`). The copy went through instrumented tier 0, so its tier-1 code had real counts ("Tier1
  with Dynamic PGO") and inlined `Add(int)` (180 bytes of IL) into the two short loops, the one that adds four bytes
  at a time and the one that adds single bytes. `System.HashCode.AddBytes` is precompiled in CoreLib; it was rejitted
  as "Tier1 with Synthesized PGO", without counts for those call sites, and the benchmark's tier-1 code holds five
  calls to `HashCode.Add(int)` where the copy's holds three (the three that flush the queue). So in the shipped type
  every four bytes below 16, and every trailing byte at any length, is a call to a method that reads, tests and
  rewrites `_length`. **N2 does not show the gap** (`Sys` 9.7, 14.0, 20.4 against `Main` 10.4, 13.2, 23.5), and no
  disassembly was taken there, so this is an x64 finding. A library change that does not depend on profile data
  (inlining `Add(int)` there, or a small-span path that does not go through it) is worth up to the x64 gap, 15 to 40%
  below 16 bytes, with identical hash values. **Sticks as a candidate for x64**; it has to be measured inside a real
  CoreLib build, which the copy cannot do. A note for §4.9: a locally built CoreLib is IL only and jitted on first
  use, so it will behave like the copy here, with `Add(int)` inlined from real counts; the gap belongs to the shipped,
  precompiled CoreLib and its static profile. The test is `Bytes.Sys` against `Bytes.Main` at 4, 8 and 15 bytes on the
  official runtime, with `DOTNET_JitDisasmSummary=1` to see which tier and which profile `HashCode.AddBytes` got.
- **.NET 11's rewrite of `AddBytes` cost the block loop 5 to 10% on x64.** `Copy`, the .NET 10 source compiled by
  .NET 11, is 8 to 10% faster than `Sys` from 256 to 4,096 bytes on Skylake (this run; 8 to 11% in the diagnostic
  run and 11 to 13% in an earlier unwarmed one), 2 to 9% faster on Broadwell in two runs, and level on N2. Each run
  alone is inside the noise band; five x64 runs in the same direction are not. **Small and real on x64**; `Locals`
  recovers it and more. (On .NET 10's JIT the span form was far worse, 10 to 32% slower than `Sys` from 128 bytes on
  Broadwell in payload `p7`'s .NET 10 run, so the rewrite needed .NET 11's JIT to get as close as it does.)
- **The accumulator spill of §3.9.1 shows on Skylake as on Broadwell**: `WyL` 92.7 and 344.5 ns at 1,024 and 4,096
  bytes against 75.2 and 256.9 for `WyK`, 23% and 34%.

### 3.9 JIT and runtime candidates

Places where .NET 11.0.1 produces worse machine code than the C# deserves, found while reading the variants'
disassembly. Each has a minimal method in `Probe\JitRepro.cs`; `Probe.dll --jit` with `DOTNET_TieredCompilation=0`
and `DOTNET_JitDisasm=*JitRepro:*` prints them. Only what .NET 11 still does is listed; one line of history is at the
end. The minimal methods are also benchmarks (class `JitRepro`, nanoseconds per array element, .NET 11.0.1):

| Method pair | Skylake, `p4` | Skylake, `p5` with `DOTNET_JitConstCSE=3` | N2, `p4` |
|---|---|---|---|
| `SumMul` (`Math.BigMul`, sum on the stack) / `SumMulx` (`mulx`, sum in a register) | 2.25 / 1.02 | 2.21 / 0.81 | 0.80 / 0.80 |
| `Rdx3Arg` (accumulator spilled) / `Rdx3Local` (not) | 0.73 / 0.82 | 0.87 / 0.74 | 0.44 / 0.44 |
| `ConstInLoop` / `ConstInRegs` | 2.41 / 0.86 | 0.84 / 0.85 | 0.65 / 0.65 |
| `TreeAdd` (flattened) / `TreeAddXor` (tree kept) | 6.84 / 7.63 | 6.78 / 7.49 | 4.47 / 4.26 |
| `TreeLoads` (flattened) / `TreeLoadsXor` (tree kept) | not in `p4` | 5.69 / 5.43 | not in `p4` |

All three effects are x64 only: on N2 every pair is level, and the ARM64 disassembly (`disasm\arm64-net11.txt`) shows
no stack traffic and the constants hoisted.

#### 3.9.1 A value carried round a loop stays on the stack when the loop holds a widening multiply (x64)

Two forms, both on .NET 11.0.1 x64.

*Form A: the accumulator arrives in RDX and the loop uses `mulx`, which reads RDX implicitly.* `Fold3Arg` is the
block loop of a wyhash-shaped byte hash reduced to its skeleton:

```csharp
static ulong Fold3Arg(ulong[] d, ulong seed)          // seed arrives in RDX on Windows x64
{
    ulong a = seed, b = seed, c = seed;
    for (int i = 0; i + 6 <= d.Length; i += 6)
    {
        a = Mum(d[i] ^ K, d[i + 1] ^ a);              // Mum(x, y) = Bmi2.X64.MultiplyNoFlags(x, y) ^ (x * y)
        b = Mum(d[i + 2] ^ K, d[i + 3] ^ b);
        c = Mum(d[i + 4] ^ K, d[i + 5] ^ c);
    }
    return a ^ b ^ c;
}
```

`b` and `c` live in `rax` and `r8`. `a` stays in `rdx`, is written to the stack after every update and read back at
the top of every iteration:

```asm
G_M000_IG04:
       mov      rdx, qword ptr [rsp+0x20]      ; a, reloaded every iteration
G_M000_IG05:
       ...
       mov      rsi, rdx
       xor      rsi, qword ptr [rcx+8*rbx+0x10]
       mov      rdx, r11
       mulx     rdx, rdx, rsi
       imul     r11, rsi
       xor      rdx, r11
       mov      qword ptr [rsp+0x20], rdx      ; a, stored every iteration
       ...                                     ; b and c: registers only
```

`Fold3Local`, the same loop with `a`, `b`, `c` initialised from a constant, keeps all three in registers (`rax`,
`r8`, `r10`) with no stack traffic. Expected code for `Fold3Arg`: one `mov` of `seed` out of `rdx` before the loop.
The store and reload put a store-to-load forward (about 5 cycles) on a chain that is otherwise xor, `mulx`, xor (about
6).

Measured on the full byte hash (`AddBytes` through `WyL`, which has the spill, against `WyK`, identical except that
the seed is a constant inside the function; §3.8, .NET 11, Broadwell): 115.8 against 87.5 ns at 1,024 bytes and 434
against 308 ns at 4,096 bytes, so the spill costs 32% and 41%. Writing the multiply as `Math.BigMul` (`WyB`) does not
avoid it: the accumulator is spilled the same way around `mul`.

*Form B: a sum carried round a loop that calls `Math.BigMul`.*

```csharp
static int SumBigMul(ulong[] d)
{
    int s = 0;
    for (int i = 0; i < d.Length; i++) { ulong hi = Math.BigMul(d[i], K, out ulong lo); s += (int)(hi ^ lo); }
    return s;
}
```

```asm
       xor      eax, eax
       mov      dword ptr [rsp+0x04], eax      ; s starts on the stack
       ...
G_M000_IG06:
       mov      rax, 0x9E3779B97F4A7C15
       mul      rdx:rax, qword ptr [rcx]
       xor      eax, edx
       add      eax, dword ptr [rsp+0x04]      ; s, reloaded every iteration
       add      rcx, 8
       dec      r8d
       je       SHORT G_M000_IG04
G_M000_IG07:
       mov      dword ptr [rsp+0x04], eax      ; s, stored every iteration
       jmp      SHORT G_M000_IG06
```

`r9`, `r10` and `r11` are free throughout. The same loop written with `Bmi2.X64.MultiplyNoFlags` and a second
multiply (`SumMum`) keeps `s` in `eax`. Expected: `s` in any free register.

Measured in the minimal methods: Form B costs a factor of 2.2 to 2.7 (`SumMul` 2.2 ns per element against 0.8 to 1.0
for `SumMulx`, two Skylake runs; part of that is `mul` against `mulx`, most is the store and reload on the sum's
chain). Form A does not resolve in its minimal method (`Rdx3Arg` against `Rdx3Local`: 0.73 / 0.82 in one run,
0.87 / 0.74 in the other), because with six bounds-checked loads per iteration that loop is bound by instruction
count, not by the accumulator's chain; the evidence for Form A is the byte hash above, 31 to 41% in two Broadwell
runs.

Upstream: [dotnet/runtime#139004](https://github.com/dotnet/runtime/pull/139004) ("JIT: Unspill stack-arriving
loop-header live-ins", open against `main` when this was written, contributing to
[#114561](https://github.com/dotnet/runtime/issues/114561)) describes this shape: a variable that enters the loop on
the stack "starts every iteration on the stack", so the header reloads it and the back edges store it. Its example is
`String.GetNonRandomizedHashCode`; it does not mention `mul` or `mulx`. **It does not fix these two forms**: the JIT
lab applied it to a .NET 12 daily build and every listing of `JitRepro` came out byte-identical (§4.6, which also
has the cause, a missing register kill for the `BigMul` and `DivRem` intrinsics and no aversion to RDX around
`mulx`, and a 35-line patch, branch `lab/mul-kills`). Confidence that the behaviour is real on .NET 11.0.1: high
(disassembly above; 23 to 41% measured on the byte hash on Skylake and Broadwell; a factor of 2.2 to 2.7 on
`SumMul`). Unfixed on `main` as of the lab's pinned daily build.

#### 3.9.2 A balanced tree of additions is flattened into a chain

```csharp
x = ((d[i] * M1 + d[i + 1] * M2) + (d[i + 2] * M3 + d[i + 3] * M4))
  + ((d[i + 4] * M1 + d[i + 5] * M2) + (d[i + 6] * M3 + d[i + 7] * M4));
```

Written three additions deep; .NET 11 emits seven additions in series into one register:

```asm
       imul     r9, qword ptr [rcx+8*r10+0x10]
       imul     r11, qword ptr [rcx+8*r10+0x10]
       add      r9, r11
       imul     r11, qword ptr [rcx+8*r10+0x10]
       add      r9, r11
       imul     r11, qword ptr [rcx+8*r10+0x10]
       add      r9, r11
       ...                                     ; and so on: r9 is the only accumulator
       imul     r10, qword ptr [rcx+8*rax+0x10]
       lea      rax, [r9+r10]
```

The eight multiplies are independent, so the tree as written finishes three additions after the last product; the
chain finishes seven after the first. Replacing the joining additions with xor (`AddXorTree`), which cannot be
re-associated with them, keeps the written shape (three levels). This is what serialises the multilinear `Combine`
variant `ML` at 5 to 8 values. Expected: keep a balanced tree balanced, or re-balance long chains of an associative
operator when the operands are independent. A search of dotnet/runtime found no issue for it.

**Measured: it costs almost nothing here. Did not stick as a candidate.** With multiplies feeding the additions the
flattened form is the faster one (6.8 against 7.5 to 7.6 ns per call, two Skylake runs): eight multiplies issue one
per cycle on the single multiplier port, so the last product arrives seven cycles after the first whatever the
shape of the additions, and a chain that consumes each product as it arrives finishes as soon as a tree. With plain
loads feeding the additions (`TreeLoads`, where a chain is seven additions deep against three) the flattened form is
5% slower on Skylake (5.69 against 5.43) and on N2 (4.47 against 4.26 for the multiply form), inside the noise band.
The behaviour is real; no workload here pays for it.

#### 3.9.3 A 64-bit constant is rebuilt at every use inside a loop (x64)

```csharp
for (int i = 0; i < d.Length; i++) s += ((d[i] ^ K) * K) ^ M;      // K, M: 64-bit constants
```

```asm
G_M000_IG04:
       mov      r8, 0x9E3779B97F4A7C15
       xor      r8, qword ptr [rcx]
       mov      r10, 0x9E3779B97F4A7C15        ; the same constant again
       imul     r8, r10
       mov      r10, 0xD6E8FEB86659FD93
       xor      r8, r10
       add      rax, r8
```

Three 10-byte `mov`s per iteration, none hoisted, one a duplicate. Every 64-bit variant in §3.4 is full of these
(`MumW2`'s `Combine(a, b)` loads five, `K1` three times), and they are what a seed folded to a constant becomes. On
ARM64 the JIT's constant CSE is on: the ARM64 listing of this method builds both constants once, with `movz`/`movk`
before the loop, and the loop body is seven instructions. On x64 it is off by default and `DOTNET_JitConstCSE=3`
turns it on in a release runtime: with it, the constants of the `MumW2` loop move to the loop's pre-header. Upstream:
[dotnet/runtime#92170](https://github.com/dotnet/runtime/issues/92170) is open on the subject (constants marked for
CSE that never become candidates, "CSE ... disables constant hoisting except on arm64"), and a draft that enabled a
shared-constant form on x64, [#129941](https://github.com/dotnet/runtime/pull/129941), was closed unmerged. Known and
unfixed.

**Measured: a factor of 2.8 on the minimal loop, and 5 to 40% on the 64-bit `Combine` variants in a loop.** Skylake,
.NET 11.0.1: `ConstInLoop` 2.41 ns per element against 0.86 with the constants read into registers by hand; with
`DOTNET_JitConstCSE=3` the unmodified loop runs at 0.84. (A 43-byte loop body holding three 10-byte instructions is
hard on Skylake's instruction decoding; Broadwell was not measured for this pair.) `Combine` of `int` in the
throughput shape, nanoseconds per call, default / `DOTNET_JitConstCSE=3` (payload `p5`, tasks `A11-sky` and
`E11-cse`, two different Skylake runs, so read differences under 10% as noise):

| Values | Sys | MumF1 | ML | NH | MumW2 |
|---|---|---|---|---|---|
| 1 | 2.23 / 2.24 | 1.96 / 1.23 | 1.62 / 1.22 | 1.99 / 1.64 | 2.77 / 2.04 |
| 2 | 3.86 / 3.58 | 2.30 / 1.74 | 3.01 / 2.00 | 2.29 / 2.18 | 2.98 / 2.84 |
| 3 | 4.12 / 4.36 | 2.73 / 2.49 | 2.94 / 2.27 | 3.88 / 4.62 | 3.83 / 3.48 |
| 4 | 5.83 / 5.72 | 4.19 / 3.62 | 5.71 / 3.33 | 5.20 / 3.74 | 5.28 / 4.51 |
| 5 | 7.24 / 7.04 | 5.61 / 4.00 | 4.34 / 4.17 | 6.32 / 4.63 | 6.03 / 5.33 |
| 6 | 8.00 / 7.71 | 5.91 / 4.46 | 5.24 / 4.76 | 7.23 / 5.55 | 7.21 / 5.81 |
| 7 | 9.22 / 8.91 | 6.45 / 5.10 | 5.64 / 5.27 | 8.86 / 6.01 | 7.24 / 6.15 |
| 8 | 9.80 / 9.69 | 7.25 / 6.83 | 6.46 / 5.91 | 7.25 / 8.84 | 7.25 / 7.22 |

xxHash32 (`Sys`), whose constants are 32-bit immediates of `imul`, does not move. `MumF1` and `ML` at 1 value go
from 1.96 and 1.62 ns to 1.23 and 1.22, and the latency shape does not move (`MumF1` 6.45 / 6.39, `ML` 6.24 / 6.33
at 1 value), as expected: hoisting removes instructions, not dependency depth. So the 64-bit variants' weakest
numbers in §3.6, the throughput shape at small sizes on x64, are in part this JIT behaviour and not the algorithms.
Confidence that it is real and unfixed on .NET 11.0.1: high; §4.10 confirms it on a .NET 12 daily build and leaves
it unpatched for want of a measurement, which is the table above. An upstream change would be to let x64 hoist and share
64-bit constants in loops. The closed draft's notes weigh it against the latency of materializing a shared constant
on a critical path; code that is not in a loop gains bytes from sharing but not time.

#### 3.9.4 History: fixed in .NET 11

`Math.BigMul(ulong, ulong, out ulong)` on .NET 8 and .NET 10 x64 emitted `mulx` and then passed the low half through
the stack (`lea r11, [rsp+0x28]; mulx r9, rbx, r9; mov [r11], rbx; mov r11, [rsp+0x28]`). .NET 11 emits one
`mul rdx:rax` with both halves in registers. Not a candidate.

### 3.10 Reproducing these tables

Everything is under `D:\repos\deep-equals\scratch\syshash`:

- `Probe\`: the probe. `python gen.py` writes `Variants.g.cs` and `CombineBench.g.cs`; `dotnet build -c Release`
  builds `net10.0` and `net8.0`. `HashCodeCopy.cs` is the runtime's file (MIT, header kept); `Streams.cs` holds the
  streaming structs and the byte functions; `JitRepro.cs` the minimal JIT methods; `Quality.cs` the quality checks.
- `pack.ps1 -Tag pN` builds and zips each target framework into `payloads\pN-net10.0.zip` and `pN-net8.0.zip`.
  `payloads\p6-x86-net11.zip` is `dotnet publish -c Release -f net11.0 -r win-x86 --self-contained
  -p:TargetFrameworks=net11.0`. `payloads\aot-win-x64-net11.zip` is the `Aot` project published with `PublishAot`.
- `results\<job>\<task>\`: `stdout.txt` and BenchmarkDotNet's CSV reports for every task; `tools\summ.py <task dir>
  --ratio` prints them as tables. `disasm\` holds the JIT listings quoted here, `quality\` the quality output.

A payload is the build output: unzip it and run the command on a machine with the runtime. No timing was done on
the development machine.

| Tables | Payload | Command | Environment |
|---|---|---|---|
| `Combine` (§3.6) | `p5-net10.0.zip` (Skylake), `p4-net10.0.zip` (Broadwell, N2) | `dotnet Probe.dll --filter '*Comb*'` | `DOTNET_ROLL_FORWARD=LatestMajor` on .NET 11 |
| `Combine` without PGO | `p5-net10.0.zip` | the same | and `DOTNET_TieredPGO=0` |
| `Combine` with constant CSE, JIT methods | `p5-net10.0.zip` | `dotnet Probe.dll --filter '*Comb*' '*JitRepro*'` | and `DOTNET_JitConstCSE=3` |
| NativeAOT | `aot-win-x64-net11.zip` | `Aot.exe` | |
| Typed inputs, `Add` loops, JIT methods (§3.6, §3.7, §3.9) | `p4-net10.0.zip` | `dotnet Probe.dll --filter '*Typ*' '*AddLoop*' '*JitRepro*'` | `DOTNET_ROLL_FORWARD=LatestMajor` |
| `AddBytes` (§3.8) | `p4-net10.0.zip` (Broadwell), `p3-net10.0.zip` (N2) | `dotnet Probe.dll --filter '*.Bytes.*'` | `DOTNET_ROLL_FORWARD=LatestMajor` |
| How the runtime compiled `AddBytes` | `p4-net10.0.zip` | `dotnet Probe.dll --filter '*.Bytes.Sys' '*.Bytes.Copy'` | and `DOTNET_JitStdOutFile=jit.txt`, `DOTNET_JitDisasmSummary=1`, `DOTNET_JitDisasm='*Bytes:Sys *Bytes:Copy *HashCode:AddBytes *HashCodeCopy:AddBytes'` |
| `AddBytes` on Skylake, with `MainLocals` | `p7-net10.0.zip` | `dotnet Probe.dll --filter '*.Bytes.*'` | `DOTNET_ROLL_FORWARD=LatestMajor` |
| `ML32` (§3.6) | `p6-net10.0.zip` | `dotnet Probe.dll --filter '*Comb*.Sys' '*Comb*.ML' '*Comb*.ML32' '*Comb*.MumF1' '*AddLoop.Sys' '*AddLoop.ML' '*AddLoop.ML32' '*AddLoop.Copy'` | `DOTNET_ROLL_FORWARD=LatestMajor` |
| 32-bit (§3.6) | `p6-x86-net11.zip` | `Probe.exe --filter '*CombL*' '*CombT1*' '*CombT2*' '*CombT4*' '*CombT8*' '*AddLoop*'` | |
| .NET 10 and .NET 8 history | `p7-net10.0.zip`, `p6-net10.0.zip`, `p6-net8.0.zip` | `dotnet Probe.dll --filter '*CombL*' '*CombT2*' '*CombT8*' '*AddLoop*'` (and `'*.Bytes.*'` on x64) | none: each zip runs on its own runtime |
| Value-for-value check of the copy and of every streaming form | any | `dotnet Probe.dll --check` | |
| Quality (§3.5) | any | `dotnet Probe.dll --quality [name]` | `PROBE_SEED=1`, `2`, `3` |
| JIT listings (§3.9) | any | `dotnet Probe.dll --jit` | `DOTNET_TieredCompilation=0`, `DOTNET_JitDisasm=*JitRepro:*` |

A node preference on the x64 pool is a hint: the CPU in each table's heading is the one in that run's
BenchmarkDotNet header, not the one asked for.

## 4. JIT lab

Patches to the JIT, and to CoreLib, tried against the problems the other sections turn up: a candidate is checked on
an unpatched build of dotnet/runtime `main` first, patched if `main` does not already fix it, built, and measured on a
runtime that differs from its baseline only by the patch. The runtime clone and the harness are outside the
repository, in `D:\repos\deep-equals` (`runtime\` the clone, `lab\` the scripts and the probe project with a README,
`scratch\jit\` builds, payloads and results); the repository-side driver is `downstream/tools/DeepEquals.JitLab`.

**Every number in this section is on a pre-release of .NET 12**, the pinned daily build of 4.1, because a pull request
targets `main` and a patch made there needs no forward port. Where an entry says ".NET 11.0.1" it is the shipped
runtime, run beside it as a reference for whether the problem exists in a released version.

### 4.1 The base: one pinned daily build of .NET 12

| | |
|---|---|
| Runtime | `12.0.0-alpha.1.26624.101`, the daily build of 24 December 2026, installed by exact version from the public daily feed (`dotnet-install -Version 12.0.0-alpha.1.26624.101 -Runtime dotnet`) |
| Built from | dotnet/dotnet commit `9bc5fcffb1df3b37f90746b13e594f592c14d724`, which holds dotnet/runtime at commit `09091c65dd8c7b879706b4136f539ca4269a5658` (22 December 2026, 19 commits behind `main` on the 25th) |
| Base branch | `lab/base` at that dotnet/runtime commit; one branch `lab/<candidate>` per patch, cut from it |
| Kept | the win-x64 and linux-arm64 archives of the daily and the source manifest, in `scratch\jit\pin` |

The `.version` file in the runtime's shared framework folder names a commit of **dotnet/dotnet**, the repository the
product is built from, not of dotnet/runtime; the dotnet/runtime commit is in that repository's
`src/source-manifest.json` at that commit. The JIT has to be built from exactly that commit: the JIT-EE interface
identifier changes often on `main`, and the runtime refuses a JIT with a different one. Every Batch task installs this
exact version, so all nodes run the same build.

The first setup used the tag `v11.0.1` as the base (branch `lab/base-11.0.1`). It is kept, built, as a secondary
check: its null experiment is in 4.3.

### 4.2 The harness

**Building.** `build.cmd -subset clr.jit -c Release` in the clone builds only the JIT. It needs nothing installed
beyond Visual Studio with the C++ x64 tools: the script finds Visual Studio 2026 (MSVC 19.52) through `vswhere` and
uses its bundled CMake 4.3.1 and Ninja, downloads the SDK the commit asks for into the clone's `.dotnet` folder, and
links with the published profile data for the JIT (`-pgodatapath`), as an official build does. `-c Checked` gives a JIT
with asserts and `JitDump`; `-subset clr.alljits` adds the cross-targeting JITs. Times on the development machine
(20 logical cores), each including configuration and restore:

| Build | Time |
|---|---|
| Release JIT, `v11.0.1`, first build (SDK download, restore) | 4 min 38 s |
| Release JIT, no change | 16 s |
| Checked, all JITs, `v11.0.1` | 4 min 56 s |
| Release JIT, the `main` commit, first build (another SDK, full rebuild) | 6 min 43 s |
| Checked, all JITs, the `main` commit | 6 min 21 s |
| Checked, all JITs, after a change to `morph.cpp` | 5 min 11 s |

A Release link is whole-program and takes most of an incremental build.

**The drop-in.** The built `clrjit.dll` (2,465,280 bytes; the official one of the daily is within 1% of that) replaces
the one in a private copy of the runtime. The runtime starts, and the JIT's listings (`DOTNET_JitDisasm`, with
`DOTNET_JitDisasmDiffable=1` and tiered compilation off) for the 64 methods a probe run compiles are byte-identical
between the official JIT and the rebuilt one, 202,925 bytes of text each. The same held for `v11.0.1` against the
official 11.0.1 runtime.

**The loop**, one script each in `D:\repos\deep-equals\lab`:

| Script | Does |
|---|---|
| `Build-Jit.ps1 -Branch lab/x [-Config Checked] [-Arm64]` | builds the JIT from a branch and files it as `scratch\jit\jits\x\<Config>\` with the commit and the time taken |
| `Get-Disasm.ps1 -Method M -Class C -Jits net11,stock,base,x [-Alt x64\|arm64] [-Tiered]` | listings of chosen methods under each JIT, and which are identical |
| `New-Payload.ps1 -Name p -Overlays base,x` | the probe's build output plus `overlays\base` and `overlays\x`, zipped |
| `Invoke-AB.ps1 -Job deq-jit-p -Zip p.zip -Filter '*C*' [-Nodes ...] [-Net11]` | one Batch task per node that runs the filter on each runtime in turn, several rounds, and prints them side by side |
| `Show-AB.ps1 -Job deq-jit-p` | the table again |
| `Test-Repo.ps1 -Jit x:Checked` | the repository's three test suites on the patched runtime, as shipped and with every method forced through the optimizer |
| `Invoke-Spmi.ps1 -Diff x` | SuperPMI asm diffs of a candidate against the base over the published method collections |

**SuperPMI works here.** The JIT team's standard evidence for a change is the difference in generated code over
recorded compilations ("method contexts"). The tools build in 1 min 21 s (`-subset clr.spmi`), and the published
collections are keyed by the JIT-EE interface version, which the pinned commit shares with a published set
(22 files for Windows x64, 5.8 GB compressed). Three are used below: `benchmarks.run_pgo` (78,783 contexts),
`libraries.pmi` and `realworld`. A replay of one collection against two Checked JITs takes 1 to 3 minutes on this
machine. It measures code size, instruction count and the JIT's own cost estimate (PerfScore), not time.

**Tests on a patched runtime.** `dotnet test` starts its host with the `dotnet` it was launched from, so the suites
run on a private runtime only from a root that also holds an SDK: SDK 11.0.101 and the daily in one folder, with the
candidate's files copied over the daily's, and `DOTNET_ROLL_FORWARD=LatestMajor` so that the SDK, the compiler, the
generator and the tests all run on the patched JIT. A listing that only a Checked JIT prints confirmed that the test
host really uses it.

`stock` is the pinned daily, `net11` the official 11.0.1 runtime, `base` the unpatched local build. The probe
(`lab\Probe`, `net11.0`, run on .NET 12 by roll-forward) has one class per candidate: the minimal methods, benchmarks
over them beside the hand-written form the JIT ought to produce, and a `Check()` that compares every variant with a
scalar reference, which is the correctness test for a patched JIT.

**Code for hardware the development machine is not.** That machine has AVX2 without AVX-512 and is not ARM64. A
Checked cross-targeting JIT loaded as an alt-JIT (`DOTNET_AltJit=<methods>`, `DOTNET_AltJitName`,
`DOTNET_RunAltJitCode=0`) compiles the chosen methods, prints the listing and discards the code:
`clrjit_universal_arm64_x64.dll` gives ARM64 code, and `clrjit_win_x64_x64.dll` in that mode enables every x64
instruction set, AVX-512 included. That gives code to read, not to time. **ARM64 timing** needs a Linux ARM64
`libclrjit.so`; an earlier version of this section said that could not be built here, which was wrong: it is
cross-compiled in Docker, in the container the runtime's own pipelines use, and 4.12 has the build, its null
experiment on the ARM64 node and the candidates' ARM64 numbers.

**Batch.** The shared submit script took a runtime as a channel, an exact release version or "newest daily"; it now
also takes an exact pre-release version, so every node installs the same daily. With a payload that holds
`overlays\<name>\clrjit.dll`, a task makes private copies of the runtime, one untouched and one per overlay, and the
same benchmark runs on each inside one task.

### 4.3 The null experiment: a locally built JIT is a fair baseline, and one process is not a measurement

The same six ordinary kernels (class `Null`: 1,024 four-word xxHash32 tails; the same through `HashCode.Combine`; a
4,096-byte `SequenceEqual`; 100 string hashes; 1,000 dictionary lookups; 256 struct compares) on the official JIT
(`stock`) and on the unpatched local build (`base`), alternating, three processes each, in one task. Nanoseconds per
call; 6 warmups and 12 iterations of 150 ms after a pre-warm that brings every method to its final tier.

.NET 12 daily, Xeon Platinum 8171M (Skylake-SP), job `deq-jit-null2`:

| Benchmark | base 1 | base 2 | base 3 | stock 1 | stock 2 | stock 3 | fastest base / fastest stock |
|---|---|---|---|---|---|---|---|
| `ScalarHash` | 5,268 | 5,673 | 5,692 | 5,752 | 5,292 | 5,651 | 0.995 |
| `SystemHashCode` | 6,093 | 6,047 | 6,081 | 5,928 | 5,938 | 6,043 | 1.020 |
| `BlockEquals` | 124.6 | 130.8 | 128.6 | 125.1 | 126.3 | 125.8 | 0.996 |
| `StringHashes` | 1,713 | 1,700 | 1,694 | 1,699 | 1,699 | 1,730 | 0.997 |
| `DictionaryLookups` | 4,659 | 5,387 | 5,437 | 4,771 | 4,749 | 5,353 | 0.981 |
| `StructCompares` | 616.4 | 463.7 | 461.3 | 615.1 | 620.9 | 469.6 | 0.982 |

.NET 11.0.1 with a JIT built from `v11.0.1`, Xeon E5-2673 v4 (Broadwell), job `deq-jit-null1`:

| Benchmark | base 1 | base 2 | base 3 | stock 1 | stock 2 | stock 3 | fastest base / fastest stock |
|---|---|---|---|---|---|---|---|
| `ScalarHash` | 6,329 | 6,326 | 6,138 | 6,104 | 6,189 | 6,036 | 1.017 |
| `SystemHashCode` | 7,168 | 7,307 | 7,163 | 7,188 | 7,254 | 7,134 | 1.004 |
| `BlockEquals` | 199.1 | 162.7 | 156.8 | 156.7 | 158.0 | 196.0 | 1.001 |
| `StringHashes` | 2,081 | 2,052 | 2,024 | 2,011 | 2,043 | 1,981 | 1.022 |
| `DictionaryLookups` | 5,360 | 5,280 | 5,392 | 5,333 | 5,378 | 5,163 | 1.023 |
| `StructCompares` | 539.8 | 527.6 | 530.0 | 521.2 | 515.6 | 529.2 | 1.023 |

**Outcome: the local build is a fair baseline.** The fastest process of each runtime agrees within 2.3% on every
kernel, on both bases, and the listings are identical.

**What it also shows, and every A/B below has to respect.** The same machine code, in the same task on the same node,
lands in one of two speeds from process to process: `StructCompares` runs at 616 or at 462 ns (33% apart),
`DictionaryLookups` at 4,700 or 5,400, `ScalarHash` at 5,270 or 5,670, `BlockEquals` on Broadwell at 157 or 197, and
both runtimes show both speeds. Inside one process the iterations agree to 1 to 3%. So one process per variant can
show a difference of 10 to 30% between two identical JITs. An A/B here is therefore at least three alternating
processes per runtime, read by the fastest process of each (the "min" ratio the table script prints) with the rounds
beside it, and a ratio that a round-to-round spread of the same size could produce is recorded as unresolved. What
decides the speed of a process was not investigated; where the benchmark's code and data land in memory is the usual
cause, and BenchmarkDotNet's in-process toolchain allocates differently on every start.

**Addendum: the same code can also differ between two JITs, consistently.** Two things learned from the A/B runs
that followed.

- With `DOTNET_TieredCompilation=0` (every method compiled once, fully optimized, no profile) the process-to-process
  spread of most rows falls to 0.1 to 2%: the two-speed behaviour above belongs mostly to tiering, where the same
  method can end a run in differently compiled forms. An A/B of a JIT change is therefore run both ways where it
  matters: default tiering is what users get, and no tiering is what isolates the code generator.
- `JitRepro.SumMulx` compiles to byte-identical machine code under the base and under the patched JIT of 4.6 (the
  listings were compared). In one task on a Skylake node, without tiering, it ran at 1.01, 1.01, 1.01 ns under the
  base and 1.20, 1.21, 1.20 under the patch: 19% apart, with no spread inside either. Under a third JIT (4.11),
  where its code does differ, 0.82. A patched JIT emits some other method a few bytes shorter or longer, everything
  compiled after it lands at a different address, and a small loop's speed depends on where it lands. The likely
  mechanism on these processors is the microcode fix for the erratum about jumps that cross a 32-byte boundary,
  which keeps such a loop out of the decoded-instruction cache; that was not verified, since the nodes expose no
  performance counters. So **on the Skylake nodes a difference up
  to about 20% on a small loop is not evidence by itself**, even when it repeats in every round. What is relied on
  below is one of: an effect well beyond that (4.5's 27%, 4.6's factors of 1.9 and 2.6, 4.7's 0.54); an untouched
  control in the same class that holds at 1.00 (4.5's hand-written rotate rows, which do); or a repeat on the
  Broadwell node, which a task cannot be pinned to (a node preference is a hint, and the task sent there for 4.7
  ran on Skylake).

### 4.4 Candidates

Each candidate is a branch in the runtime clone, cut from `lab/base`, with one commit. "Listing" means the JIT's own
disassembly, on the development machine for AVX2 code and through the alt-JIT for AVX-512 and ARM64. The repros are
classes of the probe (`lab\Probe`): `VecRotate`, `JitRepro` (the methods of 3.9, copied), `StructCopy`, `SysAddBytes`.
All of them show the same code on .NET 11.0.1 as on the .NET 12 daily unless an entry says otherwise, so none is
already fixed on `main` as of the pinned commit.

| Candidate | Branch | Where | Outcome (x64) |
|---|---|---|---|
| 4.5 A vector rotation written as two shifts | `lab/vector-rotate` | `morph.cpp` | **stuck**: 10.5 to 27% on Skylake with AVX-512, the plain C# now equal to the hand-written intrinsic; no SuperPMI differences |
| 4.6 A loop-carried variable spilled around `BigMul`, `DivRem` and `mulx` | `lab/mul-kills` | `lsrabuild.cpp`, `lsraxarch.cpp` | **stuck, both halves**: 2.6 times on a `Math.BigMul` sum, 1.85 times on a single `mulx` chain, 12 to 21% on three chains |
| 4.7 A struct local read through `Unsafe.Add(ref x, constant)` lives on the stack | `lab/unsafe-add-fold`, `lab/promote-addr` | `importercalls.cpp`, `lclvars.cpp` | the fold **stuck**, with a caution (0.56 on x64 and a factor of 6 on ARM64 where reads match the fields; also removes the by-value struct copy of 1.14 D, 9% on x64 and a factor of 3.4 on ARM64; alone it costs a two-word read of a copied decimal 3 to 13%); the promotion change gives 0.54 to 0.66 on the two-word compare and is **unresolved** as a general change |
| 4.8 A balanced tree of additions is flattened into a chain | `lab/keep-add-tree` | `morph.cpp` | **did not stick**: 4% faster over loads, 11.6% slower over products |
| 4.9 `HashCode.AddBytes` with its accumulators in locals | `lab/hashcode-addbytes` | `HashCode.cs` (CoreLib) | **sticks from 256 bytes (6 to 11%, 20% after queued values), not as written**: 19 to 20% slower at 15 and 16 bytes |
| 4.11 A 64-bit constant rebuilt at every use on x64 | `lab/const-cse64` | `optcse.cpp` | **stuck on the minimal loop** (2.8 times), small two-sided SuperPMI differences; other loops move both ways by amounts the Skylake nodes cannot resolve |
| 4.12 ARM64: a 64-bit constant that needs four instructions (1.14 C) | `lab/arm64-const-literal` | `codegenarm64.cpp` | **stuck** (ARM64 only): 32% on a hash with ten constants on a Neoverse N2, ahead of loading them from statics |
| 4.10 Not patched | | | getter copy before an unrolled `SequenceEqual`; two inlined string hashes; `Array.Sort`; `SequenceEqual<T>` for date types |

The branches are one commit each on `lab/base` (`lab/promote-addr` is one commit on `lab/unsafe-add-fold`), and all
merge onto the tip of `main` of 24 December without conflict. `lab/pr139004` is the upstream pull request of 4.6,
applied for the test only. ARM64 timing of the candidates that reach ARM64 code is in 4.12, and 4.13 answers
whether any of this speeds up decimal equality. `lab/arm64-const-literal` was added after the others (one commit on
`lab/base`, merges onto the same `main` cleanly); no other branch has gained a commit since it was first recorded
here.

### 4.5 A vector rotation written as two shifts

**Repro** (2.11 item 3). `static Vector128<uint> Rol13(Vector128<uint> v) => (v << 13) | (v >>> 19);`. The scalar
form `(x << 13) | (x >> 19)` has been recognized as a rotate for years (`fgRecognizeAndMorphBitwiseRotation`); the
vector form is not, on .NET 11.0.1 or on the .NET 12 daily. With AVX-512 (`x64 + VEX + EVEX`), before:

```asm
vmovups  xmm0, xmmword ptr [rdx]
vpslld   xmm1, xmm0, 13
vpsrld   xmm0, xmm0, 19
vpor     xmm0, xmm0, xmm1
```

**Patch** (`lab/vector-rotate`, one commit, 180 lines in `morph.cpp` and one declaration in `compiler.h`). A new
`fgOptimizeHWIntrinsicRotation`, called from `fgOptimizeHWIntrinsic` for vector `OR` and `XOR` nodes. It matches
`(x << c1) op (x >>> c2)` in either order, where both shifts are the constant-count vector forms on the same element
size, `0 < c1`, `0 < c2`, `c1 + c2` is the element size in bits, the two `x` trees compare equal and the tree has no
store, call or ordering side effect (the conditions of the scalar recognizer). On xarch with AVX-512 and 32- or 64-bit
elements the node becomes `RotateLeft(x, c1)`, reusing the node, for 128-, 256- and 512-bit vectors. On ARM64 it
becomes `ShiftRightAndInsert(x << c1, x, c2)` for every element size. Without AVX-512 on x64 nothing changes: there
is no rotate instruction to use. After, x64:

```asm
vprold   xmm0, xmmword ptr [rdx], 13
```

ARM64 before and after (the repro's own body; in a loop the `mov` that returns the value is not there):

```asm
shl     v16.4s, v0.4s, #13          shl     v16.4s, v0.4s, #13
ushr    v0.4s, v0.4s, #19           sri     v16.4s, v0.4s, #19
orr     v0.4s, v16.4s, v0.4s
```

Listings checked, each against a scalar rotate over 2,000 random vectors (`Probe.dll --check VecRotate`, on the
Checked patched JIT): changed as intended for `|` and `^`, either operand order, `int`, `uint`, `long`, `ulong`,
right rotation written as `(v >>> 7) | (v << 25)`, the `Vector128.ShiftLeft` method form, `Vector256` and
`Vector512`; `ushort` changes on ARM64 only (AVX-512 has no 16-bit rotate). Unchanged, as they must be: an arithmetic
right shift, counts that do not add up to the element size, two different operands, a variable count, and `+` in
place of `|` (the scalar recognizer does not take `+` either; it would be a one-line extension). The repository's
three test suites pass on the Checked patched JIT, both as shipped and with every method forced through the
optimizer (`DOTNET_TieredCompilation=0`, `DOTNET_ReadyToRun=0`): 80, 9 and 215 tests. None of the 78 generated
methods of the downstream context changes: the library has no vector shifts today.

**Upstream.** A search of dotnet/runtime issues and pull requests for a vector rotate idiom found nothing; the scalar
recognizer and the `RotateLeft` intrinsics are there, the link between them is not.

**Timing.** xxHash32's lane round (add, rotate, multiply; four lanes in a `Vector128<uint>`, eight in a
`Vector256<uint>`) over 8,192 bytes, and a rotate-and-xor chain over 8,192 bytes of `ulong` lanes with no multiply;
each written as two shifts and an `or` (`ShiftOr`) and with `Avx512F.VL.RotateLeft` (`RotateIntrinsic`).
Nanoseconds per pass, .NET 12 daily, Xeon Platinum 8171M (Skylake-SP), three alternating processes per JIT, job
`deq-jit-rot1`:

| Benchmark | base 1 | base 2 | base 3 | patched 1 | patched 2 | patched 3 | patched / base |
|---|---|---|---|---|---|---|---|
| `V128_ShiftOr` | 2,713 | 2,713 | 2,710 | 2,430 | 2,427 | 2,425 | **0.895** |
| `V128_RotateIntrinsic` | 2,425 | 2,430 | 2,426 | 2,426 | 2,427 | 2,425 | 1.000 |
| `V256_ShiftOr` | 1,341 | 1,341 | 1,342 | 1,191 | 1,192 | 1,191 | **0.888** |
| `V256_RotateIntrinsic` | 1,193 | 1,191 | 1,191 | 1,191 | 1,193 | 1,191 | 1.000 |
| `V128Long_ShiftOr` | 844.2 | 845.1 | 845.1 | 616.3 | 616.0 | 616.4 | **0.730** |
| `V128Long_RotateIntrinsic` | 618.5 | 618.6 | 616.9 | 616.2 | 615.7 | 615.7 | 0.998 |

The rounds agree to 0.3%. With the patch the plain C# runs at the speed of the hand-written intrinsic, in all three
loops: 10.5% and 11.2% faster where a multiply dominates the round, 27% where the rotate is most of it. The
intrinsic rows do not move, as they should not. .NET 11.0.1 on the same node (one task, three processes) gives the
base's figures: 2,710 to 2,716 against 2,424 to 2,428, 1,334 against 1,192 to 1,194, 831 to 846 against 616.

**SuperPMI.** Asm diffs of the patched JIT against the base over three published collections for the base's JIT-EE
version, `benchmarks.run_pgo` (78,783 method contexts), `libraries.pmi` (291,960) and `realworld` (29,884): no
differences in any of the 400,627 (106 contexts could not be replayed by either JIT). The collections hold what
the collecting machines compiled; a vector rotate written as shifts is rare in them, so this says the patch touches
nothing it should not, not how often it would fire.

**Outcome: stuck, on both architectures.** The ARM64 half is timed in 4.12 (8.7% and 11.5% on a Neoverse N2, equal
to the hand-written form). What a pull request would still need: a JIT test for the recognized and the rejected
shapes, and the rest of the collections.

### 4.6 A loop-carried variable is spilled around `BigMul`, `DivRem` and `mulx`

**Repro** (3.9.1). `SumBigMul` (`s += (int)(hi ^ lo)` with `hi`, `lo` from `Math.BigMul`) keeps `s` on the stack,
loading and storing it on every iteration; `Fold3Arg` (three multiply-folds through `Bmi2.X64.MultiplyNoFlags`, the
accumulators copied from an argument that arrives in RDX) keeps one accumulator on the stack the same way. Both
listings are in 3.9.1 and are the same on .NET 11.0.1 and on the daily.

**The open upstream pull request does not fix them.**
[dotnet/runtime#139004](https://github.com/dotnet/runtime/pull/139004) ("JIT: Unspill stack-arriving loop-header
live-ins") was applied to the base (its four commits cherry-pick cleanly; branch `lab/pr139004`) and built: all 35
listings of the `JitRepro` class are byte-identical with and without it. It moves a variable that arrives at a loop
header on the stack into a register when every back edge already has it in that register; here the variable is not
in a register at the back edge at all, because of what follows.

**Cause.** `X86Base.BigMul` (what `Math.BigMul` compiles to since .NET 11) and `X86Base.DivRem` produce their two
results in RAX and RDX, which the register allocator builds as two fixed definitions. Fixed definitions say nothing
to a variable that is merely live across the node. A *kill* does: `buildKillPositionsForNode` gives every live
variable an aversion to the killed registers, which is how `GT_MULHI` and `GT_DIV` keep variables out of RAX and RDX
(`getKillSetForMul`, `getKillSetForModDiv`). The two intrinsics declared no kill, so the allocator was free to put `s`
in RAX, and then had to evict it at every multiply. `Bmi2.MultiplyNoFlags` is the same with one register: `mulx`
reads its first operand from RDX, so whatever variable lives in RDX across the node is evicted to make room.

**Patch** (`lab/mul-kills`, one commit, 35 lines in `lsrabuild.cpp` and `lsraxarch.cpp`).
`getKillSetForHWIntrinsic` returns RAX and RDX for `BigMul` and `DivRem`, and `BuildHWIntrinsic` builds that kill
before the two definitions. For `MultiplyNoFlags` there is no kill (the instruction leaves RDX as it was); instead
the variables that are live across the node, other than the first operand itself, are given the same aversion to
RDX. A first version that declared a kill of RDX for `mulx` cost one `mov` in the simple loops (`FoldArg`,
`FoldLocal`, `SumMum`), whose first operand could no longer be computed in RDX; the aversion-only form leaves those
loops byte-identical.

After, `SumBigMul` (20 instructions to 15, no stack):

```asm
G_M000_IG04:
       mov      rax, 0x9E3779B97F4A7C15
       mul      rdx:rax, qword ptr [rcx]
       xor      eax, edx
       add      r8d, eax                      ; s in r8d
       add      rcx, 8
       dec      r10d
       jne      SHORT G_M000_IG04
```

`Fold3Arg`, the first of its three folds, before (the listing of 3.9.1) and after:

```asm
G_M000_IG04:                                        G_M000_IG03:
       mov      rdx, qword ptr [rsp+0x20]  ; a             ...
G_M000_IG05:                                               lea      esi, [r9+0x01]
       ...                                                 mov      edx, esi
       mov      rsi, rdx                                   xor      rax, qword ptr [rcx+8*rdx+0x10]  ; a in rax
       xor      rsi, qword ptr [rcx+8*rbx+0x10]            mov      rdx, rbx
       mov      rdx, r11                                   mulx     rdx, rdx, rax
       mulx     rdx, rdx, rsi                              imul     rax, rbx
       imul     r11, rsi                                   xor      rax, rdx
       xor      rdx, r11
       mov      qword ptr [rsp+0x20], rdx  ; a
```

`Fold3Arg` and `Fold3ArgSpan`: the three accumulators in `rax`, `r8`, `r10`, stack references in the method 5 to 0,
same instruction count; the cost is in the prolog, which now saves seven callee-saved registers instead of two,
because the index temporaries that are live across the three `mulx` also avoid RDX. The other 32 listings of the
class are unchanged, and so are all 78 generated downstream methods (the library on `main` has no widening
multiply; the 64-bit stream of section 1 does).

**Upstream.** `BigMul` became an intrinsic with fixed registers in
[dotnet/runtime#115966](https://github.com/dotnet/runtime/pull/115966), which is what removed the older round trip
of the low half through the stack (3.9.4); [#128787](https://github.com/dotnet/runtime/pull/128787) (open) adds
`mulx` to `Math.BigMul`, which would move `SumBigMul`'s problem from the first form to the second. No issue about
the missing kill was found.

**Timing.** Nanoseconds per array element (1,024 elements a call), .NET 12 daily, Xeon Platinum 8171M (Skylake-SP),
three alternating processes per JIT, default tiering, job `deq-jit-ab2`:

| Benchmark | base 1 | base 2 | base 3 | patched 1 | patched 2 | patched 3 | fastest patched / fastest base |
|---|---|---|---|---|---|---|---|
| `SumMul` (`SumBigMul`) | 2.15 | 2.10 | 2.15 | 0.84 | 0.79 | 0.83 | **0.375** |
| `SumMulx` (the same sum through `mulx`) | 0.96 | 0.93 | 0.94 | 1.00 | 0.95 | 0.98 | 1.02 |
| `Rdx3Arg` (`Fold3Arg`) | 0.71 | 0.67 | 0.70 | 0.67 | 0.63 | 0.61 | 0.92 |
| `Rdx3ArgSpan` | 0.71 | 0.67 | 0.70 | 0.73 | 0.71 | 0.69 | 1.03 |
| `Rdx3Local` (no spill to begin with) | 0.82 | 0.74 | 0.79 | 0.80 | 0.79 | 0.76 | 1.02 |
| `RdxArg`, `RdxLocal`, `RdxArg3` | 2.05 to 2.17 | | | 1.99 to 2.12 | | | 0.98 to 1.02 |
| `RdxArgBigMul`, `RdxLocalBigMul` | 1.86 to 1.91 | | | 1.82 to 1.96 | | | 0.98, 0.99 |

- **The `BigMul` kill is worth 2.6 times on a sum over `Math.BigMul`**: 2.10 ns an element to 0.79. The spilled sum
  was the loop's only carried dependency, and the round trip through the stack sat on it. With the patch the loop
  through `Math.BigMul` is no slower than the same loop written with `mulx` and a second multiply (0.79 to 0.84
  against 0.93 to 0.96); without it, on .NET 11.0.1 and the daily alike, `Math.BigMul` in a loop that carries a
  value costs more than twice the `mulx` spelling. .NET 11.0.1 on the same node: 2.44 for `SumMul`, 1.22 for
  `SumMulx`.
- **The `mulx` preference is not resolved by this loop.** `Fold3Arg` reads 8% faster by the fastest process and its
  rounds spread by 8.5%; its span form does not move; and the form that never had the spill (`Rdx3Local`) is no
  faster than the form that has it. In this loop the spilled accumulator is one of three independent chains and the
  loop is bound elsewhere. 3.9.1 measured the spill at 32 to 41% on the full byte hash, where it is on the critical
  chain; that hash is the test this half of the patch needs, and it has not been run on the patched JIT.
- Nothing else in the class moves.

**The `mulx` half, on loops that are bound by the chain.** Four more methods in `JitRepro`, with the words read
through a reference so that no bounds check is in the loop: `Wy3Arg`, `Wy3ArgRdx` and `Wy3Local` are `Fold3Arg`'s
three chains with the seed in R8, in RDX, and a constant; `Wy1ArgRdx` is one chain, each fold feeding the next, with
a second independent `mulx` in the loop while the accumulator is live. The base spills an accumulator in all four,
the constant-seeded one included; the patch removes every stack reference (`Wy3ArgRdx` 46 instructions to 38,
`Wy1ArgRdx` 34 to 27). Nanoseconds per element, .NET 12 daily, Xeon E5-2673 v4 (Broadwell), four alternating
processes per JIT, default tiering, job `deq-jit-ab4`:

| Benchmark | base, four processes | patched, four processes | fastest patched / fastest base |
|---|---|---|---|
| `Wy1_ArgRdx` | 2.52, 2.59, 2.52, 2.55 | 1.37, 1.39, 1.44, 1.36 | **0.54** |
| `Wy3_ArgRdx` | 0.82, 0.82, 0.82, 0.84 | 0.64, 0.66, 0.64, 0.65 | **0.79** |
| `Wy3_Arg` | 0.73, 0.73, 0.77, 0.75 | 0.66, 0.65, 0.65, 0.65 | **0.88** |
| `Wy3_Local` | 0.71, 0.75, 0.75, 0.72 | 0.63, 0.65, 0.67, 0.64 | **0.89** |

.NET 11.0.1 on the same node: 2.44, 0.81, 0.69, 0.70, the base's figures. Where the spilled accumulator is the only
chain the loop runs 1.85 times faster; with three chains, 12 to 21%, in line with the 23 to 41% that 3.9.1 measured
on a whole byte hash.

**SuperPMI**, three collections, 400,627 contexts: 64 methods differ, 54 smaller, 9 larger and one the same size,
1,311 bytes less code in all. In `libraries.pmi` (291,960 contexts) 29 differ and 25 of them improve by the JIT's
own cost estimate, between -8.0% and +1.2%; in `realworld` (29,884) four differ and all four improve, up to -13%;
in `benchmarks.run_pgo` (78,783) 31 differ, 25 smaller and 6 larger, 11 improving by the estimate, 11 regressing
and 9 level, between -7.3% and +4.9%. In that last collection the
largest size changes are `BigIntegerCalculator.DivideGuessTooBig` (-26%, an argument that sat on the stack around a
`BigMul` now stays in a register), `Decimal.DecCalc.VarDecCmpSub` (-15%) and `Decimal.op_GreaterThan` (-13%): decimal
comparison scales its operands through `BigMul`. The largest growth is +2.9% (`ArraySortHelper<T>.InsertionSort`).
The regressions were not examined one by one.

**On the library's 64-bit hash, end to end: nothing measurable.** The 64-bit stream of section 1 (branch
`perf/hash64`) is a real user of `Math.BigMul` and `mulx` in generated hash cores. Of the 76 methods its downstream
context compiles, the patch changes five (`GetHashCode_Money` stack references 3 to 0, `GetHashCode_OrderLine` 3 to
0, `GetHashCode_Invoice` and `GetHashCode_Person` 2 to 0, `HashMembers_Order` 4 to 2), so the spill is in the
library's own cores. The scenario benchmarks of that branch (`Generated_GetHashCode`, all sixteen scenarios, the
repository's short-run configuration, three alternating processes per JIT, Xeon E5-2673 v4, job `deq-jit-hash64`)
do not show it: `record struct Money` 14.80 ns to 14.05 by the fastest process (0.95, with the base's three
processes at 14.8 to 15.6 and the patched ones at 14.1 to 14.7), Invoice and Person 0.98, Order 1.04, every other
scenario between 0.97 and 1.08. A hash core runs its multiplies once per call with nothing carried from one to the
next, so a spilled word costs a store and a load beside a string hash, not a stall on a chain. The patch matters
for loops over a widening multiply (a byte hash, a checksum, big-number arithmetic), not for these cores.

**Outcome: stuck, both halves.** The `BigMul` and `DivRem` kill is the plainer one (it restores what `GT_MULHI` and
`GT_DIV` always declared); the `mulx` preference is a heuristic and is the part a reviewer may want as its own
change. The repository's three test suites pass on the Checked build, as shipped and with every method forced
through the optimizer. Still to do for a pull request: the remaining collections, and Linux x64, where RDX is an
argument register too. On the runtime's own decimal comparison, which SuperPMI showed shrinking, see 4.13: smaller
code, no gain in time that could be shown.

### 4.7 A struct local read through `Unsafe.Add(ref x, constant)` lives on the stack

**Repro.** The library's decimal compare, on a decimal that came out of a property getter:

```csharp
static bool DecimalEquals(in decimal x, in decimal y)
{
    ref var a = ref Unsafe.As<decimal, ulong>(ref Unsafe.AsRef(in x));
    ref var b = ref Unsafe.As<decimal, ulong>(ref Unsafe.AsRef(in y));
    return a == b && Unsafe.Add(ref a, 1) == Unsafe.Add(ref b, 1);
}
static bool HolderDecimalPropEquals(Holder x, Holder y) => DecimalEquals(x.DecProp, y.DecProp);
```

.NET 11.0.1 and the daily, the same: both decimals are copied to the stack and read back from it.

```asm
vmovups  xmm0, xmmword ptr [rcx+0x48]
vmovups  xmmword ptr [rsp+0x18], xmm0
vmovups  xmm0, xmmword ptr [rdx+0x48]
vmovups  xmmword ptr [rsp+0x08], xmm0
mov      rax, qword ptr [rsp+0x18]
cmp      rax, qword ptr [rsp+0x08]
je       SHORT G_M000_IG04
...
mov      rax, qword ptr [rsp+0x20]
cmp      rax, qword ptr [rsp+0x10]
```

This is the getter copy of Future notes §2.2, which the generator works around by reading wide auto-properties in
place through `[UnsafeAccessor]`. On these runtimes it is no longer a store-forwarding stall (one 16-byte store, two
8-byte loads inside it), but it is two stores and a forward on the path of every compare.

**Cause, in two parts** (from the JIT's dump, `DOTNET_JitDump` on the Checked base JIT).

1. `Unsafe.Add(ref a, 1)` is imported as `ADD(addr, MUL(1, 8))`. The analysis that decides which locals have their
   address taken for good (`Morph - Structs/AddrExp`) runs before morph folds the multiply, and it understands
   "local address plus constant" only. So the temporary holding the getter's decimal is marked address exposed for
   the whole method: never promoted, never in a register, the copy into it never elided. Any constant element offset
   other than zero through `Unsafe.Add` or `Unsafe.Subtract` does this to a local.
2. With that fixed, the decimal is still on the stack when it is read as two 64-bit words: regular struct promotion
   splits a decimal into its three fields (`int`, `uint`, `ulong`) before any access is looked at, a 64-bit read
   that spans the first two fields makes that promotion "dependent", which means the struct stays in memory, and
   physical promotion, which would have split it into the two words that are actually read, skips locals that are
   already promoted.

**Patches.**

- `lab/unsafe-add-fold` (10 lines in `importercalls.cpp`): `gtFoldExpr` on the element-offset multiply in the
  importer's expansion of `Unsafe.Add` and `Unsafe.Subtract`.
- `lab/promote-addr`, on top of it (12 lines in `lclvars.cpp`, `ShouldPromoteStructVar`): do not regular-promote a
  struct local with more than one field whose address is taken and none of whose fields is accessed as a field
  (`lvHasLdAddrOp && !lvFieldAccessed`), when physical promotion is enabled. Such a local is read through its
  address, at whatever widths the code chose; physical promotion decides from the accesses that exist.

With the first alone, a compare written at the decimal's own field widths (`int`, `int`, `long`) loses its copy; the
two-word compare does not. With both, the repro above becomes:

```asm
add      rcx, 72
mov      rax, qword ptr [rcx]
mov      rcx, qword ptr [rcx+0x08]
add      rdx, 72
mov      r8, qword ptr [rdx]
mov      rdx, qword ptr [rdx+0x08]
cmp      rax, r8
je       SHORT G_M000_IG04
...
cmp      rcx, rdx
```

**On the generated code.** Of the 78 methods the downstream context compiles (`DeepEquals.JitLab`, the
shared scenarios with no benchmark harness), the first patch changes one
(`Equals_DictionaryOfStringAndDecimal`, 697 to 672 bytes) and both together change eight, each with fewer stack
references: `GetHashCode_Money` 6 to 1, `GetHashCode_OrderLine` 27 to 22, `GetHashCode_DictionaryOfStringAndDecimal`
26 to 21, `Equals_DictionaryOfStringAndDecimal` 43 to 31 (697 to 604 bytes), `ShallowHashCode_Object` 83 to 62,
`Equals_Object` 44 to 36, `GetHashCode_Customer` 31 to 28, `HashMembers_Order` 33 to 31; 36,424 bytes of code in all
to 36,191. `GetHashCode_Money` shows the shape: instead of one 16-byte copy of the decimal to the stack and four
4-byte loads from it, four loads from the object into registers, which are callee-saved because they live across the
string hash, so the prolog and epilog grow by two pushes and pops (29 instructions to 34, 96 bytes to 92).

The second patch is a heuristic in the oldest promotion code and changes which structs are promoted across every
method the JIT compiles; these listings say it helps this library's shapes and nothing about the rest. It is the
part a reviewer would want SuperPMI differences for before anything else.

**Upstream.** No issue was found for the unfolded `Unsafe.Add` offset. The second is an instance of the known gap
between the two promotion schemes.

**Timing.** 256 decimal compares a call, the decimal reached through a getter on a struct in an array
(`Getter`, the `Money` shape), through a getter on a class (`ClassGetter`), and read in place from a class field
(the control: no copy to remove); compared as two 64-bit words (the library's `DecimalEquals`) or at the decimal's
field widths. Nanoseconds per call, .NET 12 daily, Xeon Platinum 8171M (Skylake-SP), three alternating processes
per JIT with `DOTNET_TieredCompilation=0`, job `deq-jit-ab3`; a second task (`deq-jit-ab5`) repeated every ratio
within 0.06:

| Benchmark | base | fold | fold + promotion | fold / base | both / base |
|---|---|---|---|---|---|
| `Getter`, two words | 544, 580, 577 | 560, 535, 574 | 297, 291, 292 | 0.98 | **0.54** |
| `ClassGetter`, two words | 954, 1,009, 1,003 | 1,002, 1,017, 1,031 | 634, 635, 627 | 1.05 | **0.66** |
| `ClassGetter`, field widths | 1,193, 1,259, 1,197 | 673, 696, 691 | 710, 695, 699 | **0.56** | **0.58** |
| `Getter`, field widths | 629, 651, 661 | 598, 622, 627 | 830, 819, 820 | 0.95 | **1.30** |
| class field in place, two words | 919, 920, 919 | 926, 920, 916 | 927, 928, 918 | 1.00 | 1.00 |

With default tiering (job `deq-jit-ab2`) the same rows read 0.57, 0.61, 0.59 and 1.30 for both patches, with one
process of three landing at twice the others in the first row.

- **The two-word compare, the one the library emits, runs in 0.54 to 0.66 of the time once both patches are in**,
  and the fold alone does nothing for it, as the listings said. The getter form then times below the in-place read
  of a class field in this loop (627 against 919); the two loops differ in more than the copy (where the null checks
  and the loads sit), and that difference was not taken apart.
- **The fold alone is worth 0.56 where the reads match the fields.**
- **One row loses 30% with the promotion change, and it is not understood.** Its loop is 15 instructions with no
  memory traffic, where the base's is 16 with four vector moves through the stack (listing below), and it runs at
  3.2 ns an iteration, eight cycles, which no count of its instructions explains. The same loop under the fold alone
  (regular promotion, the same three loads per side) is the fastest of the three. 4.3's addendum shows identical
  code timing 19% apart on these Skylake nodes depending on where it lands, so this row is recorded as **unresolved**
  until it is repeated on a processor without that sensitivity; the repeat asked for the Broadwell node and ran on
  Skylake.

```asm
G_M000_IG04:                                  ; Decimal_Getter_FieldWidths, fold + promotion
       lea      r9, bword ptr [rax+r8+0x08]
       mov      r11d, dword ptr [r9]
       mov      ebx, dword ptr [r9+0x04]
       mov      rsi, qword ptr [r9+0x08]
       lea      rdi, bword ptr [rcx+r8+0x08]
       mov      ebp, dword ptr [rdi]
       mov      r14d, dword ptr [rdi+0x04]
       mov      r15, qword ptr [rdi+0x08]
       cmp      r11d, ebp
       jne      SHORT G_M000_IG06
G_M000_IG05:
       cmp      ebx, r14d
       jne      SHORT G_M000_IG06
       cmp      rsi, r15
       jne      SHORT G_M000_IG06
       inc      edx
G_M000_IG06:
       add      r8, 24
       dec      r10d
       jne      SHORT G_M000_IG04
```

**SuperPMI**, `benchmarks.run_pgo` (78,783 contexts). The fold alone: 6 methods differ (`String.CompareOrdinalHelper`
24 bytes smaller at Tier0 and instrumented Tier0, four sort helpers 4 to 8 bytes larger), -24 bytes. With the
promotion change: 359 methods differ, 117 smaller, 106 larger, 136 the same size, +71 bytes in all; by the JIT's
cost estimate 77 improve, 83 regress, 199 are level, between -8.2% and +0.5%, and one context failed to replay with
the patched JIT (a query the recorded compilation never made). So the heuristic moves code in both directions in
about equal numbers, with larger improvements than regressions: the profile of a change that needs its regressions
read one by one before it is proposed.

**The fold also removes the by-value argument copy of 1.14 D.** That entry's shape, a struct passed by value to an
inlined method that takes its address and reads a decimal inside it word by word, is the same root cause: the
words are read with `Unsafe.Add(ref word, 1)`, `2` and `3`, so the inlined argument's local is address exposed and
has to exist in memory. Repro in the probe (`ByValueArg.HashByValue`, a `readonly record struct MoneyR(decimal,
string)` hashed through `ByValue(MoneyR o) => Core(in o)`). Base, .NET 11.0.1 the same:

```asm
       sub      rsp, 24
       vxorps   xmm4, xmm4, xmm4
       vmovdqa  xmmword ptr [rsp], xmm4          ; zero the slot
       xor      eax, eax
       mov      qword ptr [rsp+0x10], rax
       vmovdqu  xmm0, xmmword ptr [rcx+0x10]     ; copy 24 bytes
       vmovdqu  xmmword ptr [rsp], xmm0
       mov      rax, qword ptr [rcx+0x20]
       mov      qword ptr [rsp+0x10], rax
       imul     eax, dword ptr [rsp+0x08], 0x...  ; and read the words back
       ...
       imul     ecx, dword ptr [rsp+0x0C], 0x...
```

With `lab/unsafe-add-fold` alone (the promotion change adds nothing here: the listings are identical):

```asm
       add      rcx, 16
       mov      rax, gword ptr [rcx]             ; the string
       mov      edx, dword ptr [rcx+0x08]        ; the decimal's four words, from where they are
       mov      r8d, dword ptr [rcx+0x0C]
       mov      r10d, dword ptr [rcx+0x10]
       mov      ecx, dword ptr [rcx+0x14]
       imul     edx, edx, 0x...
       ...
```

No frame, no zeroing, no copy: the struct is not regular-promotable (it holds a struct field), so once its address
no longer escapes, physical promotion splits it into exactly the five pieces that are read. The by-reference form
(`HashByRef`) differs only in folding each read into its multiply. The upstream items 1.14 D cites (#133832, #133833, #133880) were not checked
against it; whatever they do, this copy has a one-line cause.

256 such hashes a call, nanoseconds, three alternating processes per JIT without tiering, Xeon Platinum 8171M
(job `deq-jit-ab6`): by value 1,154, 1,152, 1,147 under the base and 1,042, 1,042, 1,045 with the fold (**0.91**;
the promotion change the same, 1,040), by reference 1,041, 1,039, 1,038 and 1,039, 1,041, 1,039 (1.00). With the
fold the by-value form costs exactly what the by-reference form does, and the control did not move, so this 9% is
one of the few small x64 differences here that can be trusted. On ARM64 the same copy costs a factor of 3.4 (4.12).

Over all three collections (400,627 contexts) the fold changes 14 methods, 69 bytes less code, with cost estimates
between -13% and +16%; the promotion change 4,841 methods, 7,988 bytes less code, 1,913 improving by the estimate
and 928 regressing, between -8.2% and +2.9%. The repository's three test suites pass on the Checked build with both
patches, as shipped and with every method forced through the optimizer.

**Outcome: the fold stuck, with one caution; the promotion change is unresolved as a general change.** The fold
is small and its gains are large where it applies: 0.56 on x64 and a factor of 6 on ARM64 for a copied decimal read
at its field widths, 9% on x64 and a factor of 3.4 on ARM64 for a by-value struct argument, and 1.8 times on ARM64
for the generated `Money` comparer (4.12, 4.13). The caution is 4.13's: for a copied decimal read as two 64-bit
words the fold alone trades one 16-byte store for a store-forwarding stall, 3% on x64 and 13% on ARM64 in the
dictionary scenario, and the promotion change is what removes it. The promotion change is real for the library's
two-word compare (0.54 to 0.66 on x64, 0.49 to 0.79 on ARM64), costs 8% against the fold alone where the reads
match the fields, costs Customer's `Equals` 10% on ARM64, and moves 4,841 methods in SuperPMI in both directions.
The two loose ends of the x64 table above (the row that loses 30%, and the getter form timing below the in-place
read) are with section 5. For the repository it confirms the existing rule (read wide auto-properties in place)
and prices what a JIT fix would return to code that cannot.

### 4.8 A balanced tree of additions is flattened into a chain

**Repro** (3.9.2): eight products summed as `((p1 + p2) + (p3 + p4)) + ((p5 + p6) + (p7 + p8))` are emitted as seven
additions in series, on .NET 11.0.1 and on the daily.

**Cause.** `fgMorphSmpOp` calls `fgMoveOpsLeft` on any `x op (y op z)`, which rewrites it to `(x op y) op z`
repeatedly: "(a+(b+c))" to "((a+b)+c)", so that constants gather at the top of a left-deep tree. It does so when `x`
is itself an `op` node, which turns a tree of depth two into a chain of depth three.

**Patch** (`lab/keep-add-tree`, 16 lines in `morph.cpp`): leave `(a op b) op (c op d)` as written when both sides
are the same operator, all three nodes are integer typed with no overflow check, and none of the four operands is a
constant. After, `AddTree` adds the products in pairs, then the pairs, then the two halves (three additions deep,
two more instructions, one more register); `LoadTree`, the same over eight loads, likewise. Nothing else in the
class changes, and none of the 78 generated downstream methods does.

This rule sits in the path of every integer `+`, `*`, `|`, `&` and `^` the JIT compiles, including address
arithmetic that has not yet been typed as such, and the canonical left-deep form is what common-subexpression
elimination matches on. The experiment says what the shape is worth, not that the rule is safe to ship.

**Timing.** Nanoseconds per evaluation, each evaluation's index taken from the previous result so that the time is
the depth of the expression; .NET 12 daily, Xeon Platinum 8171M (Skylake-SP), three alternating processes per JIT,
job `deq-jit-ab3` (default tiering; a second task with `DOTNET_TieredCompilation=0` gave the same ratios, 0.957 and
1.112):

| Benchmark | base | patched | patched / base |
|---|---|---|---|
| `TreeLoads`: eight loads summed | 5.80, 5.80, 5.80 | 5.55, 5.55, 5.55 | 0.957 |
| `TreeLoadsXor`: the same with `^` between the halves, which the JIT never flattened | 5.55, 5.55, 5.54 | 5.55, 5.54, 5.55 | 1.000 |
| `TreeAdd`: eight products summed | 6.84, 6.83, 6.85 | 7.65, 7.63, 7.64 | **1.116** |
| `TreeAddXor` | 7.64, 7.63, 7.63 | 7.64, 7.64, 7.64 | 1.001 |

**Outcome: did not stick.** With the patch each sum runs exactly as its hand-balanced twin does, so the patch does
what it says, and that is a 4% gain over eight loads and an 11.6% loss over eight products, as 3.9.2 found from the
other side: the products leave the one multiplier a cycle apart, and a chain that takes each as it arrives beats a
tree that waits for pairs. SuperPMI over `benchmarks.run_pgo` agrees that nothing is waiting for it: 41 methods
differ, none smaller, 20 larger. The flattening is not a defect on this hardware. The branch is kept as the record.

### 4.9 `HashCode.AddBytes` with its accumulators in locals (CoreLib)

**Building CoreLib.** `build.cmd -subset clr.corelib -c Release` at the base commit takes 1 min 39 s and produces an
IL-only `System.Private.CoreLib.dll` of 6.1 MB. The official one is 15.6 MB because it is compiled ahead of time with
profile data. The local one, copied over the daily's, runs (the probe's checks pass), with every CoreLib method
jitted on first use. So a library experiment here compares two local builds, `base-corelib` (the unpatched source)
and the patched one, with the same `clrjit.dll` in both; the official runtime is run beside them to show how far a
jitted CoreLib is from the shipped one for the method in question.

**Patch** (`lab/hashcode-addbytes`, `HashCode.cs`, the change 3.8 measured as `Locals` on a copy of the type): the
block loop of `AddBytes` reads `_v1` to `_v4` into four locals, runs, and writes them back, and `_length` is advanced
once. The loop's final-tier listing, before and after:

```asm
mov      edx, dword ptr [rbx]              ; _v1, loaded          ; before the loop:
imul     ecx, dword ptr [rcx], 0x85EBCA77                         ;   mov edx, [rbx] ; mov ecx, [rbx+4] ; ...
add      edx, ecx                                                 ; in the loop, registers only:
rol      edx, 13                                                  ;   rol edx, 13 ... rol ecx, 13 ...
imul     edx, edx, 0x9E3779B1                                     ; after it:
mov      dword ptr [rbx], edx              ; _v1, stored          ;   mov [rbx], edx ; mov [rbx+4], ecx ; ...
...                                        ; _v2, _v3, _v4 alike
add      dword ptr [rbx+0x1C], 4           ; _length
```

`Probe.dll --check SysAddBytes` compares `AddBytes` with the same words through `Add` for every length from 0 to 300
after 0 to 5 queued values (1,806 cases); it passes on both builds.

**Timing.** The real `System.HashCode`, `new HashCode(); AddBytes(span); ToHashCode()`, nanoseconds per hash;
.NET 12 daily, Xeon Platinum 8171M (Skylake-SP), three alternating processes per runtime, default tiering, job
`deq-jit-ab3`. `official` is the daily as shipped, `local` the unpatched CoreLib built here, `patched` the same
with the change:

| Bytes | official | local | patched | fastest patched / fastest local |
|---|---|---|---|---|
| 15 | 37.9, 36.0, 33.7 | 33.9, 32.2, 32.6 | 39.6, 40.9, 38.4 | **1.19** |
| 16 | 14.2, 13.8, 13.8 | 12.8, 12.7, 12.7 | 15.4, 15.4, 15.2 | **1.20** |
| 64 | 26.2, 27.2, 25.9 | 26.0, 26.0, 26.0 | 25.9, 25.7, 25.0 | 0.97 |
| 256 | 69.4, 68.5, 69.3 | 69.5, 70.3, 68.9 | 65.4, 65.0, 66.4 | 0.94 |
| 1,024 | 243.2, 251.1, 244.0 | 242.9, 243.8, 244.1 | 221.4, 221.8, 219.9 | **0.91** |
| 4,096 | 943.9, 947.9, 946.3 | 945.6, 947.8, 948.5 | 852.8, 849.7, 840.9 | **0.89** |
| 1,024 after three `Add`s | 289.0, 300.8, 291.9 | 287.4, 336.4, 337.5 | 230.1, 229.0, 231.1 | **0.80** |
| `Combine` of 4, 256 times (untouched) | 1,544, 1,544, 1,546 | 1,551, 1,567, 1,568 | 1,545, 1,545, 1,548 | 1.00 |
| `Add` loop of 1,000 (untouched) | 1,561, 1,883, 1,882 | 2,848, 2,237, 2,245 | 2,863, 2,858, 1,881 | not readable |

- **The local build is a fair stand-in for the official one for this method**: the two agree within 3% from 64
  bytes up and within 8% below. The final-tier listing of `AddBytes` in the local build is marked "Synthesized PGO"
  and keeps five calls to the private `Add(int)`, which is what 3.8 found in the shipped type; so the missing inline
  3.8 describes does reproduce in a CoreLib built and jitted here, and can be worked on with this loop.
- **From 256 bytes the change gains 6 to 11%, and 20% when the queue has to be flushed first.** Less than the 16 to
  25% that 3.8 measured on a copy of the type on Broadwell; the Skylake figure for the copy was not in hand to
  compare.
- **At 15 and 16 bytes it loses 19 to 20%**, about 2.5 ns at 16 bytes and 6 ns at 15. Fifteen bytes never reach the
  block loop, so the loss there is not the loop's own work: the method is laid out differently around the same five
  calls. Sixteen bytes run the loop once, and for one block four loads, four stores and the length arithmetic cost
  more than updating in place.
- The `Add` loop row lands at 1,560, 1,880, 2,240 or 2,860 ns in different processes of all three runtimes: the
  process-to-process effect of 4.3 at its largest, on code the change does not touch.

**Outcome: sticks from 256 bytes, not as written.** A version that could go upstream has to leave the paths below
32 bytes as they are (take the locals only when at least two blocks remain, or move the block loop into its own
method), and then be measured again with 3.8's short-span candidate, `Add(int)` inlined into the two short loops,
beside it. Neither is built yet.

### 4.10 Looked at and not patched

- **A struct returned by a getter, copied, then compared by an unrolled `SequenceEqual`** (2.3, 2.11 item 2):
  still present on the daily (`D3PropBytesEqual`: a 16-byte and an 8-byte store, then 16-byte loads at offsets 0 and
  8, the second spanning both stores). The compare is unrolled in lowering (`LowerCallMemcmp`), after every
  optimization that could have removed the copy has run with the local's address passed to a call; so the local is
  address exposed for the whole method, and 4.7's patches do not reach it. Removing the copy needs either the
  unrolling moved ahead of local address analysis, or a late pass that proves the source is unchanged between the
  copy and the reads. Making the unrolled loads match the copy's stores instead (16 + 8 rather than two overlapping
  16-byte loads) would fix this shape and not a struct built field by field, and costs an instruction where there is
  no copy. **Real, and beyond a contained patch.** The generator's rule stands: a byte compare of a single value
  only where both operands are read in place.
- **A 64-bit constant rebuilt at every use in a loop on x64** (3.9.3): patched after 3.9.3 supplied its
  measurement; see 4.11.
- **Two inlined string hashes slower than two calls** (1.13, 1.14 B): no code defect to patch was identified there,
  and none was looked for here.
- **`Array.Sort` of primitive keys is a scalar introsort** (2.10a, 2.11 item 6): a library feature, not a JIT
  defect, and far beyond a contained patch. Nothing was built.
- **`SequenceEqual<T>` loops over `Equals` for `DateTime`, `TimeSpan`, `DateOnly` and `TimeOnly`** (2.11 item 3):
  not rechecked on the daily. [dotnet/runtime#130723](https://github.com/dotnet/runtime/pull/130723), which would
  cover them, is open and unmerged as of 25 December 2026, so there is nothing to add upstream but a measurement.
- **`AddBytes` below 16 bytes calls `Add(int)` instead of inlining it** (3.8): the missing inline reproduces in the
  CoreLib built and jitted here (4.9: five calls in the final-tier listing), so it can be worked on with this
  harness. A precompiled CoreLib, the faithful baseline for the shipped type, also builds here
  (`-subset clr.tools+clr.nativecorelib`, 31 minutes the first time on a busy machine, 15,630,336 bytes against the
  official 15,640,400, compiled with the published profile data; overlay `base-r2r`); it runs the probe's checks
  and has not been timed. Whether `AggressiveInlining` on the private `Add(int)` is the fix was not tried: it would
  also grow every `Add<T>` call site by that method's 180 bytes of IL, so the narrower change, the tail step
  written out for `AddBytes`'s two short loops only, is the one to build and measure first.

### 4.11 A 64-bit constant rebuilt at every use on x64

**Repro** (3.9.3): `for (...) s += ((d[i] ^ K) * K) ^ M;` with 64-bit `K` and `M` emits three 10-byte
`mov reg, imm64` per iteration, on .NET 11.0.1 and on the daily. Constant CSE is off on x64 and on for ARM64, where
the same loop builds both constants once.

**What was tried upstream.** [dotnet/runtime#129941](https://github.com/dotnet/runtime/pull/129941), a draft by a
JIT maintainer, enabled the *shared* form on x64 (constants bucketed by their upper bits, each use an `lea` from a
shared base) and made every integral constant that does not fit a 32-bit immediate or needs a relocation a
candidate, handles included. It reported about 2.5 MB less code over the x64 collections; a reviewer wrote "I'm
worried that all real-world collections (benchmarks, aspnet) seem to be 3x PerfScore regressions"; the author
suspected that the costing under-estimates large immediates; and the draft was closed by the inactivity bot on
14 October 2026. A follow-up,
[#130931](https://github.com/dotnet/runtime/pull/130931), was closed unmerged on 19 December. The tracking issue,
[#92170](https://github.com/dotnet/runtime/issues/92170), is open with milestone Future.

**Patch** (`lab/const-cse64`, 13 lines in `optcse.cpp`, `CSE_HeuristicCommon::CanConsiderTree`): much narrower
than the draft. On x64 only, a `long` constant that is *not* a handle and does not fit a sign-extended 32-bit
immediate becomes a CSE candidate; no sharing, no handles, no change to costs. Class handles, static bases and
string literals, which are most of the 64-bit immediates in jitted code and most of what the draft moved, are left
as they are. After, the repro:

```asm
       mov      r8, 0x9E3779B97F4A7C15      ; K, once
       mov      r10, 0xD6E8FEB86659FD93     ; M, once
       add      rcx, 16
G_M000_IG04:
       mov      r9, r8
       xor      r9, qword ptr [rcx]
       imul     r9, r8
       xor      r9, r10
       add      rax, r9
       add      rcx, 8
       dec      edx
       jne      SHORT G_M000_IG04
```

Eighteen of the 43 methods of `JitRepro` change, every one that uses `K`; a loop that used the constant once now
holds it in a register and pays one `mov reg, reg` instead of the 10-byte immediate. The probe's checks pass on the
Checked build.

**Timing.** Nanoseconds per element, .NET 12 daily, Xeon Platinum 8171M (Skylake-SP), three alternating processes
per JIT, `DOTNET_TieredCompilation=0`, job `deq-jit-ab5`:

| Benchmark | base | patched | patched / base |
|---|---|---|---|
| `ConstInLoop` (the repro) | 2.42, 2.42, 2.39 | 0.86, 0.86, 0.86 | **0.36** |
| `ConstInRegs` (constants hoisted by hand; code unchanged) | 0.86, 0.86, 0.86 | 0.86, 0.86, 0.86 | 1.00 |
| `SumMulx` | 1.01, 1.01, 1.01 | 0.82, 0.82, 0.81 | 0.81 |
| `Rdx3Local` | 0.81, 0.81, 0.82 | 0.75, 0.75, 0.75 | 0.93 |
| `Wy3_Arg`, `Wy3_Local`, `Wy1_ArgRdx` | 0.65, 0.66, 1.87 | 0.64, 0.64, 1.84 | 0.97 to 0.99 |
| `Wy3_ArgRdx`, `SumMul` | 0.67, 2.24 | 0.68, 2.24 | 1.00 to 1.02 |
| `Rdx3ArgSpan` | 0.73, 0.72, 0.72 | 0.75, 0.75, 0.75 | 1.04 |
| `Rdx3Arg` | 0.70, 0.72, 0.72 | 0.81, 0.82, 0.82 | **1.16** |

The repro runs 2.8 times faster and lands exactly on the hand-hoisted form, the same as `DOTNET_JitConstCSE=3` gave
in 3.9.3. The other rows are inside the band that 4.3's addendum says these nodes cannot resolve (`SumMulx`, 19%
faster here, is the very method that ran 19% slower under another JIT with identical code); `Rdx3Arg`'s 16% loss may
be the constant taking a register in a loop that was already short of one, or placement, and is not decided.

**SuperPMI**, `benchmarks.run_pgo` (78,783 contexts): 154 methods differ, 96 smaller and 58 larger, 1,038 bytes less
code in all; by the cost estimate 61 improve, 75 regress, 18 are level, all between -0.69% and +0.41%. Nothing
on the scale the draft's reviewers worried about, the handles being untouched; and the estimate barely registers
the repro's kind of win either. Over all three collections (400,627 contexts): 401 methods differ, 4,640 bytes less
code, 183 improving by the estimate and 138 regressing, between -1.2% and +2.9%. The repository's three test suites
pass on the Checked build, as shipped and with every method forced through the optimizer.

**Outcome: stuck on the case it was written for; small and two-sided elsewhere.** As a proposal it is a narrower
slice of a change upstream has already tried twice, so what it would need is what those lacked: the remaining
collections, and timings on a machine where 5% can be read.

### 4.12 ARM64: the lab on the Neoverse N2 node

**The build.** `lab\Build-JitArm64.ps1 -Branch lab/x` cross-compiles `libclrjit.so` for linux-arm64 on this x64
machine, in Docker, with nothing emulated: the container is the one the runtime's own pipelines use for that target
at the pinned commit (`eng/pipelines/common/templates/pipeline-with-resources.yml`, `linux_arm64`:
`mcr.microsoft.com/dotnet-buildtools/prereqs:azurelinux-4.0-net12.0-cross-arm64`, pinned by digest in the script;
it carries the ARM64 root file system and the build is
`./build.sh -subset clr.jit -arch arm64 -cross -c Release` with `ROOTFS_DIR=/crossrootfs/arm64`). The Linux-side
source and build tree are in a Docker named volume (`deq-jit-src`), not on the Windows file system; the Windows
clone is mounted read-only and used as a git remote, and each branch is fetched at depth 1 (that clone is a
blobless partial clone, and a depth-1 fetch asks only for files it has). The image is 8.6 GB; the first build took
24 min 39 s on a busy machine, most of it the SDK download and package restore. Nothing was installed into any WSL
distribution.

**The cross-built JIT is the official one to within 32 bytes**: 3,562,816 bytes against 3,562,848 in the daily's
linux-arm64 archive.

**Null experiment** (as 4.3: the six `Null` kernels, official JIT against the unpatched cross-built one, three
alternating processes each, one task). .NET 12 daily, Neoverse N2 (Azure Cobalt 100), Ubuntu 24.04, job
`deq-jit-armnull`; the task's log shows `libclrjit.so` copied over the runtime's own and the process running from
that copy:

| Benchmark | base 1 | base 2 | base 3 | stock 1 | stock 2 | stock 3 | fastest base / fastest stock |
|---|---|---|---|---|---|---|---|
| `ScalarHash` | 2,215.6 | 2,213.6 | 2,213.1 | 2,246.4 | 2,214.6 | 2,214.2 | 1.000 |
| `SystemHashCode` | 2,832.2 | 2,832.0 | 2,831.8 | 2,833.5 | 2,831.9 | 2,832.3 | 1.000 |
| `BlockEquals` | 196.4 | 195.7 | 195.6 | 196.4 | 196.4 | 195.7 | 1.000 |
| `StringHashes` | 1,016.7 | 1,016.7 | 1,016.8 | 1,016.8 | 1,017.0 | 1,016.7 | 1.000 |
| `DictionaryLookups` | 2,727.5 | 2,729.2 | 2,729.4 | 2,728.5 | 2,726.9 | 2,728.5 | 1.000 |
| `StructCompares` | 480.4 | 480.3 | 480.3 | 480.4 | 480.2 | 480.3 | 1.000 |

**Outcome: it loads, and it is a fair baseline.** The two agree to the fourth digit, and so do the processes of one
runtime: apart from one run of one row (1.5%) every row repeats within 0.4%, most within 0.1%. None of the
two-speed behaviour of the x64 nodes appears here, so **on this node a difference of 1% is readable**, which makes
it the better judge for any change that reaches ARM64 code, with one node and one task at a time as the price. The
Linux half of the shared submit script (the overlay copies, an exact pre-release version through
`dotnet-install.sh`) ran for the first time here and needed no change.

**4.5 on ARM64: the vector rotation, stuck.** The lane round over 8,192 bytes as two shifts and an `or`, and with
the hand-written `AdvSimd.ShiftRightAndInsert(acc << 13, acc, 19)`. Nanoseconds per pass, Neoverse N2, three
alternating processes per JIT, job `deq-jit-arm1`:

| Benchmark | base | patched | patched / base |
|---|---|---|---|
| `V128_ShiftOr` (`uint` lanes) | 1,795.4, 1,795.6, 1,795.8 | 1,639.6, 1,639.1, 1,640.7 | **0.913** |
| `V128_RotateIntrinsic` (hand-written `shl` + `sri`) | 1,639.6, 1,639.7, 1,639.5 | 1,639.4, 1,639.3, 1,639.2 | 1.000 |
| `V128Long_ShiftOr` (`ulong` lanes, no multiply) | 1,345.4, 1,345.3, 1,345.7 | 1,190.0, 1,190.0, 1,190.1 | **0.885** |
| `V128Long_RotateIntrinsic` | 1,189.9, 1,189.9, 1,189.5 | 1,189.7, 1,189.7, 1,189.5 | 1.000 |

8.7% and 11.5% faster, to the nanosecond the speed of the hand-written form, with the controls at 1.000. This was
the half of 4.5 that had only a listing.

**1.14 C: a 64-bit constant that takes four instructions, loaded from read-only data instead. Stuck.** New
candidate, ARM64 only, branch `lab/arm64-const-literal` (one commit, 24 lines in `codegenarm64.cpp`,
`instGen_Set_Reg_To_Imm`). A constant none of whose four 16-bit pieces is zero or all ones costs `movz` and three
`movk`, each waiting for the one before. The patch emits one PC-relative `ldr` from the method's read-only data in
that case, which is what the JIT already does for floating-point and vector constants; constants that take three
instructions or fewer, which includes every address, are unchanged, and so are the prolog and epilog. Repro
(`ConstFold.Hash8Const`: eight words folded with ten distinct 64-bit constants, the shape of the hash in 1.14 C;
`Hash8Loaded` is the same with the constants in static fields), before and after, from the alt-JIT:

```asm
movz    x3, #0xEB4F                      ldr     x3, [@RWD00]
movk    x3, #0x27D4 LSL #16              eor     x1, x1, x3
movk    x3, #0xAE3D LSL #32              ldr     x3, [@RWD08]
movk    x3, #0xC2B2 LSL #48              eor     x2, x2, x3
eor     x1, x1, x3                       umulh   x3, x1, x2
movz    x3, #0x79F9                      ...
movk    x3, #0x9E37 LSL #16
movk    x3, #0x67B1 LSL #32
movk    x3, #0x1656 LSL #48
eor     x2, x2, x3
umulh   x3, x1, x2
```

75 instructions to 45, 300 bytes of code to 180 plus 80 bytes of data. Nanoseconds per hash, Neoverse N2, three
alternating processes per JIT, job `deq-jit-arm2`:

| Benchmark | base | patched | patched / base |
|---|---|---|---|
| `Hash8_Const`, independent hashes | 7.11, 7.11, 7.11 | 4.83, 4.84, 4.83 | **0.680** |
| `Hash8_Loaded` (constants in static fields; code unchanged) | 5.25, 5.25, 5.26 | 5.27, 5.25, 5.28 | 1.00 |
| `Hash16_Const` | 11.74, 11.74, 11.73 | 8.02, 8.02, 8.02 | **0.683** |
| `Hash16_Loaded` | 8.60, 8.62, 8.61 | 8.58, 8.61, 8.58 | 1.00 |
| `Hash8_Const_Chained`, each hash feeding the next | 7.82, 7.81, 7.81 | 7.74, 7.75, 7.74 | 0.99 |
| `Hash8_Loaded_Chained` | 7.53, 7.53, 7.53 | 7.53, 7.53, 7.53 | 1.00 |

The base reproduces 1.14 C (folded constants 35% slower than loaded ones in throughput). The patch takes 32% off
the constant form and puts it 7 to 8% *ahead* of loading from statics, whose address still has to be built with
three instructions; the latency shape barely moves, as expected, since the constants were never on the dependency
chain. For the library this reverses the reason 1.15 gives for holding the hash secrets in ordinary static fields
"for ARM64's sake": on a runtime with this change `static readonly` secrets would be the faster spelling on ARM64
as well. The probe's checks pass on the Checked cross JIT only as listings (the alt-JIT's code is not run); the
run on the node above is the execution test, and it has no checked-JIT or test-suite run on ARM64 behind it yet.

**SuperPMI on ARM64** (the cross-targeting Checked JITs replaying the published Windows ARM64
`benchmarks.run_pgo` collection, 73,591 contexts): the vector rotation changes nothing; the constant change makes
1,505 methods smaller and none larger, 26,352 bytes of code less in all (0.10%; each constant moved adds eight bytes
of data that this count does not include). One method in fifty has such a constant.

**4.7 on ARM64: the fold is worth far more here than on x64.** The same benchmarks as 4.7 (256 decimal compares
a call) and 4.7's by-value struct argument (`ByValueArg`: 256 hashes a call), nanoseconds per call, Neoverse N2,
two alternating processes per JIT, job `deq-jit-arm3`:

| Benchmark | base | fold | fold + promotion | fold / base | both / base |
|---|---|---|---|---|---|
| `ByValueArg.Loop_ByValue` (1.14 D) | 1,548.8, 1,548.8 | 458.1, 458.2 | 458.1, 458.1 | **0.296** | **0.296** |
| `ByValueArg.Loop_ByRef` (the same hash, no copy) | 528.5, 528.4 | 528.1, 527.8 | 526.6, 528.4 | 1.00 | 1.00 |
| `Getter`, field widths | 1,443.7, 1,442.3 | 227.8, 227.8 | 247.6, 247.0 | **0.158** | **0.171** |
| `ClassGetter`, field widths | 1,442.3, 1,444.2 | 239.1, 233.3 | 250.5, 249.8 | **0.162** | **0.173** |
| `Getter`, two words | 279.8, 280.9 | 279.8, 280.3 | 221.9, 220.0 | 1.00 | **0.79** |
| `ClassGetter`, two words | 453.2, 457.1 | 449.1, 452.1 | 222.6, 229.9 | 0.99 | **0.49** |
| class field in place, two words (control) | 317.1, 316.6 | 321.9, 310.0 | 315.0, 315.1 | 0.98 | 1.00 |
| `ClassGetter`, two words, every slot the same object | 427.6, 440.5 | 426.7, 410.2 | 209.8, 209.0 | 0.96 | **0.49** |
| class field in place, the same | 282.3, 286.7 | 279.5, 285.7 | 281.2, 281.0 | 0.99 | 1.00 |

- **Reading a copied decimal four bytes at a time costs 5.6 ns a compare on this processor, and the fold removes
  it**: 1,443 ns to 228 for 256 compares, a factor of 6.3. The base copies the decimal with one 16-byte vector
  store and reads it back with 4-byte loads; on the N2 those loads evidently cannot be forwarded from that store
  (the two-word reads of the same copy, 280 ns, can). With the fold the local is promoted and nothing is stored.
- **The by-value struct argument of 1.14 D costs a factor of 3.4 here** (1,549 against 458), where it was 9% on
  x64. Same cause, same one-line fix; with it the by-value form is faster than the by-reference one.
- The promotion change does on ARM64 what it did on x64 for the two-word compare (0.49 and 0.79), and it leaves
  the field-width rows 8% behind the fold alone (247 against 228, 250 against 236): the same direction as the
  unexplained x64 row of 4.7, at a quarter of the size. That is a real, small cost of handing the local to physical
  promotion when regular promotion would have matched the reads, and it is now measured on a machine that can
  resolve it.
- The controls hold to 2%.

**4.6 and 4.11 do not apply to ARM64**: the kills and the preference are for x64's implicit registers, and constant
CSE is already on for ARM64 (the patch is inside `TARGET_AMD64`). 4.8 reaches shared code and was not run here:
it did not stick on x64 and nothing about ARM64 suggests otherwise (3.9's table has both tree shapes level on N2).

### 4.13 Does any of this speed up decimal equality?

Two different things carry that name: the runtime's `decimal.Equals`, which compares values (1.50 equals 1.5), and
the library's `DecimalEquals`, which compares the sixteen bytes. Each was measured on its real path.

**The runtime's `decimal.Equals`, `==`, `CompareTo`, `>` under `lab/mul-kills`: no, not shown.**

What the source says (`Decimal.DecCalc.cs`). `Equals` and `VarDecCmp` return before any arithmetic when either
operand is zero or the signs differ. Otherwise they call `VarDecCmpSub`, which compares the words directly when the
two scales are equal and only when the scales differ runs its scaling loop, two `Math.BigMul` per nine digits of
scale difference. So of the cases below only "different scale" executes a `BigMul`. What the listings say: compiled
without profile data `VarDecCmpSub` is byte-identical under the base and the patch (166 bytes); at the final tier,
with the profile, it is 203 bytes with three stack references under the base and 172 with none under the patch,
and the benchmark loop it is inlined into goes from 399 bytes to 339. That is the -15% SuperPMI reported in 4.6:
real, and present only in the profile-shaped code.

Time, 256 pairs a call, nanoseconds, .NET 12 daily, default tiering (the patch can only act on code the JIT
recompiles, and the shipped `Decimal` is precompiled). Six alternating processes per JIT on the Xeon E5-2673 v4
(job `deq-jit-dec2`); lowest and highest process of each:

| Case | Reaches `BigMul` | base | patched | fastest patched / fastest base |
|---|---|---|---|---|
| `Equals`, same scale, equal | no | 1,015 to 1,124 | 968 to 1,027 | 0.95 |
| `Equals`, different scale, equal | once | 1,845 to 1,926 | 1,733 to 1,863 | 0.94 |
| `==`, different scale, equal | once | 1,853 to 1,943 | 1,678 to 1,773 | 0.91 |
| `Equals`, different scale, unequal | once | 1,762 to 2,046 | 1,846 to 1,950 | 1.05 |
| `Equals`, scales 12 apart | twice | 2,457 to 2,648 | 2,438 to 2,570 | 0.99 |
| `CompareTo`, different scale | once | 1,795 to 1,951 | 1,754 to 1,938 | 0.98 |
| `>`, different scale | once | 2,030 to 2,173 | 2,014 to 2,061 | 0.99 |
| `Dictionary<decimal, int>` lookups, probe at another scale | once each | 5,576 to 5,925 | 5,713 to 6,131 | 1.02 |

A first run of all thirteen cases with three processes each, on a Skylake node (job `deq-jit-dec1`), spread by 9 to
48% between processes of one runtime and decided nothing; its different-sign and one-zero cases, which never reach
`VarDecCmpSub`, moved as much as the others. In the six-process run two rows separate (`==` and `Equals` on equal
values of different scale, 6 to 9% faster), but the row that executes no `BigMul` at all moves by 5% the same way,
and two rows that do execute it do not move. A change confined to one multiply out of a 7 ns compare cannot be
told from the layout of the loop around it on these machines. **Smaller code, no demonstrated gain in time.**

**The library's `DecimalEquals` under 4.7's patches, on the real generated code: yes for one shape, no elsewhere,
and the fold alone costs one shape.** The downstream scenarios built from the `jit-lab` worktree (the generator as
on `main`), `Generated_Equals` and `Generated_GetHashCode`, the repository's short-run configuration; x64 with three
alternating processes per JIT on a Xeon Platinum 8171M (job `deq-jit-gen1`), ARM64 with two on the Neoverse N2
(job `deq-jit-arm4`). Fastest process of each, nanoseconds:

| Scenario | x64: base / fold / fold + promotion | ARM64: base / fold / fold + promotion |
|---|---|---|
| `record struct Money`, `Equals` | 4.15 / 3.35 / 3.35 (0.81, 0.81) | 3.10 / 1.76 / 1.75 (**0.57**, **0.56**) |
| `Dictionary<string, decimal>` x100, `Equals` | 1,775 / 1,832 / 1,780 (1.03, 1.00) | 944 / 1,066 / 904 (**1.13**, 0.96) |
| Customer, `Equals` | 14.47 / 13.95 / 15.42 (0.96, 1.07) | 7.47 / 7.33 / 8.20 (0.98, **1.10**) |
| Order, `Equals` | 625 / 626 / 631 | 334 / 342 / 320 (1.02, 0.96) |
| Payload (object dispatch), `Equals` | 276 / 278 / 260 (1.01, 0.94) | 155 / 154 / 150 (1.00, 0.97) |
| Invoice, Person, `Equals` | 24.0 / 24.3 / 23.5; 26.9 / 28.0 / 27.4 | 9.36 / 9.78 / 9.68; 11.63 / 11.65 / 11.60 |
| every `GetHashCode` row (Money, Customer, Order, the dictionary, the list, Payload, Invoice, Person) | 0.98 to 1.02 | 0.99 to 1.01 |

The ARM64 processes of one runtime agree to 1% on most rows and to 2 to 3% on the rest, so its ratios can be read; the x64
rows are the short-run configuration on a Skylake node and anything within 10% of 1 there is noise (Money's
base processes were 4.33, 17.90 and 4.15).

- **Where the generator already reads the decimal in place, there is nothing to gain**: a class's decimal property
  through `[UnsafeAccessor]` (Customer, and the decimals inside Order, Invoice and Person). Those rows do not move
  with the fold. That is most generated decimal equality, by design (Future notes §2.2), so most of 4.7's 0.54 to
  0.66 does not survive into the library: it was the price of a copy the generator had already stopped making.
- **A struct compared by value through `IEqualityComparer<T>` still copied, and the fold fixes that**:
  `record struct Money` through its generated comparer is 1.8 times faster on ARM64 (3.10 ns to 1.76) and reads 19%
  faster on x64. The interface takes the two structs by value, the comparer passes them on by reference, and the
  inlined `DecimalEquals` offsets a reference with `Unsafe.Add`; the listing of the calling method goes from 225
  bytes with twelve stack references to 173 with none. This is 1.14 D again, in equality. The promotion change
  adds nothing to it.
- **The shapes that still take a copy the generator cannot avoid** are a dictionary's values (`e.Value` from the
  enumerator, the `out` value of `TryGetValue`), an element from an `IReadOnlyList<decimal>` indexer or an
  enumerator's `Current`, an unboxed `(decimal)x`, and a property that is not an auto-property. For those
  **the fold alone is a loss on the library's two-word compare**: the dictionary scenario is 13% slower on ARM64
  and 3% on x64. With the address no longer escaping, the copied decimal is promoted into its three fields, the
  64-bit read that spans the first two makes the promotion dependent, and the copy becomes two 4-byte stores and an
  8-byte one in front of an 8-byte load that covers both: the store-forwarding pattern of Future notes §2.2, where
  the base had one 16-byte store. The promotion change removes it again (0.96 on ARM64, 1.00 on x64), which is the
  strongest argument met so far for the two patches belonging together.
- **The promotion change has a cost of its own in generated code**: Customer's `Equals` is 10% slower on ARM64 with
  it (7.47 ns to 8.20, both processes) and reads 7% slower on x64, though no decimal copy is involved there;
  which of its locals lost a useful regular promotion was not traced.
- **The hashes do not move on either architecture**, although `GetHashCode_Money` lost five of its six stack
  references (4.7): the copy there is one store the reads forward from, beside a string hash.

**Answer.** `decimal.Equals`: no. `DecimalEquals`: yes where a struct that holds a decimal is compared by value
through the comparer interface (1.8 times on ARM64, about 1.2 on x64, with the one-line fold); no where the member
is read in place, which the generator arranges for most decimals; and for a decimal that arrives as a copy the
fold needs the promotion change beside it or it loses 3 to 13%.

## 5. Oddities

Results in the sections above that were measured but not explained, taken one at a time: the IL the compiler emits,
what each JIT phase makes of it, the machine code, and where that code lands in memory. Two kinds are kept apart: the
same intent compiled to different machine code, which the JIT's own dump explains, and the same machine code running
at different speeds, which only placement and the processor can explain.

**Status, 26 December.** Six of the eight explained, two narrowed (5.6, and the 19% of 5.4).

| Oddity | Kind | Outcome |
|---|---|---|
| 5.1 The same code at two speeds from process to process (4.3) | same code, different time, and in two rows different code | **explained**, three separate mechanisms: on Skylake the microcode mitigation for the jump erratum, which a method's 32-byte alignment meets or misses by where it lands in a 64-byte line; on Broadwell where the GC leaves two byte arrays relative to a 32-byte boundary; and for the `Add` loop of 4.9 a final tier whose machine code differs in every process |
| 5.2 The row that loses 30% under the promotion patch (4.7) | same code, different time | **explained**: the two loops run at the same speed at every address; one JIT's method landed at 0 and the other's at 32 in a 64-byte line |
| 5.3 A decimal through a getter faster than one read in place (4.7) | different code | **explained**: taking a field's address on an object that may be null costs an explicit null check, a load of the object's first word; reading the field's value does not |
| 5.4 `HashCode.AddBytes` at 15 and 16 bytes (3.8, 4.9) | different code | **explained** for the five calls (the inliner weighs each call site by how often the profile saw it per call of the method, with a threshold at 0.31; "Synthesized PGO" is a label, not the cause); **narrowed** for the 19% (not a property of the change) |
| 5.5 .NET 11 no longer inlines Marvin (2.8) | different code | **explained**: `Marvin.ComputeHash32` carries `NoInlining` since dotnet/runtime#118851; deliberate, still so on the .NET 12 daily |
| 5.6 Inlining a 12- or 16-word fold (1.16) | different code | **narrowed**: it is the runtime, not the processor (.NET 11's inlined fold lost its lead on Skylake too); the bodies are identical across processes and their placement does not predict the time; why six `mul`s inline are slower than the same six behind a call is not established |
| 5.7 Two inlined string hashes on .NET 10 (1.13, 1.14) | different code | **explained**: the inliner's budget runs out inside the second copy of Marvin, three `Block(ref p0, ref p1)` calls stay calls, and the second hash's state lives on the stack; a method that is only two hashes fits the budget and costs two |
| 5.8 A comparer warmed on long lists (2.10b) | different code | **explained**: the indexer call sites have an empty class histogram when the final tier is compiled, and the final tier is final; a loop in its own method is immune |

5.9 collects the rules that follow for the generated code and for measuring here.

**What this section built** (in `D:\repos\deep-equals\scratch\odd`; nothing in the lab's folders was changed):

- `Probe\`: the lab's kernels with a recorder (`Rec.cs`). An in-process `EventListener` on the runtime's own event source
  takes every `MethodLoadVerbose` event, so each compilation of each method is known with its address, size and
  tier; at the end of a benchmark the final code bytes of the methods of interest and the addresses of the
  benchmark's arrays are printed. `tools\rec.py` disassembles the bytes, masks what legitimately differs between
  processes (addresses, seeds) and hashes the rest, which answers "is it the same machine code" per process.
- `Probe.dll --place Class.Method`: the placement experiment. It takes a method's final-tier code, copies it into
  executable memory at each of 64 consecutive byte offsets, re-points the references that leave the method (calls,
  RIP-relative data), checks the copy returns the same value and times it through a function pointer. Same bytes,
  same data, same process; only the address changes. Each offset is timed five times for 8 ms, the fastest is
  kept, and the whole sweep is done twice. For every offset it also lists the jumps that cross a 32-byte boundary
  or end on one.
- `Hook\OddHook.dll`: the same recorder as a startup hook (`DOTNET_STARTUP_HOOKS`), for probes built elsewhere.

A caution found on the way: **the recorder changes what it observes.** Its string formatting calls
`SpanHelpers.SequenceEqual` on short spans while that method is being profiled, and with it running the
`BlockEquals` kernel of 4.3 came out in three different final-tier forms on Skylake (119, 270 and 321 ns), the
slow ones with the 32-byte compare loop laid out as cold code. Without the recorder (`ODD_REC=0`, eight processes
on two Skylake nodes, job `deq-odd-rec2`) it is 128 to 133 ns every time. The other rows below were checked
against the lab's unrecorded numbers and agree with them.

### 5.1 The same code at two speeds from process to process

**What was recorded.** 4.3's `Null` class, .NET 12 daily (`12.0.0-alpha.1.26624.101`), eight processes with
default tiering on each of three nodes, with four processes each of `DOTNET_TieredCompilation=0` and
`DOTNET_TieredPGO=0` between them (job `deq-odd-rec1`). For every benchmark the final-tier code of the benchmark
method was captured. The first process of every task is discarded: on all three nodes it shows two or three
benchmarks at 1.5 times their later value with a spread of 5 to 30% inside the run (`ScalarHash` 9,363, 8,741 and
9,214 ns against 5,400 to 5,800), which is the node still settling after the payload was unpacked.

**The final-tier code is the same in every process** for `StructCompares` (155 bytes), `ScalarHash` (551) and
`DictionaryLookups` (806, with `FindValue` inlined): one normalized hash each over 21 processes. It is the final
tier in each (`Tier1`, compiled once, nothing recompiled during the measurement). What differs is the address:
the JIT asks for 32-byte alignment for a method that contains a loop (`emitter::emitEndCodeGen`: optimized code,
more than 16 bytes, `fgHasLoops`), so the method starts at 0 or at 32 in a 64-byte line, and with tiering the
background compilations finish in a different order in each process, so which of the two it gets varies.
Nanoseconds per call, Xeon Platinum 8171M, every process shown, grouped by where the method started:

| Benchmark | Node | method at 0 mod 64 | method at 32 mod 64 |
|---|---|---|---|
| `StructCompares` | 1 | 627.6, 627.4, 633.2, 627.6, 628.2, 627.2 | 473.9, 473.8 |
| | 2 | 623.3, 623.1, 617.4, 623.6, 622.2 | 471.4, 467.7 |
| `ScalarHash` | 1 | 5,395, 5,461, 5,387, 5,418 | 5,838, 5,800, 5,804 |
| | 2 | 5,465, 5,407 (and one at 6,784) | 5,771, 5,781, 5,742, 5,789 |
| `DictionaryLookups` | 1 | 5,785, 5,485 | 4,875, 4,928, 4,870, 4,849, 4,879 |
| | 2 | 5,404, 5,471, 5,410, 5,390, 5,701, 5,422 | 4,855 |
| `StructCompares`, `TieredPGO=0` (153 bytes) | 1 and 2 | 729.9, 730.8, 730.5, 726.3, 722.5 | 514.4, 509.7, 508.6 |
| `StructCompares`, `TieredCompilation=0` | 1 and 2 | none | 514.4, 514.3, 513.7, 514.8, 505.2, 509.8, 508.9, 508.5 |

Not one process is on the wrong side. These are 4.3's pairs: 616 or 462, 5,270 or 5,670, 4,700 or 5,400. Without
tiering every method is compiled in the same order in every process, so the phase is the same each time (the last
row), which is why 4.3's addendum saw the spread vanish with `TieredCompilation=0`: the coin is still there, it
just always lands the same way, and it lands differently for a JIT that emits one method a few bytes longer.

**Controlling it.** `Probe.dll --place` on the same nodes, two processes, two passes each, final-tier code of
`StructCompares`. The loop is offsets `+019` to `+06b`; `F` marks a jump fused with the compare before it:

```asm
+019  lea r10d,[rdx-1]            ; loop head
+01d  cmp r10d,r8d                ; bounds check: 3 bytes, ends at +01f
+020  jae +095              F     ; 2 bytes, starts at +020
+022  lea r10,[r10+r10*2]
+026  lea r10,[rax+r10*8+10h]
+02b  vmovsd xmm0,[r10]
+030  vmovsd xmm1,[r10+8]
+036  vmovsd xmm2,[r10+10h]
+03c  lea r10,[rdx+rdx*2]
+040  lea r10,[rax+r10*8+10h]
+045  vmovsd xmm3,[r10]
+04a  vmovsd xmm4,[r10+8]
+050  vmovsd xmm5,[r10+10h]
+056  vmovq r10,xmm0
+05b  vmovq r9,xmm3
+060  cmp r10,r9
+063  je +073               F     ; not taken with this data
+065  inc edx
+067  cmp r8d,edx
+06a  jg +019               F     ; back edge
```

Nanoseconds per call by the offset of the method's first byte in a 64-byte line; the four runs of each offset
agree to 0.5% except three single outliers. "Touches" is which of the loop's three jumps crosses a 32-byte
boundary or ends on one at that offset:

| Offsets | Touches | ns |
|---|---|---|
| 3 to 19, 25, 26, 35 to 51, 57, 58 (41 of 64) | none in the loop | **446 to 450** |
| 22, 29, 32 | one, compare and jump split exactly at a 64-byte boundary | 472 to 479 |
| 52 | back edge ends on a boundary | 523 |
| 0, 30, 31, 53 to 56, 59 to 63 | one or two | **625 to 627** |
| 1, 2, 20, 21, 23, 24, 27, 28, 33, 34 | one | **726 to 729** |

The original method, where the JIT put it, timed in the same harness: 626 and 628 at 0 mod 64. So the speed is a
function of the address alone, it can be produced at will, and the loop has one true speed, 447 ns, which
**neither of the two addresses the JIT can give it reaches**: with the method 32-byte aligned the bounds-check
pair always straddles `+020`.

**Mechanism, Skylake.** These are the conditions of Intel's jump-conditional-code erratum mitigation
("Mitigations for Jump Conditional Code Erratum", Intel, November 2019): after the microcode update, a jump, or a
compare-and-jump pair that the decoder fuses, that crosses a 32-byte boundary or ends on one is not kept in the
decoded-instruction cache, and the code around it goes through the legacy decoders on every pass. Every slow
offset in the table has such a jump in the loop and no fast one does (41 clean offsets against 23). The
difference between the JIT's two placements follows from a second documented rule, that a compare and a jump are
not fused when the compare ends on the last byte of a cache line and the jump starts the next (Intel 64 and IA-32
Architectures Optimization Reference Manual, macro-fusion): at 32 mod 64 the boundary at `+020` is a line
boundary, the pair is not fused, the two-byte `jae` lies wholly inside the next 32 bytes and is not affected, and
the loop pays one more micro-operation an iteration (473 against 447: 0.10 ns, a quarter of a cycle at 2.6 GHz,
which is one micro-operation at four a cycle). At 0 mod 64 the same boundary is in the middle of a line, the pair
fuses, the fused jump crosses it, and the loop leaves the cache (626). Offsets 22 and 29, where the back edge and
the `je` are split the same way at a line boundary, show the same small cost, and offset 61, the same split in
mid-line, shows the large one. Why the large cost is 1.8 cycles an iteration at some offsets and 2.8 at others
(626 or 727) was not resolved: it needs the counters for micro-operations delivered by each decoder path, which
these nodes do not expose.

**Broadwell is not affected by that**, and shows it: `StructCompares` reads 486 to 509 at either phase in eight
processes, and the sweep over 64 offsets has no structure beyond that node's noise (it was the noisier node on
the day: 5 to 10% inside a run). What 4.3 saw there, `BlockEquals` at 157 or 197, is a different thing with the
same face. The code hash is again the same, the code phase does not predict the time, and the data does. The two
4,096-byte arrays are allocated one after the other, 4,120 bytes apart, so their data pointers are 24 apart
modulo 32 and at most one of them can be 32-byte aligned; the GC then moves them (BenchmarkDotNet forces
collections between iterations; the addresses at the end of the benchmark differ from those at setup in most
processes). Xeon E5-2673 v4, .NET 12 daily, `BlockEquals`, with the arrays' data addresses modulo 32 at the end of
the run:

| One array at 0 mod 32 | Neither |
|---|---|
| 128.8, 131.0, 134.7, 124.5 (default tiering); 134.8, 146.8, 126.0, 135.2, 139.8 (no tiering or no PGO) | 170.8, 174.7; 171.2, 174.3, 171.4 |

Fourteen processes, none on the wrong side. The loop compares 32 bytes at a time with unaligned loads; when
neither pointer is 32-byte aligned both streams have a load that crosses a cache line every 64 bytes, and when
one is aligned only the other does. On Skylake, where the loads are the same width, the same split shows nothing
(118 to 123 in eight processes with all four alignments present).

**The `Add` loop of 4.9 (1,560, 1,880, 2,240 or 2,860 ns) is the other kind.** Sixteen processes on two Skylake
nodes (job `deq-odd-rec2`) gave sixteen different final-tier bodies for `AddLoop1000`, 576 to 610 bytes, and
times from 1,559 to 3,049 ns; the one body that occurred twice (591 bytes) ran at 3,049 and 3,028. On Broadwell
eight processes gave six bodies and 2,093 to 2,595. The method is a four-way state machine (`Add(int)` inlined
into a loop), its tier-0 code is left through on-stack replacement, and the edge counts the final tier reads are
whatever the instrumented code had counted when the background compiler took its snapshot; the block order
follows them. So that row is not placement: it is a different program each time, each then meeting the 32-byte
rule in its own way, and no number of rounds makes it a control.

**Does the JIT have a mitigation?** No. Loop alignment (`DOTNET_JitAlignLoops`, adaptive, on by default) pads
some hot loop heads to a 32-byte boundary and knows nothing about jumps; for the loops of 5.2 it emitted
`align [0 bytes]` and `align [1 bytes]`.
The one piece of code that mentions the erratum (`emitter::emitCalculatePaddingForLoopAlignment`,
`compJitAlignLoopForJcc`) is compiled only into Debug and Checked builds, applies only to non-adaptive alignment and nudges
the loop head by one byte. Checked JITs can show the affected jumps (`DOTNET_JitDisasmWithAlignmentBoundaries=1`
prints `jcc erratum` at each), which is how 5.2 was first seen. Upstream:
[dotnet/announcements#153](https://github.com/dotnet/announcements/issues/153) (2020: an effect on
micro-benchmarks, none found on the applications tested, no mitigation planned) and
[dotnet/runtime#93243](https://github.com/dotnet/runtime/issues/93243) (a JIT mode that pads jumps away from the
boundaries, proposed in 2023 "primarily to aid developers analyzing the performance impact of JIT changes"; open,
milestone Future, no pull request).

**What follows.**

- *For the lab.* On the Skylake nodes a ratio between two JITs for a loop is a ratio between two placements
  unless shown otherwise, with or without tiering, however many rounds agree: 4.3's addendum, 4.7's lost row
  (5.2) and 4.11's `SumMulx` and `Rdx3Arg` rows are this. The remedy is not more rounds but removing the address
  from the comparison: `Probe.dll --place` gives each variant's time at all 64 offsets in under ten seconds a
  method, and the fair figures are the fastest offset and the spread. The Broadwell node has no such effect for
  scalar loops and is the better judge of x64 code quality, provided vector loops are given aligned data; the N2
  has neither.
- *For reading the earlier sections.* A Skylake difference of up to 40% between two spellings of a small loop,
  measured once each, can be this and nothing else. 1.3's `Dictionary<SkuId,int>` (378 to 452) and 2.10b's hash
  rows (527 against 443, 1,880 against 1,539), which those sections already set aside as spread, have this
  signature (branchy loops, default tiering, Skylake only); they were not re-run under the recorder.
- *As a JIT candidate.* The loss is real for users on Skylake-family processors (Skylake through Cascade Lake
  and the client parts of those years) and the JIT's own alignment makes it a coin toss; but it is known
  upstream and parked. What this adds is a measured case where 32-byte method alignment guarantees a penalized
  bounds check in a loop, and a tool that separates the effect.

A detail of the Broadwell table: it holds the processes that share one body of `BlockEquals` (425 bytes, six
with default tiering) and the eight without tiering or without PGO (87 bytes, the compare out of line). Two
default-tiering processes had a third body and are left out.

### 5.2 The row that loses 30% under the promotion patch (4.7)

**Kind: the same loop at two addresses.** The fold-only JIT and the fold-and-promotion JIT emit, for
`Decimal_Getter_FieldWidths`, loops of the same length with every instruction at the same offset; they differ in
two address forms and nothing else. From the Checked JITs with `DOTNET_JitDisasmWithAlignmentBoundaries=1`, which
marks the problem itself:

```asm
                                  ; fold alone                         fold + promotion
G_M12235_IG04:  ;; offset=0x0033
       lea      r9, [rax+r8]            ; 4E8D0C00                     lea  r9, [rax+r8+0x08]   ; 4E8D4C0008
       mov      r11d, dword ptr [r9+0x08]                              mov  r11d, dword ptr [r9]
       mov      ebx, dword ptr [r9+0x0C]                               mov  ebx, dword ptr [r9+0x04]
       mov      rsi, qword ptr [r9+0x10]                               mov  rsi, qword ptr [r9+0x08]
       lea      rdi, [rcx+r8]                                          lea  rdi, [rcx+r8+0x08]
       mov      ebp, dword ptr [rdi+0x08]                              mov  ebp, dword ptr [rdi]
       mov      r14d, dword ptr [rdi+0x0C]                             mov  r14d, dword ptr [rdi+0x04]
       mov      r15, qword ptr [rdi+0x10]                              mov  r15, qword ptr [rdi+0x08]
       cmp      r11d, ebp
       jne      SHORT G_M12235_IG06
G_M12235_IG05:  ;; offset=0x0057
       cmp      ebx, r14d
       jne      SHORT G_M12235_IG06
       cmp      rsi, r15                ; +0x5c
       jne      SHORT G_M12235_IG06     ; +0x5f, two bytes
; ^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^^ (jne: 1 ; jcc erratum) 32B boundary ...............................
       inc      edx
G_M12235_IG06:  ;; offset=0x0063
       add      r8, 24
       dec      r10d
       jne      SHORT G_M12235_IG04
```

The third `jne` starts on the last byte before `+060`, so with the method 32-byte aligned it crosses a 32-byte
boundary in both builds. The base's loop (the two decimals copied through the stack) has no jump near a boundary.

**The experiment.** `Probe.dll --place StructCopy.Decimal_Getter_FieldWidths` under each JIT,
`DOTNET_TieredCompilation=0` as in 4.7, .NET 12 daily, Xeon Platinum 8171M, job `deq-odd-rec2`. Nanoseconds per
call; "as placed" is the method where that JIT's runtime put it, timed in the same harness:

| JIT | as placed | at 0 | at 16 | at 32 | at 48 | fastest of 64 offsets | slowest |
|---|---|---|---|---|---|---|---|
| base (stack copy) | 677 (at 32 mod 64) | 676 | 678 | 677 | 678 | 676 | 731 |
| fold | **629** (at 32) | 833 | 423 | 629 | 423 | 422 | 833 |
| fold + promotion | **833** (at 0) | 833 | 423 | 629 | 423 | 422 | 834 |

A second Skylake node gave 607 and 776 to 808 as placed and the same columns (it was noisier that hour). 4.7's
figures were 598 to 627 and 819 to 830. **The two patched loops have the same time at every one of the 64
offsets**, 422 ns where no jump touches a boundary; the promotion JIT emitted some earlier method at a different
length, this method landed at 0 instead of 32 in its 64-byte line, and of the two penalized placements that one
is the worse (5.1's mechanism: at 32 the boundary the jump crosses is a line boundary). Without tiering the
placement repeats in every process, so both of 4.7's tasks agreed to 0.06 and the loss looked like a property of
the patch.

On the Broadwell node (same job, Xeon E5-2673 v4, which has no such mitigation; noisier, about 8%): base 650 as
placed (median of 64 offsets 647), fold 422 (404), fold and promotion 466 (451). Both patched loops are a third
faster than the base at every address there. The promotion form reads 10% behind the fold alone, which is the
size 4.12 measured on the N2 (247 against 228) and would be the two three-component `lea`s (one port, three
cycles on these processors, against one cycle for the two-component form); on Skylake at the clean offsets the
two are equal to 0.1%, so on x64 that part is not resolved from this node's noise.

**Outcome: explained.** The row is placement, not promotion. 4.7's sentence "one row loses 30% with the promotion
change" should read: no row loses; at an unpenalized address this loop takes 422 ns under either patch against
677 for the base (0.62), and both JITs' own placements are penalized on Skylake. The promotion change's standing
as a general change rests on its SuperPMI result, as 4.7 says, and not on this row.

The same table for the other rows of 4.7, same job and node, for the record (as placed, then fastest and
slowest of 64 offsets):

| Benchmark | base | fold | fold + promotion |
|---|---|---|---|
| `Getter`, two words | 582 (581 to 630) | 544 (541 to 632) | 296 (296 to 628) |
| `ClassGetter`, two words | 960 (956 to 961) | 952 (951 to 954) | 629 (561 to 733) |
| `ClassGetter`, field widths | 1,203 (1,200 to 1,207) | 674 (665 to 834) | 683 (673 to 835) |
| class field in place, two words | 928 (923 to 929) | 934 (926 to 936) | 936 (928 to 936) |

The loops that keep their operands in memory (the base columns, and the in-place row) barely move with the
address: a loop whose time is set by loads and stores has slack for the decoders to hide in. The loops the
patches free of memory traffic are the ones that expose the front end, and two of them as placed (`ClassGetter`
two words at 629, where 562 is available at more than half of the offsets; the lost row) sit on a penalized
address. 4.7's 0.54 and 0.66 are therefore, if anything, understated on this processor.

### 5.3 A decimal through a getter compares faster than one read in place (4.7)

**Kind: different code, and the difference starts in the IL.** The loop bodies of the two benchmarks, as the C#
compiler emits them (`ilspycmd -il`; the getter is `ldarg.0; ldfld <DecProp>k__BackingField; ret`):

```
getter (Decimal_ClassGetter_TwoLongs)                 in place (Decimal_ClassField_TwoLongs)
ldloc.0; ldloc.3; ldelem.ref                           ldloc.0; ldloc.3; ldelem.ref
callvirt instance valuetype Decimal get_DecProp()      ldflda valuetype Decimal D3Holder::DecField
stloc.s 4                                              ldloc.1; ldloc.3; ldelem.ref
ldloca.s 4                                             ldflda valuetype Decimal D3Holder::DecField
ldloc.1; ldloc.3; ldelem.ref                           call bool DecimalEquals(Decimal&, Decimal&)
callvirt instance valuetype Decimal get_DecProp()
stloc.s 5
ldloca.s 5
call bool DecimalEquals(Decimal&, Decimal&)
```

The getter form asks for the field's *value* (`ldfld` inside the inlined getter) and takes the address of a local
copy. The in-place form asks for the field's *address* on the heap object (`ldflda`). An address can be taken
without touching memory, so for an object that may be null the JIT has to raise the exception itself. It does so
in `Morph - Global` (`fgMorphExpandInstanceField`, the Checked JIT's dump of the unpatched base):

```
Before explicit null check morphing:
               [000021] ---XG------                         *  FIELD_ADDR byref  Probe.D3Holder:DecField
               [000020] n--XG------                         \--*  IND       ref
               [000019] ---XG------                            \--*  INDEX_ADDR byref ref[]
After adding explicit null check:
               [000093] -A-XGO-----                         *  COMMA     byref
               [000089] -A-XGO-----                         +--*  COMMA     void
               [000086] DA-XG------                         |  +--*  STORE_LCL_VAR ref    V11 tmp6
               [000088] ---X-O-----                         |  \--*  NULLCHECK byte
               [000087] -----------                         |     \--*  LCL_VAR   ref    V11 tmp6
               [000092] -----O-----                         \--*  ADD       byref
               [000090] -----------                            +--*  LCL_VAR   ref    V11 tmp6
               [000091] -----------                            \--*  CNS_INT   long   56 Fseq[DecField]
```

A `NULLCHECK` is emitted as a load of the object's first word. A value read needs none: the read itself faults
on a null object. The loops, with both of 4.7's patches (the in-place loop is the same under every JIT):

```asm
; in place: 8 loads an iteration                      ; getter, both patches: 6 loads
mov  r9, gword ptr [rax+r8]       ; a[i]              mov  r9, gword ptr [rax+r8]
cmp  dword ptr [r9], r9d          ; null check        add  r9, 72
add  r9, 56                                           mov  r11, qword ptr [r9]
mov  r11, gword ptr [rcx+r8]      ; b[i]              mov  rbx, qword ptr [r9+0x08]
cmp  dword ptr [r11], r11d        ; null check        mov  r9, gword ptr [rcx+r8]
lea  rbx, [r11+0x38]                                  lea  rsi, [r9+0x48]
mov  r11, qword ptr [r9]                              mov  rdi, qword ptr [rsi]
cmp  r11, qword ptr [rbx]                             mov  rbp, qword ptr [rsi+0x08]
jne  ...                                              cmp  r11, rdi
mov  r9, qword ptr [r9+0x08]                          jne  ...
cmp  r9, qword ptr [rbx+0x08]                         cmp  rbx, rbp
jne  ...                                              jne  ...
```

Two things follow from the two extra loads. With two load ports the in-place loop cannot go below four cycles
an iteration and the getter loop three. And the extra loads go to offset 0 of each object while the decimal sits
at offset 0x38: a second cache line for most objects. The benchmark's 512 objects are 112 bytes each and
contiguous, 57 KB against a 32 KB first-level cache, so the in-place loop walks every line of them and the
getter loop about half.

**The experiment that could have refuted it**: the same field, `DecField`, read by value into a local and then
compared (`decimal x = a[i].DecField, y = b[i].DecField; DecimalEquals(in x, in y)`: `ldfld`, no `ldflda`).
If the explanation is right this is the getter's loop at the in-place field's offset, and it is (the listing is
the right-hand column above with 56 for 72). `Probe.dll --place`, promotion JIT, `DOTNET_TieredCompilation=0`,
nanoseconds per 256 compares, as placed and (fastest of 64 offsets), jobs `deq-odd-rec2` and `deq-odd-rec3`:

| | Skylake, 512 objects | Skylake, one object in every slot | Broadwell, 512 objects | Broadwell, one object |
|---|---|---|---|---|
| in place (`ldflda`) | 921 (916) | 446 (444) | 961 (801) | 459 (449) |
| the same field by value (`ldfld`) | 580 (577) | 628, median of 64 offsets 373 (349) | 663 (580) | 363 (341) |
| getter | 589 (584) | 527, median 373 (348) | 667 (631) | 401 (380) |

(The two one-object loops on Skylake are 5.1 again: as placed both sit on a penalized address, so the median
over the offsets is given beside them.)

With every slot holding one object, so that memory is two lines, the times are the load-port bound: 444 ns is
1.74 ns an iteration against 1.37, a ratio of 1.27 where four cycles against three gives 1.33. The rest of the
gap with distinct objects (920 against 580) is the second cache line. Under the unpatched base the by-value form
equals the getter form (985 and 984: both go through the stack copy), and the in-place form is 919, which is
4.7's control row.

**Outcome: explained.** Reading a struct field of a class in place through its address costs an explicit null
check that reading its value does not; once the JIT can promote the copy, the value read is the cheaper
spelling, by a quarter with the data in cache and by a third or more when the objects' first lines are not
otherwise needed.

**What follows for the generated code.** The rule "read wide members in place" (Future notes §2.2) was right for
the runtimes it was measured on, where a value read is a copy through the stack, and stays right there: 919
against 985 on the base. It would invert on a runtime with 4.7's two changes. It also says what the in-place read
costs today on an object whose header line is cold: the generated core usually has that line in cache already
(it has read another field or the method table), which is why this did not show downstream; a core that reads
only one wide field of each element of a collection is the shape that pays. A null check the JIT could fold into
the following read (it is the same base register, 56 bytes on) is the missed optimization; it was not searched
for upstream.

### 5.4 `HashCode.AddBytes` at 15 and 16 bytes (3.8, 4.9)

**The five calls.** 3.8 found the shipped `AddBytes` calling the private `Add(int)` from its two short loops where
a copy of the source inlines it, and attributed that to "Synthesized PGO", a final tier compiled without counts.
The Checked JIT's dump of the final tier of the real method (`DOTNET_JitDump=AddBytes`,
`DOTNET_JitDumpTier0=0`, so that the dump does not slow the tiers before it) shows the counts were there:

```
Have Dynamic PGO: 9 schema records (schema at 000001AB4A5714E0, data at 000001AB4A5715B8)
Profile summary: 1 runs, 0 block probes, 9 edge probes, 0 class profiles, 0 method profiles, 0 other records
... adding known edge BB09 -> BB10: weight 1566720      ; the 16-byte loop
... adding known edge BB12 -> BB13: weight 37672        ; the 4-byte loop
... adding known edge BB15 -> BB16: weight 30000        ; the byte loop
... adding known edge BB17 -> BB01: weight 276992       ; calls of the method
INLINER: pgo source is Dynamic PGO; pgo data is consistent; trusted; sufficient
```

and the listing's header still says `optimized using Synthesized PGO`. The label is the last value of
`fgPgoSource`, and every run of profile synthesis after the first repair sets it to "Synthesis"
(`fgprofilesynthesis.cpp`, "Update pgo info": only the `RepairLikelihoods` option keeps the source); synthesis runs
again for each inlinee that has no counts of its own. **"Synthesized PGO" on a listing does not mean the method
had no profile.**

What decides the two call sites is the inliner's profitability estimate, which the same dump prints:

```
multiplier in methods of struct increased to 3.
16 ldfld or stfld over arguments which are structs.  Multiplier increased to 4.
Inline candidate has 4 binary expressions with constants.  Multiplier increased to 6.
Inline candidate callsite is in a loop.  Multiplier increased to 9.
Callsite has profile data: 0.136004.  Multiplier limited to 7.84095.
Caller has 88 locals.  Multiplier decreased to 7.16712.
calleeNativeSizeEstimate=1516
callsiteNativeSizeEstimate=115
Native estimate for function size exceeds threshold for inlining 151.6 > 82.4 (multiplier = 7.16712)
INLINER: during 'fgInline' result 'failed this call site' reason 'unprofitable inline' ... calling 'System.HashCode:Add(int):this'
```

"Profile data: 0.136" is the call site's weight over the method's entry weight: this run entered the 4-byte loop
37,672 times in 276,992 calls. The multiplier is scaled by `0.3 + 4.2 * min(weight, 1)` (9 becomes 40.5 at a
weight of 1 and 7.84 at 0.136), and the inline is taken when the callee's estimate, 151.6, is at most 11.5 times
the multiplier. With the 88-locals reduction that needs a weight of **0.31 or more**. So `Add(int)` is inlined
into a short loop of `AddBytes` exactly when the profile says that loop's body runs at least 0.31 times per call
of `AddBytes`. A process that hashes mostly spans whose length is a multiple of 16 while the method is
instrumented does not reach that; one that hashes only 15-byte spans has a weight of 3.

**The experiment**, designed from that number: the real `System.HashCode.AddBytes` called with one 15-byte span
in every *k* calls and 16-byte spans otherwise, from the first call until the final tier (`Probe.dll --mix k`);
then the calls in its final code are counted. Each 15-byte call runs the 4-byte loop three times, so the weight
is 3/k and the threshold falls between k = 9 (0.333) and k = 10 (0.300):

| k | 1 | 4 | 8 | 9 | 10 | 11 | 12 | 16 | 32 |
|---|---|---|---|---|---|---|---|---|---|
| .NET 12 daily, shipped CoreLib: calls (bytes) | 3 (743) | 3 (775) | 3 (749) | 3 (749) | 5 (378) | 5 (365) | 5 (378) | 5 (365) | 5 (378) |
| .NET 12 daily, CoreLib jitted from IL | | | 3 | 3 | 5 | 5 | | | |
| .NET 11.0.1 | | | 3 | 3 | 5 | 5 | | | |
| .NET 10.0.16 | | | 3 | 3 | 3 | 5 | | | |

The prediction holds to the unit on .NET 11 and 12, and .NET 10 has the same rule with its threshold one step
on. A precompiled CoreLib and one jitted from IL behave alike in this experiment; the difference 3.8 saw between
the real type and its copy is when each starts counting. A jitted method with loops is instrumented from its
first call (`CORJIT_FLAG_PGO_INSTR_IF_LOOPS`), a precompiled one only after it has been called 30 times and the
tiering delay has passed, so in a benchmark that warms several lengths in turn the two see different mixes. In
4.9's class the warm-up cycles through nine benchmarks of which one hashes 15 bytes, and which of them is
running while the instrumented code is live differs from process to process: in job `deq-odd-rec2` the same
jitted CoreLib gave three calls in one process and five in the next, on each of three nodes, with and without
the patch.

What three against five costs, `new HashCode(); AddBytes(15 bytes); ToHashCode()`, the method called through
the placement harness, nanoseconds, as placed (fastest and slowest of 64 offsets):

| | Skylake node 1 | Skylake node 2 | Broadwell |
|---|---|---|---|
| shipped CoreLib, five calls | 34.9 (32.3 to 36.3) | 30.1 (29.8 to 36.0) | 35.3 (31.2 to 37.4) |
| jitted, unpatched, three calls | 23.2 (21.1 to 27.6) | 22.9 (19.1 to 27.7) | 20.1 (18.7 to 24.0) |
| jitted, unpatched, five calls | 29.9 (29.7 to 34.9) | 31.2 (30.9 to 35.4) | 36.0 (32.8 to 38.4) |
| jitted, 4.9's patch, three calls | 22.5 (19.7 to 27.5) | 22.4 (19.3 to 26.7) | 20.7 (19.1 to 22.7) |
| jitted, 4.9's patch, five calls | 34.9 (32.1 to 35.8) | 34.6 (30.8 to 34.8) | 33.7 (30.3 to 35.8) |

**The 19% at 15 bytes.** Inlining or not is worth 10 to 15 ns here, a third of the time, and it is settled by
the warm-up, not by the patch. With the call count held equal the patched method is inside the unpatched
method's own range over the 64 placements on both Skylake nodes, and on Broadwell it is the faster of the two as
placed. The path 15 bytes take is instruction for instruction the same in both builds; what the patch moves is
where that path's jumps fall (in one pair of listings the unpatched path has a `ret` ending on a 32-byte
boundary, and the patched one a compare-and-jump crossing one and a `jmp` ending on one), and the bodies
themselves differ from process to process with the profile (368 and 376 bytes for the unpatched method in
consecutive local runs). At 16 bytes the harness shows no loss at all: 11.6 and 12.0 patched against 12.0 and
12.4 unpatched as placed. 4.9's 15.2 against 12.7 was therefore not in `AddBytes`; the benchmark method around
it, which inlines the constructor and `ToHashCode`, also has a different body in each process (451 to 484 bytes
in local runs).

**Outcome.** The five calls: **explained.** The 19 to 20%: **narrowed** to process-level differences in code
that the change does not touch; not reproduced when the method is isolated. 4.9's conclusion "sticks from 256
bytes, not as written" should lose its second half: nothing measured here says the change costs short spans
anything, and the requirement to "leave the paths below 32 bytes as they are" does not follow. 3.8's and 4.10's
candidate stands and is sharper: `Add(int)` in the two short loops is inlined or not according to the first
workload the process happens to give `AddBytes`, and stays that way for the life of the process; a change that
does not depend on the profile (the tail step written out, or `AggressiveInlining` on a private helper used
only by those two loops) fixes 10 to 15 ns of a 15-byte hash on x64 for the processes that got the unlucky mix.
It is still so on the .NET 12 daily, and `Probe.dll --mix 10` is the repro.

### 5.5 .NET 11 no longer inlines the string hash into a `Streaming` loop (2.8)

**An attribute.** The Checked JITs' inline trees for the probe's `Streamed` loop (`DOTNET_JitPrintInlinedMethods`),
.NET 11.0.1 and the .NET 12 daily alike:

```
Inlines into Probe.HashSpanStr2:Streamed(System.ReadOnlySpan`1[System.String]):int:
  [INLINED: below ALWAYS_INLINE size] DeepEqualsHashCode:Hash(System.String):int
    [INLINED: aggressive inline attribute DEVIRT] System.String:GetHashCode():int:this
      [INLINED: below ALWAYS_INLINE size] System.Marvin:get_DefaultSeed():ulong
      [FAILED: noinline per IL/cached result] System.Marvin:ComputeHash32(byref,uint,uint,uint):int
  [INLINED: profitable inline] DeepEqualsHashCode+Streaming:Add(int):this
```

`Marvin.ComputeHash32(ref byte, uint, uint, uint)` carries `[MethodImpl(MethodImplOptions.NoInlining)]` in the
source of both (`src/libraries/System.Private.CoreLib/src/System/Marvin.cs`), added by
[dotnet/runtime#118851](https://github.com/dotnet/runtime/pull/118851), "Mark Marvin.ComputeHash32 as
noinlining", merged 18 August 2025 and first shipped in .NET 11. Its description: "Recent changes to the JIT's
inliner may lead to this method but not all of its callees being inlined, which is not good for performance.
There is not much benefit to be had by inlining this method, so mark it as noinline." It answers a performance
regression report on `main`
([#118739](https://github.com/dotnet/runtime/issues/118739)), and the author asked for it to be considered for
.NET 10; .NET 10.0.16 does not have it (its final-tier `Streamed` is 823 bytes with no call, as 2.8 found, and
530 to 591 bytes with the call on .NET 11 and on the .NET 12 daily).

**Outcome: explained; not a JIT regression and not a candidate.** No budget, profile or size estimate is
involved: the method may not be inlined anywhere. The 11 to 29% that the hand-written `Streaming` loop lost is
the price of the call and of keeping the stream's state across it, which that loop pays and 2.10b's generated
loop turned out not to depend on. The problem the attribute was written against is the one this repository met
on .NET 10 and worked around: 5.7.

### 5.6 Inlining a 12- or 16-word fold: gains on Skylake under .NET 10, loses on Broadwell under .NET 11 (1.16)

**The missing combinations**, with the recorder attached as a startup hook to the unchanged `p5` payload, three
processes each, nanoseconds per hash (job `deq-odd-rec3`). "Called" is `Cand` or `CandNI` where the fold of that
width is not inlined; "inlined" is `CandAI`:

| | 12 `double`, called | inlined | 24 `int`, called | inlined | 16 `long`, called | inlined |
|---|---|---|---|---|---|---|
| Skylake, .NET 10.0.16 (two tasks) | 10.4 to 11.1 | **8.2 to 8.5** (one at 9.9) | 12.4 to 13.5 | 13.9 to 14.0 (one at 16.3) | 14.8 to 15.3 | 12.9 to 13.1 |
| Skylake, .NET 11.0.1 | 9.5 to 10.6 | **10.1**, 10.1, 10.1 | 11.7 to 15.1 | 14.6 to 16.3 | 13.3 to 13.5 | 12.8 to 12.9 |
| Broadwell, .NET 11.0.1 | 9.9 to 11.0 | **13.3 to 13.7** | 13.0 to 15.2 | 18.3 to 18.6 | 13.5 to 14.9 | 13.6 to 15.2 |

and for 12 `int` (six words, which `Cand` and `CandAI` both inline, so "called" is `CandNI`): Skylake .NET 10
6.8 to 7.1 called (one process 10.6) and 6.6 to 6.7 inlined; Skylake .NET 11 5.9 called and 7.1 inlined (one process 6.0);
Broadwell .NET 11 7.1 to 7.9 and 9.4 to 10.5.

**It is the runtime.** On the same Skylake processor the inlined 12-word fold goes from 20% ahead of the call
under .NET 10 to level or behind under .NET 11, and the six-word one from 6% ahead to 19% behind; Broadwell
shows the same direction larger. The recorded code says what changed. Each variant has one final-tier body in
every process of a runtime (one normalized hash each), and the inlined bodies differ between the runtimes as
1.16 said: under .NET 10 the fold is `mulx` and `imul` (330 bytes for 12 doubles, twelve multiplies), under
.NET 11 one `mul` with its implicit `rdx:rax` (285 bytes, six multiplies). Read against 1.16's Broadwell table
the larger half of the flip is the *called* form getting faster under .NET 11 (12 doubles: 12.8 to 10.5; 12
ints: 9.2 to 7.8), where the callee now does half the multiplies on a processor with one multiplier port; the
inlined form did not get that gain (12.3 to 13.5 on Broadwell, 8.3 to 10.1 on Skylake).

**What is ruled out.** Placement of the method: the bodies are identical across processes, and the same body at
the same phase of a 64-byte line read 6.02 and 7.07 ns for 12 ints in two processes. Stack traffic inside the
inlined body: there is none; the .NET 11 body for 12 doubles loads all twelve words first, into eleven integer
registers and `xmm0`, pushes and pops five callee-saved registers, and has six independent `mul`s with nothing
between them but `xor` from memory, `mov rax, reg` and the running `add`. Tier and profile: `Tier1`, once.

**Not explained.** Why six `mul`s in one straight-line body run slower than the same six behind a call with
eight words passed through the stack, by up to 3 cycles a hash on Skylake and 6 to 8 on Broadwell, is not
established. The
two-level reading of one body (6.02 or 7.07) points at something outside the body that varies per process: the
benchmark's wrapper methods and the object's and stack's addresses were not recorded in this run. What it would
take: the placement harness on the two shape methods with the wrapper included, and the same with the object
and the stack frame moved; neither needs counters.

**Outcome: narrowed.** For the question 1.16 left open ("how far to inline"): under .NET 11 the measured answer
on both x64 processors is that inlining the fold beyond eight words does not pay for 12 words and pays between
nothing and 9% for 16, and inlining the six-word fold costs 19 to 30% against a call; under .NET 10 inlining paid at every
width. The branch inlines up to 16 words on every runtime; that setting is the .NET 10 optimum.

### 5.7 Two inlined string hashes slower than two calls on .NET 10 (1.13, 1.14)

**Kind: different code. The two loops are not the same loop.** 1.13 records the two inlined Marvin loops as
"instruction for instruction the loop of the standalone method". The first is; the second is not. The final-tier
listing of the lab's own benchmark method on .NET 10.0.16 (`p4-net10.0.zip`, `--filter '*StrLen.Two'`,
`DOTNET_JitDisasm=Two`; `StrLen:Two()`, 692 bytes), second hash:

```asm
G_M000_IG22:                                    ; the second Marvin loop
       mov      edx, dword ptr [rsp+0x28]       ; p0 lives on the stack
       add      edx, dword ptr [rsi]
       mov      dword ptr [rsp+0x28], edx
       mov      edx, dword ptr [rsi+0x04]
       mov      eax, dword ptr [rsp+0x28]
       mov      r8d, dword ptr [rsp+0x20]       ; and so does p1
       xor      r8d, eax
       rol      eax, 20
       ...
       mov      dword ptr [rsp+0x28], eax
       mov      dword ptr [rsp+0x20], r8d
       add      edx, dword ptr [rsp+0x28]
       mov      dword ptr [rsp+0x28], edx
       mov      edx, dword ptr [rsp+0x28]
       mov      eax, dword ptr [rsp+0x20]
       ...
       mov      dword ptr [rsp+0x28], edx
       mov      dword ptr [rsp+0x20], eax
       add      rsi, 8
       dec      ecx
       jne      SHORT G_M000_IG22
G_M000_IG24:
       ...
       lea      rcx, [rsp+0x28]
       lea      rdx, [rsp+0x20]
       call     [System.Marvin:Block(byref,byref)]
G_M000_IG26:
       ...
       call     [System.Marvin:Block(byref,byref)]
       lea      rcx, [rsp+0x28]
       lea      rdx, [rsp+0x20]
       call     [System.Marvin:Block(byref,byref)]
```

The first copy of `Marvin.ComputeHash32` is inlined whole, with `p0` and `p1` in registers. In the second, the two
`Block(ref p0, ref p1)` calls inside the loop are inlined and the three after it (the 4-to-7-byte step and the
two closing rounds) are not. The runtime's own events give the reason (`MethodJitInliningFailed`, taken with
the startup hook, `ODD_INL=Block`), three times, once per call site:

```
MethodBeingCompiledName=Two InlinerName=Two InlineeName=Block FailAlways=False FailReason=inline exceeds budget
```

The inliner's budget for the root method ran out part of the way through the second copy. A call that takes
`ref p0, ref p1` makes both locals address-exposed for the whole method, so they live in memory, and the loop,
although its own two `Block`s are inlined, loads and stores them around each one: the state passes through a
store and a reload four times an iteration. That is the "about 14 cycles added to every turn of an 11-cycle
loop", and it is the same on Skylake and on the N2 because it is decided before code generation.

**The experiment that separates it from "two loops in one method".** A method that is nothing but two inlined
hashes, `H(o.A) ^ H(o.B)`, stays inside the budget: both copies are inlined whole (660 bytes, no call, checked
in the listing). .NET 10.0.16, Xeon Platinum 8171M, two processes, nanoseconds (job `deq-odd-rec3`):

| 12 characters | one | two inlined | two called | 40 characters | one | two inlined | two called |
|---|---|---|---|---|---|---|---|
| | 17.1, 17.2 | **31.6, 31.5** | 33.8, 34.3 | | 47.4, 47.0 | **92.4, 91.3** | 94.2, 94.4 |

Two inlined hashes cost two, 7% and 3% less than two calls, and over 64 placements the inlined method stays
between 81 and 91 ns at 40 characters. 1.13's 52 and 152 ns for the same strings are the partial inline.

**Outcome: explained.** It is the problem upstream named in #118739 ("we now inline part of the marvin hash
computation, but not all. probably better to be all or none here") and closed with the attribute of 5.5; it
exists in .NET 10 only because that fix was not taken there. 1.13's list of what is "ruled out" should lose "a
dependency between the loops" as the framing: there is none, but there is a store and reload inside the second.
The workaround in this repository (the string hash kept out of line below .NET 11) is the right one, and for the
right reason now: it removes two large inlinees from every core's budget. The general rule is in 5.9.

### 5.8 A comparer warmed on long lists compiles its short-list loop without devirtualization (2.10b)

**The mechanism in the JIT's words.** The generated `Equals_IReadOnlyListOfDouble` (decompiled from
`after2-net10.0.zip`) is one method: a span path, `if (count >= 128 && DeepEqualsBlocks.TryCopyEquals(...))`,
then `for (...) if (DoubleBits(x[i]) != DoubleBits(y[i])) return false;`. Its final tier on the .NET 12 daily
(Checked JIT, `DOTNET_JitDump`, the lab's `spin` driver), at the two `IReadOnlyList<double>.get_Item` call sites,
IL offsets 230 and 244:

```
warmed on 16 elements:
Considering guarded devirtualization at IL offset 230 (0xe6)
Marking call [000110] as guarded devirtualization candidate; will guess for class System.Collections.ObjectModel.ReadOnlyCollection`1[double]

warmed on 1,000 elements:
Considering guarded devirtualization at IL offset 230 (0xe6)
No likely class or method, sorry
Not guessing; no PGO and no exact classes
```

The class histogram at a call site is filled by the instrumented tier when the call executes. Warmed on long
lists the loop never ran, the histograms are empty, and the final tier is compiled once: nothing recompiles a
method whose assumptions later turn out stale. The two `Count` call sites, which did run, are devirtualized in
both.

**Can the generated code be written so the profile cannot do this?** Yes: put the indexer loop in a method of
its own. That method is first compiled when it is first called, instrumented while it runs, and promoted with
its own histograms, whatever the outer method saw. Repro in the probe (`ProfOrder.Whole`, the generated shape;
`ProfOrder.Split`, the same with the loop in `Loop(x, y, n)`, both `NoInlining`); the Checked JIT's dump shows
"Not guessing" for `Whole` and "will guess for class ReadOnlyCollection" for `Loop` when the long lists come
first. `Probe.dll --proforder long|short` warms both on 1,000-element lists and then 16, or on 16 only, and
times 16-element compares; nanoseconds per compare, .NET 12 daily, two processes each (job `deq-odd-rec3`):

| First workload | Skylake: loop in the method | loop in its own method | Broadwell: in the method | own method |
|---|---|---|---|---|
| long lists, then short | **140.2, 140.3** | 77.1, 77.1 | **141.3, 139.1** | 58.3, 60.3 |
| short lists only | 72.3, 72.2 | 75.9, 75.9 | 58.0, 56.3 | 58.1, 57.6 |

The method with the loop inside is 1.9 times slower (2.4 on Broadwell) for the rest of the process once it has
been promoted on long lists; the split form is the same either way and costs one call, 5% on Skylake and
nothing measurable on Broadwell, against the best case of the other.

**Outcome: explained, with a rule that removes it.** It is still so on the .NET 12 daily and is not a defect to
report: one final tier per method is the design. For the generator: a per-element loop that relies on
profile-guided devirtualization (any interface indexer or enumerator walk) should not share a method with a
fast path that can keep it from running, so emit it as its own method whenever such a path precedes it (the
copy path of 2.6, the span paths). The other route, lowering the copy threshold so the loop is never needed,
trades this for the copy's fixed cost on short lists, which 2.6 measured as a loss below 128.

### 5.9 What the oddities have in common, and what to change

Three of the eight (5.4, 5.7, 5.8) and the recorder's own artifact (the introduction to this section) are one
thing: **a method gets one final compilation, decided by whatever the process did in the first second or so of
that method's life**, and the decision is invisible afterwards. Which call sites were hot enough to inline
(5.4), whether the budget ran out before the last callee (5.7), whether a call site had seen a class (5.8),
whether a library loop was laid out as cold because other callers kept it short (the recorder and
`SequenceEqual`). Three more (5.1, 5.2, and half of 5.4) are the other thing: **on the Skylake nodes the address
of a loop is worth up to 60%**, and the JIT picks one of two.

Rules for the generated code:

- A loop that needs devirtualization goes in its own method when a fast path can precede it (5.8).
- Large inlinees in one core add up against one budget, and the callee that falls off the end may take `ref`
  locals with it (5.7). A core that inlines two or more big helpers should keep them out of line; the string
  hash below .NET 11 is the known case, and any helper that takes `ref` to a caller's local is the dangerous
  kind.
- Under 4.7's patches, read a struct field of a class by value, not by address (5.3); on today's runtimes keep
  reading in place.

Rules for measuring here:

- Discard the first process of a task.
- For a JIT A/B on Skylake, compare with `--place` (fastest offset and range), not as placed; or measure on the
  Broadwell node or the N2. With `DOTNET_TieredCompilation=0` a placement repeats in every round and looks like a
  property of the JIT.
- Before reading a difference between two processes, check that the final-tier bodies are the same (the recorder
  prints a hash). For `AddLoop1000`-like methods they never are.
- One benchmark class warms one profile. A method shared by several benchmarks of a class gets the mix of all
  of them, in an order that varies; put a method whose inlining or layout is the subject in a class of its own,
  or drive it with a fixed mix from its first call (`--mix`).
- The Broadwell node needs aligned data for vector kernels (allocate pinned, check the address) and was noisier
  than the Skylake nodes on the day (5 to 10% inside a run); the lab's 1 to 3% did not hold there.
- `Synthesized PGO` in a listing header is not evidence about the profile; the dump's `Have Dynamic PGO` line
  is.

## 6. WebAssembly

Whether the changes of sections 1 and 2 help, hurt or do nothing when the library runs on WebAssembly, and whether
any of them needs its own path there. A wasm process has 32-bit pointers but a native 64-bit integer multiply, no
instruction for the high half of a 64 by 64 product, and 128-bit vectors at most. How the code is compiled matters more
than the instruction set: the default for a browser app is an interpreter.

### 6.0 Where this stands

| Question | Outcome |
|---|---|
| The `Math.BigMul` fold of 1.1 on wasm | **off**. It loses to the multilinear sum on every shape in every wasm runtime tried, and to the old 32-bit stream on most (6.2, 6.7) |
| What replaces it | the **multilinear sum** of 1.21, the best or level with the best nearly everywhere (6.2). Used when `OperatingSystem.IsBrowser()`; a WASI process still takes the stream over 32-bit halves |
| `Equals` | gains or level, within 5%, under AOT, and no repeatable loss in the interpreter (6.3, 6.4) |
| Strings in the interpreter | two causes found, both given a browser exception. Level or faster on .NET 11; on .NET 10 Customer still loses 20 to 30% and `string[]` about 10% (6.3) |
| Three `int`, and a tree node's hash | a **known loss**, cause known for the interpreter, left alone (6.5) |
| WASI | the shipped framework **does not start** there: the random seed throws (6.6) |

### 6.1 How it is measured

BenchmarkDotNet does not run in these environments, so the harness is a small one of its own: each benchmark is warmed
for 250 ms and then timed in 11 samples of 12 ms, and the median is reported. Every process first runs correctness
checks over the same shapes, and no number below comes from a process whose checks failed. Builds are compared as whole
processes in a mirrored order (A B B A).

| Runtime | How it runs the code | Host |
|---|---|---|
| Mono 10.0.16 and 11.0.1, `browser-wasm` | interpreter that compiles hot traces to wasm (the "jiterpreter"); the default of a browser app | Chrome headless shell 159.0.8154.112 |
| the same, `RunAOTCompilation` | compiled ahead of time with LLVM | the same |
| Mono 11.0.1, `wasi-wasm` | interpreter only: no trace compiler, no SIMD | wasmtime 52.0.1 |
| NativeAOT-LLVM 10.0.0-rc.1.26357.1, `wasi-wasm` | compiled ahead of time with LLVM, no SIMD | wasmtime 52.0.1 |
| CoreCLR 11.0.1, `browser-wasm` | interpreter | Chrome as above |

Nodes are those listed at the top of this document. The page is served with cross-origin isolation, which gives a timer
resolution of 5 microseconds in place of 100. `Vector128.IsHardwareAccelerated` is true in both Mono browser builds and
false in the other three; `Vector256` is false everywhere.

**An interpreter process runs at one of two speeds.** The same build, on the same node, came out 1.3 to 1.9 times apart
from process to process on code that the trace compiler does not cover, and equal on code that it does. Forcing
V8's compiler tier reproduces the split: `--js-flags=--no-liftoff` (always the optimising compiler) gives one speed and
`--js-flags=--liftoff-only` (always the baseline compiler) another, and repeats then agree within 1 to 3% on most rows.
Which tier V8 leaves the interpreter's main loop in is therefore the likely reason; it was not observed directly. The
first comparisons, taken before this was known, are paired by speed using control rows whose code is the same in every
build. Later ones are pinned to each tier.

### 6.2 Which hash stream

Streams compared in isolation, nanoseconds per hash, throughput form, second process of two. "Old" is the xxHash32
stream over 32-bit words that `main` uses; "halves" is xxHash32 over the halves of 64-bit words; "fold" is
`Math.BigMul`; "soft fold" is the same product from four 32 by 32 multiplies written inline; "multilinear" is the
mixer of 1.21 with the avalanche of `Combine64`.

Interpreter, `browser-wasm`, .NET 10, Neoverse N2:

| Shape | Old | halves | fold | soft fold | multilinear |
|---|---:|---:|---:|---:|---:|
| 2 `int` | 84.9 | 89.5 | 150.6 | 84.4 | **73.7** |
| 3 `int` | 92.9 | 105.3 | 151.5 | 84.7 | **75.9** |
| 2 `long` | 137.1 | 103.4 | 151.6 | 83.5 | **74.3** |
| 3 `double` | 155.6 | 121.0 | 250.7 | 100.8 | **78.4** |
| 12 `int` | 157.9 | 151.0 | 368.0 | 135.6 | **105.5** |
| 24 `int` | 200.7 | 227.6 | 677.2 | 211.7 | **162.1** |
| 12 `double` | 218.9 | 192.3 | 627.5 | 177.9 | **119.5** |
| Customer | **944.7** | 1,430 | 1,416 | 1,467 | 1,184 |

AOT, `browser-wasm`, .NET 10, Neoverse N2:

| Shape | Old | halves | fold | soft fold | multilinear |
|---|---:|---:|---:|---:|---:|
| 3 `int` | 6.7 | 8.1 | 10.5 | 8.3 | **4.2** |
| 2 `long` | 12.0 | 8.5 | 10.3 | 7.7 | **4.8** |
| 3 `double` | 13.7 | 9.7 | 12.9 | 10.6 | **8.1** |
| 12 `int` | 22.8 | 20.1 | 17.3 | 13.0 | **11.9** |
| 24 `int` | 39.8 | 26.6 | 29.2 | **20.3** | 22.7 |
| 12 `double` | 45.6 | 29.0 | 29.1 | 20.1 | **19.6** |
| Customer | 68.6 | 59.9 | 61.2 | 53.8 | **49.7** |

Under .NET 11 the old stream and the halves gain from LLVM (12 `double`: 24.3 and 15.7), and the halves then beat the
multilinear sum on 24 `int`, 12 `double` and Customer (17.8, 15.7 and 44.4 against 22.9, 19.6 and 46.1).

Interpreter, `wasi-wasm`, .NET 11, wasmtime:

| Shape, Neoverse N2 | Old | halves | fold | soft fold | multilinear |
|---|---:|---:|---:|---:|---:|
| 2 `int` | 61.8 | 69.9 | 121.4 | 89.8 | **60.1** |
| 3 `int` | **74.4** | 129.2 | 126.3 | 94.9 | 77.5 |
| 2 `long` | 138.3 | 120.4 | 118.8 | 87.3 | **70.5** |
| 3 `double` | 165.6 | 145.6 | 203.7 | 137.1 | **87.2** |
| 12 `int` | 240.0 | 273.5 | 326.7 | 245.7 | **188.3** |
| 24 `int` | 393.4 | 478.5 | 615.0 | 459.9 | **345.6** |
| 12 `double` | 427.3 | 381.5 | 517.4 | 363.5 | **247.1** |
| Customer | 648.9 | 648.9 | 782.8 | 648.0 | **533.2** |

The Xeon nodes agree on the points that matter here: the fold loses to the multilinear sum on every shape, and the
multilinear sum is at or below the old stream except for 3 `int` on WASI, Customer in the browser's interpreter, and
3 `int` under AOT on .NET 11, which differs between the two processes.

**Why the fold loses.** wasm has no instruction for the high half of a 64-bit product, so `Math.BigMul` falls back to
software: four multiplies and the additions between them. The same arithmetic written inline ("soft fold") is much
cheaper in the interpreter, so much of the fold's cost there is probably calls. The multilinear sum needs only the low
64 bits of 32 by 64 products, one native `i64.mul` each.

**Outcome.** The fold is used only where a pointer has 64 bits. A browser takes the multilinear sum. A WASI process takes
the halves, which is not neutral there: 13 to 22% slower than the old stream on 2, 12 and 24 `int` and 74% on 3 `int`,
faster on the `long` and `double` shapes, level on Customer. The multilinear sum would be the better choice there as
well; the library does not start on WASI at present (6.6), so nothing was changed.

### 6.3 Generated comparers in the interpreter

A is `main` (df516df). B is the integration with the halves on wasm (bab0b22), C adds the multilinear sum in a browser
(d529855).

**Two wrong turns in C, and what caused them.**

- *`string[]` and `List<string>` hashed 1.5 to 1.8 times slower.* For elements of a reference type the generator emits a
  loop over `Streaming.Add` in place of `HashSpan` (2.8), which saves a shared-generic lookup under CoreCLR. In the
  interpreter it is a call and a position switch per element instead. The generated code now tests
  `OperatingSystem.IsBrowser()` and calls `HashSpan` there.
- *Hashes with a string in them (Customer, Person, Invoice, Shape).* The string hash of 1.13 is `NoInlining` in the
  assets below .NET 11, worth about a nanosecond per string to the JIT but an extra interpreted call here. On .NET 11,
  whose asset has no such attribute, the loss is gone (Customer 0.98 to 1.13 in B, 0.99 to 1.00 in C). In a browser the
  string is now hashed in place.

`NoInlining` was first taken to be the cause of both. The .NET 11 run ruled that out for `string[]`.

**With those exceptions in place** (E, c021775), against `main`. Neoverse N2, two processes per build and tier in the
order A E F F E A, 24 processes in all, every one passing its checks. Ratio of the means; each cell is V8's optimising
tier / its baseline tier.

| Row | .NET 10 | .NET 11 |
|---|---:|---:|
| 2 `int`, hash | 0.48 / 0.77 | 0.48 / 0.77 |
| 3 `int`, hash | **1.27 / 2.53** | **1.25 / 2.52** |
| 12 `int`, hash | 0.70 / 0.66 | 0.69 / 0.64 |
| Customer, hash | **1.22 / 1.19** | 0.85 / 0.86 |
| Customer scenario, hash | 1.08 / 1.00 | 0.88 / 0.87 |
| Customer scenario, `Equals` | 0.99 / 1.00 | 0.97 / 1.00 |
| Person, hash | 1.03 / 1.02 | 0.92 / 0.96 |
| Invoice, hash | 1.03 / 1.01 | 0.90 / 0.95 |
| Shape, hash | 1.01 / 0.98 | 0.84 / 0.90 |
| Tree node, hash | **1.31 / 2.00** | **1.29 / 1.96** |
| Order, `Equals` | 0.90 / 0.89 | 0.90 / 0.86 |
| `Dictionary<string,decimal>` x100, hash | 1.05 / 1.04 | 0.76 / 0.84 |
| `Dictionary<string,decimal>` x100, `Equals` | 1.01 / 1.00 | 0.99 / 0.98 |
| `string[]` x100, hash | **1.13 / 1.07** | 1.01 / 1.00 |
| `List<string>` x100, hash | **1.13 / 1.08** | 1.00 / 1.00 |
| `string[]` x100, `Equals` | 1.00 / 0.98 | 1.00 / 1.02 |
| `int?[]` x100, `Equals` | 0.58 / 0.43 | 0.57 / 0.39 |
| `HashSet<int>` x100, hash | **1.33 / 1.41** | **1.34 / 1.38** |

The same comparison on a Xeon E5-2673 v4 (.NET 10 only, three processes per build and tier) is much noisier, with
processes of one build 10 to 30% apart, and agrees in direction: Customer 1.33 / 1.32, the Customer scenario 1.24 / 1.10,
3 `int` 1.98 / 2.32, `string[]` 1.09 / 1.00, `int?[]` `Equals` 0.42 / 0.41, and no `Equals` row resolved as a loss.

Longer sequences were compared before the last changes, which do not touch them (C against A, .NET 10, Xeon Platinum
8171M, one process per speed): `DateTimeOffset[]` x1000 hash 0.13 to 0.18 and `Equals` 0.41 to 0.42, `Vector3[]` x1000
0.04 to 0.06 and 0.31 to 0.32, `ReadOnlyCollection<double>` x1000 0.05 to 0.08 and 0.04 to 0.05, pairing two sets of
1,000 `long` 0.48 to 0.49.

**What is left on .NET 10.** Customer still loses 20 to 30% in the narrow benchmark and less in the downstream
scenario, and `string[]` 7 to 13%. Neither happens on .NET 11. The runs differ both in the runtime and in the asset,
whose string hash has a different form, and which of the two matters was not separated.

**A variant that did not stick: calling the stream from three words up** (F) instead of inlining it. It takes Customer
on .NET 10 to 1.02 / 1.05 (1.17 / 1.06 on the Xeon), and Person to 0.90 / 0.95. But it gives up part of the gain on cores without strings (12
`int` 0.82 / 0.85 instead of 0.70 / 0.66), is slightly slower than E on .NET 11 (Customer 0.89 / 0.90 instead of 0.85
/ 0.86), and under AOT costs most of the win (Customer 0.90 and 0.98 instead of 0.63 and 0.70; Person 0.96 and 1.08
instead of 0.73 and 0.84). It helps one runtime in one mode.

### 6.4 Generated comparers under AOT

E against A, Neoverse N2, two processes per build, ratio of the means. Below 1 is faster than `main`.

| Row | .NET 10 | .NET 11 |
|---|---:|---:|
| 2 `int`, hash | 0.93 | 0.93 |
| 3 `int`, hash | **2.11** | **2.12** |
| 2 `long`, hash | 0.31 | 0.31 |
| 12 `int`, hash | 0.39 | 0.56 |
| 24 `int`, hash | 0.45 | 0.77 |
| 12 `double`, hash | 0.42 | 0.80 |
| Customer, hash | 0.63 | 0.70 |
| Customer scenario, hash | 0.89 | 0.94 |
| Person, hash | 0.73 | 0.84 |
| Invoice, hash | 0.91 | 0.90 |
| Shape, hash | 0.83 | 0.84 |
| Order, hash / `Equals` | 0.96 / 0.99 | 0.96 / 0.99 |
| Tree node, hash | **1.36 to 1.38** | **1.36 to 1.39** |
| `Dictionary<string,decimal>` x100, hash / `Equals` | 1.06 / 0.99 | 1.03 / 1.01 |
| `Dictionary<SkuId,int>` x100, hash / `Equals` | **1.20** / 1.00 | **1.19** / 1.01 |
| `string[]`, `List<string>` x100, hash | 1.00 | 1.00 |
| `int?[]` x1000, hash / `Equals` | 1.00 / 0.45 | 1.00 / 0.45 |
| `DateTimeOffset[]` x1000, hash / `Equals` | 0.32 / 0.73 | 0.29 / 0.73 |
| `Vector3[]` x1000, hash / `Equals` | 0.17 / 0.56 | 0.18 / 0.57 |
| `HashSet<int>` x100, hash / `Equals` | **1.86** / 1.00 | **1.82** / 1.01 |
| `HashSet<Item>` x100, hash / `Equals` | **1.41** / 0.54 | **1.41** / 0.52 |
| pairing two sets of 1,000 `long` in different orders | 0.31 | 0.32 |
| `ReadOnlyCollection<double>` x1000, hash / `Equals` | 0.10 / 0.12 | 0.10 / 0.12 |

- **SIMD.** The `Equals` gains on nullable and vector elements are the byte pre-checks and block compares of section 2
  carried by `Vector128`, and survive on wasm. `double[]` and `Point3[]` blocks are unchanged: `main` already compared them
  as one block.
- **Unordered matching.** The pairing table of 2.10a beats sorting here too, by two to three times.
- **Sets hash slower on purpose.** `main` adds the raw `int` elements of a set, so {1, 4} and {2, 3} collide (1.19); the
  new code mixes each element first. That is more work, not slower code.
- The cause of the 3 `int` and tree-node losses under AOT is not established. In absolute terms they are 3.1 against
  6.5 ns and 76 against 104 ns.

### 6.5 Known loss: 3 `int` and small tree nodes in the interpreter

Mono's interpreter inlines a callee only when its IL is shorter than 30 bytes, unless it is marked `AggressiveInlining`
(`INLINE_LENGTH_LIMIT` in `src/mono/mono/mini/interp/transform.c`, the same in 10.0 and on the main branch). The new
form of a small hash core is a few bytes longer or shorter than the old one, and that decides on which side it falls:

| Generated hash core | IL in `main` | IL now | Effect |
|---|---:|---:|---|
| 3 `int` | 29 | 39 | no longer inlined, 1.3 to 2.6 times slower |
| tree node | 28 | 33 | no longer inlined, 1.3 to 2.2 times slower |
| 2 `int` | 23 | 28 | still inlined, faster |
| 2 `long` | 39 | 23 | inlined now, 3 to 10 times faster (B and C) |

The runtime's own counters agree (`--jiterpreter-stats-enabled`, `--jiterpreter-count-bailouts`): the core for 3 `int`
is compiled as a trace, but left through its return once per call, whereas in `main` it disappears into the caller's
loop. Nothing in it aborts the trace. Each `Pack` call costs five bytes of IL.

**Left alone.** Both remedies change code emitted for every platform, for tens of nanoseconds on very small cores. They
are future work: `AggressiveInlining` on small generated cores, or overloads that take the 32-bit words and pack them
inside, which would bring both cores back to their old size.

### 6.6 WASI: the framework does not start

On `wasi-wasm` .NET 11 the first use of any generated comparer throws. `DeepEqualsHashCode` draws its seed from
`RandomNumberGenerator.Fill` in its type initializer, and `System.Security.Cryptography` throws
`PlatformNotSupportedException` on that platform. Confirmed under wasmtime with the unmodified package built from
`main`, so it is not a regression of this work. Nothing was changed in the library. The WASI timings in 6.2 use a
scratch copy that seeds from `System.Random.Shared`; whether that is an acceptable source for a seed that defends
against crafted keys is a decision, not a measurement. In a browser the seed works.

### 6.7 Compiled WASI, and CoreCLR in the browser

**NativeAOT-LLVM under wasmtime**, nanoseconds per hash, Neoverse N2, second process of two (the first agrees within
1%). The streams alone, as in 6.2:

| Shape | Old | halves | fold | soft fold | multilinear |
|---|---:|---:|---:|---:|---:|
| 2 `int` | 4.8 | 4.8 | 10.9 | 6.3 | **4.4** |
| 3 `int` | 5.4 | 6.2 | 10.9 | 6.6 | **5.0** |
| 2 `long` | 8.8 | 6.4 | 9.6 | 6.3 | **5.0** |
| 3 `double` | 10.6 | 7.6 | 14.8 | 8.8 | **5.9** |
| 12 `int` | 15.6 | 10.7 | 19.9 | 12.5 | **10.1** |
| 24 `int` | 29.2 | **18.5** | 36.3 | 20.5 | 19.8 |
| 12 `double` | 28.4 | **16.2** | 35.4 | 20.0 | 16.6 |
| Customer | 61.6 | 54.3 | 68.7 | 59.0 | **50.4** |

The fold loses to the old stream on every shape, and the multilinear sum beats it on every one. The compiler crashes
while reading its own profile data (`getPgoInstrumentationResults`) unless `IlcPgoOptimize` is false, so this is code
compiled without profile data.

**CoreCLR in the browser**, .NET 11, E against A, same node, two processes per build. It interprets, without a trace
compiler, and is far slower than Mono's interpreter in absolute terms (Customer hash about 28 microseconds against
under one). The interpreter-specific losses do not appear: 3 `int` 0.63, tree node 0.84, `string[]` 0.98, Customer
0.98. Hash gains elsewhere are 2 `long` 0.25, 12 `int` 0.33, Order 0.69, `Dictionary<string,decimal>` 0.72, Person
0.81. `Equals` is level or better in every row (within 2%). The one loss is the hash of a `HashSet<int>`, 2.12, for
the reason in 6.4.

### 6.8 What did not run

- **Mono AOT for WASI.** The native relink fails at link: `WasiHttpWorld_component_type.wit` is not in the 11.0.1 runtime
  pack. One attempt; no workaround tried.
- **.NET 10 on WASI with Mono.** Publishing yields no bundle. One assembled by hand starts, then fails the correctness
  checks (`DeepEqualsUnknownTypeException` for `System.String`); the cause was not looked into, so there are no numbers.
- **`perf/hash64` and `perf/simd` as separate builds.** `perf/hash64` was measured in 6.2 only; `perf/simd` only as part of the
  integration.

### 6.9 How to rerun

Everything is in `D:\repos\deep-equals\scratch\wasm`, with a private SDK 11.0.101 in `sdk\` that holds the workloads
`wasm-tools`, `wasm-tools-net10`, `wasi-experimental` and `wasi-experimental-net10`. Dot-source `env.ps1` first.

- `Build.ps1 -Branches main,inte -Tfms net10.0,net11.0 -Flavor interp` (or `aot`, `coreclr`) publishes the browser apps to
  `out\browser`. A branch name is the suffix of a package version in `pkg\`, packed from the export of that name in `src\`.
- `dotnet out\host\Host.dll <wwwroot> <chrome-headless-shell> <timeout s> --label x --filter <regex>` serves an app,
  opens it and prints the results. `DEQ_BR` adds browser switches (`--js-flags=--no-liftoff`), `DEQ_JIT` passes runtime
  options and prints the trace counters.
- WASI: publish `app\Wasi` with `-p:WasmBuildNative=false`, then `wasmtime run --dir . -S http --env "DEQ_ARGS=--filter ..."
  dotnet.wasm WasmBench`. NativeAOT-LLVM: publish `app\Llvm` with `-p:IlcPgoOptimize=false` and `WASI_SDK_PATH` set to
  wasi-sdk 29.
- `Pack.ps1` makes the payload; on the node `Setup-win.ps1` or `setup.sh` downloads Chrome, Node and wasmtime by pinned
  SHA-256. The ARM image lacks several libraries Chrome needs; `setup.sh` unpacks Ubuntu's packages into the task folder.
- `tab.py`, `abc.py` and `pair.py` print the tables: by stream, by build, and by build within one interpreter speed.

## 7. What went to `main`

Written on 27 December 2026, after sections 1 to 6. It says what was merged, what changed on the way there, and what the
merged code measures against the `main` of before (df516df).

### 7.1 What was merged, and what was not

| Change | Merged |
|---|---|
| The 64-bit word stream, wide leaves as one word or two, set elements mixed before they are summed (1.1, 1.2, 1.19) | yes |
| The multiply-fold as its mixer (1.1) | on .NET 5 and later in 64-bit processes, for two words or more |
| The multilinear sum with a one-multiply avalanche (1.21) | for a single word everywhere, on the netstandard assets in 64-bit processes, and in browsers |
| xxHash32 over the halves of each word (1.12) | in every other 32-bit process |
| Byte pre-checks, block paths, bulk copies, the pairing table, `DateTimeOffset` through `UtcTicks` (2.2 to 2.10a) | yes |
| A span of references hashed in the generated core (2.8) | from .NET 10, not in browsers |
| AES-based and other block hashes (2.9), other mixers for the ordered stream (1.4, 1.5) | no |
| The inline limit of 16 words on .NET 11 (1.16, 5.6) | unchanged; the results point both ways by CPU |
| A seed source for WASI (6.6) | no; the framework does not start there, before or after |

**The mixer question of 1.21 is closed.** With the finish of 1.21 the multilinear sum failed the entry test: two
dictionaries that swap two values between two keys collided 26 to 130 times in 2^24. With XXH3's avalanche in its
place (`h ^= h >> 37; h *= C; h ^= h >> 32`, still one multiply) it collides 0 times, and so does a two-multiply
finish, which costs more. The avalanche form is the one merged.

### 7.2 Found and fixed while integrating

- **The fold in 32-bit processes.** Enabled for every .NET 5 and later asset it was two to four times slower than `main`
  in a 32-bit .NET 10 process. It is now chosen by the size of a pointer.
- **How the size of a pointer is asked.** The first form read `IntPtr.Size` through a property. The JIT inlines the branch
  for the other word size before it folds the test, and that code counts against the inlining budget of the method it
  ends up in. On ARM64 the hash of a tree node ran out of budget: 13 calls where `main` had 10, and 33 ns where it had 25.
  With `sizeof(nint)`, a constant when the branch is imported, the same hash takes 25.2 ns on .NET 10 and 24.7 on .NET 11
  (`main`: 25.1 and 24.6; the property form, in the same run: 32.7 and 32.5). Every other hash in that run is within 4% of the property form.
- **Collections that cannot be copied.** The bulk copy of 2.6 made a list whose `CopyTo` throws `NotSupportedException`
  throw from `GetHashCode`, and from `Equals` at 128 elements and more; a default `ArraySegment<T>` seen as a list threw
  as well. Both fall back to the indexer or the enumerator now. `main` threw for some of these too, through `IList<T>`.
- **Short lists after long ones.** 5.8, met again in the end-to-end runs as `ReadOnlyCollection<double>` x16 at 2.0 to 2.7
  times `main` on .NET 8, 10 and 11. The rule of 5.9 is applied: the element loop is a method of its own. Warmed on long
  lists, 16 elements now compare in 0.74 (.NET 10, Skylake), 0.98 (.NET 11, Broadwell) and 1.15 (.NET 11, ARM64) of
  `main`'s time, where the single method took 2.19, 2.23 and 2.50.
- **The string hash on .NET Framework.** The `NoInlining` of 1.13 cost 5 to 10% on `string[]` there and bought nothing,
  since a netstandard asset never runs on .NET 10. It is gone from those assets.
- **Browsers**: section 6.

### 7.3 The merged code against `main`

The downstream suite, generated comparer over generated comparer, ratio of the means: below 1 the merged code is
faster. A ShortRun each. In the .NET 11 and .NET 10 x64 columns `main` ran before and after the merged code and the two are
averaged; they were up to 37% apart on Broadwell and 24% on Skylake, usually far less, so a single x64 cell within 10%
of 1 is unresolved, and more than that on .NET 11. ARM64 and x86 repeat within 1 to 3% on most rows. **The .NET 6
column is an earlier candidate**, before the fixes of 7.2 for short lists, for `CopyTo` and for the size of a pointer. x86 was
run for the hash only.

| Hash | .NET 11, Broadwell | .NET 10, Skylake | .NET 8, Skylake | .NET 6, Skylake | .NET 10, ARM64 | .NET 10 x86, Skylake | .NET Fx 4.8, Skylake |
|---|---:|---:|---:|---:|---:|---:|---:|
| Customer | 0.67 | 0.82 | 0.81 | 0.73 | 0.95 | 1.04 | 0.85 |
| `Dictionary<SkuId,int>` x100 | 0.68 | 0.76 | 0.88 | 0.88 | 0.90 | 0.99 | 0.86 |
| `Dictionary<string,decimal>` x100 | 0.64 | 0.79 | 0.80 | 0.84 | 0.87 | 1.07 | 0.90 |
| `IReadOnlyList<OrderLine>` x100 | 0.59 | 0.70 | 0.66 | 0.67 | 0.85 | 0.75 | 0.68 |
| Order | 0.61 | 0.75 | 0.74 | 0.76 | 0.87 | 0.97 | 0.78 |
| Payload (object members) | 0.74 | 0.87 | 0.92 | 0.98 | 0.93 | 0.82 | 0.98 |
| `Point3[]` x1000 | 1.00 | 1.00 | 1.00 | 0.99 | 1.00 | 1.00 | 1.00 |
| Shape (hierarchy) | 0.69 | 0.83 | 1.06 | 0.88 | 0.90 | 0.99 | 0.96 |
| TreeNode, cyclic | 0.80 | 0.91 | 0.93 | 1.04 | 1.01 | 1.01 | 1.11 |
| TreeNode, `Path` | 0.86 | 0.91 | 1.12 | 0.95 | 1.01 | 1.01 | 1.09 |
| TreeNode, `Tree` | 0.81 | 0.93 | 1.01 | 1.01 | 0.97 | 0.93 | 1.05 |
| `double[]` x1000 | 0.99 | 1.00 | 1.03 | 1.00 | 1.00 | 1.00 | 0.99 |
| record Invoice | 0.94 | 0.83 | 0.89 | 0.95 | 0.83 | 1.06 | 0.93 |
| record Person | 0.81 | 0.86 | 0.84 | 0.90 | 0.94 | 1.08 | 0.91 |
| record struct Money | 0.91 | 0.79 | 0.70 | 0.81 | 1.01 | 1.86 | 0.71 |
| record struct Point3 | 0.26 | 0.27 | 0.28 | 0.26 | 0.44 | 0.61 | 0.29 |
| `DateTimeOffset[]` x1000 | 0.30 | 0.28 | 0.32 | 0.44 | 0.38 | 0.57 | 0.53 |
| `Matrix4x4[]` x100 | 0.20 | 0.13 | 0.14 | 0.81 | 0.50 | 0.09 | – |
| `ReadOnlyCollection<double>` x16 | 0.74 | 0.78 | 0.97 | 0.71 | 0.95 | 0.76 | 0.99 |
| `ReadOnlyCollection<double>` x1000 | 0.13 | 0.13 | 0.13 | 0.29 | 0.30 | 0.11 | 0.34 |
| `Reading[]` x1000 (padded struct) | 0.41 | 0.43 | 0.43 | 0.52 | 0.55 | 0.89 | 0.56 |
| `Vector3[]` x1000 | 0.10 | 0.08 | 0.09 | 0.57 | 0.28 | 0.09 | – |
| `int?[]` x1000 | 1.03 | 0.89 | 1.01 | 1.00 | 0.99 | 1.25 | 1.00 |
| `string[]` x100 | 1.14 | 1.09 | 0.98 | 1.09 | 0.99 | 1.00 | 1.00 |

| `Equals` | .NET 11, Broadwell | .NET 10, Skylake | .NET 8, Skylake | .NET 6, Skylake | .NET 10, ARM64 | .NET Fx 4.8, Skylake |
|---|---:|---:|---:|---:|---:|---:|
| Customer | 0.81 | 1.02 | 0.91 | 1.11 | 1.00 | 0.99 |
| `Dictionary<SkuId,int>` x100 | 0.82 | 0.94 | 1.00 | 1.02 | 1.01 | 1.00 |
| `Dictionary<string,decimal>` x100 | 0.78 | 1.04 | 0.98 | 0.98 | 1.02 | 1.00 |
| `IReadOnlyList<OrderLine>` x100 | 0.76 | 1.09 | 0.67 | 0.65 | 0.92 | 0.79 |
| Order | 0.80 | 0.94 | 0.88 | 0.87 | 0.97 | 0.91 |
| Payload (object members) | 0.84 | 0.97 | 0.96 | 0.95 | 1.06 | 0.96 |
| `Point3[]` x1000 | 0.90 | 1.07 | 1.04 | 1.01 | 1.00 | 0.96 |
| Shape (hierarchy) | 0.92 | 1.09 | 0.92 | 0.91 | 1.01 | 1.00 |
| TreeNode, cyclic | 0.83 | 0.96 | 1.00 | 1.08 | 0.99 | 1.01 |
| TreeNode, `Path` | 0.86 | 0.95 | 1.04 | 0.98 | 1.00 | 1.04 |
| TreeNode, `Tree` | 0.83 | 1.03 | 1.00 | 1.00 | 1.00 | 0.99 |
| `double[]` x1000 | 1.03 | 0.69 | 0.97 | 1.01 | 1.00 | 1.01 |
| record Invoice | 0.79 | 1.06 | 0.98 | 1.00 | 0.98 | 1.05 |
| record Person | 0.85 | 1.05 | 1.01 | 1.04 | 1.06 | 1.03 |
| record struct Money | 0.88 | 0.93 | 0.98 | 1.00 | 0.98 | 0.98 |
| record struct Point3 | 1.01 | 0.91 | 0.76 | 0.83 | 0.85 | 0.97 |
| `DateTimeOffset[]` x1000 | 0.36 | 0.17 | 0.05 | 0.03 | 0.63 | 0.64 |
| `Matrix4x4[]` x100 | 0.39 | 0.25 | 0.23 | 0.14 | 0.90 | – |
| `ReadOnlyCollection<double>` x16 | 1.12 | 1.09 | 1.08 | 1.01 | 1.09 | 1.03 |
| `ReadOnlyCollection<double>` x1000 | 0.33 | 0.18 | 0.23 | 0.08 | 0.35 | 0.06 |
| `Reading[]` x1000 (padded struct) | 0.66 | 0.34 | 0.27 | 0.35 | 1.00 | 0.77 |
| `Vector3[]` x1000 | 0.36 | 0.20 | 0.18 | 0.14 | 0.48 | – |
| `int?[]` x1000 | 0.30 | 0.22 | 0.08 | 0.09 | 0.46 | 1.58 |
| `string[]` x100 | 1.02 | 0.93 | 1.02 | 1.01 | 0.99 | 1.00 |

A real 32-bit .NET Framework process was run too (x86, Broadwell, the earlier candidate): `IReadOnlyList<OrderLine>` 0.79,
`DateTimeOffset[]` 0.70, `ReadOnlyCollection<double>` x1000 0.52, everything else level within a noise of 50% and
more. That run settles only large effects.

**What got slower.**

- 32-bit .NET 10: `record struct Money`, 15 to 28 ns, and 4 to 8% on `Dictionary<string,decimal>` and three small objects.
  The stream runs over halves behind a call there. `int?[]` reads 1.25 in this run and 1.01 in the one before.
- `Equals` of a 16-element list without a span: 1.08 to 1.12 on .NET 8, 10 and 11, 3 to 7 ns. Probably the
  extra call to the element loop, which was not isolated. The run before had 1.11 to 1.14, and 0.65 on .NET 11 on Skylake. Against that stands a compare 3 to 5 times faster at 1,000 elements.
- `string[]` hash on .NET 10 and 11, x64: 1.09 and 1.14 here, 1.06 and 0.99 in the run before, which had the two CPUs the other way round. Not resolved; level on ARM64.
- Browsers: three `int` and tree nodes, and Customer in the .NET 10 interpreter (6.3 to 6.5).
- The hash of a `HashSet<int>`, by the mixing of 1.19: a correctness fix.
- A tree node's hash on .NET Framework, 1.09 and 1.11 (1.03 and 1.06 in the run before).

`int?[]` `Equals` on .NET Framework reads 1.58 and is not a loss. That row takes 4.4 or 6.9 microseconds, in either build: over
four runs `main` took 4.4, 6.9, 7.0 and 4.4, and the new code 6.9, 4.4, 6.9 and 4.4.

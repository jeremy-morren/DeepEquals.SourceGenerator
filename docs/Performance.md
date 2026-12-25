# Performance experiments

A running record of three experiments started on 25 December 2026: what was tried, what it measured, and whether it
stuck. Entries are added as results come in, so a section can be incomplete and an early number can be superseded by a
later one; where that happens the later entry says so. [Future notes](FutureNotes.md) holds the earlier findings these
build on, in particular §2.1 (a 64-bit hash stream that was slower and was removed).

- [1. Hashing 64-bit words](#1-hashing-64-bit-words)
- [2. SIMD sweep](#2-simd-sweep)
- [3. System.HashCode](#3-systemhashcode)
- [4. JIT lab](#4-jit-lab)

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

**Status, 25 December.** The multiply-fold of §1.1 is integrated on `perf/hash64` (§1.15) with all tests passing,
and the downstream scenario suite confirms it on .NET 10 on x64 and ARM64 in one run each (§1.17): the hashes built
from decimals, 64-bit leaves and entries drop from 1.2 to 1.5 times the hand-written hash to 0.9 to 1.1, and `record
struct Point3` from 2.0 to 2.5 times the record's hash to 0.5 to 1.0. Repeats and the other runtimes are queued. The probes are scratch BenchmarkDotNet projects
(`D:\repos\deep-equals\scratch\hash\probe1` and `probe2`, with their payload zips beside them and the downloaded
results under `results\`), every variant beside the current stream in one process. `Gen` is the comparer the generator
emitted before this work; `X32` is the same stream written by hand. Times are nanoseconds per hash unless a row says
otherwise. The §1.1 tables measure throughput: BenchmarkDotNet's calls are independent, so consecutive hashes overlap
in the processor; the latency tables follow them.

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

**Outcome: unresolved mechanism, real effect, candidate change queued.**

### 1.14 JIT and runtime candidates

Recorded for the owner; nothing has been filed. A candidate counts only if .NET 11.0.1 still shows it, so each entry
says whether that is established. The two below are **not yet established on .NET 11**: the .NET 11 runs are queued.

**B. Two `string.GetHashCode()` calls inlined into one method run slower than two calls** (§1.13): 3.1 times one
string against 2.0 at 40 characters on Skylake-SP, 3.7 against 2.0 on a Neoverse N2, .NET 10.0.16. Repro:

```csharp
static int Two(string a, string b) => a.GetHashCode() ^ b.GetHashCode();            // both Marvin loops inlined

[MethodImpl(MethodImplOptions.NoInlining)] static int H(string s) => s.GetHashCode();
static int TwoCalled(string a, string b) => H(a) ^ H(b);                             // 1.5 times faster
```

The excess over twice one string is 2.8 ns plus 5.3 ns per eight bytes of string on Skylake-SP (n = 3: 2.8, n = 4:
4.3, n = 8: 9.8, n = 12: 15.4, n = 16: 20.0, n = 40: 55.0) and 4.4 ns plus 4.5 per eight bytes on the N2: about 14
cycles added to every turn of an 11-cycle loop on both, as if each turn of the inlined loops paid one pipeline
refill. The two loops are instruction for instruction the standalone loop (§1.13). So the expected code is the code
that is emitted, and what is wrong is how it runs; a mispredicted loop branch on every turn would produce these
numbers, and performance counters, which these nodes do not expose, would confirm or refute it. Until then this is a
measured cost with a known workaround (do not inline two such loops into one method) and no diagnosis. Confidence
that it is real: high (two architectures, six lengths, two runs, and the generated comparer of a two-string class,
§1.16). Confidence that it is a JIT matter rather than a property of these processors: low. Upstream: not searched;
there is nothing specific to search for until the mechanism is known.

**C. A `static readonly ulong` folded to an immediate costs more than loading it on ARM64.** 32 secrets folded
into a 16-word hash method are 32 `movz`/`movk` sequences of up to four instructions; the same method loading them
from static fields takes 8.68 ns against 11.49 (N2, .NET 10.0.16, §1.1). On x64 loading is level or better (§1.16).
Expected: a 64-bit constant that needs three or four instructions kept as a load, or materialized once and reused.
The ARM64 disassembly of the folded form has not been captured yet, so this entry rests on the timing alone.
Not checked upstream.

**Fixed in .NET 11, so not a candidate, but it shapes this repository's code.** `Math.BigMul(ulong, ulong, out
ulong)` on x64 in .NET 8.0.34 and 10.0.16 writes the low half through the address of the `out` local and reloads it:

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
(16-byte fields of an inlined struct read in place), `40ab782` (inlined up to sixteen words, see §1.16). Tests after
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
  gains 13 to 20% on Skylake-SP (.NET 10) and 10 to 15% on the N2, and loses 24 to 29% on 12 `double` and 24 `int`
  in the Broadwell .NET 11 run, whose own repeats (`Point3` is the same code in three columns: 2.62, 2.39, 3.59)
  spread by more than that. The branch inlines up to 16 words on the strength of the first two; a repeat is queued.
- xxHash64 remains slower than or level with xxHash32 on all three, .NET 11 included.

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

**Outcome: stuck on .NET 10, x64 and ARM64, on one run each.** Repeats on a second node and the .NET 8, .NET 11 and
.NET Framework runs are queued; nothing above rests on a difference smaller than 10% except where it says so.

## 2. SIMD sweep

Every place in the framework and the generated code where a vector form could replace element-by-element work, on x64
and ARM64, including the xxHash32 stream in `DeepEqualsHashCode`. Code on branch `perf/simd`.

All numbers below are .NET 10.0.16 unless a row says otherwise, from a scratch probe (BenchmarkDotNet in process, 4
warmups and 8 iterations of 150 ms, variants side by side in one run). "Skylake" is the Xeon Platinum 8171M, "Broadwell"
the Xeon E5-2673 v4, "N2" the Neoverse N2. Sequence rows include about 8 ns of harness call per operation, the same for
every variant in a row. The probe and its payload zips are in `D:\repos\deep-equals\scratch\simd` (`Probe\` is the
project, `payloads\` its builds, `results\` the downloaded reports); a table is reproduced with
`dotnet Probe.dll --filter '*<class>*'`, the class named under each table, on the same node type. Each payload holds
every class of the earlier ones, and the early zips were deleted for disk space: `probe5-net10.0.zip` reproduces every
.NET 10 and .NET 11 table, `probe2-<tfm>.zip` the .NET 8, .NET 6 and .NET Framework ones.

**Integrated on `perf/simd` so far** (commit `7cb9bed`, all tests passing on every target): 2.2, the pre-check of
2.4, 2.5, 2.6 and the reference-type stream of 2.8. Everything else is probe-only.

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
Integrated accordingly (commit `1de5a19`): a span of reference-type elements is hashed by a `Streaming` loop in the
generated core only when the target's core library is version 10, and through `HashSpan` on every other target; both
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
6. **`Array.Sort` of `long[]` is not vectorized**, and is 49 to 80% of an unordered comparison here (2.10).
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
arity within 1% of `Copy` except two noisy cells), because the JIT inlines it already. **Did not stick: nothing to
gain.**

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

*In progress: the multilinear variant `ML`, Broadwell, .NET 10, .NET 8 and the 32-bit run are still to come.*

**.NET 11.0.1, Xeon Platinum 8171M (Skylake-SP), payload `p3`.** Nanoseconds per call; in brackets the ratio to
`Sys`, the real type, in the same run.

Latency shape (each call's inputs depend on the previous hash):

| Values | Sys | Copy | MumW1 | MumW2 | MumF1 | NH | XxH64 | Aes3 | Crc | V128 |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 9.77 | 9.75 (1.00) | 5.62 (0.57) | 7.76 (0.79) | 6.20 (0.63) | 6.74 (0.69) | 10.18 (1.04) | 9.84 (1.01) | 3.37 (0.35) | |
| 2 | 12.20 | 11.91 (0.98) | 6.68 (0.55) | 9.09 (0.74) | 7.38 (0.60) | 7.26 (0.59) | 12.91 (1.06) | 10.57 (0.87) | 4.54 (0.37) | |
| 4 | 13.02 | 13.50 (1.04) | 7.91 (0.61) | 9.91 (0.76) | 8.51 (0.65) | 8.44 (0.65) | 15.59 (1.20) | 10.15 (0.78) | 6.08 (0.47) | 22.08 (1.70) |
| 8 | 17.56 | 17.45 (0.99) | 10.22 (0.58) | 12.37 (0.70) | 11.05 (0.63) | 10.60 (0.60) | 23.23 (1.32) | 12.76 (0.73) | 9.35 (0.53) | 26.28 (1.50) |

Throughput shape (independent calls):

| Values | Sys | Copy | MumW1 | MumW2 | MumF1 | NH | XxH64 | Aes3 | Crc | V128 |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 2.11 | 2.15 (1.01) | 1.60 (0.75) | 3.07 (1.45) | 1.97 (0.93) | 2.73 (1.29) | 3.19 (1.51) | 2.36 (1.12) | 0.57 (0.27) | |
| 2 | 3.75 | 4.00 (1.07) | 2.03 (0.54) | 2.97 (0.79) | 2.39 (0.64) | 2.37 (0.63) | 3.93 (1.05) | 2.01 (0.54) | 1.20 (0.32) | |
| 3 | 4.43 | 4.43 (1.00) | 3.63 (0.82) | 4.03 (0.91) | 2.82 (0.64) | 4.03 (0.91) | 6.85 (1.54) | 2.23 (0.50) | 1.62 (0.37) | |
| 4 | 6.02 | 5.89 (0.98) | 4.42 (0.73) | 5.62 (0.93) | 4.41 (0.73) | 5.59 (0.93) | 7.62 (1.26) | 2.32 (0.39) | 3.22 (0.53) | 8.39 (1.39) |
| 5 | 7.27 | 7.25 (1.00) | 5.64 (0.78) | 5.99 (0.82) | 5.65 (0.78) | 6.42 (0.88) | 8.80 (1.21) | 5.22 (0.72) | 4.00 (0.55) | |
| 6 | 8.08 | 8.10 (1.00) | 6.06 (0.75) | 7.24 (0.90) | 5.98 (0.74) | 7.21 (0.89) | 9.55 (1.18) | 5.18 (0.64) | 4.82 (0.60) | |
| 7 | 9.14 | 9.13 (1.00) | 6.37 (0.70) | 7.17 (0.78) | 6.34 (0.69) | 9.20 (1.01) | 10.88 (1.19) | 5.23 (0.57) | 5.18 (0.57) | |
| 8 | 9.62 | 9.73 (1.01) | 7.23 (0.75) | 7.19 (0.75) | 7.16 (0.74) | 7.20 (0.75) | 15.14 (1.57) | 5.22 (0.54) | 6.37 (0.66) | 11.46 (1.19) |

**.NET 11.0.1, Neoverse N2, payload `p2`** (before the warm-up fix; `Sys` and `Copy` agree to the third digit, so the
run is clean):

| Values, latency | Sys | Copy | MumW1 | MumW2 | MumF1 | NH | XxH64 | Aes3 | Crc | V128 |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 4.99 | 4.99 | 3.57 (0.72) | 5.08 (1.02) | 3.88 (0.78) | 4.12 (0.83) | 5.58 (1.12) | 9.44 (1.89) | 2.04 (0.41) | |
| 2 | 5.88 | 5.88 | 4.12 (0.70) | 5.65 (0.96) | 4.65 (0.79) | 4.42 (0.75) | 7.06 (1.20) | 9.43 (1.60) | 2.64 (0.45) | |
| 4 | 7.49 | 7.49 | 4.61 (0.62) | 5.82 (0.78) | 4.91 (0.66) | 5.34 (0.71) | 8.28 (1.11) | 9.54 (1.27) | 3.03 (0.40) | 15.03 (2.01) |
| 8 | 9.02 | 9.01 | 6.25 (0.69) | 7.47 (0.83) | 6.50 (0.72) | 7.19 (0.80) | 11.76 (1.30) | 11.79 (1.31) | 3.76 (0.42) | 18.65 (2.07) |

| Values, throughput | Sys | Copy | MumW1 | MumW2 | MumF1 | NH | XxH64 | Aes3 | Crc | V128 |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 1.03 | 1.03 | 1.05 (1.02) | 1.53 (1.49) | 1.03 (1.00) | 1.01 (0.98) | 1.23 (1.19) | 7.07 (6.86) | 0.37 (0.36) | |
| 2 | 1.38 | 1.38 | 1.24 (0.90) | 1.64 (1.19) | 1.22 (0.88) | 1.18 (0.86) | 1.63 (1.18) | 7.26 (5.26) | 0.58 (0.42) | |
| 3 | 1.67 | 1.67 | 1.57 (0.94) | 1.93 (1.16) | 1.58 (0.95) | 1.62 (0.97) | 2.34 (1.40) | 7.22 (4.32) | 0.84 (0.50) | |
| 4 | 2.77 | 2.77 | 1.84 (0.66) | 2.23 (0.81) | 1.79 (0.65) | 1.88 (0.68) | 2.71 (0.98) | 7.00 (2.53) | 1.30 (0.47) | 7.90 (2.85) |
| 5 | 3.15 | 3.15 | 2.38 (0.76) | 2.92 (0.93) | 2.40 (0.76) | 2.38 (0.76) | 3.26 (1.03) | 9.26 (2.94) | 1.56 (0.50) | |
| 6 | 3.46 | 3.46 | 2.57 (0.74) | 3.10 (0.90) | 2.57 (0.74) | 2.66 (0.77) | 3.57 (1.03) | 9.23 (2.67) | 1.85 (0.53) | |
| 7 | 3.91 | 3.92 | 2.74 (0.70) | 3.24 (0.83) | 2.75 (0.70) | 2.98 (0.76) | 4.20 (1.07) | 9.27 (2.37) | 2.07 (0.53) | |
| 8 | 4.23 | 4.23 | 2.91 (0.69) | 3.42 (0.81) | 2.92 (0.69) | 3.26 (0.77) | 6.22 (1.47) | 9.16 (2.17) | 2.32 (0.55) | 11.95 (2.83) |

What the two machines agree on so far:

- **`MumF1` is faster than xxHash32 at every size, in both shapes, on both architectures, and passes the quality
  checks.** Skylake: 35 to 40% less time in the latency shape, 7 to 36% in the throughput shape. N2: 21 to 34% less in
  the latency shape; level at 1 value and 5 to 35% less from 2 values in the throughput shape. **Sticking so far.**
  The mechanism is multiplies on the critical path. xxHash32's `Combine(a, b)` chains `imul`, add, `rol`, `imul`, add,
  `rol`, `imul` and then `MixFinal`'s two multiplies and three xor-shifts: five multiplies and about 22 cycles deep on
  Intel, six multiplies in all. `MumF1` packs both values into one word and runs one `mulx`/`imul` pair and one
  `imul`: about 10 cycles deep, three multiplies. At 8 values xxHash32 executes 18 multiplies, `MumF1` five.
- **`NH` is about as fast as `MumF1` in the latency shape** (31 to 41% less than xxHash32 on Skylake, 17 to 29% on N2)
  and uneven in the throughput shape on Skylake (29% slower at 1 value, level at 7). Its attraction is that it needs no
  128-bit product. **Open: kept for the 32-bit run.**
- **`MumW2` passes quality but gives half the gain**, and loses in the throughput shape at 1 to 3 values on N2 and at
  1 value on Skylake: its second multiply-fold costs more than `MumF1`'s plain multiply. **Superseded by `MumF1`.**
- **xxHash64 loses** to xxHash32 almost everywhere (up to 57% slower), for the reasons Future notes §2.1 lists.
  **Did not stick.**
- **Vectorizing xxHash32's lanes loses badly**: 1.2 to 1.7 times the scalar time on Skylake, 2 to 2.9 times on N2.
  The values have to cross from general registers into a vector and back, and the lane's dependency chain then runs
  through a vector multiply (`vpmulld`, 10 cycles on Intel against 3 for `imul`; 4 against 2 on N2). **Did not stick.**
- **AES: faster than xxHash32 on Skylake in the throughput shape (28 to 61% less from 2 values), not in the latency
  shape at 1 value, and 1.3 to 6.9 times slower on N2**, where moving four values into a vector register and the
  result back out costs more than the rounds save. It would also need a second algorithm where AES instructions are
  missing. **Did not stick for `Combine`.**
- **`Crc` is the ceiling, not a candidate** (§3.5): 2 to 3 times faster than xxHash32, and `MumF1` already gets most of
  the way there.

### 3.7 `Add` in a loop

*In progress: tables to follow from payload `p4`.*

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

**.NET 11.0.1, Xeon E5-2673 v4 (Broadwell), payload `p3`:**

| Bytes | Sys | Copy | Main | Locals | LocalsT | V128 | Xxh3 | Wy | WyB | WyL | WyK | Aes |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 4 | 12.59 | 9.18 (0.73) | 9.61 (0.76) | 10.20 (0.81) | 10.07 (0.80) | 9.68 (0.77) | 12.39 (0.98) | 15.88 (1.26) | 13.58 (1.08) | 14.47 (1.15) | 15.05 (1.20) | 15.39 (1.22) |
| 8 | 17.53 | 12.07 (0.69) | 12.26 (0.70) | 12.20 (0.70) | 11.78 (0.67) | 11.96 (0.68) | 12.17 (0.69) | 14.70 (0.84) | 12.95 (0.74) | 14.54 (0.83) | 15.40 (0.88) | 14.45 (0.82) |
| 15 | 40.20 | 23.92 (0.60) | 27.86 (0.69) | 25.05 (0.62) | 21.04 (0.52) | 24.35 (0.61) | 12.07 (0.30) | 16.88 (0.42) | 13.33 (0.33) | 15.02 (0.37) | 14.58 (0.36) | 14.82 (0.37) |
| 16 | 14.83 | 16.14 (1.09) | 15.68 (1.06) | 15.42 (1.04) | 15.81 (1.07) | 26.80 (1.81) | 13.66 (0.92) | 14.66 (0.99) | 13.15 (0.89) | 14.60 (0.98) | 14.58 (0.98) | 12.73 (0.86) |
| 24 | 21.28 | 19.85 (0.93) | 20.61 (0.97) | 21.32 (1.00) | 20.70 (0.97) | 31.32 (1.47) | 14.42 (0.68) | 14.98 (0.70) | 13.20 (0.62) | 16.73 (0.79) | 14.93 (0.70) | 13.93 (0.65) |
| 32 | 20.32 | 19.74 (0.97) | 20.98 (1.03) | 19.25 (0.95) | 19.63 (0.97) | 32.72 (1.61) | 14.30 (0.70) | 15.27 (0.75) | 14.28 (0.70) | 15.17 (0.75) | 18.42 (0.91) | 14.02 (0.69) |
| 64 | 28.99 | 28.30 (0.98) | 31.52 (1.09) | 27.86 (0.96) | 26.81 (0.92) | 45.44 (1.57) | 17.55 (0.61) | 18.05 (0.62) | 16.05 (0.55) | 17.60 (0.61) | 17.76 (0.61) | 15.61 (0.54) |
| 128 | 48.32 | 46.01 (0.95) | 52.48 (1.09) | 42.96 (0.89) | 43.16 (0.89) | 70.83 (1.47) | 25.63 (0.53) | 25.12 (0.52) | 24.38 (0.50) | 25.44 (0.53) | 27.90 (0.58) | 19.04 (0.39) |
| 256 | 88.42 | 83.20 (0.94) | 96.60 (1.09) | 73.98 (0.84) | 78.17 (0.88) | 121.4 (1.37) | 55.12 (0.62) | 36.15 (0.41) | 39.06 (0.44) | 35.45 (0.40) | 34.35 (0.39) | 23.76 (0.27) |
| 1024 | 320.4 | 299.6 (0.93) | 347.7 (1.09) | 257.9 (0.80) | 259.4 (0.81) | 423.0 (1.32) | 94.53 (0.30) | 115.0 (0.36) | 112.4 (0.35) | 115.8 (0.36) | 87.53 (0.27) | 75.31 (0.24) |
| 4096 | 1,229 | 1,144 (0.93) | 1,215 (0.99) | 926.6 (0.75) | 935.2 (0.76) | 1,667 (1.36) | 264.3 (0.22) | 447.0 (0.36) | 412.7 (0.34) | 434.4 (0.35) | 308.0 (0.25) | 216.7 (0.18) |

Read so far (one machine; Skylake and N2 to follow):

- **Holding the lanes in locals takes 16 to 25% off from 256 bytes up, with identical hash values** (`Locals`:
  0.84 at 256 bytes, 0.80 at 1,024, 0.75 at 4,096). It removes the store-to-load forward from each lane's chain
  (§3.3). This is a four-line change to `AddBytes`. **Sticking: the smallest change in this section that pays.**
- **Vectorizing the lanes loses**: 1.3 to 1.8 times the scalar time from 16 bytes up. Per 16 bytes the vector lane is
  add, rotate, `vpmulld` in series, about 13 cycles on Intel against 5 for the scalar lane, and the four scalar lanes
  already run in parallel. The result rests on Intel's `vpmulld` (two multiplier uops, 10 cycles); AMD's is faster
  and was not measured. **Did not stick.**
- **A function built for bytes is 3 to 5 times faster on long inputs and 1.4 to 3 times faster from 15 to 256 bytes.**
  `Xxh3`: 0.22 at 4,096 bytes, 0.30 at 1,024, 0.61 at 64, 0.30 at 15. The wyhash shape, which is plain 64-bit scalar
  code: 0.25 to 0.36 from 1,024 bytes. AES rounds: 0.18 to 0.27 from 256 bytes. The contract allows a different
  function here (§3.1). At 4 bytes they are level or up to 26% slower than `Sys`, so a real change would keep the
  current path for the shortest spans. **Sticking as a finding; which function, and the short-span threshold, are
  open.**
- **The last 1 to 3 bytes each cost a whole `Add`.** 15 bytes take 24 to 40 ns where 16 take 15. Packing them into
  one value (`LocalsT`) takes 16% off at 15 bytes against `Locals`; the byte functions take 60 to 70% off.
- **The real type is slower than its own source below 16 bytes**: `Sys` 12.6, 17.5 and 40.2 ns at 4, 8 and 15 bytes
  against 9.6, 12.3 and 27.9 for `Main`, the same source compiled in the probe. From 16 bytes they agree. The same gap
  appeared on .NET 10 and on Skylake in the earlier runs. **Unresolved**: a diagnostic run is recording how the
  runtime compiles `HashCode.AddBytes` and its calls to the private `Add(int)` on the node.
- **.NET 11's rewrite of `AddBytes` did not make it faster, and may have cost a little.** The .NET 10 source (`Copy`)
  is 5 to 7% faster than `Sys` from 128 to 4,096 bytes here, and was 11 to 13% faster on Skylake in an earlier
  unwarmed run. Inside the noise band on one machine; **unresolved until the Skylake repeat**.

### 3.9 JIT and runtime candidates

Places where .NET 11.0.1 produces worse machine code than the C# deserves, found while reading the variants'
disassembly. Each has a minimal method in `Probe\JitRepro.cs`; `Probe.dll --jit` with `DOTNET_TieredCompilation=0`
and `DOTNET_JitDisasm=*JitRepro:*` prints them. Only what .NET 11 still does is listed; one line of history is at the
end. *Measurements of the minimal methods are in progress (payload `p4`, class `JitRepro`).*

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

Upstream: [dotnet/runtime#139004](https://github.com/dotnet/runtime/pull/139004) ("JIT: Unspill stack-arriving
loop-header live-ins", open against `main` when this was written, contributing to
[#114561](https://github.com/dotnet/runtime/issues/114561)) describes this shape: a variable that enters the loop on
the stack "starts every iteration on the stack", so the header reloads it and the back edges store it. Its example is
`String.GetNonRandomizedHashCode`; it does not mention `mul` or `mulx`. Whether it fixes these two forms is not known
until it is applied: the two methods above are ready-made tests for it. Confidence that the behaviour is real on
.NET 11.0.1: high (disassembly above, and the 32 to 41% measured on the byte hash). Confidence that it is unfixed on
`main`: moderate, since that pull request was still open.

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
operator when the operands are independent. A search of dotnet/runtime found no issue for it. Confidence that it is
real on .NET 11.0.1: high (disassembly). Its cost is being measured.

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
ARM64 the JIT's constant CSE is on, by the issue below (ARM64 disassembly not yet taken here). On x64 it is off by
default and `DOTNET_JitConstCSE=3` turns it
on in a release runtime: with it, the constants of the `MumW2` loop move to the loop's pre-header. Upstream:
[dotnet/runtime#92170](https://github.com/dotnet/runtime/issues/92170) is open on the subject (constants marked for
CSE that never become candidates, "CSE ... disables constant hoisting except on arm64"), and a draft that enabled a
shared-constant form on x64, [#129941](https://github.com/dotnet/runtime/pull/129941), was closed unmerged. Known and
unfixed; what is missing upstream is a measurement, which the run with `DOTNET_JitConstCSE=3` will give.

#### 3.9.4 History: fixed in .NET 11

`Math.BigMul(ulong, ulong, out ulong)` on .NET 8 and .NET 10 x64 emitted `mulx` and then passed the low half through
the stack (`lea r11, [rsp+0x28]; mulx r9, rbx, r9; mov [r11], rbx; mov r11, [rsp+0x28]`). .NET 11 emits one
`mul rdx:rax` with both halves in registers. Not a candidate.

## 4. JIT lab

Patches to the .NET 11 JIT, and to CoreLib, tried against the problems the other sections turn up: a candidate is
checked against .NET 12 first, patched if `main` does not already fix it, built, and measured on a runtime that differs
from its baseline only by the patch. The runtime clone and the harness are outside the repository, in
`D:\repos\deep-equals`; repository-side repros are on branch `jit-lab`.

*No findings recorded yet.*
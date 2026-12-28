# Future notes

For whoever works on this next, person or agent: what is worth doing, what was already tried and rejected, and what to
know before measuring or changing anything. [Implementation](Implementation.md) states what the generator emits today;
this file holds only what it does not do, and why.

- [1. Start here](#1-start-here)
- [2. Open work](#2-open-work)
- [3. Tried and rejected](#3-tried-and-rejected)
- [4. Constraints that look like oversights](#4-constraints-that-look-like-oversights)
- [5. Compiler, runtime and package behaviour](#5-compiler-runtime-and-package-behaviour)
- [6. Changes that belong in dotnet/runtime](#6-changes-that-belong-in-dotnetruntime)
- [7. Measuring](#7-measuring)
- [8. Testing and tooling](#8-testing-and-tooling)

## 1. Start here

**The aim.** A generated comparer is at least as fast as hand-written equality and hashing. A ratio above 1 is an open
problem, not an accepted cost, unless §4 says why it is a floor.

**Where generated code still trails**, generated time over hand-written, December 2026. Every scenario of the downstream
suite above 1.15 on some runtime is here, except `Equals` of `Point3`, whose 3 ns are at the harness's floor:

| Scenario | .NET 11 | .NET 10 | .NET 8 | .NET 10 ARM64 | .NET 10 x86 | .NET Fx 4.8 | See |
|---|---|---|---|---|---|---|---|
| `Equals`: Payload (values behind `object`) | 1.49 | 1.34 | 1.36 | 1.50 | – | 1.42 | 2.1 |
| `Equals`: tree under `Graph` | 6.7 | 5.7 | 6.7 | 5.7 | – | 14.3 | 4 |
| `Equals`: tree under `Path` | 2.9 | 2.7 | 2.6 | 3.2 | – | 6.2 | 4 |
| `Equals`: tree under `Tree` | 1.2 | 1.3 | 1.4 | 1.5 | – | 1.8 | 4 |
| `Equals`: `record struct Money` | 0.75 | 0.55 | 0.47 | 2.4 | – | 0.45 | 6 |
| Hash: tree under `Tree` | 3.0 | 3.1 | 3.7 | 3.2 | 3.8 | 3.9 | 2.1 |
| Hash: `Dictionary<SkuId, int>` | 2.1 | 1.5 | 2.0 | 2.2 | 1.2 | 1.3 | 4 |
| Hash: `DateTimeOffset[]` | 2.4 | 2.2 | 0.6 | 2.5 | 1.4 | 1.0 | 2.1 |
| Hash: `record struct Money` | 1.6 | 1.5 | 1.2 | 1.8 | 2.5 | 1.7 | 2.1, 6 |
| Hash: Payload | 1.2 | 1.2 | 1.3 | 1.4 | 1.1 | 1.7 | 2.1 |
| Hash: Customer | 1.1 | 1.0 | 1.0 | 1.1 | 1.4 | 0.7 | 2.1 |
| Hash: Order | 1.2 | 1.1 | 1.1 | 1.2 | 1.0 | 0.8 | 2.1 |

.NET 11 ran on a Broadwell Xeon, the other x64 and x86 columns on a Skylake one, ARM64 on a Neoverse N2. Single
`ShortRun`s: within 10% of 1 is unresolved. `Money` on ARM64 is 2.4 ns against 1.0.

**The full record.** The experiments behind this file, with every table, listing and command, are in
`docs/Performance.md` at commit `e2ce34a`, "Performance experiments" (`git show e2ce34a:docs/Performance.md`), beside
the code of the two experimental branches as patches; the commit after it removed the files. "Record 1.16" below is
section 1.16 of it. Read it before repeating an experiment. The longer version of this file from before December 2026,
with the measurements behind §2.2 and §3.4, is `docs/FutureNotes.md` at commit `e48c59e`.

## 2. Open work

### 2.1 Speed of the generated code and the framework

**Stop inlining the wide fold on .NET 11.** `Combine64` is `AggressiveInlining` up to 16 words (`$InlineArity64` in
`eng/Generate-HashCodeCombine.ps1`), which is the .NET 10 optimum. On .NET 11 the called form got faster and the
inlined one did not: 12 `int` (6 words) are 19 to 30% slower inlined, 12 `double` level on Skylake and 25 to 35%
slower on Broadwell, 16 `long` level to 9% faster. Next: a lower limit in the net11.0 asset only, somewhere from 4 to
8 words, judged on both x64 processors and ARM64, where inlining still gained 10 to 15% on .NET 11. Why six multiplies
in line run slower than the same six behind a call is not known (record 5.6).

**Small hashes in 32-bit processes and in the browser's interpreter.** Both lose on small streams for the same reason:
fields are packed into 64-bit words and taken apart again.

- 32-bit .NET 10: `Money` hashes in 28 ns against 15 with a plain xxHash32 over 32-bit words, and Person, Invoice and
  Customer are 4 to 8% behind that form.
- Mono's interpreter inlines a callee only below 30 bytes of IL. The hash core of three `int` is 39 bytes and that of a
  tree node 33; written over 32-bit words they were 29 and 28. Not being inlined costs 1.3 to 2.6 times.

Candidate for both: overloads that take 32-bit words and pack them inside, so the call site stays small and a 32-bit
process never packs. `AggressiveInlining` on small generated cores is the alternative for the interpreter. Either
changes code emitted for every platform, so measure x64 and ARM64 too.

**The multilinear sum on WASI.** WASI takes the 32-bit form (`CombineHalves`), because the exception is
`OperatingSystem.IsBrowser()`. The multilinear sum was the best form there on nearly every shape: under wasmtime with
Mono's interpreter 12 `double` 247 ns against 382, Customer 533 against 649; compiled with NativeAOT-LLVM Customer 50
against 54, 12 `double` level. It needs `OperatingSystem.IsWasi()` beside `IsBrowser()` in `CombineNarrow` (.NET 8 and
later), and a check that both stay constants to the JIT.

**Values behind `object`.** Payload is 1.3 to 1.5 times the hand-written compare on every runtime: about 3.5 ns per
value over a virtual `Equals` on .NET 8 and 10 and 13 ns on .NET Framework. The cycle state, the closure size and the
mode are not involved. On .NET it is the chain of type tests (0.3 ns each on .NET 10, 1.5 on .NET 8) plus the call. On
.NET Framework it is neither the tests nor the map; a hand-written chain of a few cases against the generated 60-case
core would show whether that JIT handles the size of the method badly. On .NET 8 the `Comparer` checks of the
string-keyed dictionary path, a virtual call per side, are a suspect that was not measured.

**The hash of a tree under `Tree`** is 3 to 4 times the hand-written one on every runtime, the largest hash ratio
left. The record says only that the walk dominates it. Profile it first.

**`DateTimeOffset[]` hash**, 2.2 to 2.5 times the hand-written loop on .NET 10 and 11. Each element is one two-word
`Combine64` inside the ordered stream. Feeding the words of all elements to one stream was not tried.

**Lists without a span.**

- `List<T>` on targets without `CollectionsMarshal` (.NET Framework, .NET Core before 5) walks the indexer; only the
  interface paths copy. One `CopyTo` of 1,000 doubles compared in 838 ns against 2,838 there.
- A 16-element `ReadOnlyCollection<double>` compares 8 to 12% slower (3 to 7 ns) than a single-method loop would,
  probably the call to the separate element loop. That split must stay (§4); a cheaper way in is the thing to look for.
- A type that implements only `IReadOnlyList<T>` has no bulk way in: 16 doubles hash in 42 ns against 7 for the array.

**The hash of blocks where XxHash3 has no vector code** (.NET Framework, .NET 6): the framework's own xxHash32 lanes
run over the block's words are faster from about 100 bytes (1,024 bytes: 291 ns against 447 on .NET Framework 4.8, 253
against 405 on .NET 6). A block hash without `System.IO.Hashing` would also serve the netstandard2.1 and net5.0
assets, which hash blocks element by element today (694 to 782 ns), and remove a dependency. It is a dependency
decision as much as a speed one.

**`BlockEquals` on .NET Framework** has a fixed cost of about 20 ns in `System.Memory`: one double compares in 27.6 ns
against 7.5 in a loop, and the block leads only from about 32 doubles. A length test is the obvious fix; not tried.

**`Equals` of one `Matrix4x4`** as bytes, read in place, is 1.6 to 4.4 times faster than sixteen component compares on
every processor and runtime. Not done because it helps only 64-byte aggregates and each use needs a size flag and a
fallback. Through a getter copy it must not be done for smaller structs (§3.2).

**Unordered matching degrades on fingerprint collisions.** 100 keys that share one fingerprint compare in 10.8 µs
against 0.21 with none, because colliding elements fall to a k-by-k matrix of deep comparisons. Candidate: a stateless
pass over that matrix. The fingerprint benchmarks in `StrategyBenchmarks.cs` measure it.

**Never measured:** AMD processors (every x64 conclusion rests on Intel's one multiplier port), the net5.0 asset,
Native AOT outside WebAssembly, and a 32-bit .NET Framework process with less than 50% noise.

### 2.2 The generator

- **A second compilation per keystroke.** The analysis runs on a `MetadataImportOptions.All` view, whose symbols and
  attributes are rebuilt on every edit; `GetDeclaredSymbol` on it alone is about 25 ms. Working on the host's own
  compilation and consulting the All view only for private members of metadata types would remove that, at the cost of
  two symbol universes in one analysis. On a real 640-file context a method-body edit takes 16 ms, an unrelated
  declaration edit 140 to 156 and a cold run 0.7 s.
- **What is left in a cold run** of a synthetic 2,000-class closure (526 ms, 409 MB): the garbage collector, the emitter
  and `ModelBuilder` about 20% each, `IsAssignable`'s interface scans 15%, `Expand` and `SelectMembers` 8%. The graph
  passes are not the cost; that suspicion was checked with a profiler and was wrong.
- **Generated size.** `global::` prefixes are a quarter of the text, indentation 14%, XML documentation 5%. A one-call
  float compare would halve the 1,200 `FloatBits` calls of the downstream models, for more framework code.

### 2.3 Known defects and gaps

- **C# 7.3 on net8.0 and later** fails to compile the generated code for some shapes: `nint`, and
  `Nullable.GetValueRefOrDefaultRef(in …)`. C# 7.3 on .NET Framework is covered by the fixtures; this pairing is not.
- **A collection whose `Count` disagrees with its contents** is not guarded against beyond what `CopyTo` checks itself.
- **Whether a comparison throws or returns false can depend on element order** when unequal elements share a fingerprint
  and one of them exceeds a limit.
- **`Path` and `Tree` are exponential on heavily shared graphs**: eight levels of diamonds take 0.42 µs under `Graph`,
  58 under `Path` and 15 under `Tree`. Documented for users; such data belongs under `Graph`.

### 2.4 Features not built

- Inlining a small struct when any member needs an accessor.
- Canonical collection cases behind a dispatch type for element types that no reached container has.
- `fixed` buffers and `[InlineArray]` structs as spans; multi-dimensional arrays; array types as roots (register a
  type that holds the array).
- `[DeepEqualsInclude]` for computed properties; member ordering by cost; automatic discovery of derived types.
- Bit-block structs from referenced assemblies: Roslyn does not expose their layout (§5).

## 3. Tried and rejected

Each entry says what would reopen it. Without such a reason, do not repeat it.

### 3.1 Hashing

| Idea | Result | Reopen if |
|---|---|---|
| **xxHash64** for the member stream, built once as an option and measured again beside every later candidate | Slower than xxHash32 or level on x64, ARM64 and .NET 11; 12 `int` 18.4 ns against 13.1. A round costs three multiplies, most objects never reach its lanes, and the lanes need four merge rounds | no |
| **xxHash32 over the high and low half of each wide value**, in 64-bit processes | Four multiplies per `double`, where the fold spends one per two. 2 `long` 4.5 ns against 2.0, 12 `double` 23.8 against 13.3; ARM64 2.3 against 0.9 and 9.9 against 6.2. It is the right form in a 32-bit process and is used there | no |
| **One nested hash per wide member**, combined afterwards | `decimal` 5.8 ns against 2.9 for one two-word fold | no |
| **The multiply-fold where 64 × 64 → 128 is not one instruction** (.NET Framework, 32-bit processes, WebAssembly) | Four multiplies per fold. 2 to 4 times slower in a 32-bit .NET 10 process; 2 to 2.8 times slower for two `int` on .NET Framework; behind the multilinear sum on every WebAssembly runtime | WebAssembly gains a wide multiply the runtime uses |
| **The multilinear sum for wide streams** in 64-bit .NET | Two multiplies per word: 1.2 to 2.5 times slower than the fold from six words | no |
| **The multilinear sum over whole 64-bit words**, one multiply each | Broken: with odd secrets, adding 2^63 to two words cancels, so two doubles with both signs flipped collide under every seed | never |
| **A cheaper finish for the multilinear sum** (one xor-shift, one high half) | Broken for entries: two dictionaries that swap two values between two keys collided 26 to 1,566 times in 2^24. XXH3's avalanche collides 0 times for one multiply | never |
| **A fold without a final avalanche** | Fails avalanche (deviation 0.37 to 0.50 where 0.03 is ideal) | never |
| **Raw words in a set's sum** | Broken: `{1, 4}` and `{2, 3}` collide under every seed. The mixing costs 1.6 to 2.6 ns per element and stays | never |
| **The fold for the ordered stream** (`HashSpan`, `Streaming`) | 100 cheap elements 91 to 105 ns against 88; strings level. The element hashes dominate | no |
| **A member stream as bytes through XxHash3** | Three doubles 9.1 ns against 3.3; 16 `long` 25.6 against 17.2 | no |
| **Secrets as `static readonly` constants** | Level on x64 and slower on ARM64 (16 `long` 11.5 ns against 8.7), where a 64-bit constant takes four instructions | the runtime loads such constants (§6) |
| **Calling the stream from three words up in browsers** | Fixes Customer on .NET 10's interpreter (1.2 → 1.0 of the 32-bit form) and gives up most of the gain when compiled ahead of time (0.63 → 0.90) | no |
| **Inlining the string hash below .NET 11** | Two Marvin loops in one method exhaust the .NET 10 inliner's budget part way through the second: two strings 52 ns against 35. Counting strings per stream does not find the cases, because cores are inlined into each other on profile | .NET 10 is dropped |
| **Splitting off the string hash on the netstandard assets** as well | 5 to 10% slower on `string[]`, for nothing: .NET 10 never resolves them | no |

### 3.2 Vectors

Vectors pay for whole blocks of memory, and nowhere else that was tried. The generated code reaches them through
`SequenceEqual` and XxHash3. On the N2 both are worth much less than on x64: a block compare leads a scalar loop by
13% at 64 doubles, and XxHash3 leads xxHash32 by 1.2 to 1.3 times where on x64 it is 3.5 to 4.3.

| Idea | Result | Reopen if |
|---|---|---|
| **The four xxHash32 lanes in one vector** | Slower at every arity and length on Skylake, Broadwell and N2 (8,192 bytes 2,728 ns against 1,874; N2 1,815 against 891). The rounds of a lane depend on each other, so the vector multiply's latency is the limit. A native rotate gains 9 to 12% and still loses | no |
| **Eight lanes** | A different function; 1.2 to 1.3 times faster on x64, slower on ARM64, and XxHash3 beats it | no |
| **A vector queue in `Streaming`** | 3 to 5 times slower | no |
| **Vectors across the entries of a dictionary** | Through a buffer slower everywhere (store forwarding). Built in registers from four enumerator steps: 19 to 28% faster on x64, 76% slower on N2, and slower with string keys | a per-architecture path is acceptable |
| **AES rounds as a block hash** | Faster than XxHash3 below 1 KB (64 bytes 8.5 ns against 18.9) and above it on N2. A new hash function with a hardware requirement and a fallback | someone decides to own a hash function |
| **AES or CRC32 to combine fields** | AES loses on N2 (19.9 ns against 8.0). CRC32 is linear, so collisions can be built without the seed | never for CRC32 |
| **Comparing a small struct as bytes** | In place level below 64 bytes. Through a getter up to four times slower: the copy is written in 16 + 8 bytes and read back in two overlapping 16s, a store-forwarding stall of 7 ns | §6 is fixed upstream |
| **An inlined compare for short blocks** | Never beats the call; a loop wins only below three elements | no |
| **Skipping an equal prefix** (`CommonPrefixLength`) before the element loop | 84 ns against 44 for the plain byte pre-check | no |
| **A masked vector compare of `DateTimeOffset`** | 3 times faster than a loop over `Ticks`, and tied to the type's private layout | no |
| **The byte pre-check for padded structs on ARM64** | 19% slower for a cheap rule; skipped there on purpose | 32-byte vectors |
| **SVE** | 128 bits wide on the N2, 1.5 times slower than NEON's `SequenceEqual`, and its experimental API broke between .NET 10 and 11 | a wider implementation and a stable API |
| **512-bit XxHash3** | No faster on Skylake | newer hardware |

### 3.3 Collections and matching

| Idea | Result | Reopen if |
|---|---|---|
| **A faster sort for unordered matching** | A radix sort is 2 to 5 times faster than `Array.Sort` from 1,000 keys and an AVX-512 quicksort 1.8 times. Both lose to the table that pairs distinct fingerprints without sorting (8 to 14 times faster than the sort at 1,000 and more); the sort now runs only for repeated fingerprints | repeated fingerprints turn out common |
| **Sorting 32-bit keys with separate indexes** | As slow or up to twice as slow as sorting the packed 64-bit keys | no |
| **Copying short lists to compare them** | 16 doubles 182 ns against 77 through the indexer; hence the threshold of 128 elements | no |
| **A `Streaming` loop for reference elements in the browser** | Mono's interpreter pays for a call and a branch on the position per element; `HashSpan` stays there | the interpreter inlines it |
| **A `Streaming` loop for reference elements below .NET 10**, or for elements in their own cycle | Not measured below .NET 10; for a shallow element hash 19% slower on N2 | someone measures .NET 8 |

### 3.4 Shape of the generated code

| Idea | Result | Reopen if |
|---|---|---|
| **`c ? a : b` instead of `if`**, or one folded prelude expression | The same instructions; 0.1% less text | no |
| **Unboxing leaves in place** in the dispatch core | No gain, and each reference takes a frame slot at Tier0: the frame grew from 0x880 to 0xCA0 bytes and a 512-deep chain through `object` overflowed the stack before the depth guard | no |
| **Reading `float` and `double` properties in place** | The same load; on .NET 8 `Point3` lost its inlining (1.38 ns against 0.30) | no |
| **Wide leaf words read in place on .NET 10** | `Money` 0.6 to 1.1 ns slower: there the copy lives in registers. Done for .NET 8 only | no |
| **A dispatch map keyed by type handle on .NET Framework** | 12.6 ns against 9.6 by `Type`: `IntPtr` boxes there | no |
| **Two-space indentation** | 7.9% less text; does not read as C# | no |
| **Merging `EqualsMembers_T` into `Equals_T`** | 0.3% less text | no |
| **Fewer, larger files** | Roslyn's hint-name check is quadratic in files but costs 0.3 ms for 640. One file per type is what lets the IDE reuse unchanged trees | no |

### 3.5 Design

- **A stable hash mode, and comparison by declared type.** Hash values are per process by design; sealing a class is
  how it opts out of dispatch.
- **Options per root.** Every shared core would need two variants.
- **Splitting each guarded core under `Path`** into a guard and a body. One `try`/`finally` everywhere is simpler and
  safe against exceptions.
- **Seeding from `System.Random`** where the cryptographic generator is missing. `Guid.NewGuid()` reads the source that
  seeds the runtime's own string hash there, without a generator in between.

## 4. Constraints that look like oversights

Undoing any of these brings back a defect that was measured or a collision that was built.

- **A process's pointer size is read as `sizeof(nint)`.** It is a constant when the JIT imports the branch.
  `IntPtr.Size` behind a property is folded only after the untaken side was inlined, which uses up the caller's
  inlining budget: a tree node's hash on ARM64 went from 25 to 33 ns.
- **The element loop of a list without a span is its own method.** A method gets one final compilation. In one method
  with the bulk copy, a process that met long lists first compiles the loop without a class profile, and short lists
  then compare 1.9 to 2.4 times slower for the life of the process. The rule is general: a loop that relies on
  devirtualization does not share a method with a fast path that can bypass it.
- **Two large inlinees do not belong in one core**, least of all one that takes a `ref` to the caller's local: when the
  budget runs out inside it, that local lives in memory.
- **The per-entry avalanche stays**, though it is why `Dictionary<SkuId, int>` hashes at 1.2 to 2.2 times two
  multiply-adds. Without it the sum is linear and swapped values collide.
- **Strings keep the runtime's randomized hash**, and seeded Marvin on netstandard2.0. That is part of `Money`'s hash
  ratio on .NET Framework, whose own string hash is not randomized.
- **Cycle tracking costs what it costs**: `Graph` about 19 ns per node, `Path` 2 to 3 times the untracked compare.
  `Tree` is the mode for data that cannot hold cycles. The ninth retained pair leaves `Graph`'s inline buffer, about
  300 ns.
- **Wide members are read in place, at the widths the runtime stores them.** A getter copies the struct through the
  stack, and a load that spans two stores stalls: `Money`'s `Equals` was 3.5 ns through a getter against 0.4 in place.
  The first word of a decimal is therefore two 32-bit reads joined.
- **Not bit blocks:** `bool` (its byte is not normalized), `nint` and `nuint`, `DateTimeOffset` (padding), and
  anything with a custom or default comparer. An `Equals` that uses `==` on a double is false for a NaN against
  itself, so identical bytes do not imply equality there.
- **Raw bits, never a numeric conversion**, in hash words, always inside `unchecked`: a conversion rounds, saturates and
  merges `-0.0` with `0.0`.
- **`MatchingHashDepth` defaults to 4.** 65 chains that differ at the third node share every fingerprint at depth 1 and
  exceed the default collision cap.
- **The matching fingerprint is not the public hash.** It is never observed, so it may look several edges into a cycle.
- **`Tree` bounds its traversal and does not validate.** `Equals(a, a)` is true even when `a` closes a cycle.
- **`MaxDepth` is 512**, and the stack check stays beside it, so a small thread stack ends in an exception and not a
  crash.
- **Brent's detector runs after each node is compared**, so a finite chain that differs early returns false.
- **The framework ships as little as possible.** Generated code calls the base library directly and suppresses the odd
  warning; a wrapper needs a reason.
- **The generator and the framework ship at one version.** A mismatch is `DEQ036`. Capability probes are about the
  target framework, not the package version.

## 5. Compiler, runtime and package behaviour

**Roslyn**

- `Compilation.ClassifyConversion` costs about a thousand times a walk of the type hierarchy. Ask it last.
- `Compilation.IsSymbolAccessibleWithin` scans every reference on each call; `GetAttributes` binds a source symbol's
  attributes on first request per compilation. Answer from the symbol where possible.
- `AddSource` compares each hint name with every earlier one, ignoring case. Names of equal length are the slow case.
- A decimal constant converted straight to a span (`new[] { 1.50m }`) loses its scale. Tests go through locals.
- Metadata structs have no visible layout, and `[StructLayout]` is dropped from `GetAttributes()`. Bit-block structs are
  source-declared only, and checked against `Unsafe.SizeOf<T>()` at run time.
- An alias inside a namespace clashes (CS0576) with a type of that name in the same namespace, and an alias at the top
  of a file with a `global using` alias (CS1537). Hence the underscore names, inside the namespace. Generic types
  cannot be aliased.

**Warnings that cannot be avoided** are suppressed one line each, naming the symbol: an `[Obsolete]` type that the
private cores must name, an `[Obsolete]` member with no `[UnsafeAccessor]` to read it, and `[Experimental]` ids.
Marking a core `[Obsolete]` only moves the warning to its callers. The private implementation is under `#nullable
disable annotations`, because one core serves `List<string>` and `List<string?>`.

**Runtime**

- `Unsafe.BitCast` adds nothing over `BitConverter` for 4 and 8 bytes; `*(uint*)&f` spills the local for the whole
  method.
- Generic `[UnsafeAccessor]` is missing on .NET 8 for a generic declaring type.
- `Math.BigMul` writes its low half through memory on x64 before .NET 11; the framework spells the product as `mulx`
  and a multiply there.
- `RandomNumberGenerator` throws `PlatformNotSupportedException` on WASI in .NET 11 and earlier. dotnet/runtime
  implements it for .NET 12, so the fallback to `Guid.NewGuid()` can go once no older runtime is served.
- An interpreted WebAssembly process runs at one of two speeds, 1.3 to 1.9 times apart, probably by the tier V8 leaves
  the interpreter's loop in. Pin it with `--js-flags=--no-liftoff` or `--liftoff-only`.

**Packages**

- `System.IO.Hashing` is chosen per asset: the newest release that builds without a warning on every runtime the asset
  serves. 11.x would warn on net8.0 and net9.0, 9.x and 10.x on net6.0, and every release on netcoreapp3.x and net5.0.
  It has vector code only in its net7.0 and later builds, and only above 240 bytes.
- FluentAssertions 8 (licence) and xunit.runner.visualstudio 4 (xunit v3) are held back on purpose.

## 6. Changes that belong in dotnet/runtime

Found while measuring, still present on .NET 11.0.1 and on `main` of late December 2026. Nothing has been filed. Each
has a tested branch in the owner's fork of dotnet/runtime, and the comparisons were run on a daily build of .NET 12
with only that change.

| Change | Branch | Effect | State |
|---|---|---|---|
| `HashCode.AddBytes` with its accumulators in locals | `pr/hashcode-addbytes-locals` | half the time from 16 bytes on ARM64, 0.75 from 256 bytes on Broadwell; about 1 ns slower at 16 bytes on x64 | ready |
| Report RAX and RDX as killed by `BigMul` and `DivRem` | `pr/lsra-bigmul-divrem-kills` | a sum of `Math.BigMul` 2.6 times faster, `UInt128` multiply 1.5 to 1.7, `BigInteger` up to 18% | ready |
| Fold null checks when fields of two objects are read in place | `pr/fold-null-check-past-null-check` | removes one load per object | ready; ask first |
| Fold the constant offset of `Unsafe.Add` at import | `pr/unsafe-add-constant-offset` | `Money.Equals` 1.8 times faster on ARM64 | **not alone**: `Dictionary<Guid, int>` writes are 1.6 to 2 times slower on x64 |
| Leave structs read only through their address unpromoted | `pr/promote-address-only-structs` | removes that loss for decimals; slows other code by up to 10% | needs a better condition |
| Recognize a vector rotate written as two shifts | `pr/vector-rotate-idiom` | 10 to 27% on such loops | ask whether an API is preferred |
| Share 64-bit constants inside loops on x64 | `pr/cse-large-constants-x64` | 2.8 times on a minimal loop, small and two-sided elsewhere | wait for upstream PR 137826 |
| Keep live variables out of EDX across `mulx` | `pr/lsra-mulx-fixed-rdx` | 1.85 times on a single chain | wait for upstream PR 128787 |

If the `Unsafe.Add` and promotion changes both ship, reading a wide member by value becomes the cheaper form, and the
in-place rule of §4 should be measured again.

**Looked at and dropped:** keeping balanced addition trees (4% faster over loads, 12% slower over products); loading
ARM64 constants from memory (32% on a hash with ten constants, but upstream tried it and dropped it); a vectorized
`Array.Sort` (real, and far too large for a first change); copying a getter's struct before an unrolled
`SequenceEqual` (real, and needs the unrolling moved to an earlier phase); a faster mixer for `System.HashCode` (the
multilinear sum takes 0.5 to 0.7 of the time in 64-bit processes and changes every hash value).

The harness that builds a JIT and compares two of them is described in record 4.2. `downstream/tools/DeepEquals.JitLab`
drives the generated comparers under such a JIT, untimed: `check` for correctness, `spin` for listings at the final tier.

## 7. Measuring

**Ground rules**

- Do not time on a machine in use: a busy workstation drifted 20 to 40% between launches.
- Compare only inside one run on one machine, and run the baseline before and after the candidate. Two runs of the same
  build were up to 37% apart on a Broadwell node and 24% on a Skylake one. ARM64 repeats within 1 to 3%.
- Use Skylake or newer, Broadwell and ARM64 before changing a form for all of them. Several results change sign between
  processors or between .NET 10 and 11.
- Measure latency as well as throughput for hashes: a benchmark that hashes independent objects lets them overlap, and a
  dictionary lookup does not.
- Run the downstream suite before believing a probe. Two forms that won in isolation lost inside generated code.

**What produces false results**

- **Profile order.** One benchmark class warms one profile, and a method is finally compiled once. Give a method whose
  inlining is the subject a class or a process of its own.
- **Code placement on Skylake.** The same loop runs up to 60% slower at an unlucky address, consistently within a
  process. A difference of 20% on a small loop is not evidence there, even when it repeats. Check that the machine
  code differs.
- **Data alignment on Broadwell.** Two arrays on different sides of a 32-byte boundary give a vector loop two speeds.
- **`int?[]` equality on .NET Framework** reads 4.4 or 6.9 µs in any build.
- **An AnyCPU .NET Framework program runs as x64.** Set the 32-bit-required flag to measure x86.
- **BenchmarkDotNet shortens scenario names** to the first and last five characters and the length: `Dicti(...) x100
  [26]` is `Dictionary<SkuId,int> x100` and `[31]` is `Dictionary<string,decimal> x100`.

**Hash quality** has to be tested before speed, over the process's real secrets: avalanche on random and counter
inputs, collisions in 2^20 structured inputs, and whether the sum of two entry hashes survives swapping their values,
with keys one bit apart, over 2^24 trials. The last one rejects forms that pass the others.

## 8. Testing and tooling

- Tests that assert two values hash differently use fixed seeds; tests that assert equal values hash equal run over
  many.
- `RawBitsTests` checks the storage-bits rule on the semantic model, since a textual scan is fooled by comments.
- The generator test host always enables nullable, so it covers C# 9 and later; the fixtures cover C# 7.3 on .NET
  Framework and .NET Core 2.2, and C# 8 on .NET Core 3.1.
- `downstream/.packages` caches by version. After repacking at an unchanged version, delete its `deepequals.*` folders
  or the old packages are used. `artifacts/package/release` must hold one version, or the smoke suite fails.
- The Mono smoke test needs `C:\Program Files\Mono\bin` on `PATH`, and the WASI one `wasmtime` and the
  `wasi-experimental` workload; each skips otherwise. A browser test failing with
  `STATUS_INVALID_IMAGE_FORMAT` means a damaged Chromium: `playwright.ps1 install --force chromium-headless-shell`.
- **Profiling the generator:** a console project that builds a closure with `CSharpCompilation.Create` and runs
  `CSharpGeneratorDriver` over it several times, under `dotnet-trace collect --providers
  Microsoft-DotNETCore-SampleProfiler`, then `dotnet-trace report <trace> topN -n 40 --inclusive`. Time in
  `Thread.PollGCWorker` is the garbage collector. dotTrace's `ConsoleProfiler.exe` agreed on every hotspot.
- **The generator benchmark stops at 2,000 classes:** 4,000 pass the closure cap and time a `DEQ018` refusal.
- **Reading JIT decisions:** `DOTNET_JitDisasm=<method>` on a release runtime gives the listing,
  `DOTNET_JitDisasmSummary` the tiers, and the runtime's `MethodJitInliningFailed` event the reason a call was not
  inlined.

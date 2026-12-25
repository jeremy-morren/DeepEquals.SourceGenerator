// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using DeepEquals.Downstream;
using DeepEquals.SourceGeneration;

namespace DeepEquals.Benchmarks
{
    /// <summary>A struct with four bytes of padding: not a bit block, though equal values usually share their bytes.</summary>
    public struct Reading
    {
        public int Sensor;
        public long Value;
    }

    /// <summary>Sequences whose elements are not the plain bit blocks of the shared scenarios.</summary>
    public sealed class Sequences
    {
        public int?[] Maybe { get; set; }
        public DateTimeOffset[] Stamps { get; set; }
        public Reading[] Readings { get; set; }
        public IReadOnlyList<double> ReadOnly { get; set; }
        public string[] Names { get; set; }
#if NETCOREAPP
        public System.Numerics.Vector3[] Vectors { get; set; }
        public System.Numerics.Matrix4x4[] Matrices { get; set; }
#endif
    }

    [GenerateDeepEquals(typeof(Sequences))]
    public partial class SequenceContext : DeepEqualsContextBase
    {
    }

    /// <summary>
    /// The generated comparer against the element loop a developer would write, for the sequence shapes the shared
    /// scenarios do not hold. Same shape as <see cref="EqualityBenchmarks"/>: the ratio reads generated over hand-written.
    /// </summary>
    [Config(typeof(InProcessConfig))]
    [MemoryDiagnoser]
    [CategoriesColumn]
    [GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory, BenchmarkLogicalGroupRule.ByParams)]
    public class SequenceBenchmarks
    {
        private static Scenario Sequence<T>(string name, Func<T[]> build, IEqualityComparer<T[]> generated)
        {
            T[] a = build(), b = build();
            return new Scenario(name,
                () => generated.Equals(a, b),
                () => BuiltIn.SequenceEquals(a, b),
                () => generated.GetHashCode(a),
                () => BuiltIn.SequenceHash(a),
                () => generated.GetHashCode(b));
        }

        public static IEnumerable<Scenario> Cases()
        {
            var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
            yield return Sequence("int?[] x1000", () => Enumerable.Range(0, 1000).Select(i => i % 5 == 0 ? (int?)null : i).ToArray(), SequenceContext.ArrayOfNullableOfInt32);
            yield return Sequence("DateTimeOffset[] x1000", () => Enumerable.Range(0, 1000).Select(i => new DateTimeOffset(start.AddMinutes(i), TimeSpan.FromHours(i % 12))).ToArray(), SequenceContext.ArrayOfDateTimeOffset);
            yield return Sequence("Reading[] x1000", () => Enumerable.Range(0, 1000).Select(i => new Reading { Sensor = i, Value = i * 3L }).ToArray(), SequenceContext.ArrayOfReading);
            yield return Sequence("string[] x100", () => Enumerable.Range(0, 100).Select(i => "item-" + i).ToArray(), SequenceContext.ArrayOfString);
#if NETCOREAPP
            yield return Sequence("Vector3[] x1000", () => Enumerable.Range(0, 1000).Select(i => new System.Numerics.Vector3(i, i + 0.5f, i * 3f)).ToArray(), SequenceContext.ArrayOfVector3);
            yield return Sequence("Matrix4x4[] x100", () => Enumerable.Range(0, 100).Select(i => new System.Numerics.Matrix4x4(i, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, i * 2f)).ToArray(), SequenceContext.ArrayOfMatrix4x4);
#endif

            foreach (var count in new[] { 16, 1000 })
            {
                IReadOnlyList<double> a = new ReadOnlyCollection<double>(Data.Doubles(21, count).ToList());
                IReadOnlyList<double> b = new ReadOnlyCollection<double>(Data.Doubles(21, count).ToList());
                yield return new Scenario("ReadOnlyCollection<double> x" + count,
                    () => SequenceContext.IReadOnlyListOfDouble.Equals(a, b),
                    () => BuiltIn.SequenceEquals(a, b),
                    () => SequenceContext.IReadOnlyListOfDouble.GetHashCode(a),
                    () => BuiltIn.SequenceHash(a),
                    () => SequenceContext.IReadOnlyListOfDouble.GetHashCode(b));
            }
        }

        [Benchmark(Baseline = true), BenchmarkCategory("Equals"), ArgumentsSource(nameof(Cases))]
        public bool BuiltIn_Equals(Scenario scenario) => scenario.BuiltInEquals();

        [Benchmark, BenchmarkCategory("Equals"), ArgumentsSource(nameof(Cases))]
        public bool Generated_Equals(Scenario scenario) => scenario.GeneratedEquals();

        [Benchmark(Baseline = true), BenchmarkCategory("GetHashCode"), ArgumentsSource(nameof(Cases))]
        public int BuiltIn_GetHashCode(Scenario scenario) => scenario.BuiltInHash();

        [Benchmark, BenchmarkCategory("GetHashCode"), ArgumentsSource(nameof(Cases))]
        public int Generated_GetHashCode(Scenario scenario) => scenario.GeneratedHash();
    }
}

// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace DeepEquals.Smoke.Tests;

/// <summary>
/// WebAssembly outside a browser, under wasmtime. .NET 11 has no cryptographic random generator there, so every hash
/// seed takes the fallback, which no other platform reaches: without it the first use of any comparer throws.
/// </summary>
[Trait("Category", "Wasi")]
public sealed class WasiTests
{
    private readonly ITestOutputHelper _output;

    public WasiTests(ITestOutputHelper output) => _output = output;

    private static string Project => SmokePaths.Consumer("Wasi");

    private static string Bundle =>
        Path.Combine(Project, "bin", SmokePaths.Configuration, "net11.0", "wasi-wasm", "AppBundle");

    [Fact]
    public void The_published_application_runs_the_comparers_under_wasmtime()
    {
        var wasmtime = FindWasmtime();
        var missing = wasmtime is null ? "wasmtime is not on PATH"
            : !HasWorkload() ? "the wasi-experimental workload is not installed"
            : null;

        if (missing is not null)
        {
            // As for Mono: a developer may lack the tools, but CI sets SMOKE_REQUIRE_WASI, so there it fails.
            Environment.GetEnvironmentVariable("SMOKE_REQUIRE_WASI").Should().BeNullOrEmpty(
                "SMOKE_REQUIRE_WASI is set, but {0}", missing);

            _output.WriteLine($"{missing}; skipping");
            return;
        }

        var publish = Dotnet.Publish(_output, Project);
        publish.ExitCode.Should().Be(0, "the WASI consumer must publish");

        // The bundle's own run-wasmtime.sh omits -S http, without which the runtime's HTTP imports do not resolve.
        var run = Dotnet.RunExecutable(
            _output, wasmtime!, Bundle, ["run", "--dir", ".", "-S", "http", "dotnet.wasm", "Wasi"]);

        run.Output.Should().Contain("OK ", "the assertions must pass under wasmtime");
        run.Output.Should().Contain("pointer=32-bit", "WASI is a 32-bit target");
        run.ExitCode.Should().Be(0);
    }

    private bool HasWorkload() =>
        Dotnet.Run(_output, "workload list").Lines.Any(line => line.StartsWith("wasi-experimental ", StringComparison.Ordinal));

    private static string? FindWasmtime()
    {
        var name = OperatingSystem.IsWindows() ? "wasmtime.exe" : "wasmtime";
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);
    }
}

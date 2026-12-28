// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using DeepEquals.Downstream;

namespace DeepEquals.JitLab
{
    /// <summary>Runs the shared scenarios untimed; the project file says what for.</summary>
    public static class Program
    {
        private const string Usage = @"DeepEquals.JitLab <command> [-filter <text>]

  check          every scenario once; exit code 1 if a result is wrong
  spin [rounds]  2,000 calls per scenario and round (default 30), with pauses, so tiered code reaches its final tier
  list           the names of the scenarios

  -filter <text> only the scenarios whose name contains the text";

        private const int SpinCalls = 2000;

        public static int Main(string[] args)
        {
            var filter = string.Empty;
            var at = Array.IndexOf(args, "-filter");
            if (at >= 0)
            {
                if (at + 1 == args.Length) return Fail("-filter needs a text");
                filter = args[at + 1];
                args = args.Where((_, i) => i != at && i != at + 1).ToArray();
            }

            var scenarios = Scenarios.All().Where(s => s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (scenarios.Length == 0) return Fail($"no scenario contains '{filter}'");

            switch (args)
            {
                case ["check"]:
                    return Run(scenarios, rounds: 1, calls: 1);
                case ["spin"]:
                    return Run(scenarios, rounds: 30, SpinCalls);
                case ["spin", var text] when int.TryParse(text, out var rounds) && rounds > 0:
                    return Run(scenarios, rounds, SpinCalls);
                case ["list"]:
                    foreach (var scenario in scenarios) Console.WriteLine(scenario.Name);
                    return 0;
                default:
                    return Fail(null);
            }
        }

        private static int Fail(string error)
        {
            if (error is not null) Console.Error.WriteLine(error + Environment.NewLine);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        private static int Run(Scenario[] scenarios, int rounds, int calls)
        {
            Console.WriteLine($"runtime={RuntimeInformation.FrameworkDescription} arch={RuntimeInformation.ProcessArchitecture}");

            var failures = 0;
            for (var round = 0; round < rounds; round++)
            {
                foreach (var scenario in scenarios)
                {
                    for (var call = 0; call < calls; call++)
                    {
                        // The operands are equal by construction, so both equalities are true and the generated hashes agree.
                        var ok = scenario.GeneratedEquals() && scenario.BuiltInEquals()
                            && scenario.GeneratedHash() == scenario.GeneratedHashOfOther();
                        GC.KeepAlive(scenario.BuiltInHash());

                        if (!ok && ++failures <= 20)
                            Console.WriteLine($"FAILED: {scenario.Name} (round {round}, call {call})");
                    }
                }

                // Lets background tier-up compilation land between rounds.
                if (rounds > 1) Thread.Sleep(100);
            }

            Console.WriteLine($"{scenarios.Length} scenarios, {rounds} round(s): {(failures == 0 ? "ok" : failures + " failures")}");
            return failures == 0 ? 0 : 1;
        }
    }
}

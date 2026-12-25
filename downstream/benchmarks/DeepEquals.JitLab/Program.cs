// Copyright 2026 The DeepEquals source generator project contributors. All rights reserved.
// Source code is available at https://github.com/jeremy-morren/DeepEquals.SourceGenerator
// Use of this source code is governed by the MIT License as found in the LICENSE.txt file

using System;
using System.Runtime.InteropServices;
using System.Threading;
using DeepEquals.Downstream;

namespace DeepEquals.JitLab
{
    /// <summary>Runs the shared scenarios untimed; see the project file.</summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            Console.WriteLine($"runtime={RuntimeInformation.FrameworkDescription} arch={RuntimeInformation.ProcessArchitecture}");
            string mode = args.Length > 0 ? args[0] : "check";
            int rounds = mode == "spin" ? (args.Length > 1 ? int.Parse(args[1]) : 30) : 1;
            int callsPerRound = mode == "spin" ? 2000 : 1;

            var scenarios = Scenarios.All();
            int failures = 0;
            for (int round = 0; round < rounds; round++)
            {
                foreach (var scenario in scenarios)
                {
                    for (int call = 0; call < callsPerRound; call++)
                    {
                        // Every scenario's operands are equal by construction, so both equalities are true and the
                        // generated hashes of the two operands agree. The values themselves are seeded per process.
                        bool ok = scenario.GeneratedEquals() && scenario.BuiltInEquals()
                            && scenario.GeneratedHash() == scenario.GeneratedHashOfOther();
                        GC.KeepAlive(scenario.BuiltInHash());
                        if (!ok)
                        {
                            failures++;
                            if (failures < 20) Console.WriteLine($"FAILED: {scenario.Name} (round {round}, call {call})");
                        }
                    }
                }

                // Lets background tier-up compilation land between rounds.
                if (mode == "spin") Thread.Sleep(100);
            }

            Console.WriteLine($"{scenarios.Length} scenarios, {rounds} round(s): {(failures == 0 ? "ok" : failures + " failures")}");
            return failures == 0 ? 0 : 1;
        }
    }
}

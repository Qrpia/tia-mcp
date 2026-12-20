using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Siemens.Simatic.Simulation.Runtime;
using TiaMcp.Tia;

namespace TiaMcp.Sim
{
    /// <summary>
    /// Drives FB_TestRunner (PLC unit tests) in a simulator. Interface of the runner's instance DB:
    ///   bRunTests  BOOL  start request (set here; the runner may reset it when it is done)
    ///   iPassed    INT   passed tests
    ///   iFailed    INT   failed tests
    ///   bAllPassed BOOL  every test passed
    ///   statResults      per-test results (structure/array), read back in full
    /// Called inside PlcSimService.Locked.
    /// </summary>
    public static class TestRunner
    {
        private const string StartMember = "bRunTests";

        public static string Run(string instance, string? runner, TimeSpan timeout)
        {
            var sim = PlcSimService.RequireOn(instance);
            if (sim.OperatingState != EOperatingState.Run)
                throw new ToolException($"Instance '{instance}' is in {sim.OperatingState}. Switch it to RUN (sim_set_mode) first.");

            var db = ResolveRunner(instance, runner);
            var start = $"{db}.{StartMember}";
            int passedBefore = ReadInt(instance, $"{db}.iPassed"), failedBefore = ReadInt(instance, $"{db}.iFailed");

            // A rising edge: make sure the start bit is FALSE for at least one cycle first.
            PlcSimService.WriteBool(instance, start, false);
            System.Threading.Thread.Sleep(200);
            var t0 = DateTime.UtcNow;
            PlcSimService.WriteBool(instance, start, true);

            // Done when the runner resets bRunTests, or when the counters have moved and then stayed put for a while.
            var lastSum = -1;
            var stableSince = DateTime.UtcNow;
            var resetSeen = false;
            var finished = PlcSimService.WaitUntil(() =>
            {
                if (!ReadBool(instance, start))
                {
                    resetSeen = true;
                    return true;
                }
                var sum = ReadInt(instance, $"{db}.iPassed") + ReadInt(instance, $"{db}.iFailed");
                if (sum != lastSum)
                {
                    lastSum = sum;
                    stableSince = DateTime.UtcNow;
                    return false;
                }
                return sum > 0 && DateTime.UtcNow - stableSince > TimeSpan.FromSeconds(2);
            }, timeout, TimeSpan.FromMilliseconds(100));
            var elapsed = DateTime.UtcNow - t0;

            var sb = new StringBuilder();
            var passed = ReadInt(instance, $"{db}.iPassed");
            var failed = ReadInt(instance, $"{db}.iFailed");
            var allPassed = TryBool(instance, $"{db}.bAllPassed");
            var verdict = !finished ? "TIMEOUT" : failed > 0 || allPassed == false ? "FAILED" : "PASSED";
            sb.AppendLine($"Tests {verdict}: passed {passed}, failed {failed}" +
                          (allPassed.HasValue ? $", bAllPassed {(allPassed.Value ? "TRUE" : "FALSE")}" : "") +
                          $" ({elapsed.TotalSeconds:0.0}s, runner {db}).");
            if (!finished)
                sb.AppendLine($"The runner did not finish within {timeout.TotalSeconds:0}s (bRunTests still TRUE, counters still changing or zero). " +
                              $"Before the start: passed {passedBefore}, failed {failedBefore}.");
            else if (!resetSeen)
                sb.AppendLine("Note: the runner kept bRunTests TRUE; finish was detected from the counters. bRunTests is now reset to FALSE.");
            if (!resetSeen)
                PlcSimService.WriteBool(instance, start, false);

            sb.AppendLine();
            sb.AppendLine("statResults:");
            sb.Append(PlcSimService.ReadTags(instance, new[] { $"{db}.statResults" }));
            return sb.ToString().TrimEnd();
        }

        /// <summary>The runner DB: the one given, or the only DB that has a bRunTests member.</summary>
        private static string ResolveRunner(string instance, string? runner)
        {
            if (!string.IsNullOrWhiteSpace(runner))
            {
                var name = runner!.Trim();
                if (PlcSimService.TryRead(instance, $"{name}.{StartMember}") == null)
                    throw new ToolException($"'{name}.{StartMember}' not found in '{instance}'. Pass the instance DB of FB_TestRunner " +
                                            "(see sim_list_tags with filter 'bRunTests').");
                return name;
            }
            var hits = PlcSimService.FindTags(instance, "." + StartMember)
                .Select(n => n.Substring(0, n.Length - StartMember.Length - 1))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (hits.Count == 1)
                return hits[0];
            if (hits.Count == 0)
                throw new ToolException($"No '{StartMember}' found in '{instance}'. Is the test program downloaded and the runner DB " +
                                        "visible (not 'accessible from HMI' = false)?");
            throw new ToolException($"More than one runner: {string.Join(", ", hits)}. Pass runner.");
        }

        private static int ReadInt(string instance, string tag)
        {
            var v = PlcSimService.TryRead(instance, tag)
                    ?? throw new ToolException($"'{tag}' not found in '{instance}'.");
            switch (v.Type)
            {
                case EPrimitiveDataType.Int16: return v.Int16;
                case EPrimitiveDataType.Int32: return v.Int32;
                case EPrimitiveDataType.Int8: return v.Int8;
                case EPrimitiveDataType.UInt8: return v.UInt8;
                case EPrimitiveDataType.UInt16: return v.UInt16;
                case EPrimitiveDataType.UInt32: return (int)v.UInt32;
                case EPrimitiveDataType.Int64: return (int)v.Int64;
                default: throw new ToolException($"'{tag}' is {v.Type}, expected an integer.");
            }
        }

        private static bool ReadBool(string instance, string tag) =>
            TryBool(instance, tag) ?? throw new ToolException($"BOOL '{tag}' not found in '{instance}'.");

        private static bool? TryBool(string instance, string tag)
        {
            var v = PlcSimService.TryRead(instance, tag);
            return v.HasValue && v.Value.Type == EPrimitiveDataType.Bool ? v.Value.Bool : (bool?)null;
        }
    }
}

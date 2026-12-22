using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Siemens.Simatic.Simulation.Runtime;
using TiaMcp.Tia;

namespace TiaMcp.Sim
{
    /// <summary>
    /// Drives the PLC unit tests (FB_TestRunner) in a simulator. The test DB (e.g. DB_Test_SimCylinder) has:
    ///   bRunTests   BOOL  start request, rising edge
    ///   bFinished   BOOL  the run is complete
    ///   bAllPassed  BOOL, iPassed / iFailed INT
    ///   statRunner.statResults[1..n] { iStatus, iFailStep, sMsg }, statRunner.iCaseCount, statRunner.sInfo
    /// Members are found by name anywhere below the DB, so the runner may sit at the top level or in statRunner.
    /// Without bFinished the end is detected from bRunTests going back to FALSE or the counters standing still.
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
            var finishedTag = Member(instance, db, "bFinished");
            var runningTag = Member(instance, db, "bRunning");
            var passedTag = Member(instance, db, "iPassed") ?? throw new ToolException($"{db} has no iPassed.");
            var failedTag = Member(instance, db, "iFailed") ?? throw new ToolException($"{db} has no iFailed.");

            // Rising edge: FALSE for a few cycles, then TRUE.
            PlcSimService.WriteBool(instance, start, false);
            System.Threading.Thread.Sleep(300);
            var t0 = DateTime.UtcNow;
            PlcSimService.WriteBool(instance, start, true);

            bool finished;
            var note = "";
            if (finishedTag != null)
            {
                // bFinished may still be TRUE from the previous run: wait to see the new run start, then end.
                var sawStart = false;
                Func<bool> poll = () =>
                {
                    var done = ReadBool(instance, finishedTag);
                    var running = runningTag != null && ReadBool(instance, runningTag);
                    if (!done || running)
                        sawStart = true;
                    return sawStart && done && !running;
                };
                finished = PlcSimService.WaitUntil(() => poll() || (!sawStart && DateTime.UtcNow - t0 > TimeSpan.FromSeconds(3)),
                                                   timeout, TimeSpan.FromMilliseconds(50));
                if (!sawStart)
                {
                    // Runners that test once per start-up ignore bRunTests after the first run: restart the CPU.
                    PlcSimService.WriteBool(instance, start, false);
                    sim.Stop(30000);
                    sim.Run(30000);
                    note = "The runner ignored bRunTests (it runs once per start-up), so the CPU was restarted STOP -> RUN.";
                    var left = timeout - (DateTime.UtcNow - t0);
                    finished = PlcSimService.WaitUntil(poll, left > TimeSpan.Zero ? left : TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50));
                    if (!sawStart)
                        note += " The start of a new run was still not seen; the results may be from the previous run.";
                }
            }
            else
            {
                var lastSum = -1;
                var stableSince = DateTime.UtcNow;
                finished = PlcSimService.WaitUntil(() =>
                {
                    if (!ReadBool(instance, start))
                        return true;
                    var sum = ReadInt(instance, passedTag) + ReadInt(instance, failedTag);
                    if (sum != lastSum)
                    {
                        lastSum = sum;
                        stableSince = DateTime.UtcNow;
                        return false;
                    }
                    return sum > 0 && DateTime.UtcNow - stableSince > TimeSpan.FromSeconds(2);
                }, timeout, TimeSpan.FromMilliseconds(100));
            }
            var elapsed = DateTime.UtcNow - t0;
            PlcSimService.WriteBool(instance, start, false);

            var passed = ReadInt(instance, passedTag);
            var failed = ReadInt(instance, failedTag);
            var allTag = Member(instance, db, "bAllPassed");
            bool? allPassed = allTag != null ? ReadBool(instance, allTag) : (bool?)null;
            var verdict = !finished ? "TIMEOUT" : failed > 0 || allPassed == false ? "FAILED" : "PASSED";

            var sb = new StringBuilder();
            sb.AppendLine($"Tests {verdict}: passed {passed}, failed {failed}" +
                          (allPassed.HasValue ? $", bAllPassed {(allPassed.Value ? "TRUE" : "FALSE")}" : "") +
                          $" ({elapsed.TotalSeconds:0.0}s, {db}).");
            if (!finished)
                sb.AppendLine($"The runner did not finish within {timeout.TotalSeconds:0}s.");
            if (note.Length > 0)
                sb.AppendLine(note);
            var info = Member(instance, db, "sInfo");
            if (info != null)
                sb.AppendLine("sInfo: " + PlcSimService.TryReadText(instance, info));

            sb.AppendLine();
            sb.Append(Results(instance, db));
            return sb.ToString().TrimEnd();
        }

        /// <summary>One line per test case: statResults[i] {iStatus, iFailStep, sMsg}, limited to iCaseCount.</summary>
        private static string Results(string instance, string db)
        {
            var first = PlcSimService.FindTags(instance, ".statResults[1].iStatus")
                .FirstOrDefault(n => n.StartsWith(db + ".", StringComparison.OrdinalIgnoreCase));
            if (first == null)
            {
                var whole = Member(instance, db, "statResults");
                return whole == null ? "No statResults found." : "statResults:" + Environment.NewLine + PlcSimService.ReadTags(instance, new[] { whole });
            }
            var basePath = first.Substring(0, first.Length - "[1].iStatus".Length);
            var countTag = Member(instance, db, "iCaseCount");
            var count = countTag != null ? ReadInt(instance, countTag) : 0;
            var sb = new StringBuilder();
            sb.AppendLine($"Cases ({basePath}, iCaseCount {(countTag != null ? count.ToString() : "?")}):");
            var max = count > 0 ? count : 50;
            for (var i = 1; i <= max; i++)
            {
                var status = PlcSimService.TryReadText(instance, $"{basePath}[{i}].iStatus");
                if (status == null)
                    break;
                var step = PlcSimService.TryReadText(instance, $"{basePath}[{i}].iFailStep") ?? "?";
                var msg = PlcSimService.TryReadText(instance, $"{basePath}[{i}].sMsg") ?? "";
                if (count == 0 && status == "0" && (msg == "''" || msg.Length == 0))
                    continue;
                sb.AppendLine($"  #{i}: iStatus {status}, iFailStep {step}, sMsg {msg}");
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>The runner DB: the one given, or the only DB with a top-level bRunTests member.</summary>
        private static string ResolveRunner(string instance, string? runner)
        {
            if (!string.IsNullOrWhiteSpace(runner))
            {
                var name = runner!.Trim().Replace("\"", "");
                if (PlcSimService.TryRead(instance, $"{name}.{StartMember}") == null)
                    throw new ToolException($"'{name}.{StartMember}' not found in '{instance}'. Pass the test DB " +
                                            "(see sim_list_tags with filter 'bRunTests').");
                return name;
            }
            var hits = PlcSimService.FindTags(instance, "." + StartMember)
                .Select(n => n.Substring(0, n.Length - StartMember.Length - 1))
                .Where(n => n.IndexOf('.') < 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (hits.Count == 1)
                return hits[0];
            if (hits.Count == 0)
                throw new ToolException($"No DB with '{StartMember}' found in '{instance}'. Is the test program downloaded and the DB " +
                                        "accessible from HMI/OPC UA?");
            throw new ToolException($"More than one test DB: {string.Join(", ", hits)}. Pass runner.");
        }

        /// <summary>Full name of a member anywhere below the DB, the shallowest one first; null when absent.</summary>
        private static string? Member(string instance, string db, string member) =>
            PlcSimService.FindTags(instance, "." + member)
                .Where(n => n.StartsWith(db + ".", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n.Count(c => c == '.'))
                .FirstOrDefault();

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

        private static bool ReadBool(string instance, string tag)
        {
            var v = PlcSimService.TryRead(instance, tag);
            if (!v.HasValue || v.Value.Type != EPrimitiveDataType.Bool)
                throw new ToolException($"BOOL '{tag}' not found in '{instance}'.");
            return v.Value.Bool;
        }
    }
}

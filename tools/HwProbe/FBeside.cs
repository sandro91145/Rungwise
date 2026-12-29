using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Safety;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

/// <summary>
/// The facts for the reviewer's question in backlog item 26: does a standard module plugged beside fail-safe ones change anything of the safety side?
/// Reads every F module (all attributes), the addresses of every module and the offline signature of every safety block: before, with the module, and after
/// it was taken out again. Only in a _Test project, compiles nothing, never saves.
/// </summary>
static class FBesideProbe
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(int pid)
    {
        using (var portal = TiaPortal.GetProcesses().First(p => p.Id == pid).Attach())
        {
            var project = portal.Projects.First();
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            var watch = Stopwatch.StartNew();
            var devices = Probe.Devices(project).ToList();
            var stations = devices.Select(d => (device: d, items: All(d.DeviceItems).ToList())).ToList();
            var safe = stations.SelectMany(s => s.items.Where(IsF).Select(i => (s.device, item: i))).ToList();
            var plc = stations.SelectMany(s => s.items).Where(i => i.Classification.ToString().Contains("CPU")).Select(i => i.GetService<SoftwareContainer>()?.Software as PlcSoftware).First(p => p != null);
            var cpu = stations.SelectMany(s => s.items).First(i => i.Classification.ToString().Contains("CPU"));
            var blocks = Blocks(plc.BlockGroup).Where(b => b.ProgrammingLanguage.ToString().StartsWith("F_")).ToList();
            Console.WriteLine("stations " + stations.Count + ", F items " + safe.Count + ", safety blocks " + blocks.Count + ", found in " + (int)watch.Elapsed.TotalSeconds + " s");

            Dictionary<string, string> Read()
            {
                var clock = Stopwatch.StartNew();
                var all = new Dictionary<string, string>();
                void Put(string key, string value) { while (all.ContainsKey(key)) key += "'"; all[key] = value; }
                int attributes = 0, signatures = 0, failed = 0;
                foreach (var (device, item) in safe)
                    foreach (var info in item.GetAttributeInfos())
                    {
                        string value;
                        try { value = Convert.ToString(item.GetAttribute(info.Name)); attributes++; } catch (Exception e) { value = "<" + e.GetType().Name + ">"; }
                        Put("attribute " + device.Name + "/" + item.Name + "@" + item.PositionNumber + "." + info.Name, value);
                    }
                foreach (var (device, items) in stations)
                    foreach (var item in items)
                        foreach (var a in item.Addresses) Put("address " + device.Name + "/" + item.Name + "@" + item.PositionNumber + " " + a.IoType, a.StartAddress + "+" + a.Length);
                foreach (var block in blocks)
                {
                    string value;
                    try
                    {
                        var provider = block.GetService<SafetySignatureProvider>();
                        value = provider == null ? "(none)" : string.Join(",", provider.Signatures.Select(s => s.Type + "=" + s.Value));
                        if (provider != null) signatures++;
                    }
                    catch (Exception e) { value = "<" + e.GetType().Name + ">"; failed++; }
                    Put("signature " + block.Name, value);
                    Put("block " + block.Name, block.IsConsistent + " " + block.ModifiedDate.Ticks + " " + block.CompileDate.Ticks);
                }
                try
                {
                    var admin = cpu.GetService<SafetyAdministration>();
                    if (admin != null) foreach (var info in admin.GetAttributeInfos()) Put("safety administration." + info.Name, Convert.ToString(admin.GetAttribute(info.Name)));
                }
                catch (Exception e) { Put("safety administration", "<" + e.GetType().Name + ">"); }
                Console.WriteLine("  read " + attributes + " attributes, " + all.Keys.Count(k => k.StartsWith("address ")) + " addresses, " + signatures + " signatures (" + failed + " failed), " + (int)clock.Elapsed.TotalSeconds + " s");
                return all;
            }

            void Compare(string when, Dictionary<string, string> old, Dictionary<string, string> now)
            {
                var differ = old.Keys.Union(now.Keys).Where(k => (old.TryGetValue(k, out var a) ? a : null) != (now.TryGetValue(k, out var b) ? b : null)).ToList();
                Console.WriteLine("  " + when + ": " + differ.Count + " differences in " + old.Count + " values");
                foreach (var k in differ.Take(20)) Console.WriteLine("    " + k + ": " + (old.TryGetValue(k, out var a) ? a : "(not there)") + " -> " + (now.TryGetValue(k, out var b) ? b : "(gone)"));
            }

            var before = Read();
            Compare("read twice, nothing done", before, Read());

            // one station of each kind of head that has an F module, or the F-CPU itself
            var done = new HashSet<string>();
            foreach (var (device, items) in stations)
            {
                if (!items.Any(i => IsF(i) || i == cpu)) continue;
                var head = items.FirstOrDefault(i => i.Classification.ToString().Contains("CPU") || i.Classification.ToString().Contains("HM"));
                if (head == null || head.TypeIdentifier == null || !head.TypeIdentifier.StartsWith("OrderNumber:") || done.Contains(head.TypeIdentifier)) continue;
                var rack = device.DeviceItems.First();
                var server = device.DeviceItems.Where(i => (i.TypeIdentifier ?? "").Replace(" ", "").Contains("6ES7193-6PA")).Select(i => (int?)i.PositionNumber).FirstOrDefault();
                (string type, int slot) at = (null, 0);
                foreach (var type in new[] { "OrderNumber:6ES7 521-1BH00-0AB0/V2.1", "OrderNumber:6ES7 131-6BF01-0BA0/V0.0" })
                {
                    var slot = rack.GetPlugLocations().Select(l => l.PositionNumber).Where(n => n > 0).OrderBy(n => server.HasValue && n > server ? 1 : 0).ThenBy(n => n).FirstOrDefault(n => rack.CanPlugNew(type, "ZZ_Beside", n));
                    if (slot > 0) { at = (type, slot); break; }
                }
                if (at.type == null) continue;
                done.Add(head.TypeIdentifier);
                Console.WriteLine("\n=== head " + head.TypeIdentifier + ", " + items.Count(IsF) + " F items in the station; " + at.type + " in slot " + at.slot + (server.HasValue && at.slot > server ? " (behind the server module)" : ""));
                DeviceItem plugged = null;
                try
                {
                    plugged = rack.PlugNew(at.type, "ZZ_Beside", at.slot);
                    Console.WriteLine("  plugged; its addresses: " + string.Join(", ", All(plugged.DeviceItems).Concat(new[] { plugged }).SelectMany(i => i.Addresses).Select(a => a.IoType + " " + a.StartAddress + "+" + a.Length)));
                    Compare("with the module", before, Read());
                }
                catch (Exception e) { Console.WriteLine("  failed: " + e.GetType().Name + ": " + e.Message); }
                finally { plugged?.Delete(); }
                Compare("after taking it out", before, Read());
            }
            Console.WriteLine("\nproject modified: " + project.IsModified + " (never saved here); " + (int)watch.Elapsed.TotalSeconds + " s in all");
        }
        return 0;
    }

    static bool IsF(DeviceItem item)
    {
        foreach (var name in new[] { "Failsafe_FDestinationAddress", "Failsafe_FSourceAddress", "Failsafe_FSIL" })
            try { item.GetAttribute(name); return true; } catch (EngineeringNotSupportedException) { }
        return false;
    }

    static IEnumerable<DeviceItem> All(DeviceItemComposition items)
    {
        foreach (var item in items) { yield return item; foreach (var below in All(item.DeviceItems)) yield return below; }
    }

    static IEnumerable<PlcBlock> Blocks(PlcBlockGroup group)
    {
        foreach (var block in group.Blocks) yield return block;
        foreach (var below in group.Groups) foreach (var block in Blocks(below)) yield return block;
    }
}

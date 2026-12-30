using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Safety;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

/// <summary>
/// The facts for the reviewer's question in backlog item 26: does a standard module plugged beside fail-safe ones change anything of the safety side?
/// Reads every F module (all attributes), the addresses of every module and the offline signature of every safety block: before, with the module, and after
/// it was taken out again. Only in a _Test project, never saves. Without "compile" nothing is compiled; with it (step 1b, only allowed in this probe) hardware and
/// software of the F-CPU, safety program included, are compiled before and after, and the compiled states are compared.
/// </summary>
static class FBesideProbe
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(int pid, bool compile, bool io = false)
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
            List<PlcBlock> SafetyBlocks() => Blocks(plc.BlockGroup).Where(b => b.ProgrammingLanguage.ToString().StartsWith("F_")).ToList();     // compiling makes some of them anew
            var blocks = SafetyBlocks();
            Console.WriteLine("stations " + stations.Count + ", F items " + safe.Count + ", safety blocks " + blocks.Count + ", found in " + (int)watch.Elapsed.TotalSeconds + " s");

            Dictionary<string, string> Read()
            {
                var clock = Stopwatch.StartNew();
                var all = new Dictionary<string, string>();
                void Put(string key, string value) { while (all.ContainsKey(key)) key += "'"; all[key] = value; }
                int attributes = 0, signatures = 0, failed = 0;
                blocks = SafetyBlocks();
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
                    Put("consistent " + block.Name, block.IsConsistent.ToString());
                    Put("dates " + block.Name, block.ModifiedDate.Ticks + " " + block.CompileDate.Ticks);
                }
                try
                {
                    var admin = cpu.GetService<SafetyAdministration>();
                    if (admin != null) foreach (var info in admin.GetAttributeInfos()) Put("safety administration." + info.Name, Convert.ToString(admin.GetAttribute(info.Name)));
                }
                catch (Exception e) { Put("safety administration", "<" + e.GetType().Name + ">"); }
                Console.WriteLine("  read " + attributes + " attributes, " + all.Keys.Count(k => k.StartsWith("address ")) + " addresses, " + signatures + " signatures (" + failed + " failed), " + all.Count(v => v.Key.StartsWith("consistent ") && v.Value != "True") + " blocks not consistent, " + (int)clock.Elapsed.TotalSeconds + " s");
                return all;
            }

            void Compare(string when, Dictionary<string, string> old, Dictionary<string, string> now)
            {
                var differ = old.Keys.Union(now.Keys).Where(k => (old.TryGetValue(k, out var a) ? a : null) != (now.TryGetValue(k, out var b) ? b : null)).ToList();
                var dates = differ.Count(k => k.StartsWith("dates "));                     // compiling writes them, they are no safety value
                if (compile) differ.RemoveAll(k => k.StartsWith("dates "));
                Console.WriteLine("  " + when + ": " + differ.Count + " differences in " + old.Count + " values" + (compile ? " (and " + dates + " blocks with other dates)" : ""));
                foreach (var k in differ.Take(20)) Console.WriteLine("    " + k + ": " + (old.TryGetValue(k, out var a) ? a : "(not there)") + " -> " + (now.TryGetValue(k, out var b) ? b : "(gone)"));
            }

            void Compile(string when)
            {
                foreach (var (what, service) in new[] { ("hardware", stations.First(s => s.items.Contains(cpu)).device.GetService<ICompilable>()), ("software", plc.GetService<ICompilable>()) })
                {
                    var clock = Stopwatch.StartNew();
                    if (service == null) throw new InvalidOperationException("The " + what + " cannot be compiled.");
                    var result = service.Compile();
                    var lines = new List<string>();
                    void Walk(IEnumerable<CompilerResultMessage> messages)
                    {
                        foreach (var m in messages) { if (m.State == CompilerResultState.Error || m.State == CompilerResultState.Warning) lines.Add(m.State + " | " + m.Path + " | " + m.Description); Walk(m.Messages); }
                    }
                    Walk(result.Messages);
                    Console.WriteLine("  compiled the " + what + ", " + when + ": " + result.State + ", errors " + result.ErrorCount + ", warnings " + result.WarningCount + ", " + (int)clock.Elapsed.TotalSeconds + " s");
                    foreach (var l in lines.Where(l => l.StartsWith("Error") || l.IndexOf("ZZ_Beside", StringComparison.Ordinal) >= 0).Take(12)) Console.WriteLine("      " + l);
                }
            }

            var before = Read();
            if (compile)
            {
                var safety = cpu.GetService<SafetyAdministration>() ?? throw new InvalidOperationException("The CPU shows no safety administration.");
                Console.WriteLine("  safety password set: " + safety.IsSafetyOfflineProgramPasswordSet + ", logged on: " + safety.IsLoggedOnToSafetyOfflineProgram);
                if (safety.IsSafetyOfflineProgramPasswordSet && !safety.IsLoggedOnToSafetyOfflineProgram) throw new InvalidOperationException("Stopped before compiling: the safety program has a password and nobody is logged on.");
                var opened = before;
                Compile("without the module");
                before = Read();
                Compare("what the first compiling changed", opened, before);
                Compile("without the module, again");
                Compare("compiled twice, nothing done", before, Read());
            }
            else Compare("read twice, nothing done", before, Read());

            if (io)
            {
                WithDevice(project, cpu, when => { Compile(when); Compare(when, before, Read()); });
                Console.WriteLine("\nproject modified: " + project.IsModified + " (never saved here); " + (int)watch.Elapsed.TotalSeconds + " s in all");
                return 0;
            }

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
                // between the last module and the server module, as a person does it: the server module goes one slot on
                DeviceItem closing = null;
                if (compile && server is int end)
                {
                    const string type = "OrderNumber:6ES7 131-6BF01-0BA0/V0.0";
                    closing = device.DeviceItems.First(i => i.PositionNumber == end);
                    if (!rack.CanPlugMove(closing, end + 1)) { Console.WriteLine("\n" + head.TypeIdentifier + ": the server module cannot go to slot " + (end + 1) + ", next station"); continue; }
                    closing = rack.PlugMove(closing, end + 1);
                    if (rack.CanPlugNew(type, "ZZ_Beside", end)) at = (type, end);
                    else { Console.WriteLine("\n" + head.TypeIdentifier + ": slot " + end + " takes no module, next station"); rack.PlugMove(closing, end); continue; }
                }
                if (at.type == null) continue;
                done.Add(head.TypeIdentifier);
                Console.WriteLine("\n=== head " + head.TypeIdentifier + ", " + items.Count(IsF) + " F items in the station; " + at.type + " in slot " + at.slot + (server.HasValue && at.slot > server ? " (behind the server module)" : closing != null ? " (the server module went from " + at.slot + " to " + (at.slot + 1) + ")" : ""));
                DeviceItem plugged = null;
                try
                {
                    plugged = rack.PlugNew(at.type, "ZZ_Beside", at.slot);
                    Console.WriteLine("  plugged; its addresses: " + string.Join(", ", All(plugged.DeviceItems).Concat(new[] { plugged }).SelectMany(i => i.Addresses).Select(a => a.IoType + " " + a.StartAddress + "+" + a.Length)));
                    if (compile) Compile("with the module");
                    Compare("with the module", before, Read());
                }
                catch (Exception e) { Console.WriteLine("  failed: " + e.GetType().Name + ": " + e.Message); }
                finally { plugged?.Delete(); if (closing != null) rack.PlugMove(closing, at.slot); }
                if (compile) Compile("after taking it out");
                Compare("after taking it out", before, Read());
            }
            Console.WriteLine("\nproject modified: " + project.IsModified + " (never saved here); " + (int)watch.Elapsed.TotalSeconds + " s in all");
        }
        return 0;
    }

    /// <summary>
    /// "fbeside io" (step 3, allowed by the owner for the test only, 2026-12-30): a new standard ET 200SP goes into the F-CPU's IO system, out of it, and away again.
    /// </summary>
    static void WithDevice(Project project, DeviceItem cpu, Action<string> look)
    {
        var controller = All(cpu.DeviceItems).Select(i => i.GetService<NetworkInterface>()).Where(n => n != null)
            .Select(n => (net: n, system: n.IoControllers.Select(c => c.IoSystem).FirstOrDefault(s => s != null))).FirstOrDefault(n => n.system != null);
        if (controller.system == null) throw new InvalidOperationException("The F-CPU has no IO system.");
        var subnet = controller.net.Nodes.First().ConnectedSubnet ?? throw new InvalidOperationException("The F-CPU is in no subnet.");
        Console.WriteLine("\n=== a new standard ET 200SP and the F-CPU's IO system (" + controller.system.ConnectedIoDevices.Count + " devices in it)");
        Device device = null;
        try
        {
            device = NewStation(project);
            var net = All(device.DeviceItems).Select(i => i.GetService<NetworkInterface>()).First(n => n != null && n.IoConnectors.Count > 0);
            net.Nodes.First().ConnectToSubnet(subnet);
            net.IoConnectors.First().ConnectToIoSystem(controller.system);
            Console.WriteLine("  in; address " + net.Nodes.First().GetAttribute("Address") + ", device number " + net.IoConnectors.First().GetAttribute("PnDeviceNumber") + ", I/O " +
                string.Join(", ", All(device.DeviceItems).SelectMany(i => i.Addresses).Select(a => a.IoType + " " + a.StartAddress + "+" + a.Length)) + "; now " + controller.system.ConnectedIoDevices.Count + " devices");
            look("with the device in the IO system");
            net.IoConnectors.First().DisconnectFromIoSystem();
            net.Nodes.First().DisconnectFromSubnet();
            Console.WriteLine("  out; now " + controller.system.ConnectedIoDevices.Count + " devices");
            look("with the device out of it");
        }
        finally { device?.Delete(); }
        look("with the device deleted");
    }

    /// <summary>"fbeside station": only the new standard ET 200SP, in no subnet and no IO system, for a try of the bridge's own tool. Never saved here.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Station(int pid)
    {
        using (var portal = TiaPortal.GetProcesses().First(p => p.Id == pid).Attach())
        {
            var project = portal.Projects.First();
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            Console.WriteLine("added " + NewStation(project).Name + "; not saved");
        }
        return 0;
    }

    static Device NewStation(Project project)
    {
        var device = project.Devices.CreateWithItem("OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "ZZ_Beside_Io", "ZZ_Beside_Io");
        var rack = device.DeviceItems.First();
        foreach (var (type, name, slot) in new[] { ("OrderNumber:6ES7 131-6BH01-0BA0/V0.0", "ZZ_Beside_DI", 1), ("OrderNumber:6ES7 132-6BH01-0BA0/V0.0", "ZZ_Beside_DQ", 2), ("OrderNumber:6ES7 193-6PA00-0AA0/V1.1", "ZZ_Beside_End", 3) })
            if (rack.CanPlugNew(type, name, slot)) rack.PlugNew(type, name, slot); else Console.WriteLine("  does not fit: " + type);
        if (All(device.DeviceItems).Any(IsF)) throw new InvalidOperationException("The new device has a fail-safe item.");
        return device;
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

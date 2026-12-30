using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

// HwProbe <pid>   reads the hardware of the project open in TIA Portal V20 process <pid> (path must contain "_Test") and
//                 times, over all device items, the ways the bridge can tell F modules (Safety.IsFModule) and PLC software
//                 (TiaSession.DiscoverPlcs) apart. Changes nothing.
// HwProbe <pid> plcs   only the search for the PLCs, device by device: the kinds of devices, what each step costs, and whether the
//                 items' Classification (CPU) finds the same PLCs. In a new process each time, or the second way is the warm one.
// HwProbe <pid> show [devices per kind]   what the project answers about hardware: per kind of device the first ones (default 1) with every item, all
//                 its attributes (w = writable), addresses, network interface, nodes, ports and IO systems. For tia_list_hardware and tia_list_ports.
// HwProbe <pid> plug    for tia_add_module (backlog item 26): what the hardware catalogue finds, which slots are free, what CanPlugNew and
//                 PlugNew answer, which addresses a module gets, and whether Delete brings everything back. The only one that changes the
//                 project: it adds two stations of its own (ZZ_Plug_...), takes them out again and never saves. No fail-safe module is plugged.
// HwProbe <pid> undo V20|V21   for tia_add_module: in a ZZ_ scratch project, compiles the first station, plugs a standard module, compiles, takes it
//                 out again and compiles; says whether the station is as before. Never saves.
// HwProbe <pid> kinds   for finding the PLC faster (backlog item 30): in an empty ZZ_ scratch project, adds one station of each kind of PLC, says whether its Classification
//                 (CPU) and its PLC software agree, and takes the stations out again. Never saves.
// HwProbe <pid> kinds|plcs V20|V21   the same two on V21 too, fail-safe entries left out; "plcs" reads only and says whether both ways find the same PLCs.
// HwProbe <pid> limits <order number, _ for a space> ...   how much %M, %I and %Q a CPU has (backlog item 31): in an empty ZZ_ scratch project, one station after the other, tags on both
//                 sides of each possible border, a block for each tag, and what the compiler says. Never saves.
// HwProbe <pid> coupler V20|V21   for the safety guard (bug 167): in an empty ZZ_ scratch project, adds a PN/PN coupler with two normal and two PROFIsafe modules, shows all their
//                 attributes, and takes it out again. No F-CPU, no fail-safe module. Never saves.
// HwProbe <pid> hwcompile V20|V21 <station, | for a space>   for item 26: compiles the hardware of one station in a _Test project and shows what the compiler says. Never saves.
// HwProbe <pid> iosystem V20|V21   for item 26, step 3: in an empty ZZ_ project, a device into an IO system, out, to another controller, and what comes back. Never saves. With "keep" it only sets up two controllers with
//                 an IO system of the same name and three devices, and leaves them there, unsaved, to try tia_set_io_system on.
//                 "links" (item 40): an ET 200eco PN IO-Link block and an ET 200SP with an IO-Link master, left there unsaved for the Ports tab.
//                 "signals" is the same for item 44: one device at each controller, both with the same addresses, tags there on both PLCs, and cables between the devices.
//                 "gsd" (item 50) adds to "signals" two field blocks and two CPX terminals, one with fibre ports, in the first PLC's IO system.
// HwProbe <pid> portset V20|V21   for item 26, step 4: in an empty ZZ_ project, every value of every port setting and the partner port; what else changes, what comes back. Never saves.
// HwProbe <pid> changes V20|V21 <folder>   for item 55 (tia_hardware_changes): in an empty ZZ_ project, stations of its own and one hardware change after the other, each when the bridge has
//                 saved the state before as <n>.json in the folder. Takes its stations out again. No fail-safe module. Never saves.
// HwProbe <pid> names V20|V21   for item 26, step 2: in an empty ZZ_ scratch project, writes PROFINET names, IP addresses and masks (good, taken and wrong ones) to stations of
//                 its own, alone, in a subnet and in an IO system; says what else changed and whether writing the old value back brings everything back. Never saves.
// HwProbe <pid> find <regex>   as show, for the first device of each kind of head that has a part whose name, type or identifier fits (backlog item 40: IO-Link masters),
//                 and how many there are of each. Reads only.
// HwProbe <pid> iolink [keep]   for item 40 (keep: leaves its stations in the unsaved project, for the bridge to read): in a ZZ_ scratch project, plugs Siemens IO-Link masters into stations of its own, shows them, takes them out again. Never saves.
// HwProbe <pid> fbeside   for item 26: in a _Test project with an F-CPU, does a standard module beside F modules change their addresses, attributes or the safety blocks' signatures? Takes it out again, never saves.
// HwProbe <pid> fbeside io   for item 26, step 3 (the owner allows the test, 2026-12-30): the same with compiling, for a new standard device that goes into the F-CPU's IO system and out again.
// HwProbe <pid> fbeside station   only that new standard device, loose and not saved, for a try of tia_set_io_system.
// HwProbe <pid> fbeside compile   for item 26, step 1b: the same with hardware and software (safety program included) compiled before and after; an ET 200SP gets the module in front of its
//                 server module. Stops when the safety program has a password and nobody is logged on. Never saves.
// HwProbe <pid> cables   for bug 171: every port's medium, cable and signal delay, counted, with and without a partner. Reads only.
// HwProbe <pid> cables <head> [<module> <slot>]   the same for two devices of its own in an empty ZZ_ scratch project: a port alone, with a cable written, connected, apart
//                 again; _ for a space. Takes them out again. Never saves.
static class Program
{
    const string Api = @"C:\Program Files\Siemens\Automation\Portal V20\PublicAPI\V20";

    static int Main(string[] args)
    {
        if (args.Length == 3 && args[1] == "undo" && int.TryParse(args[0], out var own))
        {
            try { return UndoProbe.Run(own, args[2]); }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        }
        if (args.Length == 3 && args[1] == "coupler" && int.TryParse(args[0], out var scratch))
        {
            try { return CouplerProbe.Run(scratch, args[2]); }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        }
        if (args.Length == 4 && args[1] == "hwcompile" && int.TryParse(args[0], out var any))
        {
            try { return UndoProbe.CompileStation(any, args[2], args[3].Replace("|", " ")); }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        }
        if ((args.Length == 3 || args.Length == 4 && (args[3] == "keep" || args[3] == "signals" || args[3] == "links" || args[3] == "gsd")) && args[1] == "iosystem" && int.TryParse(args[0], out var bare))
        {
            try { return NamesProbe.RunIoSystem(bare, args[2], args.Length == 4 ? args[3] : null); }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        }
        if (args.Length == 4 && args[1] == "changes" && int.TryParse(args[0], out var stepwise))
        {
            try { return NamesProbe.RunChanges(stepwise, args[2], args[3]); }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        }
        if (args.Length == 3 && args[1] == "portset" && int.TryParse(args[0], out var plain))
        {
            try { return NamesProbe.RunPorts(plain, args[2]); }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        }
        if (args.Length == 3 && args[1] == "names" && int.TryParse(args[0], out var empty))
        {
            try { return NamesProbe.Run(empty, args[2]); }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        }
        if (args.Length == 3 && (args[1] == "kinds" || args[1] == "plcs") && int.TryParse(args[0], out var either))
        {
            try { return args[1] == "plcs" ? KindsAnyProbe.Plcs(either, args[2]) : KindsAnyProbe.Kinds(either, args[2], WantedKinds.All); }
            catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        }
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            var file = Path.Combine(Api, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        if (args.Length < 1 || !int.TryParse(args[0], out var pid)) { Console.Error.WriteLine("HwProbe <pid> [plcs | plug | kinds | limits <order number> ... | undo V20|V21 | coupler V20|V21 | names V20|V21 | iosystem V20|V21 [keep] | portset V20|V21 | hwcompile V20|V21 <station> | cables [<head> [<module> <slot>]] | find <regex> | iolink [keep] | fbeside [compile|io] | show [devices per kind]]"); return 2; }
        try
        {
            if (args.Length == 3 && args[1] == "find") return Probe.Find(pid, args[2]);
            if (args.Length >= 2 && args[1] == "iolink") return IoLinkMasterProbe.Run(pid, args.Length > 2 && args[2] == "keep");
            if (args.Length == 3 && args[1] == "fbeside" && args[2] == "station") return FBesideProbe.Station(pid);
            if ((args.Length == 2 || args.Length == 3 && (args[2] == "compile" || args[2] == "io")) && args[1] == "fbeside") return FBesideProbe.Run(pid, args.Length == 3, args.Length == 3 && args[2] == "io");
            if (args.Length == 2 && args[1] == "network") return NetworkProbe.Run(pid);
            if (args.Length == 2 && args[1] == "cables") return CablesProbe.Read(pid);
            if (args.Length > 2 && args[1] == "cables") return CablesProbe.Try(pid, args[2].Replace("_", " "), args.Length > 4 ? args[3].Replace("_", " ") : null, args.Length > 4 ? args[4] : null);
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
        try { return args.Length > 1 && args[1] == "show" ? Probe.Show(pid, args.Length > 2 ? int.Parse(args[2]) : 1) : args.Length > 1 && args[1] == "plug" ? PlugProbe.Run(pid) : args.Length > 1 && args[1] == "kinds" ? KindsProbe.Run(pid) : args.Length > 2 && args[1] == "limits" ? LimitsProbe.Run(pid, args.Skip(2).Select(a => a.Replace("_", " ")).ToArray()) : args.Length > 1 ? Probe.Plcs(pid) : Probe.Run(pid); }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
    }
}

static class Probe
{
    static readonly string[] FParameters = { "Failsafe_FDestinationAddress", "Failsafe_FSourceAddress" };

    [MethodImpl(MethodImplOptions.NoInlining)]   // the Siemens types are resolved only after Main installed the resolver
    public static int Run(int pid)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.Id == pid) ?? throw new InvalidOperationException("No TIA Portal V20 process " + pid + ".");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            var watch = Stopwatch.StartNew();
            var devices = Devices(project).ToList();
            var items = new List<(DeviceItem item, int depth, DeviceItem parent)>();
            foreach (var device in devices)
                foreach (var top in device.DeviceItems) Flatten(top, 1, null, items);
            Console.WriteLine(devices.Count + " devices, " + items.Count + " device items (listing them: " + watch.ElapsedMilliseconds + " ms)");

            // 1) F modules: as the bridge does now (all attribute infos and their names), then the F-parameters directly
            var byInfos = Pass("GetAttributeInfos + names", items, i => i.GetAttributeInfos().Any(a => FParameters.Contains(a.Name)));
            var byAttribute = Pass("GetAttribute of the 2 F-parameters", items, i => FParameters.Any(a => { try { return i.GetAttribute(a) != null; } catch { return false; } }));
            var byInfosAgain = Pass("GetAttributeInfos + names, again", items, i => i.GetAttributeInfos().Any(a => FParameters.Contains(a.Name)));
            var differ = Enumerable.Range(0, items.Count).Where(k => byInfos[k] != byAttribute[k] || byInfos[k] != byInfosAgain[k]).ToList();
            Console.WriteLine("F modules: " + byInfos.Count(x => x) + " / " + byAttribute.Count(x => x) + " / " + byInfosAgain.Count(x => x) +
                              (differ.Count == 0 ? ", the same items" : ", DIFFERENT for " + differ.Count + " items, e.g. " + Path(items[differ[0]].item)));

            // 2) PLC software: GetService on every item, as DiscoverPlcs does; where it is found
            var plc = Pass("GetService<SoftwareContainer> on every item", items, i => i.GetService<SoftwareContainer>()?.Software is PlcSoftware);
            for (var k = 0; k < items.Count; k++)
                if (plc[k])
                {
                    var (item, depth, parent) = items[k];
                    Console.WriteLine("PLC software at depth " + depth + ": " + Path(item) + " (parent " + (parent == null ? "the device" : parent.Name) +
                                      ", " + item.DeviceItems.Count + " sub-items, " + item.Addresses.Count + " addresses)");
                }
            var withAddresses = items.Count(x => x.item.Addresses.Count > 0);
            var belowIo = Enumerable.Range(0, items.Count).Count(k => plc[k] && items[k].parent != null && items[k].parent.Addresses.Count > 0);
            Console.WriteLine(withAddresses + " items have I/O addresses; PLC software below an item with addresses: " + belowIo);
            var topOnly = Pass("GetService<SoftwareContainer> on depth 1 and 2 only", items, i => true, k => items[k].depth <= 2
                ? items[k].item.GetService<SoftwareContainer>()?.Software is PlcSoftware : false);
            Console.WriteLine("PLCs found that way: " + topOnly.Count(x => x) + " of " + plc.Count(x => x));
        }
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Plcs(int pid)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.Id == pid) ?? throw new InvalidOperationException("No TIA Portal V20 process " + pid + ".");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            long devicesMs = 0, typeMs = 0, topMs = 0, belowMs = 0, classMs = 0, serviceMs = 0;
            var clock = new Stopwatch();
            T Time<T>(ref long sum, Func<T> step) { clock.Restart(); try { return step(); } finally { sum += clock.ElapsedTicks; } }
            var kinds = new SortedDictionary<string, (int devices, int items, int cpus, int plcs, int plcsNotCpu, int cpuDepth)>(StringComparer.Ordinal);
            foreach (var device in Time(ref devicesMs, () => Devices(project).ToList()))
            {
                var type = Time(ref typeMs, () => { try { return device.TypeIdentifier ?? "(none)"; } catch (Exception e) { return e.GetType().Name; } });
                // GSD devices: only the kind, not each maker's file
                if (type.StartsWith("GSD", StringComparison.OrdinalIgnoreCase) || type.StartsWith("System:Device.GSD", StringComparison.OrdinalIgnoreCase)) type = type.Split('/', '.')[0] + " (GSD)";
                kinds.TryGetValue(type, out var k);
                k.devices++;
                var level = Time(ref topMs, () => device.DeviceItems.ToList());
                for (var depth = 1; level.Count > 0; depth++)
                {
                    foreach (var item in level)
                    {
                        k.items++;
                        var cpu = Time(ref classMs, () => { try { return item.Classification.ToString() == "CPU"; } catch { return false; } });
                        var plc = Time(ref serviceMs, () => item.GetService<SoftwareContainer>()?.Software is PlcSoftware);
                        if (cpu) { k.cpus++; k.cpuDepth = Math.Max(k.cpuDepth, depth); }
                        if (plc) { k.plcs++; if (!cpu) k.plcsNotCpu++; }
                    }
                    level = Time(ref belowMs, () => level.SelectMany(i => i.DeviceItems).ToList());
                }
                kinds[type] = k;
            }
            foreach (var k in kinds)
                Console.WriteLine(k.Key + ": " + k.Value.devices + " devices, " + k.Value.items + " items, " + k.Value.cpus + " classified CPU (deepest at " + k.Value.cpuDepth + "), " +
                                  k.Value.plcs + " with PLC software, " + k.Value.plcsNotCpu + " of them not classified CPU");
            long Ms(long ticks) => ticks * 1000 / Stopwatch.Frequency;
            Console.WriteLine("devices " + Ms(devicesMs) + " ms, their type " + Ms(typeMs) + " ms, items at the top " + Ms(topMs) + " ms, items below " + Ms(belowMs) +
                              " ms, Classification " + Ms(classMs) + " ms, software container " + Ms(serviceMs) + " ms");
        }
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Show(int pid, int perKind)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.Id == pid) ?? throw new InvalidOperationException("No TIA Portal V20 process " + pid + ".");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            foreach (var subnet in project.Subnets)
            {
                Attributes("subnet", subnet, "");
                foreach (var system in subnet.IoSystems) Attributes("IO system", system, "  ");
            }
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var device in Devices(project))
            {
                string type;
                try { type = device.TypeIdentifier ?? "(none)"; } catch (Exception e) { type = e.GetType().Name; }
                if (type.StartsWith("GSD", StringComparison.OrdinalIgnoreCase)) type = "GSD";
                seen.TryGetValue(type, out var n);
                seen[type] = n + 1;
                if (n >= perKind) continue;
                var watch = Stopwatch.StartNew();
                Console.WriteLine();
                Attributes("DEVICE", device, "");
                foreach (var item in device.DeviceItems) ShowItem(item, "  ");
                Console.WriteLine("(" + watch.ElapsedMilliseconds + " ms)");
            }
            Console.WriteLine();
            foreach (var kind in seen.OrderByDescending(k => k.Value)) Console.WriteLine(kind.Value + " x " + kind.Key);
        }
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Find(int pid, string pattern)
    {
        var fits = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        using (var portal = TiaPortal.GetProcesses().First(p => p.Id == pid).Attach())
        {
            var project = portal.Projects.First();
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            string Type(DeviceItem i) { try { return i.GetAttribute("TypeName") as string ?? ""; } catch { return ""; } }
            var seen = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var device in Devices(project))
            {
                var all = new List<(DeviceItem item, int, DeviceItem)>();
                foreach (var top in device.DeviceItems) Flatten(top, 1, null, all);
                if (!all.Any(x => fits.IsMatch(x.item.Name + "|" + Type(x.item) + "|" + x.item.TypeIdentifier))) continue;
                var head = all.Select(x => x.item).FirstOrDefault(i => i.Classification.ToString() == "HM" || i.Classification.ToString() == "CPU") ?? device.DeviceItems.First();
                var kind = head.TypeIdentifier + " " + Type(head);
                seen.TryGetValue(kind, out var n);
                seen[kind] = n + 1;
                if (n > 0) continue;
                Console.WriteLine();
                Console.WriteLine("DEVICE " + device.Name + ": " + kind);
                foreach (var item in device.DeviceItems) ShowItem(item, "  ");
            }
            Console.WriteLine();
            foreach (var kind in seen.OrderByDescending(k => k.Value)) Console.WriteLine(kind.Value + " x " + kind.Key);
        }
        return 0;
    }

    static void ShowItem(DeviceItem item, string indent)
    {
        Attributes("item", item, indent);
        foreach (var address in item.Addresses) Attributes("address", address, indent + "  ");
        var net = item.GetService<NetworkInterface>();
        if (net != null)
        {
            Attributes("network interface", net, indent + "  ");
            foreach (var node in net.Nodes)
            {
                Attributes("node", node, indent + "    ");
                Console.WriteLine(indent + "      subnet: " + (node.ConnectedSubnet?.Name ?? "(none)"));
            }
            foreach (var c in net.IoControllers) { Attributes("IO controller", c, indent + "    "); Console.WriteLine(indent + "      IO system: " + (c.IoSystem?.Name ?? "(none)")); }
            foreach (var c in net.IoConnectors) { Attributes("IO connector", c, indent + "    "); Console.WriteLine(indent + "      IO system: " + (c.ConnectedToIoSystem?.Name ?? "(none)")); }
        }
        var port = item.GetService<NetworkPort>();
        if (port != null)
        {
            Attributes("port", port, indent + "  ");
            foreach (var other in port.ConnectedPorts) Console.WriteLine(indent + "    connected to: " + ((other.Parent as DeviceItem) is DeviceItem at ? Path(at) : "(unknown)"));
        }
        foreach (var child in item.DeviceItems) ShowItem(child, indent + "  ");
    }

    internal static void Attributes(string what, IEngineeringObject target, string indent)
    {
        var parts = new List<string>();
        try
        {
            foreach (var info in target.GetAttributeInfos())
            {
                string value;
                try { value = target.GetAttribute(info.Name) is object v ? (v is DeviceItem of ? of.Name + " @" + of.PositionNumber : v) + (v.GetType().IsEnum ? " (" + v.GetType().Name + ")" : "") : "null"; }
                catch (Exception e) { value = "<" + e.GetType().Name + ">"; }
                parts.Add(info.Name + ((info.AccessMode & EngineeringAttributeAccessMode.Write) != 0 ? " w" : "") + "=" + value);
            }
        }
        catch (Exception e) { parts.Add("<no attribute list: " + e.GetType().Name + ">"); }
        Console.WriteLine(indent + what + ": " + string.Join("; ", parts));
    }

    static bool[] Pass(string name, List<(DeviceItem item, int depth, DeviceItem parent)> items, Func<DeviceItem, bool> test, Func<int, bool> byIndex = null)
    {
        var result = new bool[items.Count];
        var watch = Stopwatch.StartNew();
        for (var k = 0; k < items.Count; k++)
        {
            try { result[k] = byIndex != null ? byIndex(k) : test(items[k].item); }
            catch { result[k] = false; }
        }
        Console.WriteLine(name + ": " + watch.ElapsedMilliseconds + " ms (" + (items.Count == 0 ? 0 : watch.ElapsedMilliseconds * 1000 / items.Count) + " µs an item)");
        return result;
    }

    internal static IEnumerable<Device> Devices(Project project)
    {
        foreach (var d in project.Devices) yield return d;
        foreach (var d in project.UngroupedDevicesGroup.Devices) yield return d;
        foreach (var g in project.DeviceGroups)
            foreach (var d in Group(g)) yield return d;
    }

    static IEnumerable<Device> Group(DeviceUserGroup group)
    {
        foreach (var d in group.Devices) yield return d;
        foreach (var g in group.Groups)
            foreach (var d in Group(g)) yield return d;
    }

    static void Flatten(DeviceItem item, int depth, DeviceItem parent, List<(DeviceItem, int, DeviceItem)> into)
    {
        into.Add((item, depth, parent));
        foreach (var child in item.DeviceItems) Flatten(child, depth + 1, item, into);
    }

    static string Path(DeviceItem item)
    {
        var names = new List<string>();
        for (IEngineeringObject o = item; o != null && !(o is Project); o = o.Parent) names.Insert(0, (o as DeviceItem)?.Name ?? (o as Device)?.Name ?? o.GetType().Name);
        return string.Join("/", names);
    }
}

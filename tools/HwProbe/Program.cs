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
static class Program
{
    const string Api = @"C:\Program Files\Siemens\Automation\Portal V20\PublicAPI\V20";

    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            var file = Path.Combine(Api, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        if (args.Length < 1 || !int.TryParse(args[0], out var pid)) { Console.Error.WriteLine("HwProbe <pid>"); return 2; }
        try { return Probe.Run(pid); }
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

    static IEnumerable<Device> Devices(Project project)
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

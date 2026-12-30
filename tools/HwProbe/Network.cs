using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;

/// <summary>HwProbe &lt;pid&gt; network: what each step of reading the topology costs, and which shorter ways find the same (backlog item 56). Reads only, prints counts and times, no names.</summary>
static class NetworkProbe
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(int pid)
    {
        using (var portal = TiaPortal.GetProcesses().First(p => p.Id == pid).Attach())
        {
            var project = portal.Projects.First();
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            var clock = Stopwatch.StartNew();
            T Timed<T>(string what, Func<T> act, Func<T, object> says)
            {
                clock.Restart();
                var r = act();
                Console.WriteLine("{0,7} ms  {1}: {2}", clock.ElapsedMilliseconds, what, says(r));
                return r;
            }
            var devices = Timed("devices", () => Probe.Devices(project).ToList(), r => r.Count);
            var items = Timed("all items", () => devices.SelectMany(d => All(d.DeviceItems)).ToList(), r => r.Count);
            Timed("all items again", () => devices.SelectMany(d => All(d.DeviceItems)).Count(), r => r);
            Timed("names", () => items.Select(i => i.Name).ToList(), r => r.Count);
            Timed("IsPlugged", () => items.Count(i => i.IsPlugged), r => r);
            Timed("Classification", () => items.Select(i => i.Classification).ToList(), r => string.Join(", ", r.GroupBy(c => c).Select(g => g.Key + " " + g.Count())));
            var nets = Timed("service interface", () => items.Select(i => i.GetService<NetworkInterface>()).Where(n => n != null).ToList(), r => r.Count);
            var ports = Timed("service port", () => items.Select(i => (item: i, port: i.GetService<NetworkPort>())).Where(p => p.port != null).ToList(), r => r.Count);
            var under = Timed("ports of the interfaces", () => nets.SelectMany(n => n.Ports).ToList(), r => r.Count);
            Timed("  same as by service", () => new HashSet<NetworkPort>(under).SetEquals(ports.Select(p => p.port)), r => r);
            Timed("  their items", () => under.Select(p => p.OwnedBy).ToList(), r => new HashSet<DeviceItem>(r).SetEquals(ports.Select(p => p.item)));
            var ends = Timed("ConnectedPorts", () => under.Select(p => p.ConnectedPorts.ToList()).ToList(), r => r.Sum(e => e.Count));
            Timed("  partner found by equality", () => { var known = new HashSet<NetworkPort>(under); return ends.Sum(e => e.Count(known.Contains)); }, r => r);
            Timed("  partner's path by its parents", () => ends.SelectMany(e => e).Select(e => { IEngineeringObject x = e.OwnedBy; var n = 0; while (x is DeviceItem i) { var name = i.Name; x = i.Parent; n++; } return n; }).Sum(), r => r);
            Timed("labels of the ports", () => ports.Select(p => Text(p.item)).ToList(), r => r.Count(l => l != null));
            Timed("IO systems", () => nets.SelectMany(n => n.IoControllers.Select(c => c.IoSystem).Concat(n.IoConnectors.Select(c => c.ConnectedToIoSystem))).Where(s => s != null).ToList(), r => r.Count + ", different " + r.Distinct().Count());
            var bySubnet = Timed("interfaces by the subnets", () => project.Subnets.SelectMany(s => s.Nodes).Select(n => n.Parent).OfType<NetworkInterface>().Distinct().ToList(), r => r.Count + ", with ports " + r.Count(n => n.Ports.Any()));
            Timed("  ports missing that way", () => ports.Count - new HashSet<NetworkPort>(bySubnet.SelectMany(n => n.Ports)).Count, r => r);
            var systems = Timed("IO systems by the subnets", () => project.Subnets.SelectMany(s => s.IoSystems).ToList(), r => r.Count);
            Timed("  their devices", () => systems.SelectMany(s => s.ConnectedIoDevices).ToList(), r => r.Count);
            // where interfaces are: a branch that never holds one need not be walked
            Timed("depth of the interfaces", () => nets.Select(n => { var d = 0; for (IEngineeringObject x = n.OwnedBy; x is DeviceItem i; x = i.Parent) d++; return d; }).ToList(), r => string.Join(", ", r.GroupBy(d => d).Select(g => g.Key + ": " + g.Count())));
        }
        return 0;
    }

    static string Text(DeviceItem item) { try { return item.GetAttribute("Label") as string; } catch (EngineeringException) { return null; } }

    static IEnumerable<DeviceItem> All(DeviceItemComposition items)
    {
        foreach (var i in items) { yield return i; foreach (var b in All(i.DeviceItems)) yield return b; }
    }
}

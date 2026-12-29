using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;

/// <summary>HwProbe &lt;pid&gt; cables ..., see Program.cs: when a port's cable values are real (bug 171: an unconnected fibre port answers a cable that TIA Portal does not show).</summary>
static class CablesProbe
{
    static readonly string[] Names = { "MediumAttachmentType", "CableName", "CableLength", "SignalDelaySelection", "SignalDelayTime" };

    static Project Open(TiaPortal portal, bool empty)
    {
        var project = portal.Projects.First();
        var path = project.Path.FullName;
        if (path.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
        if (empty && (!Path.GetFileName(path).StartsWith("ZZ_", StringComparison.Ordinal) || project.Devices.Count + project.UngroupedDevicesGroup.Devices.Count + project.DeviceGroups.Count > 0))
            throw new InvalidOperationException("Refused: only an empty ZZ_ project.");
        return project;
    }

    /// <summary>Every port of the project: which combinations of values there are, how often, with and without a partner. (w) = can be written.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Read(int pid)
    {
        using (var portal = TiaPortal.GetProcesses().First(p => p.Id == pid).Attach())
        {
            var rows = Probe.Devices(Open(portal, false)).SelectMany(d => Ports(d.DeviceItems).Select(p => (says: Says(p.port), at: p.item.TypeIdentifier ?? "in " + Holder(p.item)))).ToList();
            Console.WriteLine(rows.Count + " ports");
            foreach (var g in rows.GroupBy(r => r.says).OrderByDescending(g => g.Count())) Console.WriteLine(g.Count() + " x " + g.Key + "   e.g. " + string.Join(" | ", g.Select(r => r.at).Distinct().Take(3)));
        }
        return 0;
    }

    /// <summary>In an empty ZZ_ project two devices of this type: the first port of the wanted medium alone, with a cable set, connected, and apart again. Taken out again, never saved.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Try(int pid, string head, string module, string slot)
    {
        using (var portal = TiaPortal.GetProcesses().First(p => p.Id == pid).Attach())
        {
            var project = Open(portal, true);
            var made = new List<Device>();
            try
            {
                var ports = new List<NetworkPort>();
                foreach (var name in new[] { "ZZ_Cable_1", "ZZ_Cable_2" })
                {
                    var device = project.Devices.CreateWithItem(head, name, name);
                    made.Add(device);
                    if (module != null)
                    {
                        var holder = All(device.DeviceItems).FirstOrDefault(i => i.CanPlugNew(module, "ZZ_Port", int.Parse(slot))) ?? throw new InvalidOperationException("The module does not fit in slot " + slot + ".");
                        holder.PlugNew(module, "ZZ_Port", int.Parse(slot));
                    }
                    foreach (var (item, port) in Ports(device.DeviceItems)) Console.WriteLine(name + " " + item.Name + ": " + Says(port));
                    ports.Add(Ports(device.DeviceItems).Select(p => p.port).OrderByDescending(p => "" + Value(p, "MediumAttachmentType") == "FiberOptic").First());
                }
                var a = ports[0];
                void Step(string what, Action act)
                {
                    try { act(); Console.WriteLine(what + ": " + Says(a) + "   partner: " + Says(ports[1])); }
                    catch (Exception e) { Console.WriteLine(what + ": " + e.GetType().Name + ": " + e.Message.Replace("\r", "").Replace("\n", " / ")); }
                }
                object other = null;
                Step("alone", () => { });
                Step("cable written while alone", () => { other = Other(a); a.SetAttribute("CableName", other); });
                Step("connected", () => a.ConnectToPort(ports[1]));
                Step("cable written while connected", () => { other = Other(a); a.SetAttribute("CableName", other); });
                Step("length written while connected", () => a.SetAttribute("CableLength", OtherOf(a, "CableLength")));
                Step("apart again", () => a.DisconnectFromPort(ports[1]));
            }
            finally { foreach (var d in made) d.Delete(); }
            Console.WriteLine("left in the project: " + project.Devices.Count + " (never saved here)");
        }
        return 0;
    }

    static object Other(NetworkPort port) => OtherOf(port, "CableName");

    /// <summary>Another value of the same enum than the one it has.</summary>
    static object OtherOf(NetworkPort port, string attribute)
    {
        var now = port.GetAttribute(attribute);
        var all = Enum.GetValues(now.GetType()).Cast<object>().Where(v => !v.Equals(now) && v.ToString() != "None").ToList();
        Console.WriteLine("  " + attribute + " can be: " + string.Join(", ", Enum.GetNames(now.GetType())));
        // of the same medium: the other cables of the family
        return all.FirstOrDefault(v => v.ToString().Split('_')[0] == now.ToString().Split('_')[0]) ?? all.First();
    }

    static object Value(NetworkPort port, string name) { try { return port.GetAttribute(name); } catch { return null; } }

    static string Says(NetworkPort port)
    {
        var infos = port.GetAttributeInfos().ToDictionary(i => i.Name, i => (i.AccessMode & EngineeringAttributeAccessMode.Write) != 0);
        return (port.ConnectedPorts.Count > 0 ? "partner" : "alone") + "; " + string.Join("; ", Names.Select(n => n + (infos.TryGetValue(n, out var w) ? w ? " (w)" : "" : " (not listed)") + "=" + (Value(port, n) ?? "-")));
    }

    static string Holder(DeviceItem item)
    {
        for (IEngineeringObject o = item; o != null; o = o.Parent) if (o is DeviceItem i && !string.IsNullOrEmpty(i.TypeIdentifier)) return i.TypeIdentifier;
        return "?";
    }

    static IEnumerable<DeviceItem> All(IEnumerable<DeviceItem> items)
    {
        foreach (var i in items) { yield return i; foreach (var c in All(i.DeviceItems)) yield return c; }
    }

    static IEnumerable<(DeviceItem item, NetworkPort port)> Ports(IEnumerable<DeviceItem> items) =>
        All(items).Select(i => (i, i.GetService<NetworkPort>())).Where(p => p.Item2 != null);
}

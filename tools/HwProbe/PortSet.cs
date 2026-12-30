using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

/// <summary>HwProbe &lt;pid&gt; portset V20|V21, see Program.cs: writing port settings and the partner port, what else changes and what comes back (backlog item 26, step 4).</summary>
static partial class NamesProbe
{
    static readonly List<(string name, dynamic port)> ports = new List<(string, dynamic)>();

    public static int RunPorts(int pid, string version)
    {
        UndoProbe.Load(version);
        dynamic process = ((IEnumerable)UndoProbe.ApiType("Siemens.Engineering.TiaPortal").GetMethod("GetProcesses", Type.EmptyTypes).Invoke(null, null)).Cast<object>().FirstOrDefault(p => ((dynamic)p).Id == pid)
            ?? throw new InvalidOperationException("No TIA Portal " + version + " process " + pid + ".");
        using (IDisposable attached = process.Attach())
        {
            project = ((IEnumerable)((dynamic)attached).Projects).Cast<object>().First();
            string path = project.Path.FullName;
            if (path.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0 || !Path.GetFileName(path).StartsWith("ZZ_", StringComparison.Ordinal) || project.Devices.Count > 0 || project.Subnets.Count > 0)
                throw new InvalidOperationException("Refused: only an empty ZZ_ project whose path contains _Test.");
            dynamic net = null;
            try
            {
                foreach (var (type, name) in new[] { ("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "Cpu"), ("OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "Et"), ("OrderNumber:6GK5 208-0BA00-2AC2/V4.3", "Sw"), ("OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "Et2") })
                    Step(name, () => { Add(type, name); PortsOf(made[made.Count - 1].DeviceItems, name); });
                Console.WriteLine(string.Join(", ", ports.Select(p => p.name)));
                net = project.Subnets.Create("System:Subnet.Ethernet", "ZZ_Net");
                dynamic system = null;
                Step("CPU, ET in one IO system", () =>
                {
                    nodes[0].node.ConnectToSubnet(net); system = First(Interfaces(made[0]), "IoControllers").CreateIoSystem("ZZ_Io");
                    nodes.First(n => n.name.StartsWith("Et/", StringComparison.Ordinal)).node.ConnectToSubnet(net); First(Interfaces(made[1]), "IoConnectors").ConnectToIoSystem(system);
                });
                dynamic P(string start, int nth = 0) => ports.Where(p => p.name.StartsWith(start + "/", StringComparison.Ordinal)).ElementAt(nth).port;

                foreach (var who in new[] { "Cpu", "Et", "Sw" }) if (ports.Any(p => p.name.StartsWith(who + "/", StringComparison.Ordinal))) Settings(who + " alone", P(who), true);

                Console.WriteLine("== partners");
                var none = PortState();
                Change("Cpu P1 - Et P1", () => P("Cpu").ConnectToPort(P("Et")));
                Change("the same once more", () => P("Cpu").ConnectToPort(P("Et")));
                Change("the other way round", () => P("Et").ConnectToPort(P("Cpu")));
                Change("Et P1, taken - Sw P1", () => P("Sw").ConnectToPort(P("Et")));
                Change("Et P2 - Et P2, itself", () => P("Et", 1).ConnectToPort(P("Et", 1)));
                Change("Sw P2 - Sw P3, one device", () => P("Sw", 1).ConnectToPort(P("Sw", 2)));
                Change("Sw P2 - Sw P3, apart", () => P("Sw", 1).DisconnectFromPort(P("Sw", 2)));
                Change("Et P2 - Sw P4", () => P("Et", 1).ConnectToPort(P("Sw", 3)));
                Change("Sw P5 - Et2 P1, no subnet", () => P("Sw", 4).ConnectToPort(P("Et2")));
                Settings("Cpu with a partner", P("Cpu"), false);
                Settings("Et with a partner", P("Et"), false);
                Change("not connected: Cpu P2 from Sw P1", () => P("Cpu", 1).DisconnectFromPort(P("Sw")));
                Change("apart from the other side", () => P("Et").DisconnectFromPort(P("Cpu")));
                foreach (var p in ports) foreach (var other in ((IEnumerable)p.port.ConnectedPorts).Cast<object>().ToList()) Step(p.name + " apart", () => p.port.DisconnectFromPort((dynamic)other));
                var left = Changes(none, PortState());
                Console.WriteLine("all apart: " + (left == "" ? "everything as before" : "DIFFERENT" + left));
                Change("a port that is off gets a partner", () => { P("Cpu", 1).SetAttribute("PortActivation", false); P("Cpu", 1).ConnectToPort(P("Et", 1)); });
                Change("alternative partners, two of them", () => { P("Sw").SetAttribute("AlternativePartnerPorts", true); P("Sw").ConnectToPort(P("Et2")); P("Sw").ConnectToPort(P("Et2", 1)); });
                UndoProbe.Compile(made[0], "CPU");
            }
            finally
            {
                foreach (var d in made) d.Delete();
                if (net != null) net.Delete();
            }
            Console.WriteLine("left in the project: " + project.Devices.Count + " devices, " + project.Subnets.Count + " subnets (never saved here)");
        }
        return 0;
    }

    /// <summary>Every writable setting, every value it can have: taken or not, what else changed, and whether the old value brings everything back.</summary>
    static void Settings(string who, dynamic port, bool cables)
    {
        var near = new HashSet<string>(ports.Where(p => p.name.Split('/')[0] == who.Split(' ')[0] || ((IEnumerable)port.ConnectedPorts).Cast<object>().Any(o => o.Equals((object)p.port))).Select(p => p.name));
        if (near.Count > 4) near = new HashSet<string>(near.Take(3).Concat(near.Where(n => ((IEnumerable)port.ConnectedPorts).Cast<object>().Any(o => o.Equals((object)ports.First(p => p.name == n).port)))));
        Console.WriteLine("== " + who);
        foreach (dynamic info in ((IEnumerable)port.GetAttributeInfos()).Cast<object>().ToList())
        {
            string name = info.Name;
            if (Beside.Contains(name)) continue;
            object old = Get(port, name);
            Console.WriteLine(name + " (" + info.AccessMode + ", " + old?.GetType().Name + ") = " + old);
            if (!Convert.ToString((object)info.AccessMode).Contains("Write") || old == null || !cables && name.StartsWith("Cable", StringComparison.Ordinal)) continue;
            var values = old is bool b ? new object[] { !b } : old.GetType().IsEnum ? Enum.GetValues(old.GetType()).Cast<object>().Where(v => !v.Equals(old)).ToArray() : old is double d ? new object[] { d + 1, -1.0 } : old is float f ? new object[] { f + 1, -1f } : old is int n ? new object[] { n + 1, -1 } : new object[0];
            foreach (var value in values)
            {
                var before = PortState(near);
                var said = Attempt(() => port.SetAttribute(name, value));
                var changed = Changes(before, PortState(near));
                if (said != null && changed == "") { Console.WriteLine("    " + value + ": no, " + said.Substring(Math.Max(0, said.Length - 60))); continue; }
                var back = Attempt(() => port.SetAttribute(name, old));
                var left = Changes(before, PortState(near));
                Console.WriteLine("    " + value + ": " + (said ?? "yes") + changed + "\n        put back: " + (back ?? "yes") + (left == "" ? "" : ", STILL DIFFERENT" + left));
            }
        }
    }

    static void Change(string what, Action act)
    {
        var before = PortState();
        var watch = Stopwatch.StartNew();
        var said = Attempt(act);
        Console.WriteLine(what + " (" + watch.ElapsedMilliseconds + " ms): " + (said ?? "done") + Changes(before, PortState()));
    }

    static readonly HashSet<string> Beside = new HashSet<string> { "Name", "Author", "Comment", "CommentML", "Interface", "ConnectedPorts", "Label", "PositionNumber" };

    static Dictionary<string, string> PortState(HashSet<string> only = null)
    {
        var all = new Dictionary<string, string>();
        foreach (var (name, port) in ports)
        {
            if (only != null && !only.Contains(name)) continue;
            all[name + " partners"] = string.Join(", ", ((IEnumerable)port.ConnectedPorts).Cast<object>().Select(o => ports.First(p => ((object)p.port).Equals(o)).name));
            foreach (dynamic i in (IEnumerable)port.GetAttributeInfos()) if (!Beside.Contains((string)i.Name)) all[name + "." + i.Name] = Convert.ToString((object)Get(port, (string)i.Name));
        }
        return all;
    }

    static void PortsOf(dynamic items, string at)
    {
        var type = UndoProbe.ApiType("Siemens.Engineering.HW.Features.NetworkPort");
        foreach (object item in (IEnumerable)items)
        {
            var get = new[] { item.GetType() }.Concat(item.GetType().GetInterfaces()).SelectMany(t => t.GetMethods()).First(m => m.Name == "GetService" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            var port = get.MakeGenericMethod(type).Invoke(item, null);
            if (port != null)
            {
                string name = at + "/" + ((dynamic)item).Name;
                while (ports.Any(p => p.name == name)) name += "'";
                ports.Add((name, port));
            }
            PortsOf(((dynamic)item).DeviceItems, at);
        }
    }
}

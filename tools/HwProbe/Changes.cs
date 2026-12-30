using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

/// <summary>HwProbe &lt;pid&gt; changes V20|V21 &lt;folder&gt;, see Program.cs: one hardware change after the other, for tia_hardware_changes (backlog item 55).</summary>
static partial class NamesProbe
{
    public static int RunChanges(int pid, string version, string folder)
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
            const string di = "OrderNumber:6ES7 131-6BH01-0BA0/V0.0", dq = "OrderNumber:6ES7 132-6BH01-0BA0/V0.0", head = "OrderNumber:6ES7 155-6AU01-0BN0/V4.2";
            dynamic net = null, system = null;
            dynamic Node(string of) => nodes.First(n => n.name.StartsWith(of + "/", StringComparison.Ordinal)).node;
            dynamic P(string of, int nth) => ports.Where(p => p.name.StartsWith(of + "/", StringComparison.Ordinal)).ElementAt(nth).port;
            dynamic Item(dynamic device, string name)
            {
                foreach (dynamic i in (IEnumerable)device.DeviceItems) if (i.Name == name) return i;
                foreach (dynamic i in (IEnumerable)device.DeviceItems) foreach (dynamic k in (IEnumerable)i.DeviceItems) if (k.Name == name) return k;
                throw new InvalidOperationException("no item " + name);
            }
            void Station(string name)
            {
                Add(head, name);
                dynamic d = made[made.Count - 1];
                Plug(d, di, "DI", 1); Plug(d, dq, "DQ", 2);
                Node(name).ConnectToSubnet(net);
                First(Interfaces(d), "IoConnectors").ConnectToIoSystem(system);
                PortsOf(d.DeviceItems, name);
            }
            dynamic Connector(int i) => First(Interfaces(made[i]), "IoConnectors");
            try
            {
                Step("set up", () =>
                {
                    net = project.Subnets.Create("System:Subnet.Ethernet", "ZZ_Net");
                    Add("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "ZZ_Cpu");
                    Node("ZZ_Cpu").ConnectToSubnet(net);
                    system = First(Interfaces(made[0]), "IoControllers").CreateIoSystem("ZZ_Io");
                    foreach (var name in new[] { "ZZ_Et_1", "ZZ_Et_2", "ZZ_Et_3" }) Station(name);
                    P("ZZ_Et_1", 1).ConnectToPort(P("ZZ_Et_2", 0));
                });
                var steps = new List<(string what, Action act)>
                {
                    ("nothing", () => { }),
                    ("a new station ZZ_Et_4", () => Station("ZZ_Et_4")),
                    ("ZZ_Et_4 deleted", () => { made[4].Delete(); made.RemoveAt(4); }),
                    ("ZZ_Et_3 renamed to ZZ_Press", () => made[3].Name = "ZZ_Press"),
                    ("ZZ_Et_1: DQ in slot 2 replaced by a DI", () => { Item(made[1], "DQ").Delete(); Plug(made[1], di, "DQ", 2); }),
                    ("ZZ_Et_1: a DQ named Lamps into slot 3", () => Plug(made[1], dq, "Lamps", 3)),
                    ("ZZ_Et_1: Lamps renamed to Horns", () => Item(made[1], "Lamps").Name = "Horns"),
                    ("ZZ_Et_1: Horns from slot 3 to 4", () => { dynamic horns = Item(made[1], "Horns"); foreach (dynamic rack in (IEnumerable)made[1].DeviceItems) if (rack.CanPlugMove(horns, 4)) { rack.PlugMove(horns, 4); return; } throw new InvalidOperationException("cannot move"); }),
                    ("ZZ_Et_1: Horns taken out", () => Item(made[1], "Horns").Delete()),
                    ("ZZ_Et_2: DI at byte 100", () => Start(made[2], "DI", 100)),
                    ("ZZ_Et_2: head to V4.1", () => Item(made[2], "ZZ_Et_2").ChangeType("OrderNumber:6ES7 155-6AU01-0BN0/V4.1")),
                    ("ZZ_Et_2: IP address 192.168.0.77", () => Node("ZZ_Et_2").SetAttribute("Address", "192.168.0.77")),
                    ("ZZ_Et_2: PROFINET name zz-own", () => { Node("ZZ_Et_2").SetAttribute("PnDeviceNameAutoGeneration", false); Node("ZZ_Et_2").SetAttribute("PnDeviceName", "zz-own"); }),
                    ("ZZ_Et_2: device number 42", () => Connector(2).SetAttribute("PnDeviceNumber", 42)),
                    ("ZZ_Et_2: out of the IO system", () => Connector(2).DisconnectFromIoSystem()),
                    ("ZZ_Et_1 P1 off", () => P("ZZ_Et_1", 0).SetAttribute("PortActivation", false)),
                    ("ZZ_Cpu P1 monitoring turned round", () => P("ZZ_Cpu", 0).SetAttribute("PortMonitoring", !(bool)P("ZZ_Cpu", 0).GetAttribute("PortMonitoring"))),
                    ("cable of ZZ_Et_1 P2 from ZZ_Et_2 P1 to P2", () => { P("ZZ_Et_1", 1).DisconnectFromPort(P("ZZ_Et_2", 0)); P("ZZ_Et_1", 1).ConnectToPort(P("ZZ_Et_2", 1)); }),
                    ("that cable taken away", () => P("ZZ_Et_1", 1).DisconnectFromPort(P("ZZ_Et_2", 1))),
                };
                PortsOf(made[0].DeviceItems, "ZZ_Cpu");
                Console.WriteLine(string.Join(", ", ports.Select(p => p.name)));
                File.WriteAllText(Path.Combine(folder, "ready"), "");
                for (var n = 0; n < steps.Count; n++)
                {
                    // the bridge has saved the state before: its file is there and whole
                    var wait = Path.Combine(folder, n + ".json");
                    for (var i = 0; i < 1200 && !File.Exists(wait); i++) Thread.Sleep(100);
                    if (!File.Exists(wait)) throw new InvalidOperationException("waited two minutes for " + wait);
                    Thread.Sleep(300);
                    Step((n + 1) + " " + steps[n].what, steps[n].act);
                    File.WriteAllText(Path.Combine(folder, "did" + (n + 1)), "");
                }
                for (var i = 0; i < 600 && !File.Exists(Path.Combine(folder, steps.Count + ".json")); i++) Thread.Sleep(100);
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
}

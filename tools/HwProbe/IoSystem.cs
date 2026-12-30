using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

/// <summary>HwProbe &lt;pid&gt; iosystem V20|V21, see Program.cs: putting a device into an IO system, taking it out, moving it to another controller, and what comes back (backlog item 26, step 3).</summary>
static partial class NamesProbe
{
    public static int RunIoSystem(int pid, string version, string keep)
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
            if (keep == "links")
            {
                Add("OrderNumber:6ES7 148-6JG00-0BB0/V5.2", "ZZ_Eco_1");
                Add("OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "ZZ_Et_1");
                Plug(made[1], "OrderNumber:6ES7 131-6BH01-0BA0/V0.0", "DI", 1);
                Plug(made[1], "OrderNumber:6ES7 137-6BD00-0BA0/V2.2", "IOL", 2);
                Console.WriteLine("stations are there, not saved");
                return 0;
            }
            if (keep != null) { Keep(); if (keep == "signals" || keep == "gsd") Signals(); if (keep == "gsd") Gsd(); return 0; }
            var subnets = new List<dynamic>();
            try
            {
                Add("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "ZZ_Cpu");
                Add("OrderNumber:6ES7 513-1AL02-0AB0/V2.9", "ZZ_Cpu_2");
                Add("OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "ZZ_Et_1");
                Add("OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "ZZ_Et_2");
                for (var i = 2; i < 4; i++)
                {
                    var d = made[i];
                    Step("modules", () => { Plug(d, "OrderNumber:6ES7 131-6BH01-0BA0/V0.0", "DI", 1); Plug(d, "OrderNumber:6ES7 132-6BH01-0BA0/V0.0", "DQ", 2); });
                }
                dynamic net = project.Subnets.Create("System:Subnet.Ethernet", "ZZ_Net"), net2 = project.Subnets.Create("System:Subnet.Ethernet", "ZZ_Net_2");
                subnets.Add(net); subnets.Add(net2);
                dynamic system = null, system2 = null;
                dynamic Node(int i) => nodes.First(n => n.name.StartsWith((string)made[i].Name + "/", StringComparison.Ordinal)).node;
                dynamic Connector(int i) => First(Interfaces(made[i]), "IoConnectors");
                Do("CPU into the subnet", () => Node(0).ConnectToSubnet(net));
                Do("CPU gets an IO system", () => system = First(Interfaces(made[0]), "IoControllers").CreateIoSystem("ZZ_Io"));
                Do("second CPU into another subnet, address 10.1.1.1, IO system", () => { Node(1).SetAttribute("Address", "10.1.1.1"); Node(1).ConnectToSubnet(net2); system2 = First(Interfaces(made[1]), "IoControllers").CreateIoSystem("ZZ_Io_2"); });
                foreach (dynamic i in (IEnumerable)Connector(2).GetAttributeInfos()) Console.WriteLine("    connector " + i.Name + " (" + i.AccessMode + ")");
                UndoProbe.Compile(made[0], "CPU, no device yet");
                var empty = State();

                Do("ET 1: into the IO system without a subnet", () => Connector(2).ConnectToIoSystem(system));
                Back("ET 1: out of the IO system", empty, () => Connector(2).DisconnectFromIoSystem());
                Back("ET 1: out of the subnet too", empty, () => Node(2).DisconnectFromSubnet());
                Do("ET 1: into the subnet", () => Node(2).ConnectToSubnet(net));
                Do("ET 1: into the IO system", () => Connector(2).ConnectToIoSystem(system));
                Do("ET 2: subnet and IO system", () => { Node(3).ConnectToSubnet(net); Connector(3).ConnectToIoSystem(system); });
                UndoProbe.Compile(made[0], "CPU, two devices");

                // values a person set: do they survive going out and in?
                Do("ET 1: own values", () => { Node(2).SetAttribute("Address", "192.168.0.50"); Connector(2).SetAttribute("PnDeviceNumber", 77); Start(made[2], "DI", 100); Start(made[2], "DQ", 200); });
                var own = State();
                Do("ET 1: out", () => Connector(2).DisconnectFromIoSystem());
                Back("ET 1: in again", own, () => Connector(2).ConnectToIoSystem(system));
                Back("ET 1: old values written back", own, () => { Node(2).SetAttribute("Address", "192.168.0.50"); Connector(2).SetAttribute("PnDeviceNumber", 77); Start(made[2], "DI", 100); Start(made[2], "DQ", 200); });
                Do("ET 1: device number of ET 2", () => Connector(2).SetAttribute("PnDeviceNumber", Get(Connector(3), "PnDeviceNumber")));
                Do("ET 1: start address of ET 2", () => Start(made[2], "DI", StartOf(made[3], "DI")));
                Back("ET 1: old values again", own, () => { Connector(2).SetAttribute("PnDeviceNumber", 77); Start(made[2], "DI", 100); });

                // the connector's own settings are gone while it is in no IO system: can they be written back, and in which order?
                void Times() { Connector(2).SetAttribute("PnUpdateTimeAutoCalculation", false); Connector(2).SetAttribute("PnUpdateTime", Convert.ChangeType(8000000, (Type)Get(Connector(2), "PnUpdateTime").GetType())); Connector(2).SetAttribute("PnWatchdogFactor", Convert.ChangeType(5, (Type)Get(Connector(2), "PnWatchdogFactor").GetType())); }
                Do("ET 1: own update time and watchdog", Times);
                foreach (dynamic i in (IEnumerable)Connector(2).GetAttributeInfos()) Console.WriteLine("    connector " + i.Name + " (" + i.AccessMode + ") " + Get(Connector(2), (string)i.Name)?.GetType());
                var timed = State();
                Back("ET 1: out and in again", timed, () => { Connector(2).DisconnectFromIoSystem(); Connector(2).ConnectToIoSystem(system); });
                Back("ET 1: number and times written back", timed, () => { Connector(2).SetAttribute("PnDeviceNumber", 77); Times(); });
                Back("ET 1: automatic times again", own, () => { Connector(2).SetAttribute("PnWatchdogFactor", Convert.ChangeType(3, (Type)Get(Connector(2), "PnWatchdogFactor").GetType())); Connector(2).SetAttribute("PnUpdateTimeAutoCalculation", true); });

                Do("ET 1: straight to the second CPU, other subnet", () => Connector(2).ConnectToIoSystem(system2));
                Do("ET 1: out, subnet changed, second CPU", () => { Connector(2).DisconnectFromIoSystem(); Node(2).DisconnectFromSubnet(); Node(2).ConnectToSubnet(net2); Connector(2).ConnectToIoSystem(system2); });
                UndoProbe.Compile(made[1], "second CPU, with ET 1");
                Back("ET 1: back to the first CPU, no values written", own, () => { Connector(2).DisconnectFromIoSystem(); Node(2).DisconnectFromSubnet(); Node(2).ConnectToSubnet(net); Connector(2).ConnectToIoSystem(system); });
                Back("ET 1: old values written back", own, () => { Node(2).SetAttribute("Address", "192.168.0.50"); Connector(2).SetAttribute("PnDeviceNumber", 77); Start(made[2], "DI", 100); Start(made[2], "DQ", 200); });
                UndoProbe.Compile(made[0], "CPU, as before the move");

                // two controllers in one subnet, both IO systems with the same name (the reviewer, bug 176): is one IO system, reached in two ways, "the same"?
                Add("OrderNumber:6ES7 513-1AL02-0AB0/V2.9", "ZZ_Cpu_3");
                dynamic system3 = null;
                Do("third CPU into the first subnet, IO system with the first one's name", () => { Node(4).SetAttribute("Address", "192.168.0.200"); Node(4).ConnectToSubnet(net); system3 = First(Interfaces(made[4]), "IoControllers").CreateIoSystem("ZZ_Io"); });
                if (system3 != null)
                {
                    Do("ET 2: to the third CPU", () => { Connector(3).DisconnectFromIoSystem(); Connector(3).ConnectToIoSystem(system3); });
                    object Through(int cpu) => First(Interfaces(made[cpu]), "IoControllers").IoSystem;
                    var ways = new (string way, string of, object system)[]
                    {
                        ("created", "1", system), ("CPU 1", "1", Through(0)), ("ET 1", "1", Connector(2).ConnectedToIoSystem),
                        ("created", "3", system3), ("CPU 3", "3", Through(4)), ("ET 2", "3", Connector(3).ConnectedToIoSystem),
                    };
                    foreach (var w in ways) Console.WriteLine("    IO system " + w.of + " through " + w.way + ": name '" + ((dynamic)w.system).Name + "', number " + Get(w.system, "Number"));
                    for (var a = 0; a < ways.Length; a++)
                        for (var b = a + 1; b < ways.Length; b++)
                        {
                            bool equal = ways[a].system.Equals(ways[b].system), hash = ways[a].system.GetHashCode() == ways[b].system.GetHashCode();
                            Console.WriteLine("    " + ways[a].of + "/" + ways[a].way + " and " + ways[b].of + "/" + ways[b].way + ": Equals " + equal + ", same hash code " + hash + (equal == (ways[a].of == ways[b].of) ? "" : "   WRONG"));
                        }
                }
            }
            finally
            {
                foreach (var d in made) d.Delete();
                foreach (var s in subnets) s.Delete();
            }
            Console.WriteLine("left in the project: " + project.Devices.Count + " devices, " + project.Subnets.Count + " subnets (never saved here)");
        }
        return 0;
    }

    static void Keep()
    {
        Add("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "ZZ_Cpu");
        Add("OrderNumber:6ES7 513-1AL02-0AB0/V2.9", "ZZ_Cpu_2");
        for (var i = 1; i < 4; i++)
        {
            Add("OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "ZZ_Et_" + i);
            Plug(made[i + 1], "OrderNumber:6ES7 131-6BH01-0BA0/V0.0", "DI", 1); Plug(made[i + 1], "OrderNumber:6ES7 132-6BH01-0BA0/V0.0", "DQ", 2);
        }
        dynamic Node(int i) => nodes.First(n => n.name.StartsWith((string)made[i].Name + "/", StringComparison.Ordinal)).node;
        dynamic net = project.Subnets.Create("System:Subnet.Ethernet", "ZZ_Net"), net2 = project.Subnets.Create("System:Subnet.Ethernet", "ZZ_Net_2");
        Node(0).ConnectToSubnet(net);
        dynamic system = First(Interfaces(made[0]), "IoControllers").CreateIoSystem("ZZ_Io");
        Node(1).SetAttribute("Address", "10.1.1.1");
        Node(1).ConnectToSubnet(net2);
        First(Interfaces(made[1]), "IoControllers").CreateIoSystem("ZZ_Io");
        foreach (var i in new[] { 2, 3 }) { Node(i).ConnectToSubnet(net); First(Interfaces(made[i]), "IoConnectors").ConnectToIoSystem(system); }
        dynamic own = First(Interfaces(made[2]), "IoConnectors");
        own.SetAttribute("PnDeviceNumber", 77);
        own.SetAttribute("PnUpdateTimeAutoCalculation", false);
        own.SetAttribute("PnUpdateTime", 8000000L);
        own.SetAttribute("PnWatchdogFactor", 5);
        foreach (var line in State().OrderBy(s => s.Key, StringComparer.Ordinal)) if (line.Key.StartsWith("ZZ_Et", StringComparison.Ordinal)) Console.WriteLine(line.Key + " = " + line.Value);
        Console.WriteLine("left there: " + project.Devices.Count + " devices, " + project.Subnets.Count + " subnets, not saved");
    }

    /// <summary>For the window with the tags behind a port (item 44): ZZ_Et_2 has ZZ_Et_1 (first PLC) at its first port and ZZ_Et_3 (second PLC) at its second, both with %I100 and %Q100.</summary>
    static void Signals()
    {
        dynamic Node(int i) => nodes.First(n => n.name.StartsWith((string)made[i].Name + "/", StringComparison.Ordinal)).node;
        dynamic system = First(Interfaces(made[1]), "IoControllers").IoSystem;
        Node(4).SetAttribute("Address", "10.1.1.2");
        Node(4).ConnectToSubnet(Node(1).ConnectedSubnet);
        First(Interfaces(made[4]), "IoConnectors").ConnectToIoSystem(system);
        foreach (var i in new[] { 2, 4 }) { Start(made[i], "DI", 100); Start(made[i], "DQ", 100); }
        for (var i = 0; i < 2; i++)
        {
            dynamic tags = SoftwareOf(made[i].DeviceItems).TagTableGroup.TagTables.Create("ZZ_Io").Tags;
            string of = made[i].Name;
            tags.Create(of + "_Bit", "Bool", "%I100.3");
            tags.Create(of + "_Byte", "Byte", "%IB100");
            tags.Create(of + "_Out", "Bool", "%Q100.0");
            tags.Create(of + "_Elsewhere", "Bool", "%I50.0");
        }
        foreach (var i in new[] { 2, 3, 4 }) PortsOf(made[i].DeviceItems, (string)made[i].Name);
        Console.WriteLine(string.Join(", ", ports.Select(p => p.name)));
        dynamic P(string device, int nth) => ports.Where(p => p.name.StartsWith(device + "/", StringComparison.Ordinal)).ElementAt(nth).port;
        P("ZZ_Et_2", 0).ConnectToPort(P("ZZ_Et_1", 0));
        P("ZZ_Et_2", 1).ConnectToPort(P("ZZ_Et_3", 0));
        Console.WriteLine("tags and cables are there, not saved");
    }

    /// <summary>For item 50: devices of other makers in the first PLC's IO system, with tags on two of their inputs. No fail-safe module.</summary>
    static void Gsd()
    {
        const string murr = "GSD:GSDML-V2.3-MURRELEKTRONIK-MVK_MPNIO-20160928-093000.XML/", dio = "GSD:GSDML-V2.33-MURRELEKTRONIK-MVK_MPNIO_0125-20200417.XML/", cpx = "GSD:GSDML-V2.34-FESTO-CPX-20220412.XML/";
        dynamic net = nodes[0].node.ConnectedSubnet, system = First(Interfaces(made[0]), "IoControllers").IoSystem;
        void One(string head, string name, params (string type, string name, int slot, int start)[] modules)
        {
            Console.WriteLine(name + ": " + (Attempt(() =>
            {
                Add(head, name);
                dynamic device = made[made.Count - 1];
                foreach (var m in modules) Plug(device, m.type, m.name, m.slot);
                nodes.First(n => n.name.StartsWith(name + "/", StringComparison.Ordinal)).node.ConnectToSubnet(net);
                First(Interfaces(device), "IoConnectors").ConnectToIoSystem(system);
                foreach (var m in modules) Start(device, m.name, m.start);
            }) ?? "done"));
        }
        One(murr + "DAP/555280_V40", "ZZ_Block_1", (murr + "M/12", "Ports_03", 2, 300), (murr + "M/13", "Ports_47", 3, 301));
        One(dio + "DAP/55516", "ZZ_Block_2");
        One(cpx + "DAP/DAP CU R30", "ZZ_Cpx_1", (cpx + "M/CPX_016_000", "Doors", 1, 310));
        One(cpx + "DAP/DAP FO R30", "ZZ_Cpx_2", (cpx + "M/CPX_016_000", "Guards", 1, 320));
        dynamic tags = SoftwareOf(made[0].DeviceItems).TagTableGroup.TagTables.Create("ZZ_Gsd").Tags;
        tags.Create("ZZ_Block_Pin", "Bool", "%I300.3");
        tags.Create("ZZ_Cpx_Pin", "Bool", "%I310.4");
        tags.Create("ZZ_No_Module", "Bool", "%I900.0");
        Console.WriteLine("devices of other makers are there, not saved");
    }

    static dynamic SoftwareOf(dynamic items)
    {
        var type = UndoProbe.ApiType("Siemens.Engineering.HW.Features.SoftwareContainer");
        foreach (object item in (IEnumerable)items)
        {
            var get = new[] { item.GetType() }.Concat(item.GetType().GetInterfaces()).SelectMany(t => t.GetMethods()).First(m => m.Name == "GetService" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            dynamic container = get.MakeGenericMethod(type).Invoke(item, null);
            object software = container == null ? null : container.Software;
            if (software != null) return software;
            software = SoftwareOf(((dynamic)item).DeviceItems);
            if (software != null) return software;
        }
        return null;
    }

    static void Do(string what, Action act)
    {
        var before = State();
        Console.WriteLine(what + ": " + (Attempt(act) ?? "done") + Changes(before, State()));
    }

    static void Back(string what, Dictionary<string, string> wanted, Action act)
    {
        var said = Attempt(act);
        var left = Changes(wanted, State());
        Console.WriteLine(what + ": " + (said ?? "done") + (left == "" ? ", everything as before" : ", DIFFERENT from before" + left));
    }

    /// <summary>Network settings, subnet, IO system, the connector's settings and the I/O addresses of all stations.</summary>
    static Dictionary<string, string> State()
    {
        var all = Snapshot();
        foreach (var (name, node) in nodes) all[name + " subnet"] = node.ConnectedSubnet == null ? "none" : (string)node.ConnectedSubnet.Name;
        foreach (var device in made)
        {
            var n = 0;
            foreach (var net in Interfaces(device))
                foreach (dynamic c in (IEnumerable)net.IoConnectors)
                {
                    var key = device.Name + " connector " + n++;
                    all[key + " IO system"] = c.ConnectedToIoSystem == null ? "none" : (string)c.ConnectedToIoSystem.Name;
                    foreach (dynamic i in (IEnumerable)c.GetAttributeInfos()) all[key + "." + i.Name] = Convert.ToString((object)Get(c, (string)i.Name));
                }
            foreach (var (item, address) in (List<(string item, dynamic address)>)AddressesOf(device)) all[device.Name + "/" + item + " " + address.IoType] = address.StartAddress + " length " + address.Length;
        }
        return all;
    }

    static List<(string item, dynamic address)> AddressesOf(dynamic device)
    {
        var found = new List<(string, dynamic)>();
        void Walk(dynamic items, string at)
        {
            foreach (dynamic item in (IEnumerable)items)
            {
                foreach (dynamic a in (IEnumerable)item.Addresses) found.Add((at + item.Name, a));
                Walk(item.DeviceItems, at + item.Name + "/");
            }
        }
        Walk(device.DeviceItems, "");
        return found;
    }

    static dynamic Module(dynamic device, string name) => ((List<(string item, dynamic address)>)AddressesOf(device)).First(a => a.item.Split('/').Contains(name)).address;
    static void Start(dynamic device, string name, int start) => Module(device, name).StartAddress = start;
    static int StartOf(dynamic device, string name) => Module(device, name).StartAddress;

    static void Plug(dynamic device, string type, string name, int slot)
    {
        foreach (dynamic rack in (IEnumerable)device.DeviceItems) if (rack.CanPlugNew(type, name, slot)) { rack.PlugNew(type, name, slot); return; }
        throw new InvalidOperationException("no place for " + type);
    }
}

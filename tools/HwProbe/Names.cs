using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

/// <summary>HwProbe &lt;pid&gt; names V20|V21, see Program.cs: writing the PROFINET device name and the IP address (backlog item 26, step 2). Without the V20 types, so that it runs on V21 too.</summary>
static partial class NamesProbe
{
    static dynamic project;
    static readonly List<dynamic> made = new List<dynamic>();
    static readonly List<(string name, dynamic node)> nodes = new List<(string, dynamic)>();

    public static int Run(int pid, string version)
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
            dynamic subnet = null;
            try
            {
                Add("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "ZZ_Cpu");
                Add("OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "ZZ_Et_1");
                Add("OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "ZZ_Et_2");
                foreach (var (name, node) in nodes) { Console.WriteLine(name); foreach (dynamic i in (IEnumerable)node.GetAttributeInfos()) Console.WriteLine("    " + i.Name + " (" + i.AccessMode + ") = " + Get(node, (string)i.Name)); }

                Console.WriteLine("== alone, no subnet");
                Writes();

                subnet = project.Subnets.Create("System:Subnet.Ethernet", "ZZ_Net");
                foreach (var (name, node) in nodes) Step(name + ": into the subnet", () => node.ConnectToSubnet(subnet));
                Console.WriteLine("== in one subnet, no IO system");
                Writes();

                dynamic system = null;
                Step("IO system", () => system = First(Interfaces(made[0]), "IoControllers").CreateIoSystem("ZZ_Io"));
                if (system != null)
                {
                    for (var i = 1; i < 3; i++) { var d = made[i]; Step("into the IO system", () => First(Interfaces(d), "IoConnectors").ConnectToIoSystem(system)); }
                    Console.WriteLine("== in the IO system");
                    Writes();
                }
            }
            finally
            {
                foreach (var d in made) d.Delete();
                if (subnet != null) subnet.Delete();
            }
            Console.WriteLine("left in the project: " + project.Devices.Count + " devices, " + project.Subnets.Count + " subnets (never saved here)");
        }
        return 0;
    }

    static void Writes()
    {
        var et = nodes.First(n => n.name.StartsWith("ZZ_Et_1", StringComparison.Ordinal)).node;
        var cpu = nodes.First(n => n.name.StartsWith("ZZ_Cpu", StringComparison.Ordinal)).node;
        var other = nodes.First(n => n.name.StartsWith("ZZ_Et_2", StringComparison.Ordinal)).node;
        foreach (var (name, node) in new[] { ("ET", et), ("CPU", cpu) })
        {
            Try(name, node, "Address", "192.168.0.77");
            Try(name, node, "Address", "10.20.30.40");                       // another network than the subnet's others
            Try(name, node, "Address", (string)Get(other, "Address"));       // taken
            Try(name, node, "Address", "192.168.0.255");                     // broadcast
            Try(name, node, "Address", "192.168.0.0");                       // the network itself
            Try(name, node, "Address", "300.1.1.1");
            Try(name, node, "Address", "");
            Try(name, node, "SubnetMask", "255.255.0.0");
            Try(name, node, "SubnetMask", "255.0.255.0");
            Try(name, node, "PnDeviceName", "zz-new-name");
            Try(name, node, "PnDeviceNameAutoGeneration", false);
            Step(name + ": automatic name off", () => node.SetAttribute("PnDeviceNameAutoGeneration", false));
            Try(name, node, "PnDeviceName", "zz-new-name");
            Try(name, node, "PnDeviceName", (string)Get(other, "PnDeviceName"));   // taken
            Try(name, node, "PnDeviceName", "ZZ New_Name");
            Try(name, node, "PnDeviceName", "zz..name");
            Try(name, node, "PnDeviceName", "");
            Try(name, node, "PnDeviceName", new string('a', 300));
            Step(name + ": automatic name on again", () => node.SetAttribute("PnDeviceNameAutoGeneration", true));
        }
    }

    /// <summary>Writes one value, says everything that changed in any of the three stations, writes the old value back and says what stayed different.</summary>
    static void Try(string who, dynamic node, string attribute, object value)
    {
        var before = Snapshot();
        var old = Get(node, attribute);
        var watch = Stopwatch.StartNew();
        var said = Attempt(() => node.SetAttribute(attribute, value));
        var ms = watch.ElapsedMilliseconds;
        var text = Convert.ToString(value);
        Console.WriteLine(who + "." + attribute + " = '" + (text.Length > 40 ? text.Length + " characters" : text) + "' (" + ms + " ms): " + (said ?? "written") + Changes(before, Snapshot()));
        if (said != null && Changes(before, Snapshot()) == "") return;
        var back = Attempt(() => node.SetAttribute(attribute, old));
        var left = Changes(before, Snapshot());
        Console.WriteLine("    put back: " + (back ?? "written") + (left == "" ? ", everything as before" : ", STILL DIFFERENT" + left));
    }

    static void Step(string what, Action act) => Console.WriteLine(what + ": " + (Attempt(act) ?? "done"));

    static string Attempt(Action act)
    {
        try { act(); return null; }
        catch (Exception e)
        {
            var i = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
            return i.GetType().Name + ": " + i.Message.Replace("\r", "").Replace("\n", " / ");
        }
    }

    static Dictionary<string, string> Snapshot()
    {
        var all = new Dictionary<string, string>();
        foreach (var (name, node) in nodes)
            foreach (dynamic i in (IEnumerable)node.GetAttributeInfos()) all[name + "." + i.Name] = Convert.ToString((object)Get(node, (string)i.Name));
        return all;
    }

    static string Changes(Dictionary<string, string> before, Dictionary<string, string> after) =>
        string.Concat(before.Keys.Union(after.Keys).Where(k => (before.TryGetValue(k, out var a) ? a : "(not listed)") != (after.TryGetValue(k, out var b) ? b : "(not listed)"))
            .Select(k => "\n      " + k + ": " + (before.TryGetValue(k, out var a) ? a : "(not listed)") + " -> " + (after.TryGetValue(k, out var b) ? b : "(not listed)")));

    static object Get(dynamic node, string attribute)
    {
        try { return node.GetAttribute(attribute); }
        catch (Exception e) { return "(" + e.GetType().Name + ")"; }
    }

    static void Add(string type, string name)
    {
        dynamic device = project.Devices.CreateWithItem(type, name, name);
        made.Add(device);
        foreach (var net in Interfaces(device)) foreach (dynamic node in (IEnumerable)net.Nodes) if (Ethernet(node)) nodes.Add((name + "/" + node.Name, node));       // not the CPU's PROFIBUS interface
    }

    static dynamic First(List<dynamic> interfaces, string what) =>
        interfaces.Where(n => ((IEnumerable)n.Nodes).Cast<object>().Any(o => Ethernet(o))).SelectMany(n => ((IEnumerable)(what == "IoControllers" ? n.IoControllers : n.IoConnectors)).Cast<object>()).First();

    static bool Ethernet(dynamic node) => Convert.ToString((object)Get(node, "NodeType")) == "Ethernet";

    static List<dynamic> Interfaces(dynamic device)
    {
        var type = UndoProbe.ApiType("Siemens.Engineering.HW.Features.NetworkInterface");
        var found = new List<dynamic>();
        void Walk(dynamic items)
        {
            foreach (object item in (IEnumerable)items)
            {
                var get = new[] { item.GetType() }.Concat(item.GetType().GetInterfaces()).SelectMany(t => t.GetMethods()).First(m => m.Name == "GetService" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
                var net = get.MakeGenericMethod(type).Invoke(item, null);
                if (net != null) found.Add(net);
                Walk(((dynamic)item).DeviceItems);
            }
        }
        Walk(device.DeviceItems);
        return found;
    }
}

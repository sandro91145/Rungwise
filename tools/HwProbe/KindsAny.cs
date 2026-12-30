using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

/// <summary>HwProbe &lt;pid&gt; kinds|plcs V20|V21, see Program.cs: Classification beside the full walk for backlog item 30, without the V20 types, so that it runs on V21 too.</summary>
static class KindsAnyProbe
{
    static object Software(object item)
    {
        var container = UndoProbe.ApiType("Siemens.Engineering.HW.Features.SoftwareContainer");
        var get = item.GetType().GetMethods().First(m => m.Name == "GetService" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
        dynamic service = get.MakeGenericMethod(container).Invoke(item, null);
        return service == null ? null : (object)service.Software;
    }

    static string Kind(object item) { try { return Convert.ToString(((dynamic)item).Classification); } catch (Exception e) { return e.GetType().Name; } }

    static IEnumerable<object> Below(dynamic items)
    {
        foreach (var item in ((IEnumerable)items).Cast<object>())
        {
            yield return item;
            foreach (var child in Below(((dynamic)item).DeviceItems)) yield return child;
        }
    }

    static IEnumerable<object> InGroup(dynamic group)
    {
        foreach (var d in ((IEnumerable)group.Devices).Cast<object>()) yield return d;
        foreach (var g in ((IEnumerable)group.Groups).Cast<object>()) foreach (var d in InGroup(g)) yield return d;
    }

    static IDisposable Attach(int pid, string version)
    {
        UndoProbe.Load(version);
        dynamic process = ((IEnumerable)UndoProbe.ApiType("Siemens.Engineering.TiaPortal").GetMethod("GetProcesses", Type.EmptyTypes).Invoke(null, null)).Cast<object>().FirstOrDefault(p => ((dynamic)p).Id == pid)
            ?? throw new InvalidOperationException("No TIA Portal " + version + " process " + pid + ".");
        return process.Attach();
    }

    /// <summary>The same PLCs both ways in the open project, and what each way costs. Reads only.</summary>
    public static int Plcs(int pid, string version)
    {
        using (var portal = Attach(pid, version))
        {
            dynamic project = ((IEnumerable)((dynamic)portal).Projects).Cast<object>().First();
            string path = project.Path.FullName;
            if (path.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            var clock = Stopwatch.StartNew();
            var devices = ((IEnumerable)project.Devices).Cast<object>().ToList();
            foreach (var g in ((IEnumerable)project.DeviceGroups).Cast<object>()) devices.AddRange(InGroup(g));
            devices.AddRange(((IEnumerable)project.UngroupedDevicesGroup.Devices).Cast<object>());   // a system group: it has no groups below it
            var items = devices.SelectMany(d => (IEnumerable<object>)Below(((dynamic)d).DeviceItems)).ToList();
            var listing = clock.ElapsedMilliseconds;
            clock.Restart();
            var kinds = items.Select(Kind).ToList();
            var asking = clock.ElapsedMilliseconds;
            clock.Restart();
            var plcs = items.Select(i => Software(i)?.GetType().Name == "PlcSoftware").ToList();
            Console.WriteLine(Path.GetFileName(path) + ": " + devices.Count + " devices, " + items.Count + " items (listed in " + listing + " ms); " + kinds.Count(k => k == "CPU") + " classified CPU (" + asking + " ms), " + plcs.Count(p => p) +
                              " with PLC software (" + clock.ElapsedMilliseconds + " ms), " + Enumerable.Range(0, items.Count).Count(i => plcs[i] && kinds[i] != "CPU") + " of them not classified CPU");
        }
        return 0;
    }

    /// <summary>One station of each kind in an empty ZZ_ project, taken out again. Never saves. No fail-safe one.</summary>
    public static int Kinds(int pid, string version, IEnumerable<(string what, string search)> wanted)
    {
        using (var portal = Attach(pid, version))
        {
            dynamic project = ((IEnumerable)((dynamic)portal).Projects).Cast<object>().First();
            string path = project.Path.FullName;
            if (path.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0 || !Path.GetFileName(path).StartsWith("ZZ_", StringComparison.Ordinal) || project.Devices.Count > 0)
                throw new InvalidOperationException("Refused: only an empty ZZ_ project whose path contains _Test.");
            var made = new List<object>();
            var missed = 0;
            try
            {
                foreach (var (what, search) in wanted)
                {
                    var found = ((IEnumerable)((dynamic)portal).HardwareCatalog.Find(search)).Cast<object>().Select(e => (id: (string)((dynamic)e).TypeIdentifier ?? "", name: (string)((dynamic)e).TypeName ?? ""))
                        .Where(e => (e.id.StartsWith("OrderNumber:", StringComparison.Ordinal) || e.id.StartsWith("System:", StringComparison.Ordinal)) && !Regex.IsMatch(e.name, @"\d[A-Z]*F\b|\bT?F\b|fail-?safe", RegexOptions.IgnoreCase)).ToList();
                    Console.WriteLine("\n=== " + what + " (" + search + "): " + found.Count + " in the catalogue that are not fail-safe");
                    foreach (var (id, name) in found.AsEnumerable().Reverse().Take(4))
                        try
                        {
                            var own = "ZZ_Kind_" + (made.Count + 1);
                            object device = project.Devices.CreateWithItem(id, own, own);
                            made.Add(device);
                            Console.WriteLine(id + " | " + name);
                            foreach (var item in Below(((dynamic)device).DeviceItems))
                            {
                                var kind = Kind(item);
                                var software = Software(item)?.GetType().Name;
                                if (software == null && kind != "CPU") continue;
                                Console.WriteLine("   " + ((dynamic)item).Name + ": Classification " + kind + ", software " + (software ?? "none"));
                                if (software == "PlcSoftware" && kind != "CPU") missed++;
                            }
                            break;
                        }
                        catch (Exception e) { Console.WriteLine("not possible: " + id + ": " + (e.InnerException ?? e).Message.Split('\n')[0].Trim()); }
                }
            }
            finally { foreach (dynamic d in made) try { d.Delete(); } catch (Exception e) { Console.WriteLine("not deleted: " + e.Message.Split('\n')[0]); } }
            Console.WriteLine("\n" + made.Count + " stations, " + missed + " items with PLC software that Classification CPU would miss; left in the project: " + project.Devices.Count + " (never saved here)");
        }
        return 0;
    }
}

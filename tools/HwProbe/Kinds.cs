using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

/// <summary>HwProbe &lt;pid&gt; kinds, see Program.cs: the PLCs that are no plain S7-1500, for backlog item 30.</summary>
static class KindsProbe
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(int pid)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.Id == pid) ?? throw new InvalidOperationException("No TIA Portal V20 process " + pid + ".");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            var path = project.Path.FullName;
            if (path.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0 || !Path.GetFileName(path).StartsWith("ZZ_", StringComparison.Ordinal) || project.Devices.Count > 0)
                throw new InvalidOperationException("Refused: only an empty ZZ_ project whose path contains _Test.");
            var made = new List<Device>();
            var wrong = 0;
            try
            {
                foreach (var (what, search) in WantedKinds.All)
                {
                    var found = portal.HardwareCatalog.Find(search).Where(e => (e.TypeIdentifier ?? "").StartsWith("OrderNumber:", StringComparison.Ordinal) || (e.TypeIdentifier ?? "").StartsWith("System:Device", StringComparison.Ordinal)).ToList();
                    Console.WriteLine("\n=== " + what + " (" + search + "): " + found.Count + " in the catalogue");
                    Device device = null;
                    // the newest first; a few tries, since not every entry can be a station of its own
                    foreach (var entry in found.AsEnumerable().Reverse().Take(4))
                        try
                        {
                            var name = "ZZ_Kind_" + (made.Count + 1);
                            device = project.Devices.CreateWithItem(entry.TypeIdentifier, name, name);
                            made.Add(device);
                            Console.WriteLine(entry.TypeIdentifier + " | " + entry.TypeName);
                            break;
                        }
                        catch (Exception e) { Console.WriteLine("not possible: " + entry.TypeIdentifier + ": " + e.Message.Split('\n')[0].Trim()); }
                    if (device != null) wrong += Compare(device);
                }
            }
            finally { foreach (var d in made) try { d.Delete(); } catch (Exception e) { Console.WriteLine("not deleted: " + e.Message.Split('\n')[0]); } }
            Console.WriteLine("\n" + made.Count + " stations, " + wrong + " with PLC software that Classification CPU would miss; left in the project: " + project.Devices.Count + " (never saved here)");
        }
        return 0;
    }

    static int Compare(Device device)
    {
        var missed = 0;
        foreach (var item in Below(device.DeviceItems))
        {
            string kind;
            try { kind = item.Classification.ToString(); } catch (Exception e) { kind = e.GetType().Name; }
            var software = item.GetService<SoftwareContainer>()?.Software;
            if (software == null && kind != "CPU") continue;
            Console.WriteLine("   " + item.Name + ": Classification " + kind + ", software " + (software == null ? "none" : software.GetType().Name));
            if (software is PlcSoftware && kind != "CPU") missed++;
        }
        Console.WriteLine("   (kind of device: " + device.TypeIdentifier + ")");
        return missed;
    }

    static IEnumerable<DeviceItem> Below(DeviceItemComposition items)
    {
        foreach (var item in items) { yield return item; foreach (var child in Below(item.DeviceItems)) yield return child; }
    }
}

static class WantedKinds
{
    // standard CPUs only, no fail-safe one; what this catalogue does not have is said and left out
    internal static readonly (string what, string search)[] All =
    {
        ("S7-1500", "6ES7 516-3AN02-0AB0"), ("a second S7-1500", "6ES7 513-1AL02-0AB0"), ("CPU of an ET 200SP", "6ES7 512-1DK01-0AB0"), ("ET 200SP head, no CPU", "6ES7 155-6AU01-0BN0"),
        ("S7-1200", "6ES7 214-1AG40-0XB0"), ("S7-300", "6ES7 315-2EH14-0AB0"), ("S7-400", "6ES7 414-3EM07-0AB0"), ("S7-1500R, redundant", "6ES7 513-1RL00-0AB0"), ("S7-1500H, redundant", "6ES7 517-3HP00-0AB0"),
        ("drive controller", "6ES7 615-4DF10-0AB0"), ("ET 200pro CPU", "6ES7 516-2PN00-0AB0"), ("software controller", "CPU 1505SP"), ("software controller", "CPU 1507S"), ("software controller", "CPU 1508S"), ("open controller", "6ES7 677-2"), ("PC station", "PC station"), ("panel, no PLC", "6AV2 124-0GC01-0AX0"),
    };
}

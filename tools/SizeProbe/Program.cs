using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;

// SizeProbe <ZZ_db>
//   Attaches to the TIA Portal V20 whose open project's path contains "_Test" and shows, for each member of that compiled
//   DB, what TIA Portal says about where it lies: its attributes and the interface snapshot's export. Read-only.
//   For "Sizes as TIA Portal counts them" (reviewer, 2026-12-07): TypeSizes must never come out smaller than TIA Portal.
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
        if (args.Length != 1 || !args[0].StartsWith("ZZ_", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("SizeProbe <ZZ_db>");
            return 2;
        }
        try { return Probe.Run(args[0]); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

static class Probe
{
    [MethodImpl(MethodImplOptions.NoInlining)]   // the Siemens types are resolved only after Main installed the resolver
    public static int Run(string dbName)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.ProjectPath != null && p.ProjectPath.FullName.Contains("_Test"))
                      ?? throw new InvalidOperationException("No TIA Portal V20 with a _Test project open.");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            var plc = Devices(project.Devices, project.DeviceGroups).SelectMany(d => Items(d.DeviceItems))
                .Select(i => i.GetService<SoftwareContainer>()?.Software as PlcSoftware).First(s => s != null);
            var db = Blocks(plc.BlockGroup).FirstOrDefault(b => b.Name == dbName) ?? throw new InvalidOperationException(dbName + " not found.");
            Console.WriteLine($"{project.Path.FullName}: {db.Name} ({db.GetType().Name}, consistent {db.IsConsistent})");

            Console.WriteLine("--- block attributes (a length here gives the size of a DB with one member)");
            foreach (var info in db.GetAttributeInfos())
            {
                object value;
                try { value = db.GetAttribute(info.Name); } catch (Exception e) { value = "(" + e.GetType().Name + ")"; }
                Console.WriteLine("  " + info.Name + "=" + value);
            }

            Console.WriteLine("--- member attributes");
            var sections = ((GlobalDB)db).Interface.Members;
            var members = sections.ToList();
            foreach (var m in members)
            {
                var parts = new List<string>();
                foreach (var info in m.GetAttributeInfos())
                {
                    object value;
                    try { value = m.GetAttribute(info.Name); } catch (Exception e) { value = "(" + e.GetType().Name + ")"; }
                    parts.Add(info.Name + "=" + value);
                }
                Console.WriteLine(m.Name + ": " + string.Join(", ", parts));
            }

            Console.WriteLine("--- interface snapshot");
            try
            {
                var snapshot = db.GetService<InterfaceSnapshot>();
                if (snapshot == null) Console.WriteLine("no snapshot service");
                else
                {
                    var file = new FileInfo(Path.Combine(Path.GetTempPath(), "ZZ_SizeProbe_" + Guid.NewGuid().ToString("N") + ".xml"));
                    snapshot.Export(file, ExportOptions.None);
                    foreach (var line in File.ReadAllLines(file.FullName).Where(l => l.IndexOf("Offset", StringComparison.OrdinalIgnoreCase) >= 0 || l.Contains("<Member ") || l.Contains("<Value")).Take(80))
                        Console.WriteLine("  " + line.Trim());
                    file.Delete();
                }
            }
            catch (Exception e) { Console.WriteLine("snapshot failed: " + e.Message.Split('\n')[0]); }
        }
        return 0;
    }

    static IEnumerable<PlcBlock> Blocks(PlcBlockGroup g) => g.Blocks.Concat(g.Groups.SelectMany(Blocks));
    static IEnumerable<Device> Devices(DeviceComposition devices, DeviceUserGroupComposition groups) =>
        devices.Concat(groups.SelectMany(g => Devices(g.Devices, g.Groups)));
    static IEnumerable<DeviceItem> Items(DeviceItemComposition items) => items.SelectMany(i => new[] { i }.Concat(Items(i.DeviceItems)));
}

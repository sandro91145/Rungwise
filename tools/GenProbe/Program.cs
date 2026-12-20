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
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Types;

// GenProbe <source.scl> <plain|group|typegroup> <folder>
//   Attaches to the TIA Portal V20 whose open project's path contains "_Test" and generates the source there:
//   plain     = GenerateBlocksFromSource(None), what the bridge does today (blocks land in the root);
//   group     = GenerateBlocksFromSource(<block folder>, None);
//   typegroup = GenerateBlocksFromSource(<type folder>, None).
//   The folder (ZZ_ only) is created when missing. Prints the time and where every block and PLC data type named ZZ_Gen*
//   is afterwards. Changes the project: close it without saving afterwards (found 2026-12-07: new blocks in a folder on
//   the F-CPU copy spent most of a source write being moved into the folder).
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
        if (args.Length != 3 || !new[] { "plain", "group", "typegroup" }.Contains(args[1]) || !args[2].StartsWith("ZZ_", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("GenProbe <source.scl> <plain|group|typegroup> <ZZ_folder>");
            return 2;
        }
        try { return Probe.Run(Path.GetFullPath(args[0]), args[1], args[2]); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

static class Probe
{
    [MethodImpl(MethodImplOptions.NoInlining)]   // the Siemens types are resolved only after Main installed the resolver
    public static int Run(string source, string mode, string folder)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.ProjectPath != null && p.ProjectPath.FullName.Contains("_Test"))
                      ?? throw new InvalidOperationException("No TIA Portal V20 with a _Test project open.");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            var plc = Devices(project.Devices, project.DeviceGroups).SelectMany(d => Items(d.DeviceItems))
                .Select(i => i.GetService<SoftwareContainer>()?.Software as PlcSoftware).First(s => s != null);
            Console.WriteLine("project " + project.Path.FullName + ", PLC " + plc.Name + ", mode " + mode);
            Show(plc, "before");
            var watch = Stopwatch.StartNew();
            var external = plc.ExternalSourceGroup.ExternalSources.CreateFromFile("ZZ_GenProbe_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".scl", source);
            try
            {
                if (mode == "plain") external.GenerateBlocksFromSource(GenerateBlockOption.None);
                else if (mode == "group")
                {
                    var g = plc.BlockGroup.Groups.Find(folder) ?? plc.BlockGroup.Groups.Create(folder);
                    Console.WriteLine($"folder ready {watch.ElapsedMilliseconds} ms");
                    external.GenerateBlocksFromSource(g, GenerateBlockOption.None);
                }
                else
                {
                    var g = plc.TypeGroup.Groups.Find(folder) ?? plc.TypeGroup.Groups.Create(folder);
                    Console.WriteLine($"folder ready {watch.ElapsedMilliseconds} ms");
                    external.GenerateBlocksFromSource(g, GenerateBlockOption.None);
                }
                Console.WriteLine($"generated in {watch.ElapsedMilliseconds} ms");
            }
            catch (Exception e) { Console.WriteLine($"generate failed after {watch.ElapsedMilliseconds} ms: " + e.Message.Split('\n')[0].Trim()); }
            finally { external.Delete(); }
            Show(plc, "after");
        }
        return 0;
    }

    static void Show(PlcSoftware plc, string when)
    {
        foreach (var (b, path) in Blocks(plc.BlockGroup, "Program blocks").Where(x => x.Item1.Name.StartsWith("ZZ_Gen", StringComparison.Ordinal)))
            Console.WriteLine($"{when}: block {b.Name} ({b.GetType().Name}, consistent {b.IsConsistent}) in {path}");
        foreach (var (t, path) in Types(plc.TypeGroup, "PLC data types").Where(x => x.Item1.Name.StartsWith("ZZ_Gen", StringComparison.Ordinal)))
            Console.WriteLine($"{when}: type {t.Name} in {path}");
    }

    static IEnumerable<(PlcBlock, string)> Blocks(PlcBlockGroup g, string path) =>
        g.Blocks.Select(b => (b, path)).Concat(g.Groups.SelectMany(s => Blocks(s, path + "/" + s.Name)));
    static IEnumerable<(PlcType, string)> Types(PlcTypeGroup g, string path) =>
        g.Types.Select(t => (t, path)).Concat(g.Groups.SelectMany(s => Types(s, path + "/" + s.Name)));
    static IEnumerable<Device> Devices(DeviceComposition devices, DeviceUserGroupComposition groups) =>
        devices.Concat(groups.SelectMany(g => Devices(g.Devices, g.Groups)));
    static IEnumerable<DeviceItem> Items(DeviceItemComposition items) => items.SelectMany(i => new[] { i }.Concat(Items(i.DeviceItems)));
}

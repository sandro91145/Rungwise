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

// ExportProbe <output folder> [--languages LAD,FBD,GRAPH]
//   Attaches to the TIA Portal V20 that has a project open and exports every block in those languages (default LAD, FBD,
//   GRAPH, also their F_ variants) of every PLC to <output folder>\<PLC>\<block>.xml. Read-only: blocks that are know-how
//   protected or inconsistent are listed and skipped, nothing is compiled. Keep the folder outside the repository: library
//   blocks carry their owners' copyright.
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
        if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("ExportProbe <output folder> [--languages LAD,FBD,GRAPH]");
            return 2;
        }
        try { return Probe.Run(args); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

static class Probe
{
    [MethodImpl(MethodImplOptions.NoInlining)]   // the Siemens types are resolved only after Main installed the resolver
    public static int Run(string[] args)
    {
        var output = Path.GetFullPath(args[0]);
        var at = Array.IndexOf(args, "--languages");
        var languages = new HashSet<string>((at >= 0 && at + 1 < args.Length ? args[at + 1] : "LAD,FBD,GRAPH")
            .Split(',').Select(l => l.Trim().ToUpperInvariant()), StringComparer.OrdinalIgnoreCase);

        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.ProjectPath != null)
                      ?? throw new InvalidOperationException("No TIA Portal V20 with an open project.");
        var exported = 0; var skipped = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            Console.WriteLine("project " + project.Path.FullName + " -> " + output);
            var plcs = Devices(project.Devices, project.DeviceGroups).SelectMany(d => Items(d.DeviceItems))
                .Select(i => i.GetService<SoftwareContainer>()?.Software as PlcSoftware).Where(s => s != null).ToList();
            foreach (var plc in plcs)
            {
                var folder = Path.Combine(output, Safe(plc.Name));
                Directory.CreateDirectory(folder);
                foreach (var block in Blocks(plc.BlockGroup))
                {
                    var language = block.ProgrammingLanguage.ToString();
                    if (!languages.Contains(language.StartsWith("F_", StringComparison.Ordinal) ? language.Substring(2) : language)) continue;
                    string why = null;
                    if (block.IsKnowHowProtected) why = "know-how protected";
                    else if (!block.IsConsistent) why = "inconsistent (not compiled)";
                    if (why == null)
                    {
                        var file = new FileInfo(Path.Combine(folder, Safe(block.Name) + ".xml"));
                        try
                        {
                            if (file.Exists) file.Delete();
                            block.Export(file, ExportOptions.None);
                            exported++;
                            Console.WriteLine($"exported {plc.Name}/{block.Name} ({language})");
                            continue;
                        }
                        catch (Exception e) { why = e.Message.Split('\n')[0].Trim(); }
                    }
                    skipped++;
                    Console.WriteLine($"skipped  {plc.Name}/{block.Name} ({language}): {why}");
                }
            }
        }
        Console.WriteLine($"{exported} exported, {skipped} skipped, {watch.Elapsed.TotalSeconds:0} s");
        return 0;
    }

    static string Safe(string name) => new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());

    static IEnumerable<PlcBlock> Blocks(PlcBlockGroup g) => g.Blocks.Concat(g.Groups.SelectMany(Blocks));
    static IEnumerable<Device> Devices(DeviceComposition devices, DeviceUserGroupComposition groups) =>
        devices.Concat(groups.SelectMany(g => Devices(g.Devices, g.Groups)));
    static IEnumerable<DeviceItem> Items(DeviceItemComposition items) => items.SelectMany(i => new[] { i }.Concat(Items(i.DeviceItems)));
}

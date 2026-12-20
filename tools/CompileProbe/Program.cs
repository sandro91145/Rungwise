using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;

// CompileProbe <block> [...]   compiles each block on its own twice, in the open project (path must contain "_Test"; only ZZ_
//                              blocks), and prints what changed each time: its attributes and its generated source. Saves nothing.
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
        if (args.Length == 0 || args.Any(a => !a.StartsWith("ZZ_"))) { Console.Error.WriteLine("CompileProbe <ZZ_block> [...]"); return 2; }
        try { return Probe.Run(args); }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
    }
}

static class Probe
{
    [MethodImpl(MethodImplOptions.NoInlining)]   // the Siemens types are resolved only after Main installed the resolver
    public static int Run(string[] names)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.ProjectPath != null)
                      ?? throw new InvalidOperationException("No TIA Portal V20 with an open project.");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            var software = project.Devices.SelectMany(d => d.DeviceItems.SelectMany(Flatten))
                .Select(i => i.GetService<SoftwareContainer>()?.Software).OfType<PlcSoftware>().First();
            foreach (var name in names)
            {
                var block = software.BlockGroup.Blocks.Find(name) ?? throw new InvalidOperationException("No block '" + name + "' in the root of Program blocks.");
                var before = State(software, block);
                Console.WriteLine("=== " + name);
                foreach (var a in before.Where(a => a.Key.EndsWith("Date") || a.Key == "IsConsistent")) Console.WriteLine("  " + a.Key + " = " + a.Value);
                for (var round = 1; round <= 2; round++)
                {
                    var result = block.GetService<ICompilable>().Compile();
                    var after = State(software, block);
                    var changed = after.Where(a => !before.TryGetValue(a.Key, out var old) || old != a.Value).ToList();
                    Console.WriteLine("  compile " + round + ": " + result.State + ", errors " + result.ErrorCount + "; changed: " + (changed.Count == 0 ? "nothing" : ""));
                    foreach (var a in changed) Console.WriteLine("    " + a.Key + " -> " + a.Value);
                    before = after;
                }
            }
        }
        return 0;
    }

    static Dictionary<string, string> State(PlcSoftware software, PlcBlock block)
    {
        var state = new Dictionary<string, string>();
        foreach (var info in block.GetAttributeInfos())
        {
            object value;
            try { value = block.GetAttribute(info.Name); } catch (Exception e) { value = "(" + e.GetType().Name + ")"; }
            state[info.Name] = value is DateTime d ? d.ToString("yyyy-MM-dd HH:mm:ss.fffffff") : value?.ToString();
        }
        var file = new FileInfo(Path.Combine(Path.GetTempPath(), "compileprobe-" + Guid.NewGuid().ToString("N") + ".scl"));
        try { software.ExternalSourceGroup.GenerateSource(new[] { block }, file, GenerateOptions.None); state["(source)"] = File.ReadAllText(file.FullName); }
        catch (Exception e) { state["(source)"] = e.GetType().Name; }
        finally { if (File.Exists(file.FullName)) File.Delete(file.FullName); }
        return state;
    }

    static IEnumerable<DeviceItem> Flatten(DeviceItem item) => new[] { item }.Concat(item.DeviceItems.SelectMany(Flatten));
}

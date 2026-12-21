using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

// XrefProbe <name> [<name> ...] [--all] [--system]
//   Attaches to the TIA Portal V20 that has a project open and prints, for each block, PLC data type, tag table or tag
//   of that name, what TIA Portal's own cross-reference list says (sources, the objects referring to them, locations).
//   --all lists objects without references too. Blocks under System blocks (F-I/O DBs, F-system blocks) are searched
//   too; --system also lists every block there with its group, type and language. Read-only: it changes nothing.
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
        if (args.Length == 0 || args.All(a => a == "--all")) { Console.Error.WriteLine("XrefProbe <name> [<name> ...] [--all] [--system]"); return 2; }
        try { return Probe.Run(args); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

static class Probe
{
    [MethodImpl(MethodImplOptions.NoInlining)]   // the Siemens types are resolved only after Main installed the resolver
    public static int Run(string[] args)
    {
        var all = args.Contains("--all");
        var names = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.ProjectPath != null)
                      ?? throw new InvalidOperationException("No TIA Portal V20 with an open project.");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            Console.WriteLine("project " + project.Path.FullName);
            var plcs = Devices(project.Devices, project.DeviceGroups).SelectMany(d => Items(d.DeviceItems))
                .Select(i => i.GetService<SoftwareContainer>()?.Software as PlcSoftware).Where(s => s != null).ToList();
            if (args.Contains("--system"))
                foreach (var plc in plcs)
                    foreach (var (path, b) in SystemBlocks(plc))
                        Console.WriteLine($"system {plc.Name} | {path} | {b.Name} | {b.GetType().Name} | {Attr(b, "ProgrammingLanguage")} | number {Attr(b, "Number")}");
            foreach (var name in names)
            {
                var found = plcs.SelectMany(plc => Find(plc, name)).ToList();
                if (found.Count == 0) { Console.WriteLine($"== {name}: not found"); continue; }
                foreach (var (kind, obj) in found)
                {
                    var service = ((IEngineeringServiceProvider)obj).GetService<CrossReferenceService>();
                    Console.WriteLine($"== {name} ({kind})");
                    if (service == null) { Console.WriteLine("   no CrossReferenceService"); continue; }
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var result = service.GetCrossReferences(all ? CrossReferenceFilter.AllObjects : CrossReferenceFilter.ObjectsWithReferences);
                    foreach (var source in result.Sources) Print(source, "   ");
                    Console.WriteLine($"   ({watch.ElapsedMilliseconds} ms)");
                }
            }
        }
        return 0;
    }

    static void Print(SourceObject source, string indent)
    {
        Console.WriteLine($"{indent}source {source.Name} [{source.TypeName}]{Opt("addr", source.Address)}{Opt("path", source.Path)}");
        foreach (var reference in source.References)
        {
            Console.WriteLine($"{indent}  ref {reference.Name} [{reference.TypeName}]{Opt("addr", reference.Address)}{Opt("path", reference.Path)}{Opt("device", reference.Device)}");
            foreach (var at in reference.Locations)
                Console.WriteLine($"{indent}    at {at.Name} | {at.Access} | {at.ReferenceType}{Opt("loc", at.ReferenceLocation)}" +
                                  $"{Opt("as", at.ReferencedAsName)}{Opt("addr", at.Address)}{Opt("type", at.TypeName)}");
        }
        foreach (var child in source.Children) Print(child, indent + "  ");
    }

    static string Opt(string label, string value) => string.IsNullOrEmpty(value) ? "" : $" | {label}={value}";

    static IEnumerable<(string, object)> Find(PlcSoftware plc, string name)
    {
        foreach (var b in Blocks(plc.BlockGroup)) if (Same(b.Name, name)) yield return (b.GetType().Name, b);
        foreach (var (path, b) in SystemBlocks(plc)) if (Same(b.Name, name)) yield return (b.GetType().Name + " in System blocks/" + path, b);
        foreach (var t in Types(plc.TypeGroup)) if (Same(t.Name, name)) yield return ("PlcType", t);
        foreach (var table in Tables(plc.TagTableGroup))
        {
            if (Same(table.Name, name)) yield return ("PlcTagTable", table);
            foreach (var tag in table.Tags) if (Same(tag.Name, name)) yield return ("PlcTag in " + table.Name, tag);
        }
    }

    static bool Same(string a, string b) => string.Equals(a, b.Trim('"'), StringComparison.OrdinalIgnoreCase);

    static IEnumerable<PlcBlock> Blocks(PlcBlockGroup g) => g.Blocks.Concat(g.Groups.SelectMany(Blocks));
    static IEnumerable<(string, PlcBlock)> SystemBlocks(PlcSoftware plc) =>
        plc.BlockGroup is PlcBlockSystemGroup root ? root.SystemBlockGroups.SelectMany(g => SystemBlocks(g, g.Name)) : Enumerable.Empty<(string, PlcBlock)>();
    static IEnumerable<(string, PlcBlock)> SystemBlocks(PlcSystemBlockGroup g, string path) =>
        g.Blocks.Select(b => (path, b)).Concat(g.Groups.SelectMany(s => SystemBlocks(s, path + "/" + s.Name)));
    static string Attr(PlcBlock b, string name) { try { return Convert.ToString(b.GetAttribute(name)); } catch (Exception) { return "?"; } }
    static IEnumerable<PlcType> Types(PlcTypeGroup g) => g.Types.Concat(g.Groups.SelectMany(Types));
    static IEnumerable<PlcTagTable> Tables(PlcTagTableGroup g) => g.TagTables.Concat(g.Groups.SelectMany(Tables));
    static IEnumerable<Device> Devices(DeviceComposition devices, DeviceUserGroupComposition groups) =>
        devices.Concat(groups.SelectMany(g => Devices(g.Devices, g.Groups)));
    static IEnumerable<DeviceItem> Items(DeviceItemComposition items) => items.SelectMany(i => new[] { i }.Concat(Items(i.DeviceItems)));
}

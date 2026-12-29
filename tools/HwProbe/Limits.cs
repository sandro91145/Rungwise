using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

/// <summary>HwProbe &lt;pid&gt; limits, see Program.cs: how much %M, %I and %Q a CPU has, asked of the compiler (backlog item 31).</summary>
static class LimitsProbe
{
    static readonly int[] Borders = { 1024, 2048, 4096, 8192, 16384, 32768 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(int pid, string[] orders)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.Id == pid) ?? throw new InvalidOperationException("No TIA Portal V20 process " + pid + ".");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            var path = project.Path.FullName;
            if (path.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0 || !Path.GetFileName(path).StartsWith("ZZ_", StringComparison.Ordinal) || project.Devices.Count > 0)
                throw new InvalidOperationException("Refused: only an empty ZZ_ project whose path contains _Test.");
            foreach (var order in orders)
            {
                var watch = Stopwatch.StartNew();
                var entry = portal.HardwareCatalog.Find(order).LastOrDefault(e => (e.TypeIdentifier ?? "").StartsWith("OrderNumber:" + order, StringComparison.Ordinal));
                if (entry == null) { Console.WriteLine(order + ": not in this catalogue"); continue; }
                Device device = null;
                try
                {
                    device = project.Devices.CreateWithItem(entry.TypeIdentifier, "ZZ_Limits", "ZZ_Limits");
                    Console.WriteLine(entry.TypeIdentifier + " | " + entry.TypeName + " | " + Ask(Plc(device.DeviceItems)) + " | " + watch.ElapsedMilliseconds + " ms");
                }
                catch (Exception e) { Console.WriteLine(entry.TypeIdentifier + ": " + e.Message.Split('\n')[0].Trim()); }
                finally { device?.Delete(); }
            }
            Console.WriteLine("left in the project: " + project.Devices.Count + " (never saved here)");
        }
        return 0;
    }

    /// <summary>A tag on both sides of each border, a block of its own for each, one compile: which blocks fail?</summary>
    static string Ask(PlcSoftware plc)
    {
        var tags = new List<(string name, string type, string address, char area, int border, bool inside)>();
        foreach (var area in "MIQ")
            foreach (var b in Borders)
            {
                void Add(string type, string address, bool inside) => tags.Add(("ZZ_" + tags.Count.ToString("000"), type, address, area, b, inside));
                Add("Bool", "%" + area + (b - 1) + ".7", true); Add("Bool", "%" + area + b + ".0", false);
                Add("Byte", "%" + area + "B" + (b - 1), true); Add("Byte", "%" + area + "B" + b, false);
                Add("Word", "%" + area + "W" + (b - 2), true); Add("Word", "%" + area + "W" + (b - 1), false);
                Add("DWord", "%" + area + "D" + (b - 4), true); Add("DWord", "%" + area + "D" + (b - 3), false);
            }
        var table = plc.TagTableGroup.TagTables.Create("ZZ_Limits");
        var notStored = new List<string>();
        var source = new StringBuilder();
        foreach (var t in tags)
        {
            try { table.Tags.Create(t.name, t.type, t.address); }
            catch (Exception e) { notStored.Add(t.name); if (notStored.Count == 1) Console.WriteLine("   not even stored: " + t.address + ": " + e.Message.Split('\n')[0].Trim()); continue; }
            source.Append("FUNCTION \"F_" + t.name + "\" : Void\nVAR_TEMP\n x : " + t.type + ";\nEND_VAR\nBEGIN\n #x := \"" + t.name + "\";\nEND_FUNCTION\n\n");
        }
        var file = Path.Combine(Path.GetTempPath(), "ZZ_Limits_" + Guid.NewGuid().ToString("N") + ".scl");
        File.WriteAllText(file, source.ToString(), new UTF8Encoding(true));
        try { plc.ExternalSourceGroup.ExternalSources.CreateFromFile("ZZ_Limits", file).GenerateBlocksFromSource(); }
        finally { File.Delete(file); }
        var made = new HashSet<string>(plc.BlockGroup.Blocks.Select(b => b.Name));
        var result = plc.GetService<ICompilable>().Compile();
        var failed = new Dictionary<string, string>();
        Collect(result.Messages, null, failed);
        bool Ok((string name, string type, string address, char area, int border, bool inside) t) => !notStored.Contains(t.name) && made.Contains("F_" + t.name) && !failed.ContainsKey("F_" + t.name);
        var text = new List<string>();
        foreach (var area in "MIQ")
        {
            var of = tags.Where(t => t.area == area).ToList();
            // the size is a border when everything that ends below it passes and everything that reaches over it fails, for all four types
            var size = Borders.Where(b => of.Where(t => t.border < b || t.border == b && t.inside).All(Ok) && of.Where(t => t.border > b || t.border == b && !t.inside).All(t => !Ok(t))).ToList();
            text.Add("%" + area + " " + (size.Count == 1 ? size[0] + " bytes" : of.All(Ok) ? "more than " + Borders.Last() : "not a clear border: passes " + string.Join(" ", of.Where(Ok).Select(t => t.address))));
        }
        return string.Join(", ", text) + " | " + failed.Count + " of " + made.Count + " blocks failed, e.g. " + (failed.Count == 0 ? "none" : failed.First().Key + ": " + failed.First().Value);
    }

    static void Collect(CompilerResultMessageComposition messages, string block, Dictionary<string, string> failed)
    {
        foreach (var m in messages)
        {
            var at = System.Text.RegularExpressions.Regex.Match(m.Path ?? "", @"F_ZZ_\d+");
            var here = at.Success ? at.Value : block;
            if (here != null && m.State == CompilerResultState.Error && (!failed.TryGetValue(here, out var old) || old.Length == 0)) failed[here] = (m.Description ?? "").Trim();
            Collect(m.Messages, here, failed);
        }
    }

    static PlcSoftware Plc(DeviceItemComposition items)
    {
        foreach (var item in items)
            if ((item.GetService<SoftwareContainer>()?.Software as PlcSoftware ?? Plc(item.DeviceItems)) is PlcSoftware plc) return plc;
        return null;
    }
}

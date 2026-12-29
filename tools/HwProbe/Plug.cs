using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;

/// <summary>HwProbe &lt;pid&gt; plug, see Program.cs.</summary>
static class PlugProbe
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(int pid)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.Id == pid) ?? throw new InvalidOperationException("No TIA Portal V20 process " + pid + ".");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            foreach (var text in new[] { "6ES7 521-1BH00-0AB0", "6ES7521-1BH00-0AB0", "6ES7 521-1BH0", "6ES7 526-1BH00-0AB0", "6ES7 136-6BA00-0CA0", "6ES7 131-6BH01-0BA0", "6ES7 999-9XX99-0XX0", "DI 16x24VDC" })
                Timed("Find " + text, () =>
                {
                    var found = portal.HardwareCatalog.Find(text);
                    return found.Count + string.Concat(found.Take(5).Select(e => "\n      " + e.TypeIdentifier + " | " + e.ArticleNumber + " | " + e.Version + " | " + e.TypeName + " | " + e.CatalogPath + " | " + e.Description?.Replace("\n", " ").Replace("\r", "")));
                });

            var made = new List<Device>();
            try
            {
                Station(project, made, "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "ZZ_Plug_CPU", new[]
                {
                    ("OrderNumber:6ES7 521-1BH00-0AB0/V2.1", 2), ("OrderNumber:6ES7 521-1BH00-0AB0/V2.1", 2), ("OrderNumber:6ES7 522-1BH00-0AB0/V2.0", 5), ("OrderNumber:6ES7 521-1BL00-0AB0/V2.1", 3),
                    ("OrderNumber:6ES7 521-1BH00-0AB0/V9.9", 4), ("OrderNumber:6ES7 521-1BH00-0AB0", 4), ("OrderNumber:6ES7521-1BH00-0AB0/V2.1", 4), ("OrderNumber:6ES7 131-6BH01-0BA0/V0.0", 6), ("OrderNumber:6ES7 521-1BH00-0AB0/V2.1", 99),
                });
                Station(project, made, "OrderNumber:6ES7 155-6AU01-0BN0/V4.2", "ZZ_Plug_ET", new[]
                {
                    ("OrderNumber:6ES7 131-6BH01-0BA0/V0.0", 1), ("OrderNumber:6ES7 132-6BH01-0BA0/V0.0", 3), ("OrderNumber:6ES7 193-6PA00-0AA0/V1.1", 2),
                });
            }
            finally { foreach (var d in made) Timed("Delete station " + d.Name, () => { d.Delete(); return "gone"; }); }
            Console.WriteLine("project modified: " + project.IsModified + " (never saved here)");
        }
        return 0;
    }

    static void Station(Project project, List<Device> made, string head, string name, (string type, int slot)[] plugs)
    {
        Console.WriteLine("\n=== " + name + " " + head);
        Device device = null;
        Timed("CreateWithItem", () => { device = project.Devices.CreateWithItem(head, name, name); made.Add(device); return "ok"; });
        if (device == null) return;
        var rack = device.DeviceItems.First();
        Console.WriteLine("rack " + rack.Name + " " + rack.TypeIdentifier);
        Show(device);
        Timed("GetPlugLocations", () => string.Join(", ", rack.GetPlugLocations().Take(12).Select(l => l.PositionNumber + "=" + l.Label)) + " of " + rack.GetPlugLocations().Count);
        var plugged = new List<DeviceItem>();
        var n = 0;
        foreach (var (type, slot) in plugs)
        {
            var item = name + "_M" + ++n;
            Timed("CanPlugNew " + type + " slot " + slot, () => rack.CanPlugNew(type, item, slot).ToString());
            Timed("   PlugNew", () => { var i = rack.PlugNew(type, item, slot); plugged.Add(i); return i.Name + " in slot " + i.PositionNumber; });
        }
        Show(device);
        if (plugged.Count > 1)
            Timed("the first name again", () => { var i = rack.PlugNew(plugged[0].TypeIdentifier, plugged[0].Name, rack.GetPlugLocations().Select(l => l.PositionNumber).Where(p => p > 1).First()); plugged.Add(i); return i.Name + " in slot " + i.PositionNumber; });
        foreach (var i in plugged.AsEnumerable().Reverse()) Timed("Delete " + i.Name, () => { i.Delete(); return "gone"; });
        Show(device);
    }

    static void Show(Device device)
    {
        void Walk(DeviceItemComposition items, string indent)
        {
            foreach (var i in items)
            {
                var addresses = string.Join(" ", i.Addresses.Select(a => a.IoType + ":" + a.StartAddress + "/" + a.Length));
                if (!i.IsBuiltIn || addresses.Length > 0) Console.WriteLine(indent + i.PositionNumber + " " + i.Name + " [" + i.TypeIdentifier + "]" + (i.IsBuiltIn ? " built in " : " ") + addresses);
                Walk(i.DeviceItems, indent + "  ");
            }
        }
        Walk(device.DeviceItems, "    ");
    }

    static void Timed(string what, Func<string> run)
    {
        var watch = Stopwatch.StartNew();
        string said;
        try { said = run(); }
        catch (Exception e) { said = e.GetType().Name + ": " + e.Message.Replace("\r", "").Replace("\n", " / "); }
        Console.WriteLine(what + " (" + watch.ElapsedMilliseconds + " ms): " + said);
    }
}

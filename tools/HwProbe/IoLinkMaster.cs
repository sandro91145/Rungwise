using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;

/// <summary>What Openness gives for the ports of Siemens' own IO-Link masters (backlog item 40): items, channels and their attributes.</summary>
static class IoLinkMasterProbe
{
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public static int Run(int pid)
    {
        using (var portal = TiaPortal.GetProcesses().First(p => p.Id == pid).Attach())
        {
            var project = portal.Projects.First();
            if (!project.Name.StartsWith("ZZ_", StringComparison.OrdinalIgnoreCase) || project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("Refused: only a scratch project ZZ_..._Test.");
            string Newest(string order)
            {
                var found = portal.HardwareCatalog.Find(order).Where(e => e.TypeIdentifier.StartsWith("OrderNumber:" + order)).ToList();
                foreach (var e in found) Console.WriteLine("catalogue: " + e.TypeIdentifier + " | " + e.TypeName);
                return found.LastOrDefault()?.TypeIdentifier;
            }
            var made = new List<Device>();
            try
            {
                // is a CPU with inputs and outputs of its own "CPU" or "CPU, CompactModule"? The safety check of tia_add_module asks
                foreach (var order in new[] { "6ES7 214-1AF40-0XB0", "6ES7 214-1AG40-0XB0", "6ES7 512-1CK01-0AB0", "6ES7 516-3FN02-0AB0" })
                    if (Newest(order) is string cpu) Try("CPU " + cpu, () =>
                    {
                        var device = project.Devices.CreateWithItem(cpu, "ZZ_IOL_Cpu" + made.Count, "ZZ_IOL_CpuStation" + made.Count);
                        made.Add(device);
                        foreach (var item in device.DeviceItems) Console.WriteLine("  " + item.Name + " | " + item.TypeIdentifier + " | " + item.Classification);
                    });
                var head = Newest("6ES7 155-6AU01-0BN0");
                var master = Newest("6ES7 137-6BD00-0BA0");
                if (head != null && master != null) Try("ET 200SP with " + master, () =>
                {
                    var device = project.Devices.CreateWithItem(head, "ZZ_IOL_Head", "ZZ_IOL_Station");
                    made.Add(device);
                    var rack = device.DeviceItems.First();
                    Show(rack.PlugNew(master, "ZZ_IOL_Master", rack.GetPlugLocations().First(l => l.PositionNumber > 0).PositionNumber), "  ");
                });
                foreach (var order in new[] { "6ES7 148-6JG00-0BB0", "6ES7 148-6JD00-0AB0" })
                    if (Newest(order) is string block) Try("ET 200eco PN " + block, () =>
                    {
                        var device = project.Devices.CreateWithItem(block, "ZZ_IOL_Eco" + made.Count, "ZZ_IOL_EcoStation" + made.Count);
                        made.Add(device);
                        foreach (var item in device.DeviceItems) Show(item, "  ");
                    });
            }
            finally { foreach (var d in made) Try("delete " + d.Name, () => d.Delete()); }
        }
        return 0;
    }

    static void Try(string what, Action action)
    {
        Console.WriteLine("\n=== " + what);
        try { action(); }
        catch (Exception e) { Console.WriteLine("  failed: " + e.GetType().Name + ": " + e.Message.Split('\n')[0]); }
    }

    static void Show(DeviceItem item, string indent)
    {
        Probe.Attributes("item", item, indent);
        foreach (var address in item.Addresses) Probe.Attributes("address", address, indent + "  ");
        foreach (var channel in item.Channels) Probe.Attributes("channel " + channel.Type + " " + channel.IoType + " " + channel.Number, channel, indent + "  ");
        foreach (var child in item.DeviceItems) Show(child, indent + "  ");
    }
}

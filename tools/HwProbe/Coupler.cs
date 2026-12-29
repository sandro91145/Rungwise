using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

/// <summary>HwProbe &lt;pid&gt; coupler V20|V21, see Program.cs: what marks the PROFIsafe modules of a PN/PN coupler (bug 167). Without the V20 types, so that it runs on V21 too.</summary>
static class CouplerProbe
{
    const string Gsd = "GSD:GSDML-V2.35-SIEMENS-PNPNIOC-20200924.XML/";

    public static int Run(int pid, string version)
    {
        UndoProbe.Load(version);
        dynamic process = ((IEnumerable)UndoProbe.ApiType("Siemens.Engineering.TiaPortal").GetMethod("GetProcesses", Type.EmptyTypes).Invoke(null, null)).Cast<object>().FirstOrDefault(p => ((dynamic)p).Id == pid)
            ?? throw new InvalidOperationException("No TIA Portal " + version + " process " + pid + ".");
        using (IDisposable attached = process.Attach())
        {
            dynamic project = ((IEnumerable)((dynamic)attached).Projects).Cast<object>().First();
            string path = project.Path.FullName;
            if (path.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0 || !Path.GetFileName(path).StartsWith("ZZ_", StringComparison.Ordinal) || project.Devices.Count > 0)
                throw new InvalidOperationException("Refused: only an empty ZZ_ project whose path contains _Test.");
            dynamic device = null;
            try
            {
                device = project.Devices.CreateWithItem(Gsd + "DAP/DAP X1 V4.2", "ZZ_Coupler", "ZZ_Coupler");
                dynamic rack = ((IEnumerable)device.DeviceItems).Cast<object>().First();
                var slot = 1;
                foreach (var type in new[] { "M/16, GETV4_64 Bytes Input", "M/26, GETV4_64 Bytes Output", "M/1, GETV4_6 Bytes Input / 12 Bytes Output", "M/2, GETV4_12 Bytes Input / 6 Bytes Output" })
                {
                    try { rack.PlugNew(Gsd + type, "ZZ_Module_" + slot, slot); }
                    catch (Exception e) { Console.WriteLine("not plugged: " + type + ": " + e.Message.Replace("\r", "").Replace("\n", " / ")); }
                    slot++;
                }
                Show(device.DeviceItems, "");
            }
            finally { if (device != null) device.Delete(); }
            Console.WriteLine("left in the project: " + project.Devices.Count + " (never saved here)");
        }
        return 0;
    }

    static void Show(dynamic items, string indent)
    {
        foreach (dynamic item in (IEnumerable)items)
        {
            Console.WriteLine(indent + item.PositionNumber + " " + item.Name + " [" + item.TypeIdentifier + "]");
            foreach (dynamic info in (IEnumerable)item.GetAttributeInfos())
            {
                string value;
                try { value = Convert.ToString(item.GetAttribute((string)info.Name)); } catch (Exception e) { value = e.GetType().Name; }
                Console.WriteLine(indent + "    " + info.Name + "=" + value);
            }
            foreach (dynamic a in (IEnumerable)item.Addresses) Console.WriteLine(indent + "    address " + a.IoType + ":" + a.StartAddress + "/" + a.Length);
            Show(item.DeviceItems, indent + "  ");
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

// NameProbe folder <name>   creates a program-block folder <name> under ZZ_Claude_Test in the open project (path must
//                           contain "_Test"), prints what TIA Portal answered and the name it kept, then deletes it again.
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
        if (args.Length < 2 || args[0] != "folder") { Console.Error.WriteLine("NameProbe folder <name>"); return 2; }
        try { return Probe.Run(args[1]); }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
    }
}

static class Probe
{
    [MethodImpl(MethodImplOptions.NoInlining)]   // the Siemens types are resolved only after Main installed the resolver
    public static int Run(string name)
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
            var parent = software.BlockGroup.Groups.Find("ZZ_Claude_Test") ?? software.BlockGroup.Groups.Create("ZZ_Claude_Test");
            try
            {
                var group = parent.Groups.Create(name);
                Console.WriteLine("created; TIA Portal kept the name: " + group.Name);
                group.Delete();
                Console.WriteLine("deleted again");
            }
            catch (Exception e) { Console.WriteLine("refused: " + e.GetType().Name + ": " + e.Message.Replace("\r\n", " ")); }
        }
        return 0;
    }

    static System.Collections.Generic.IEnumerable<DeviceItem> Flatten(DeviceItem item) =>
        new[] { item }.Concat(item.DeviceItems.SelectMany(Flatten));
}

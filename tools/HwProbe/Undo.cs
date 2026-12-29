using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

/// <summary>HwProbe &lt;pid&gt; undo V20|V21, see Program.cs. Without the V20 types, so that it runs on V21 too.</summary>
static class UndoProbe
{
    static readonly List<Assembly> Api = new List<Assembly>();

    internal static void Load(string version)
    {
        var dir = @"C:\Program Files\Siemens\Automation\Portal " + version + @"\PublicAPI\" + version;
        if (Directory.Exists(Path.Combine(dir, "net48"))) dir = Path.Combine(dir, "net48");
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            var file = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        foreach (var file in Directory.GetFiles(dir, "Siemens.Engineering*.dll").Where(f => f.IndexOf("AddIn", StringComparison.OrdinalIgnoreCase) < 0))
            try { Api.Add(Assembly.LoadFrom(file)); } catch (Exception e) { Console.WriteLine("not loaded: " + Path.GetFileName(file) + " " + e.GetType().Name); }
    }

    public static int Run(int pid, string version)
    {
        Load(version);
        dynamic process = ((IEnumerable)ApiType("Siemens.Engineering.TiaPortal").GetMethod("GetProcesses", Type.EmptyTypes).Invoke(null, null)).Cast<object>().FirstOrDefault(p => ((dynamic)p).Id == pid)
            ?? throw new InvalidOperationException("No TIA Portal " + version + " process " + pid + ".");
        using (IDisposable attached = process.Attach())
        {
            dynamic portal = attached;
            dynamic project = Enumerable.First(((IEnumerable)portal.Projects).Cast<object>());
            string path = project.Path.FullName;
            // own scratch projects only: it changes one of their stations
            if (path.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0 || !Path.GetFileName(path).StartsWith("ZZ_", StringComparison.Ordinal))
                throw new InvalidOperationException("Refused: only ZZ_ projects whose path contains _Test.");
            dynamic device = ((IEnumerable)project.Devices).Cast<object>().First();
            dynamic rack = ((IEnumerable)device.DeviceItems).Cast<object>().First();
            var before = Show(device);
            Console.WriteLine(before);
            Compile(device, "before");
            var again = Show(device);
            dynamic module = null;
            Timed("PlugNew", () => { module = rack.PlugNew("OrderNumber:6ES7 521-1BH00-0AB0/V2.1", "ZZ_Undo", 5); return (string)module.Name + " in slot " + module.PositionNumber; });
            if (module == null) return 1;
            Console.WriteLine(Show(device));
            Compile(device, "with the module");
            Timed("Delete", () => { module.Delete(); return "gone"; });
            var after = Show(device);
            Console.WriteLine("the station as before: " + (after == before) + " (compiling alone left it the same: " + (again == before) + ")");
            if (after != before) Console.WriteLine(after);
            Compile(device, "after taking it out");
            Console.WriteLine("project modified: " + project.IsModified + " (never saved here)");
        }
        return 0;
    }

    /// <summary>The hardware of one station, also one in "ungrouped devices"; only in a _Test project, never saved here.</summary>
    internal static int CompileStation(int pid, string version, string station)
    {
        Load(version);
        dynamic process = ((IEnumerable)ApiType("Siemens.Engineering.TiaPortal").GetMethod("GetProcesses", Type.EmptyTypes).Invoke(null, null)).Cast<object>().FirstOrDefault(p => ((dynamic)p).Id == pid)
            ?? throw new InvalidOperationException("No TIA Portal " + version + " process " + pid + ".");
        using (IDisposable attached = process.Attach())
        {
            dynamic project = ((IEnumerable)((dynamic)attached).Projects).Cast<object>().First();
            string path = project.Path.FullName;
            if (path.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            var device = ((IEnumerable)project.Devices).Cast<object>().Concat(((IEnumerable)project.UngroupedDevicesGroup.Devices).Cast<object>()).FirstOrDefault(d => ((dynamic)d).Name == station)
                ?? throw new InvalidOperationException("No station '" + station + "'.");
            Compile(device, station);
        }
        return 0;
    }

    internal static Type ApiType(string name) => Api.Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null) ?? throw new InvalidOperationException("No type " + name + ".");

    internal static void Compile(object device, string when)
    {
        Timed("Compile the station, " + when, () =>
        {
            var get = new[] { device.GetType() }.Concat(device.GetType().GetInterfaces()).SelectMany(t => t.GetMethods()).First(m => m.Name == "GetService" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            var compilable = ApiType("Siemens.Engineering.Compiler.ICompilable");
            var compiler = get.MakeGenericMethod(compilable).Invoke(device, null);
            if (compiler == null) return "cannot be compiled";
            dynamic result = compilable.GetMethod("Compile", Type.EmptyTypes).Invoke(compiler, null);      // its own class is not public
            var lines = new List<string>();
            void Walk(dynamic messages, string indent)
            {
                foreach (dynamic m in (IEnumerable)messages) { lines.Add(indent + m.State + " | " + m.Path + " | " + m.Description); Walk(m.Messages, indent + "  "); }
            }
            Walk(result.Messages, "      ");
            return result.State + ", errors " + result.ErrorCount + ", warnings " + result.WarningCount + "\n" + string.Join("\n", lines.Take(40));
        });
    }

    static string Show(object device)
    {
        var lines = new List<string>();
        void Walk(dynamic items, string indent)
        {
            foreach (dynamic i in (IEnumerable)items)
            {
                var addresses = string.Join(" ", ((IEnumerable)i.Addresses).Cast<object>().Select(a => (string)(((dynamic)a).IoType + ":" + ((dynamic)a).StartAddress + "/" + ((dynamic)a).Length)));
                lines.Add(indent + i.PositionNumber + " " + i.Name + " [" + i.TypeIdentifier + "] " + addresses);
                Walk(i.DeviceItems, indent + "  ");
            }
        }
        Walk(((dynamic)device).DeviceItems, "    ");
        return string.Join("\n", lines);
    }

    static void Timed(string what, Func<string> run)
    {
        var watch = Stopwatch.StartNew();
        string said;
        try { said = run(); }
        catch (Exception e) { var i = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e; said = i.GetType().Name + ": " + i.Message.Replace("\r", "").Replace("\n", " / "); }
        Console.WriteLine(what + " (" + watch.ElapsedMilliseconds + " ms): " + said);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Siemens.Engineering;

// SettingsProbe list                lists the "General" settings of the running TIA Portal V20 (name, value, choices)
// SettingsProbe ui <culture>        sets its user interface language (e.g. de-DE, en-US); changes no project
// SettingsProbe messages <culture>  with that UI culture in this process: compiles the first PLC of the open project (its
//                                   path must contain _Test), imports a broken block and creates a folder with a name that
//                                   is too long (neither is created), and prints TIA Portal's texts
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
        if (args.Length < 1 || (args[0] != "list" && args.Length < 2)) { Console.Error.WriteLine("SettingsProbe list | ui <culture> | messages <culture>"); return 2; }
        if (args[0] == "messages") Thread.CurrentThread.CurrentUICulture = new CultureInfo(args[1]);
        try { return Probe.Run(args[0], args.Length > 1 ? args[1] : null); }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
    }
}

static class Probe
{
    [MethodImpl(MethodImplOptions.NoInlining)]   // the Siemens types are resolved only after Main installed the resolver
    public static int Run(string command, string culture)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault() ?? throw new InvalidOperationException("No TIA Portal V20 is running.");
        using (var portal = process.Attach())
        {
            if (command == "messages") return Messages(portal);
            var general = portal.SettingsFolders.Find("General") ?? throw new InvalidOperationException("No settings folder 'General'.");
            if (command == "list")
            {
                foreach (var setting in general.Settings)
                {
                    string choices = "";
                    try { choices = string.Join(", ", ((System.Collections.IEnumerable)setting.GetType().GetProperty("AvailableValues")?.GetValue(setting) ?? new object[0]).Cast<object>()); } catch { }
                    Console.WriteLine(setting.Name + " = " + setting.Value + (choices.Length > 0 ? "   [" + choices + "]" : ""));
                }
                return 0;
            }
            var ui = general.Settings.Find("UserInterfaceLanguage") ?? throw new InvalidOperationException("No setting 'UserInterfaceLanguage'.");
            Console.WriteLine("was: " + ui.Value);
            ui.Value = new CultureInfo(culture);
            Console.WriteLine("now: " + ui.Value);
        }
        return 0;
    }

    static int Messages(TiaPortal portal)
    {
        var project = portal.Projects.First();
        if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0)
            throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
        var software = project.Devices.SelectMany(d => d.DeviceItems.SelectMany(Flatten))
            .Select(i => i.GetService<Siemens.Engineering.HW.Features.SoftwareContainer>()?.Software).OfType<Siemens.Engineering.SW.PlcSoftware>().First();
        var result = software.GetService<Siemens.Engineering.Compiler.ICompilable>().Compile();
        Console.WriteLine("compile: " + result.State + " (UI culture " + Thread.CurrentThread.CurrentUICulture.Name + ")");
        foreach (var m in All(result.Messages).Where(m => !string.IsNullOrEmpty(m.Description)).Take(6)) Console.WriteLine("  " + m.State + ": " + m.Description);

        var file = new FileInfo(Path.Combine(Path.GetTempPath(), "settingsprobe-broken.xml"));
        File.WriteAllText(file.FullName, "<Document><SW.Blocks.FC><AttributeList><Name>ZZ_Kaputt</Name></AttributeList></SW.Blocks.FC></Document>");
        try { software.BlockGroup.Blocks.Import(file, ImportOptions.None); Console.WriteLine("import: no error"); }
        catch (Exception e) { Console.WriteLine("import: " + e.GetType().Name + ": " + OneLine(e.Message)); }
        try { software.BlockGroup.Groups.Create(new string('F', 129)); Console.WriteLine("folder: no error (created!)"); }
        catch (Exception e) { Console.WriteLine("folder: " + e.GetType().Name + ": " + OneLine(e.Message)); }
        return 0;
    }

    static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ");

    static IEnumerable<Siemens.Engineering.Compiler.CompilerResultMessage> All(Siemens.Engineering.Compiler.CompilerResultMessageComposition messages) =>
        messages.SelectMany(m => new[] { m }.Concat(All(m.Messages)));

    static IEnumerable<Siemens.Engineering.HW.DeviceItem> Flatten(Siemens.Engineering.HW.DeviceItem item) =>
        new[] { item }.Concat(item.DeviceItems.SelectMany(Flatten));
}

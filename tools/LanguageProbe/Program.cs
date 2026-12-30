using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

// LanguageProbe <V20|V21> <process id> [culture]   prints the languages of the project open in that TIA Portal (path must contain
//                                                  "_Test"); with a culture ("de-DE") makes it active and the editing language. Saves nothing.
static class Program
{
    static int Main(string[] args)
    {
        if (args.Length < 2 || args[0] != "V20" && args[0] != "V21") { Console.Error.WriteLine("LanguageProbe <V20|V21> <process id> [culture]"); return 2; }
        var api = @"C:\Program Files\Siemens\Automation\Portal " + args[0] + @"\PublicAPI\" + args[0];
        if (Directory.Exists(Path.Combine(api, "net48"))) api = Path.Combine(api, "net48");
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            var file = Path.Combine(api, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        try
        {
            var dll = new[] { "Siemens.Engineering.dll", "Siemens.Engineering.Base.dll" }.Select(f => Path.Combine(api, f)).First(File.Exists);
            return Run(Assembly.LoadFrom(dll).GetType("Siemens.Engineering.TiaPortal", true), int.Parse(args[1]), args.Length > 2 ? args[2] : null);
        }
        catch (Exception ex) { ex = (ex as TargetInvocationException)?.InnerException ?? ex; Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 1; }
    }

    static int Run(Type tiaPortal, int id, string culture)
    {
        dynamic process = null;
        foreach (dynamic p in (System.Collections.IEnumerable)tiaPortal.GetMethod("GetProcesses", Type.EmptyTypes).Invoke(null, null)) if (p.Id == id) process = p;
        if (process == null) throw new InvalidOperationException("No TIA Portal with the process id " + id + ".");
        dynamic portal = process.Attach();
        try
        {
            dynamic project = null;
            foreach (dynamic p in portal.Projects) { project = p; break; }
            if (project == null) throw new InvalidOperationException("No project is open.");
            if (((FileInfo)project.Path).FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            dynamic settings = project.LanguageSettings;
            Show("before", settings);
            if (culture == null) return 0;
            dynamic language = settings.Languages.Find(new CultureInfo(culture));
            if (language == null) throw new InvalidOperationException("TIA Portal has no language " + culture + ".");
            if (settings.ActiveLanguages.Find(new CultureInfo(culture)) == null) settings.ActiveLanguages.Add(language);
            settings.EditingLanguage = language;
            Show("after", settings);
            return 0;
        }
        finally { ((IDisposable)portal).Dispose(); }
    }

    static void Show(string when, dynamic settings)
    {
        var active = "";
        foreach (dynamic l in settings.ActiveLanguages) active += " " + l.Culture;
        Console.WriteLine(when + ": editing " + settings.EditingLanguage?.Culture + ", reference " + settings.ReferenceLanguage?.Culture + ", active" + active);
    }
}

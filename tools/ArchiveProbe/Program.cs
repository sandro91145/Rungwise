using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

// ArchiveProbe <folder with Siemens.Engineering*.dll> archive <target folder> <file name> [<ProjectArchivationMode>]
//                              archives the open project (default mode: Compressed); the project itself is not changed.
// ArchiveProbe <folder> retrieve <archive> <target folder> [upgrade]
//                              retrieves the archive, says where the project lies, and closes it without saving. No project may be open.
// Only for paths that contain "_Test" (the VM's scratch copies); it refuses any other.
static class Program
{
    static int Main(string[] args)
    {
        if (args.Length < 4) { Console.Error.WriteLine("ArchiveProbe <Openness folder> archive|retrieve <...>"); return 2; }
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            var file = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        try { Run(args); return 0; }
        catch (Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException) Console.Error.WriteLine(e.GetType().FullName + ": " + e.Message);
            return 1;
        }
    }

    static void OnlyTest(string path)
    {
        if (Path.GetFullPath(path).IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Refused: only paths that contain _Test.");
    }

    static void Run(string[] args)
    {
        var dll = new[] { "Siemens.Engineering.dll", "Siemens.Engineering.Base.dll" }.Select(n => Path.Combine(args[0], n)).First(File.Exists);
        var portalType = Assembly.LoadFrom(dll).GetType("Siemens.Engineering.TiaPortal", true);
        dynamic process = ((System.Collections.IEnumerable)portalType.GetMethod("GetProcesses", Type.EmptyTypes).Invoke(null, null)).Cast<object>().FirstOrDefault()
                          ?? throw new InvalidOperationException("No TIA Portal of this version runs.");
        dynamic portal = process.Attach();
        var watch = Stopwatch.StartNew();
        try
        {
            object open = null;
            foreach (var p in portal.Projects) { open = p; break; }
            if (args[1] == "archive")
            {
                dynamic project = open ?? throw new InvalidOperationException("No project is open.");
                Console.WriteLine("project " + project.Path.FullName + ", modified " + project.IsModified);
                OnlyTest(project.Path.FullName);
                OnlyTest(args[2]);
                var modeType = portalType.Assembly.GetType("Siemens.Engineering.ProjectArchivationMode", true);
                Console.WriteLine("modes: " + string.Join(", ", Enum.GetNames(modeType)));
                var archive = open.GetType().GetMethods().First(m => m.Name == "Archive" && m.GetParameters().Length == 3);
                archive.Invoke(open, new[] { new DirectoryInfo(args[2]), (object)args[3], Enum.Parse(modeType, args.Length > 4 ? args[4] : "Compressed") });
                Console.WriteLine("archived in " + watch.ElapsedMilliseconds + " ms");
            }
            else if (args[1] == "retrieve")
            {
                if (open != null) throw new InvalidOperationException("A project is open.");
                OnlyTest(args[2]);
                OnlyTest(args[3]);
                object projects = portal.Projects;
                var name = args.Length > 4 && args[4] == "upgrade" ? "RetrieveWithUpgrade" : "Retrieve";
                var retrieve = projects.GetType().GetMethods().First(m => m.Name == name && m.GetParameters().Length == 2);
                dynamic project = retrieve.Invoke(projects, new object[] { new FileInfo(args[2]), new DirectoryInfo(args[3]) });
                Console.WriteLine("retrieved in " + watch.ElapsedMilliseconds + " ms: " + project.Name + " | " + project.Path.FullName + " | modified " + project.IsModified);
                project.Close();
                Console.WriteLine("closed");
            }
            else throw new ArgumentException("unknown command " + args[1]);
        }
        finally { portal.Dispose(); }
    }
}

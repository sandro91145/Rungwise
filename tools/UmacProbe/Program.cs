using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security;
using Siemens.Engineering;
using Siemens.Engineering.Umac;

// UmacProbe protect <user>     protects the open project with user management: <user> becomes its administrator, with
//                              the password from the environment variable UMAC_PASSWORD (never printed); then saves.
// UmacProbe users              lists the project's users and roles.
// UmacProbe rights             lists the engineering rights and what each system role has.
// UmacProbe add-user <user> <role> [<right id> ...]   creates the custom role <role> with exactly these engineering
//                              rights (none: a role without rights) and the user <user> (password from UMAC_PASSWORD)
//                              with only that role; then saves.
// Only for a project whose path contains "_Test" (the VM's scratch copies); it refuses any other.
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
        if (args.Length == 0) { Console.Error.WriteLine("UmacProbe protect <user> | users"); return 2; }
        try { return Probe.Run(args); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}

static class Probe
{
    [MethodImpl(MethodImplOptions.NoInlining)]   // the Siemens types are resolved only after Main installed the resolver
    public static int Run(string[] args)
    {
        var process = TiaPortal.GetProcesses().FirstOrDefault(p => p.ProjectPath != null)
                      ?? throw new InvalidOperationException("No TIA Portal V20 with an open project.");
        using (var portal = process.Attach())
        {
            var project = portal.Projects.First();
            Console.WriteLine("project " + project.Path.FullName);
            if (project.Path.FullName.IndexOf("_Test", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("Refused: only projects whose path contains _Test.");
            switch (args[0])
            {
                case "protect":
                    var password = Environment.GetEnvironmentVariable("UMAC_PASSWORD");
                    if (args.Length < 2 || string.IsNullOrEmpty(password)) throw new ArgumentException("protect <user> with UMAC_PASSWORD set");
                    var secure = new SecureString();
                    foreach (var c in password) secure.AppendChar(c);
                    secure.MakeReadOnly();
                    project.ProtectProject(args[1], secure);
                    project.Save();
                    Console.WriteLine("protected; administrator " + args[1] + "; saved");
                    break;
                case "users":
                    var umac = project.GetService<UmacConfigurator>();
                    if (umac == null) { Console.WriteLine("no user management service"); break; }
                    foreach (var u in umac.ProjectUsers) Console.WriteLine("user " + u.Name + " active=" + u.IsActive);
                    foreach (var r in umac.SystemRoles) Console.WriteLine("system role " + r.Name);
                    foreach (var r in umac.CustomRoles) Console.WriteLine("custom role " + r.Name);
                    break;
                case "rights":
                {
                    var config = project.GetService<UmacConfigurator>() ?? throw new InvalidOperationException("no user management service");
                    foreach (var r in config.EngineeringFunctionRights) Console.WriteLine("right " + r.Identifier + " | " + r.Name);
                    foreach (var r in config.SystemRoles)
                        Console.WriteLine("system role " + r.Name + ": " + string.Join(", ", r.AssignedEngineeringRights.Select(x => x.Identifier)));
                    break;
                }
                case "add-user":
                {
                    var config = project.GetService<UmacConfigurator>() ?? throw new InvalidOperationException("no user management service");
                    var userPassword = Environment.GetEnvironmentVariable("UMAC_PASSWORD");
                    if (args.Length < 3 || string.IsNullOrEmpty(userPassword)) throw new ArgumentException("add-user <user> <role> [rights] with UMAC_PASSWORD set");
                    var role = config.CustomRoles.Find(args[2]) ?? config.CustomRoles.Create(args[2], "ZZ test role");
                    foreach (var id in args.Skip(3))
                        role.AssignedEngineeringRights.Add(config.EngineeringFunctionRights.First(r => r.Identifier == id));
                    var userSecure = new SecureString();
                    foreach (var c in userPassword) userSecure.AppendChar(c);
                    userSecure.MakeReadOnly();
                    var user = config.ProjectUsers.Create(args[1], userSecure);
                    user.Roles.Add(role);
                    project.Save();
                    Console.WriteLine("user " + args[1] + " with role " + args[2] + " (" + role.AssignedEngineeringRights.Count + " rights); saved");
                    break;
                }
                default:
                    throw new ArgumentException("unknown command " + args[0]);
            }
        }
        return 0;
    }
}

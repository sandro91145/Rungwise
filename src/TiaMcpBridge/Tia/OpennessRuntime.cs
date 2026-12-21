using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Loads Siemens.Engineering.dll of the chosen TIA Portal version at runtime.
    ///
    /// Version choice, in order:
    ///  1. --openness-dll / TIA_MCP_OPENNESS_DLL (explicit path)
    ///  2. --tia-version / TIA_MCP_VERSION (e.g. 19)
    ///  3. the version of the TIA Portal that is currently running (Openness can only attach to its own version)
    ///  4. the newest installed version
    ///
    /// A .NET process cannot unload an assembly, so the version is fixed until the bridge restarts.
    /// </summary>
    internal static class OpennessRuntime
    {
        static readonly object Gate = new object();
        static readonly List<string> ProbeDirectories = new List<string>();
        static bool resolverInstalled;

        public static string ConfiguredDll { get; set; }

        /// <summary>Where ConfiguredDll came from, as the user set it: "--openness-dll" or the variable TIA_MCP_OPENNESS_DLL.</summary>
        public static string ConfiguredDllFrom { get; set; } = "--openness-dll";
        public static int? ConfiguredMajor { get; set; }

        public static Assembly Engineering { get; private set; }
        public static OpennessInstall Loaded { get; private set; }

        /// <summary>Why the loaded version was chosen, for tia_status after loading (V20 and V21 running: "already loaded" said nothing).</summary>
        internal static string LoadedReason { get; set; }

        public static void EnsureLoaded()
        {
            if (Engineering != null) return;
            lock (Gate)
            {
                if (Engineering != null) return;
                var install = Choose(out var reason);
                Load(install);
                LoadedReason = reason;
                Log.Info("Loaded " + install.Label + " from " + install.DllPath + " (" + reason + ")");
            }
        }

        /// <summary>Which version would be loaded, without loading it (for diagnostics).</summary>
        public static OpennessInstall Preview(out string reason)
        {
            if (Loaded != null) { reason = "loaded: " + (LoadedReason ?? "chosen when the bridge started"); return Loaded; }
            try { return Choose(out reason); }
            catch (UserError e) { reason = e.Message; return null; }
        }

        internal static OpennessInstall Choose(out string reason)
        {
            if (!string.IsNullOrEmpty(ConfiguredDll))
            {
                if (!File.Exists(ConfiguredDll))
                    throw new UserError("The configured Openness DLL does not exist: " + ConfiguredDll + ". Correct the path " +
                                        (ConfiguredDllFrom == "--openness-dll" ? "after --openness-dll, or remove that option" : "in " + ConfiguredDllFrom + ", or remove it") +
                                        ": the bridge then finds the installed TIA Portal by itself.");
                reason = "path given with " + ConfiguredDllFrom;
                var major = OpennessLocator.ParseMajor(System.Text.RegularExpressions.Regex.Match(ConfiguredDll, @"V(\d+)").Value) ?? 0;
                return new OpennessInstall { Major = major, DllPath = ConfiguredDll, Source = "configured" };
            }

            var installs = OpennessLocator.Discover();
            if (installs.Count == 0)
                throw new UserError(
                    "No TIA Portal Openness installation (V" + OpennessLocator.MinimumMajor + " or later) was found. " +
                    "Run the TIA Portal setup again and select the option 'TIA Openness'. If it is installed in a place the bridge does not know, start the bridge with --openness-dll <path to Siemens.Engineering.dll, from V21 on Siemens.Engineering.Base.dll>.");

            var available = string.Join(", ", installs.Select(i => "V" + i.Major));

            if (ConfiguredMajor.HasValue)
            {
                var match = installs.FirstOrDefault(i => i.Major == ConfiguredMajor.Value);
                if (match == null)
                    throw new UserError("The bridge is set to use TIA Portal V" + ConfiguredMajor + ", but on this PC Openness is installed only for " + available + ". " +
                                        "Choose one of these, or Automatic: " + WhereToChoose + ".");
                reason = "version given with --tia-version";
                return match;
            }

            var running = OpennessLocator.RunningPortals().Where(p => p.Major.HasValue).Select(p => p.Major.Value).Distinct().OrderByDescending(v => v).ToList();
            foreach (var major in running)
            {
                var match = installs.FirstOrDefault(i => i.Major == major);
                if (match != null)
                {
                    reason = "matches the running TIA Portal V" + major + (running.Count > 1 ? " (several versions are running; use --tia-version to choose)" : "");
                    return match;
                }
            }

            // with V20 and V21 installed and nothing running, the newest would open a V20 project in V21 (an upgrade); the project
            // file being opened says which version the user works with
            if (ProjectMajor is int wanted && installs.FirstOrDefault(i => i.Major == wanted) is OpennessInstall forProject)
            {
                reason = "matches the project file (.ap" + wanted + ")";
                return forProject;
            }

            reason = "newest installed version (installed: " + available + ")";
            return installs[0];
        }

        /// <summary>
        /// The TIA Portal version of the project file about to be opened (.ap20 → 20), when Openness is not loaded yet: it then
        /// decides the version, after an explicit choice and a running TIA Portal. Set by TiaSession.OpenProject.
        /// </summary>
        public static int? ProjectMajor { get; set; }

        /// <summary>The TIA Portal version a project file belongs to, from its extension (.ap17 … .ap21), or null.</summary>
        public static int? MajorOfProjectFile(string path)
        {
            var m = System.Text.RegularExpressions.Regex.Match(Path.GetExtension(path ?? ""), @"^\.ap(\d+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? int.Parse(m.Groups[1].Value) : (int?)null;
        }

        /// <summary>Tests only: says why this Openness must not be loaded (null: load it). The tests allow only their fake.</summary>
        internal static Func<string, string> Refuse { get; set; }

        static void Load(OpennessInstall install)
        {
            var refusal = Refuse?.Invoke(install.DllPath);
            if (refusal != null) throw new InvalidOperationException(refusal);
            var dir = Path.GetDirectoryName(Path.GetFullPath(install.DllPath));
            AddProbe(dir);
            AddProbe(Path.GetDirectoryName(dir));

            // <Portal Vxx>\PublicAPI\Vxx\Siemens.Engineering.dll -> <Portal Vxx>\Bin\PublicAPI
            var portalRoot = FindAncestor(dir, "PublicAPI");
            if (portalRoot != null) AddProbe(Path.Combine(Path.GetDirectoryName(portalRoot), "Bin", "PublicAPI"));

            if (!resolverInstalled)
            {
                AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                resolverInstalled = true;
            }

            Engineering = Assembly.LoadFrom(install.DllPath);
            // V21 and later: Base holds TiaPortal, projects, hardware and compiling; PlcSoftware, blocks, tags and sources are in
            // Step7, the safety administration in Safety. Nothing references them from Base, so FindType (which looks in the loaded
            // Siemens.Engineering assemblies) needs them loaded up front.
            if (string.Equals(Path.GetFileName(install.DllPath), OpennessLocator.BaseDll, StringComparison.OrdinalIgnoreCase))
                foreach (var part in SplitParts)
                {
                    var path = Path.Combine(dir, part);
                    if (!File.Exists(path)) { Log.Warn(install.Label + ": " + part + " is missing next to " + OpennessLocator.BaseDll); continue; }
                    try { Assembly.LoadFrom(path); }
                    catch (Exception e) { Log.Warn("Could not load " + path + ": " + e.Message); }
                }
            Loaded = install;
        }

        /// <summary>The parts of the V21 API the bridge uses, besides Siemens.Engineering.Base.dll.</summary>
        static readonly string[] SplitParts = { "Siemens.Engineering.Step7.dll", "Siemens.Engineering.Safety.dll" };

        static void AddProbe(string dir)
        {
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && !ProbeDirectories.Contains(dir, StringComparer.OrdinalIgnoreCase))
                ProbeDirectories.Add(dir);
        }

        static string FindAncestor(string dir, string name)
        {
            for (var d = dir; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
                if (string.Equals(Path.GetFileName(d), name, StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }

        static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            var simpleName = new AssemblyName(args.Name).Name;

            // A Siemens assembly that is already loaded (possibly with another version number) satisfies the request.
            if (simpleName.StartsWith("Siemens.", StringComparison.OrdinalIgnoreCase))
            {
                var loaded = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => string.Equals(a.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase));
                if (loaded != null) return loaded;
            }

            foreach (var dir in ProbeDirectories)
            {
                var candidate = Path.Combine(dir, simpleName + ".dll");
                if (File.Exists(candidate))
                {
                    try { return Assembly.LoadFrom(candidate); }
                    catch (Exception e) { Log.Warn("Could not load " + candidate + ": " + e.Message); }
                }
            }
            return null;
        }

        /// <summary>True in the app and setup windows: they switch TIA Portal versions differently from the MCP server.</summary>
        internal static bool InWindow { get; set; }

        const string WhereToChoose = "in Claude Desktop under Settings > Extensions > TIA Portal (then restart Claude Desktop), in the TIA MCP Bridge " +
                                     "app under Setup (gear icon) > TIA Portal version (then Install / Update), or with --tia-version";

        /// <summary>
        /// What the user does to use TIA Portal V<paramref name="major"/> instead of the loaded version: one process loads one
        /// Openness version, so the app window must be opened again, the MCP server restarted with another version.
        /// </summary>
        public static string HowToSwitch(int? major) =>
            InWindow && ConfiguredMajor is int chosen && chosen != major   // opening the window again alone would choose that version again (click test, 2026-12-14)
                ? "Setup (gear icon) > TIA Portal version is set to V" + chosen + ": change it to Automatic" + (major is int w ? " or V" + w : "") +
                  " and click Install / Update, then close this TIA MCP Bridge window and open it again"
            : InWindow
                ? "close this TIA MCP Bridge window and open it again: it then uses the version of the TIA Portal that is running" +
                  (major is int m ? " (V" + m + ")" : "") + ", unless Setup (gear icon) > TIA Portal version names another one"
                : "restart the bridge with --tia-version" + (major is int n ? " " + n : " <version>") +
                  " (in Claude Desktop: the extension's TIA Portal version setting, or Setup > TIA Portal version)";

        /// <summary>Tests only: types to treat as missing, as in a version that lacks them.</summary>
        internal static Func<string, bool> Hidden;

        /// <summary>Finds an Openness type by full name in Siemens.Engineering or the Siemens assemblies it references.</summary>
        public static Type FindType(string fullName)
        {
            EnsureLoaded();
            if (Hidden != null && Hidden(fullName)) return null;
            var type = Engineering.GetType(fullName, throwOnError: false);
            if (type != null) return type;

            foreach (var asm in SiemensAssemblies())
            {
                type = asm.GetType(fullName, throwOnError: false);
                if (type != null) return type;
            }

            foreach (var reference in Engineering.GetReferencedAssemblies().Where(r => r.Name.StartsWith("Siemens.Engineering", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    type = Assembly.Load(reference).GetType(fullName, throwOnError: false);
                    if (type != null) return type;
                }
                catch { /* not resolvable */ }
            }
            return null;
        }

        public static Type RequireType(string fullName) =>
            FindType(fullName) ?? throw new UserError((Loaded?.Label ?? "The loaded Openness API") + " does not offer something the bridge needs for this. Do this step in TIA Portal, " +
                                                       "and please report it with the bridge's log (missing: type " + fullName + ").");

        static IEnumerable<Assembly> SiemensAssemblies() =>
            AppDomain.CurrentDomain.GetAssemblies().Where(a => (a.GetName().Name ?? "").StartsWith("Siemens.Engineering", StringComparison.OrdinalIgnoreCase));
    }
}

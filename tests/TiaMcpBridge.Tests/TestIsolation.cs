using System;
using System.IO;
using System.Runtime.CompilerServices;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// Keeps the tests away from the real data folder: with the app's "Review first" switched on (its marker file in
    /// %LOCALAPPDATA%\TiaMcpBridge\staging), every write tool in the tests was staged instead of carried out.
    /// </summary>
    static class TestIsolation
    {
        public static readonly string StagingRoot = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", "staging-" + Guid.NewGuid().ToString("N"));

        [ModuleInitializer]
        internal static void Init()
        {
            Staging.Root = StagingRoot;
            // never the real Openness: on 2026-12-07 a test calling tia_status's report before any test had set the fake
            // made the net48 run load TIA Portal V20's own API in the VM; 256 tests then called the real TIA Portal (an
            // "Openness access" prompt nobody answered, and TIA Portal wrote an allow-list entry for testhost.net48.exe)
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            // and nothing can undo that: an Openness from outside the test folder is refused before it is loaded (with only
            // the fake loaded, every TIA Portal process a test sees or attaches to is one the fake made) ...
            OpennessRuntime.Refuse = OutsideTheTests;
            // ... and the installed TIA Portals are never looked up (as on a build machine without TIA Portal)
            OpennessLocator.Installs = () => new System.Collections.Generic.List<OpennessInstall>();
            OpennessLocator.RefuseLookup = () => "A test looked up the TIA Portals installed on this PC. The tests use only the fake.";
            // nor the ones running on it (the VM's V20 was in every test's list of running TIA Portals)
            OpennessLocator.Running = () => new System.Collections.Generic.List<RunningPortal>();
            // a real TIA Portal starting or closing on the test machine (the VM) must not reach the simulated start
            TiaSession.PortalWindowsProcesses = () => Array.Empty<int>();
            TiaSession.PortalStart = id => null;       // nor a program of this PC be taken for the fake's process
            // nor its "Openness access" window
            OpennessPrompt.OpenWindows = () => new System.Collections.Generic.List<(int, string)>();
            AccessWindow.Find = () => new System.Collections.Generic.List<(IntPtr, IntPtr)>();
            AccessWindow.Flash = (window, on) => { };
            OpennessPrompt.SelfAllowedForTests = false;   // nor whether this machine's TIA Portal lists the test host
            OpennessPrompt.OpennessClients = () => new System.Collections.Generic.List<(int, string)>();   // nor the programs using Openness on it
            OpennessPrompt.OnTheList = exe => false;
            OpennessPrompt.ForgetLastLook();
            OpennessPrompt.LastRefusal = null;
            OpennessPrompt.MainWindowDisabled = pid => false;
            // nor whether this machine's Windows user is in the Openness group (CI: no; the VM: yes): unknown, as on Linux
            OpennessPrompt.InOpennessGroup = () => null;
            Setup.SetupActions.GroupStateOf = () => Setup.GroupState.Unknown;
            // the user's folders are a temp folder: AnswerSizeTests wrote its "Big" project's cross-reference index into the
            // real %LOCALAPPDATA%\TiaMcpBridge\xref, and logons, the change log, Claude's configs and the Start Menu are there too
            Setup.SetupPaths.Folder = folder => Path.Combine(MachineRoot, folder.ToString());
            // a TIA_MCP_* variable set on the machine (review mode, read-only, backup folder) is not the tests' to see
            foreach (System.Collections.DictionaryEntry v in Environment.GetEnvironmentVariables())
                if (v.Key is string name && name.StartsWith("TIA_MCP_", StringComparison.OrdinalIgnoreCase))
                    Environment.SetEnvironmentVariable(name, null);
            // and a test never starts the real TIA Portal: one that needs a start fakes it
            TiaSession.LaunchPortal = (exe, file) =>
                throw new InvalidOperationException("A test tried to start the real TIA Portal (" + exe + "). Fake TiaSession.LaunchPortal.");
        }

        public static readonly string MachineRoot = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", "machine-" + Guid.NewGuid().ToString("N"));

        internal static string OutsideTheTests(string dllPath)
        {
            var dir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(dllPath).StartsWith(dir, StringComparison.OrdinalIgnoreCase) ? null
                : "A test tried to load the Openness API from " + dllPath + ". The tests use only the fake in " + dir +
                  ": a real Openness would reach the TIA Portal running on this PC.";
        }

        /// <summary>The block was changed in TIA Portal by hand after the bridge imported it (its ModifiedDate moves on).</summary>
        public static void ChangedByHand(object block) =>
            block.GetType().GetProperty("ModifiedDate")!.SetValue(block, DateTime.Now.AddMinutes(5));
    }
}

#if NETFRAMEWORK
namespace System.Runtime.CompilerServices
{
    /// <summary>.NET Framework lacks it; the C# compiler accepts this definition (for the net48 test run).</summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    sealed class ModuleInitializerAttribute : Attribute { }
}
#endif

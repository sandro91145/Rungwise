using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;

namespace TiaMcpBridge
{
    internal static class Program
    {
        const string Usage =
@"TiaMcpBridge - MCP server for Siemens TIA Portal V17 and later (Openness API)

Usage: TiaMcpBridge.exe [options]

  --tia-version <n>      Use TIA Portal V<n> (17, 18, 19, 20, 21, ...). Default: the version
                         that is running, otherwise the newest installed one.
  --openness-dll <path>  Use this Siemens.Engineering.dll (V21 and later: Siemens.Engineering.Base.dll) explicitly.
  --read-only            Only expose tools that do not modify the project.
  --log <file>           Also write the log to a file.
  --check                Print diagnostics (installed versions, permissions) and exit.
  --app [file.xml ...]   Open the app: project tree, LAD/FBD/SCL viewer, compile results
                         (also opens when you double-click the exe). Exported XML files open as tabs.
  --setup                Open the setup window.
  --dashboard            Open the dashboard: live activity, block backups (restore) and log.
  --tab <name>           With --dashboard: open on the activity, backups or log tab.
  --install              Install with the saved/default settings, without a window.
  --uninstall            Remove the bridge from Claude, the Start Menu and this PC.
  --build-mcpb <file>    Pack this program as a Claude Desktop extension (.mcpb) and exit.
  --help                 Show this help.

Environment variables: TIA_MCP_VERSION, TIA_MCP_OPENNESS_DLL, TIA_MCP_READ_ONLY=1, TIA_MCP_LOG.

The server talks MCP over stdin/stdout; configure it as a stdio server in your MCP client.";

        [STAThread]
        static int Main(string[] args)
        {
#if NETFRAMEWORK
            // export folders deep in shared folders (reviewer, 2026-12-18): paths over 260 characters are read as .NET 8 reads
            // them, not refused with PathTooLongException. Before anything touches a path: the setting is read once.
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
#endif
            string tiaVersion = Environment.GetEnvironmentVariable("TIA_MCP_VERSION");
            string dll = Environment.GetEnvironmentVariable("TIA_MCP_OPENNESS_DLL");
            var dllFrom = "the variable TIA_MCP_OPENNESS_DLL";
            string logFile = Environment.GetEnvironmentVariable("TIA_MCP_LOG");
            bool readOnly = Switches.On(Environment.GetEnvironmentVariable("TIA_MCP_READ_ONLY"), "TIA_MCP_READ_ONLY");
            bool readOnlyFlag = false;
            bool check = false;
            string setupCommand = null;

            var appFiles = new List<string>();
            // the program file as started: an update while it runs must not make TIA Portal ask for access (SelfUpdate)
            try { SelfUpdate.Remember(System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName); }
            catch (Exception e) { Log.Warn("Could not read the program file: " + e.Message); }

            // Double-clicked (no arguments, keyboard attached): open the app window.
            // MCP clients always start the server with redirected stdin, so they never land here.
            if (args.Length == 0 && !Console.IsInputRedirected && OpennessLocator.IsWindows)
                setupCommand = "--app";

            for (var i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("Missing value for " + args[i]);
                switch (args[i].ToLowerInvariant())
                {
                    case "--tia-version": tiaVersion = Next(); break;
                    case "--openness-dll": dll = Next(); dllFrom = "--openness-dll"; break;
                    case "--log": logFile = Next(); break;
                    case "--read-only": readOnly = true; readOnlyFlag = true; break;
                    case "--check": check = true; break;
                    case "--build-mcpb":
                        var target = Next();
                        try
                        {
                            Console.Out.WriteLine("Created " + Setup.McpbBuilder.Build(Setup.SetupPaths.CurrentDir, Path.GetFullPath(target)));
                            return 0;
                        }
                        catch (UserError e) { Console.Error.WriteLine(e.Message); return 1; }
                    case "--tab": Setup.SetupPaths.DashboardTab = Next(); break;
                    case "--render-block":
                    {
                        // Developer aid: draw an exported block (SimaticML XML) to a PNG.
                        var xmlPath = Next();
                        var pngPath = Next();
#if NETFRAMEWORK
                        var view = new Viewer.BlockView(Viewer.SimaticMl.Parse(File.ReadAllText(xmlPath)));
                        var pages = Viewer.DiagramPainter.RenderToPng(view, pngPath);
                        var graph = view.Block.Graph;
                        Console.Out.WriteLine("Rendered " + view.Block.Name + " (" +
                                              (graph != null ? graph.Sequences.Sum(q => q.Steps.Count) + " steps, " + graph.Sequences.Sum(q => q.Transitions.Count) + " transitions"
                                                             : view.Block.Networks.Count + " networks") + ") to " + string.Join(", ", pages));
                        return 0;
#else
                        Console.Error.WriteLine("--render-block needs the Windows (net48) build. " + xmlPath + " " + pngPath);
                        return 2;
#endif
                    }
                    case "--app":
                        setupCommand = "--app";
                        while (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) appFiles.Add(args[++i]);
                        break;
                    case "--dashboard":
                    case "--setup":
                    case "--install":
                    case "--uninstall":
                        setupCommand = args[i].ToLowerInvariant();
                        break;
                    case "-h":
                    case "--help":
                    case "/?":
                        Console.Out.WriteLine(Usage);
                        return 0;
                    default:
                        Console.Error.WriteLine("Unknown option: " + args[i] + Environment.NewLine + Environment.NewLine + Usage);
                        return 2;
                }
            }

            Log.Init(logFile);
            WatchForCrashes();
            OpennessRuntime.ConfiguredDll = string.IsNullOrWhiteSpace(dll) ? null : dll.Trim('"');
            OpennessRuntime.ConfiguredDllFrom = dllFrom;
            OpennessRuntime.ConfiguredMajor = OpennessLocator.ParseMajor(tiaVersion);
            // the app and the dashboard too: opened by a read-only bridge (tia_open_app), they inherit TIA_MCP_READ_ONLY and must not
            // apply pending changes or restore backups either (reviewer, 2026-12-10)
            Switches.ReadOnly = readOnly;
            Switches.ReadOnlyBecause = readOnly ? Switches.ReadOnlyReason(readOnlyFlag, Environment.GetEnvironmentVariable("TIA_MCP_READ_ONLY")) : null;

            if (setupCommand == "--app")
            {
#if NETFRAMEWORK
                OpennessRuntime.InWindow = true;
                return App.AppForm.Run(appFiles);
#else
                Console.Error.WriteLine("The app window is part of the Windows (net48) build.");
                return 2;
#endif
            }
            if (setupCommand != null) { OpennessRuntime.InWindow = true; return RunSetup(setupCommand); }

            if (check)
            {
                var report = Diagnostics.Report(null);
                Console.Out.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }));
                return 0;
            }

            // stdout carries only MCP messages; anything else written to Console goes to stderr.
            var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            Console.SetOut(Console.Error);

            Log.Info("TiaMcpBridge " + BridgeVersion.Text +
                     (readOnly ? " (read-only: " + Switches.ReadOnlyBecause + ")" : "") +
                     (OpennessRuntime.ConfiguredMajor.HasValue ? ", TIA Portal V" + OpennessRuntime.ConfiguredMajor : ""));

            using (var session = new TiaSession())
            {
#if NETFRAMEWORK
                // protected projects: show the Log on window on the user's PC (the password never goes through Claude)
                if (OpennessLocator.IsWindows || Environment.GetEnvironmentVariable("TIA_MCP_LOGON_WINDOW") == "1")
                    session.LogonProvider = App.LogonDialog.AskStandalone;
#endif
                var server = new McpServer(ToolCatalog.Build(session, readOnly), ToolCatalog.InstructionsFor(readOnly));
                server.Run(stdin, stdout);
            }
            return 0;
        }

        /// <summary>
        /// Writes any crash to the log (with the stack trace), so a bridge that stops can be diagnosed, and logs a normal exit.
        /// "stdin closed" in the log = Claude Desktop closed the connection; "FATAL" = a crash; neither = the process was killed.
        /// </summary>
        static void WatchForCrashes()
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                Log.Error("FATAL" + (e.IsTerminating ? " (the bridge stops)" : "") + ": " + e.ExceptionObject);
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Log.Error("Background task failed: " + e.Exception);
                e.SetObserved();
            };
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Log.Info("Bridge process exits (pid " + System.Diagnostics.Process.GetCurrentProcess().Id + ").");
        }

        static int RunSetup(string command)
        {
            try
            {
                switch (command)
                {
                    case "--install":
                        Setup.SetupActions.Install(Setup.SetupSettings.Load(), Console.Out.WriteLine);
                        return 0;
                    case "--uninstall":
                        if (Setup.SetupActions.Uninstall(Console.Out.WriteLine)) Setup.SetupActions.ScheduleInstallDirDeletion();
                        return 0;
                    case "--dashboard":
#if NETFRAMEWORK
                        return Setup.DashboardForm.Run();
#else
                        Console.Error.WriteLine("The dashboard is part of the Windows (net48) build.");
                        return 2;
#endif
                    default:
#if NETFRAMEWORK
                        return Setup.SetupForm.Run();
#else
                        Console.Error.WriteLine("The setup window is part of the Windows (net48) build. Use --install instead.");
                        return 2;
#endif
                }
            }
            catch (UserError e)
            {
                Console.Error.WriteLine(e.Message);
                return 1;
            }
        }
    }
}

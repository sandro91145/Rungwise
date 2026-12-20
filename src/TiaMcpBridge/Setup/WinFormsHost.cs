#if NETFRAMEWORK
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.Setup
{
    /// <summary>Shared start-up for the setup window and the dashboard.</summary>
    internal static class WinFormsHost
    {
        public static void Init(string title)
        {
            if (OpennessLocator.IsWindows)
            {
                HideOwnConsoleWindow();
                try { SetProcessDPIAware(); } catch { /* old Windows */ }
            }
            App.Theme.Init();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) =>
                MessageBox.Show(e.Exception.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        /// <summary>When the exe is double-clicked Windows opens a console window for it; close it (but never a console we share, e.g. cmd).</summary>
        static void HideOwnConsoleWindow()
        {
            try
            {
                var processes = new uint[2];
                if (GetConsoleProcessList(processes, 2) == 1) FreeConsole();
            }
            catch { /* no console */ }
        }

        [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList(uint[] processList, uint processCount);
        [DllImport("kernel32.dll")] static extern bool FreeConsole();
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    }
}
#endif

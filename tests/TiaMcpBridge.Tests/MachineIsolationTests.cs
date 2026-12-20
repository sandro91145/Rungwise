using System;
using System.IO;
using TiaMcpBridge.Setup;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// The tests give the same result on the VM, on Linux and on GitHub (reviewer, 2026-12-09): GitHub's Windows build was
    /// red for two days because a test read the real Windows user's Openness group, and a test wrote into the real
    /// %LOCALAPPDATA%\TiaMcpBridge. Nothing a test reaches reads this machine.
    /// </summary>
    public class MachineIsolationTests
    {
        static readonly string Machine = Path.GetFullPath(TestIsolation.MachineRoot) + Path.DirectorySeparatorChar;

        [Fact]
        public void The_users_folders_are_a_temp_folder()
        {
            foreach (var path in new[] { SetupPaths.DataDir, SetupPaths.InstallDir, SetupPaths.StartMenuDir, SetupPaths.SettingsFile })
                Assert.StartsWith(Machine, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
            foreach (var path in SetupActions.ClaudeDesktopConfigPathsToClean())
                Assert.StartsWith(Machine, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
            foreach (var path in SetupPaths.DataDirCandidates())
                Assert.StartsWith(Machine, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void The_data_files_left_at_their_default_land_in_the_temp_folder()
        {
            // a test that does not set them (AnswerSizeTests' "Big" project wrote its cross-reference index for real)
            var xref = typeof(XrefIndex).GetField("root", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var logon = typeof(LogonStore).GetField("path", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            var xrefBefore = xref!.GetValue(null);
            var logonBefore = logon!.GetValue(null);
            try
            {
                xref.SetValue(null, null);
                logon.SetValue(null, null);
                Assert.StartsWith(Machine, Path.GetFullPath(XrefIndex.Root), StringComparison.OrdinalIgnoreCase);
                Assert.StartsWith(Machine, Path.GetFullPath(LogonStore.FilePath), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                xref.SetValue(null, xrefBefore);
                logon.SetValue(null, logonBefore);
            }
        }

        [Fact]
        public void No_TIA_MCP_variable_of_the_machine_reaches_the_tests()
        {
            foreach (System.Collections.DictionaryEntry v in Environment.GetEnvironmentVariables())
                Assert.False(v.Key is string name && name.StartsWith("TIA_MCP_", StringComparison.OrdinalIgnoreCase), "set: " + v.Key);
        }

        [Fact]
        public void The_Openness_group_of_this_Windows_user_is_not_read()
        {
            Assert.Equal(GroupState.Unknown, SetupActions.OpennessGroupState());
            Assert.Null(OpennessPrompt.InOpennessGroup());
        }

        [Fact]
        public void A_test_cannot_start_the_real_TIA_Portal()
        {
            var e = Assert.Throws<InvalidOperationException>(() => TiaSession.LaunchPortal("Siemens.Automation.Portal.exe", null));
            Assert.Contains("Fake TiaSession.LaunchPortal", e.Message);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// Which TIA Portal version the bridge chooses, as seen so far only in the VM (V20 and V21 installed). The installs and
    /// running TIA Portals are faked; nothing is loaded (the choice is made before loading), and the faked paths are inside
    /// the test folder, so the fake stays the only Openness a test could ever load (reviewer, 2026-12-08).
    /// </summary>
    public class VersionChoiceTests : IDisposable
    {
        readonly string configuredDll = OpennessRuntime.ConfiguredDll;
        readonly int? configuredMajor = OpennessRuntime.ConfiguredMajor;
        readonly int? projectMajor = OpennessRuntime.ProjectMajor;
        readonly Func<List<OpennessInstall>> installs = OpennessLocator.Installs;
        readonly Func<List<RunningPortal>> running = OpennessLocator.Running;

        public VersionChoiceTests()
        {
            OpennessRuntime.ConfiguredDll = null;   // as installed: no --openness-dll
            OpennessRuntime.ConfiguredMajor = null;
            OpennessRuntime.ProjectMajor = null;
        }

        public void Dispose()
        {
            OpennessRuntime.ConfiguredDll = configuredDll;
            OpennessRuntime.ConfiguredMajor = configuredMajor;
            OpennessRuntime.ProjectMajor = projectMajor;
            OpennessLocator.Installs = installs;
            OpennessLocator.Running = running;
        }

        /// <summary>An install as the VM has it, its path inside the test folder (V21: the split API's Base DLL).</summary>
        static OpennessInstall Install(int major) => new OpennessInstall
        {
            Major = major,
            Source = "test",
            DllPath = Path.Combine(AppContext.BaseDirectory, "versions", "V" + major,
                                   major >= 21 ? OpennessLocator.BaseDll : "Siemens.Engineering.dll"),
        };

        static void Installed(params int[] majors) => OpennessLocator.Installs = () => majors.Select(Install).ToList();
        static void Running(params int[] majors) =>
            OpennessLocator.Running = () => majors.Select((m, i) => new RunningPortal { ProcessId = 1000 + i, Major = m }).ToList();

        static (int major, string reason) Chosen()
        {
            var install = OpennessRuntime.Choose(out var reason);
            return (install.Major, reason);
        }

        [Fact]
        public void V20_and_V21_installed_auto_takes_the_newest_unless_something_says_otherwise()
        {
            Installed(20, 21);
            Running();
            var (major, reason) = Chosen();
            Assert.Equal(21, major);
            Assert.Equal("newest installed version (installed: V21, V20)", reason);
            Assert.EndsWith(OpennessLocator.BaseDll, OpennessRuntime.Choose(out _).DllPath);

            Running(20);                                   // a running TIA Portal: Openness attaches only to its own version
            Assert.Equal((20, "matches the running TIA Portal V20"), Chosen());

            Running(20, 21);                               // both running: the newest, and how to choose
            (major, reason) = Chosen();
            Assert.Equal(21, major);
            Assert.Contains("several versions are running; use --tia-version to choose", reason);

            Running();
            OpennessRuntime.ProjectMajor = 20;             // nothing running, a .ap20 being opened: V20, not an upgrade in V21
            Assert.Equal((20, "matches the project file (.ap20)"), Chosen());
            Running(21);                                   // a running TIA Portal still comes first
            Assert.Equal(21, Chosen().major);
        }

        [Theory]
        [InlineData(20)]
        [InlineData(21)]
        public void A_version_asked_for_is_taken_whatever_runs(int asked)
        {
            Installed(20, 21);
            Running(asked == 20 ? 21 : 20);
            OpennessRuntime.ProjectMajor = asked == 20 ? 21 : 20;
            OpennessRuntime.ConfiguredMajor = asked;
            Assert.Equal((asked, "version given with --tia-version"), Chosen());
        }

        [Fact]
        public void A_version_that_is_not_installed_names_the_ones_that_are()
        {
            Installed(20, 21);
            OpennessRuntime.ConfiguredMajor = 19;
            var e = Assert.Throws<UserError>(() => OpennessRuntime.Choose(out _));
            Assert.StartsWith("The bridge is set to use TIA Portal V19, but on this PC Openness is installed only for V21, V20. Choose one of these, or Automatic: ", e.Message);
            Assert.Contains("Setup (gear icon) > TIA Portal version", e.Message);
        }

        [Fact]
        public void When_only_another_version_runs_the_answer_names_it_and_how_to_switch()
        {
            // it said "Start TIA Portal" while one was open, only of another version (reviewer, 2026-12-14: messages a technician understands)
            Running(20);
            var text = TiaSession.OtherVersionRuns(21);
            Assert.StartsWith("TIA Portal V20 is running, but the bridge uses V21. To use V20: ", text);
            Assert.Contains(OpennessRuntime.HowToSwitch(20), text);
            Assert.Null(TiaSession.OtherVersionRuns(20));      // the same version
            Assert.Null(TiaSession.OtherVersionRuns(null));    // nothing loaded yet
            Running();
            Assert.Null(TiaSession.OtherVersionRuns(21));      // none runs: start one
        }

        [Fact]
        public void Only_V21_is_found_by_its_base_dll_and_chosen()
        {
            Installed(21);
            Running();
            OpennessRuntime.ProjectMajor = 20;             // a V20 project with only V21 installed: V21 (the open says upgrade)
            var install = OpennessRuntime.Choose(out var reason);
            Assert.Equal(21, install.Major);
            Assert.Equal(OpennessLocator.BaseDll, Path.GetFileName(install.DllPath));
            Assert.Equal("newest installed version (installed: V21)", reason);
        }

        [Fact]
        public void Installs_below_V17_are_left_out_and_each_version_counts_once()
        {
            OpennessLocator.Installs = () => new List<OpennessInstall>
            {
                Install(16), Install(20),
                new OpennessInstall { Major = 20, DllPath = @"C:\elsewhere\Siemens.Engineering.dll", Source = "program files" },   // registry first, wins
            };
            var found = OpennessLocator.Discover();
            Assert.Equal(new[] { 20 }, found.Select(i => i.Major));
            Assert.Equal("test", found[0].Source);

            OpennessLocator.Installs = () => new List<OpennessInstall> { Install(15), Install(16) };
            var e = Assert.Throws<UserError>(() => OpennessRuntime.Choose(out _));
            Assert.StartsWith("No TIA Portal Openness installation (V17 or later) was found.", e.Message);
            Assert.Contains("select the option 'TIA Openness'", e.Message);
        }

        [Fact]
        public void No_install_at_all_names_the_openness_dll_option()
        {
            Installed();
            var e = Assert.Throws<UserError>(() => OpennessRuntime.Choose(out _));
            Assert.Contains("--openness-dll", e.Message);
            Assert.Contains("from V21 on Siemens.Engineering.Base.dll", e.Message);
        }

        [Fact]
        public void A_given_dll_path_comes_before_everything_must_exist_and_is_named_as_it_was_given()
        {
            Installed(20, 21);
            Running(21);
            OpennessRuntime.ConfiguredMajor = 21;
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");   // the fake
            Assert.Equal("path given with --openness-dll", Chosen().reason);

            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "versions", "V20", "missing.dll");
            var e = Assert.Throws<UserError>(() => OpennessRuntime.Choose(out _));
            Assert.StartsWith("The configured Openness DLL does not exist: ", e.Message);
            Assert.Contains("remove that option", e.Message);

            // set with the variable, not the option: the answer names the variable (seen 2026-12-21, offline guide walk-through)
            OpennessRuntime.ConfiguredDllFrom = "the variable TIA_MCP_OPENNESS_DLL";
            try
            {
                var byVariable = Assert.Throws<UserError>(() => OpennessRuntime.Choose(out _)).Message;
                Assert.Contains("Correct the path in the variable TIA_MCP_OPENNESS_DLL, or remove it: the bridge then finds", byVariable);
                Assert.DoesNotContain("--openness-dll", byVariable);
            }
            finally { OpennessRuntime.ConfiguredDllFrom = "--openness-dll"; }
        }

        [Fact]
        public void The_project_file_against_the_version_chosen()
        {
            Assert.Null(TiaSession.ProjectVersionMismatch("Line1.ap20", 20, 20, upgrade: false));
            Assert.Null(TiaSession.ProjectVersionMismatch("Line1.ap20", null, 20, upgrade: false));       // not a .apNN name
            Assert.Null(TiaSession.ProjectVersionMismatch("Line1.ap20", 20, 0, upgrade: false));          // version unknown (a given DLL)

            var newer = TiaSession.ProjectVersionMismatch("Line1.ap21", 21, 20, upgrade: true);           // never, even as an upgrade
            Assert.StartsWith("'Line1.ap21' is a TIA Portal V21 project, but the bridge uses V20 Openness, which cannot open it. Nothing was opened. To use V21: ", newer);

            var older = TiaSession.ProjectVersionMismatch("Line1.ap20", 20, 21, upgrade: false);
            Assert.StartsWith("'Line1.ap20' is a TIA Portal V20 project, but the bridge uses V21 Openness. Nothing was opened. To keep working in V20: ", older);
            Assert.Contains("call again with upgrade=true (better on a copy: the upgraded project cannot be opened in V20 any more)", older);
            Assert.Null(TiaSession.ProjectVersionMismatch("Line1.ap20", 20, 21, upgrade: true));          // the upgrade asked for
        }
    }
}

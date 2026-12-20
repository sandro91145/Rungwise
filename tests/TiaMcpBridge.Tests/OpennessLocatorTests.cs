using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class OpennessLocatorTests : IDisposable
    {
        readonly string root = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", "pf-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { Directory.Delete(root, true); } catch { }
        }

        /// <summary>A Windows path as this platform writes it, so Path.GetFileName works on Linux too.</summary>
        static string Native(string windowsPath) => windowsPath.Replace('\\', Path.DirectorySeparatorChar);

        void File(string relative)
        {
            var path = Path.Combine(root, relative.Replace('\\', Path.DirectorySeparatorChar));   // also runs on Linux
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, "");
        }

        [Fact]
        public void Switching_versions_is_explained_for_the_window_and_for_claude()
        {
            // the app and setup window load one Openness version per process: --tia-version means nothing to its user
            try
            {
                OpennessRuntime.InWindow = true;
                var app = OpennessRuntime.HowToSwitch(21);
                Assert.Contains("close this TIA MCP Bridge window and open it again", app);
                Assert.Contains("(V21)", app);
                Assert.Contains("Setup (gear icon) > TIA Portal version", app);
                Assert.DoesNotContain("--tia-version", app);

                // Setup names the version: opening the window again would choose it again (click test on V21, 2026-12-14)
                OpennessRuntime.ConfiguredMajor = 20;
                Assert.Equal("Setup (gear icon) > TIA Portal version is set to V20: change it to Automatic or V21 and click Install / Update, then close this " +
                             "TIA MCP Bridge window and open it again", OpennessRuntime.HowToSwitch(21));
                OpennessRuntime.ConfiguredMajor = null;

                OpennessRuntime.InWindow = false;
                var server = OpennessRuntime.HowToSwitch(21);
                Assert.Contains("restart the bridge with --tia-version 21", server);
                Assert.Contains("the extension's TIA Portal version setting", server);
                Assert.Contains("--tia-version <version>", OpennessRuntime.HowToSwitch(null));
            }
            finally { OpennessRuntime.InWindow = false; OpennessRuntime.ConfiguredMajor = null; }
        }

        [Fact]
        public void V21_is_found_by_its_split_api()
        {
            // as installed in the VM (2026-12-05): V20 has one Siemens.Engineering.dll, V21 Siemens.Engineering.Base.dll and
            // .Step7, .Safety, ... in PublicAPI\V21\net48; the bridge saw only V20 before
            File(@"Siemens\Automation\Portal V20\PublicAPI\V20\Siemens.Engineering.dll");
            File(@"Siemens\Automation\Portal V21\PublicAPI\V21\net48\Siemens.Engineering.Base.dll");
            File(@"Siemens\Automation\Portal V21\PublicAPI\V21\net48\Siemens.Engineering.Step7.dll");
            File(@"Siemens\Automation\Portal V21\PublicAPI\V21\net48\Siemens.Engineering.AddIn.Base.dll");

            var found = new List<OpennessInstall>();
            OpennessLocator.FromProgramFiles(found, new[] { root });
            var byMajor = found.ToDictionary(i => i.Major, i => i.DllPath.Substring(root.Length).TrimStart('\\', '/').Replace('/', '\\'));
            Assert.Equal(@"Siemens\Automation\Portal V20\PublicAPI\V20\Siemens.Engineering.dll", byMajor[20]);
            Assert.Equal(@"Siemens\Automation\Portal V21\PublicAPI\V21\net48\Siemens.Engineering.Base.dll", byMajor[21]);
        }

        [Fact]
        public void A_project_file_names_its_version()
        {
            // with V20 and V21 installed and nothing running, a .ap20 project must load V20 Openness, not the newest
            Assert.Equal(20, OpennessRuntime.MajorOfProjectFile(@"C:\Projects\Line1_Test\Line1_Test.ap20"));
            Assert.Equal(21, OpennessRuntime.MajorOfProjectFile(@"C:\Projects\V21\x.AP21"));
            Assert.Null(OpennessRuntime.MajorOfProjectFile(@"C:\Projects\x.zap20"));                    // an archive is not opened
            Assert.Null(OpennessRuntime.MajorOfProjectFile(null));
        }

        [Fact]
        public void Missing_device_descriptions_say_what_to_install()
        {
            // V21's answer to OpenWithUpgrade of the V20 project in the VM (2026-12-05), shortened to two of its 13 files
            const string tia = "Unable to open the project under path 'C:\\Projects\\V21\\Line1_V21_Test\\Line1.ap20'.\r\n\r\n" +
                               "Required products are missing in the installation. The project cannot be opened without these products: \n" +
                               "gsdml-v2.35-phoenix_contact-caparoc_pm_pn-20210625.xml, gsdml-v2.4-kuka-kr c5-20201026.xml";
            var text = ProjectOpener.OpenFailure(Native(@"C:\Projects\V21\Line1_V21_Test\Line1.ap20"), tia);
            Assert.StartsWith("Could not open Line1.ap20: Unable to open", text);
            Assert.Contains("caparoc", text);                                                         // TIA Portal's list stays
            Assert.Contains("Manage general station description files", text);
            Assert.Contains(@"C:\ProgramData\Siemens\Automation\Portal V20\data\Xdd\gsd", text);
            Assert.Contains("Copying the files into a folder is not enough", text);

            Assert.Equal("Could not open x.ap20: The project is in use.", ProjectOpener.OpenFailure(Native(@"C:\p\x.ap20"), "The project is in use."));
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The Openness types the bridge looks up by name are all in one list, which `--check` tests on the real API.</summary>
    public class OpennessNamesTests
    {
        [Fact]
        public void Every_type_looked_up_by_name_is_in_the_list_that_check_tests()
        {
            var src = AppContext.BaseDirectory;
            while (src != null && !Directory.Exists(Path.Combine(src, "src", "TiaMcpBridge"))) src = Path.GetDirectoryName(src);
            Assert.NotNull(src);
            var lookup = new Regex(@"(?:GetService\([^,()]+,\s*|FindType\(|RequireType\()""(?<name>[^""]+)""");
            var strays = Directory.GetFiles(Path.Combine(src!, "src", "TiaMcpBridge"), "*.cs", SearchOption.AllDirectories)
                .SelectMany(f => lookup.Matches(File.ReadAllText(f)).Cast<Match>().Select(m => Path.GetFileName(f) + ": " + m.Groups["name"].Value))
                .ToList();
            Assert.True(strays.Count == 0, "Put these in OpennessNames: " + string.Join("; ", strays));
        }

        [Fact]
        public void The_fake_api_has_every_name()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Assert.Empty(OpennessNames.Missing());
        }

        [Fact]
        public void Check_reports_the_names_and_a_missing_one_as_a_problem()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            var used = (System.Collections.Generic.Dictionary<string, object>)TiaMcpBridge.Tools.Diagnostics.Report(null)["openness_in_use"];
            Assert.Equal("all 6 found", used["api_names"]);
            OpennessRuntime.Hidden = n => n == OpennessNames.SafetyAdministration;
            try
            {
                var report = TiaMcpBridge.Tools.Diagnostics.Report(null);
                Assert.Equal("missing: " + OpennessNames.SafetyAdministration, ((System.Collections.Generic.Dictionary<string, object>)report["openness_in_use"])["api_names"]);
                Assert.Contains((System.Collections.Generic.List<string>)report["problems"], p => p.Contains("lacks " + OpennessNames.SafetyAdministration));
            }
            finally { OpennessRuntime.Hidden = null; }
        }
    }
}

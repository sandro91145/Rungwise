using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// The .NET 8 suite also runs on Linux (the reviewer's). A test that starts a program, reads the registry or calls a
    /// Windows DLL returns early there, before it does so (reviewer, 2026-12-18: twice a new test did not).
    /// </summary>
    public class WindowsOnlyTests
    {
        const string Guard = "if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;";

        static readonly Regex Returns = new Regex(@"if \(!(?:[\w.]+\.)?RuntimeInformation\.IsOSPlatform\((?:[\w.]+\.)?OSPlatform\.Windows\)\) return;");
        static readonly Regex Member = new Regex(@"^ {8}(?:public|private|internal|protected|static|async|\w[\w<>\[\],.? ]* \w+\()");
        static readonly Regex Needs = new Regex(@"\bProcess\.Start\(|\bnew (?:[\w.]+\.)?ProcessStartInfo\(|\bRegistry(?:Key)?\.\w");
        static readonly Regex Extern = new Regex(@"\bstatic extern [\w.\[\]]+ (\w+)\(");

        /// <summary>"Method (line N)" for each member that needs Windows before, or without, the early return.</summary>
        static List<string> Unguarded(string source)
        {
            var lines = source.Replace("\r\n", "\n").Split('\n');
            var native = lines.Select(l => Extern.Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
            var found = new List<string>();
            string member = null;
            bool guarded = false, named = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (Member.IsMatch(line)) { member = line.Trim(); guarded = named = false; }
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal) || Extern.IsMatch(line)) continue;
                if (Returns.IsMatch(line)) guarded = true;
                if (guarded || named || member == null) continue;
                if (!Needs.IsMatch(line) && !native.Any(n => Regex.IsMatch(line, @"\b" + n + @"\("))) continue;
                found.Add(member + " (line " + (i + 1) + ")");
                named = true;
            }
            return found;
        }

        static string Sources()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "build.ps1")) && Directory.Exists(Path.Combine(dir.FullName, "tests", "TiaMcpBridge.Tests")))
                    return Path.Combine(dir.FullName, "tests", "TiaMcpBridge.Tests");
            throw new DirectoryNotFoundException("the repository's tests were not found above " + AppContext.BaseDirectory);
        }

        [Fact]
        public void A_test_that_needs_Windows_returns_early_elsewhere()
        {
            var files = Directory.GetFiles(Sources(), "*.cs").Where(f => Path.GetFileName(f) != "WindowsOnlyTests.cs").ToList();
            Assert.True(files.Count > 20, "only " + files.Count + " test files read");
            Assert.True(files.Any(f => Needs.IsMatch(File.ReadAllText(f))), "no test starts a program any more: is this check still reading the right thing?");
            var missing = files.SelectMany(f => Unguarded(File.ReadAllText(f)).Select(u => Path.GetFileName(f) + ": " + u)).ToList();
            Assert.True(missing.Count == 0, "Needs Windows, and would fail on Linux. Put this line first in the test:\n  " + Guard + "\n" + string.Join("\n", missing));
        }

        [Theory]
        [InlineData("var p = System.Diagnostics.Process.Start(\"robocopy\");")]
        [InlineData("var i = new System.Diagnostics.ProcessStartInfo(\"cmd.exe\");")]
        [InlineData("var k = Registry.LocalMachine;")]
        [InlineData("GetShortPathName(file, buffer, 1);")]
        public void The_check_finds_a_test_without_the_early_return_and_one_where_it_comes_too_late(string needsWindows)
        {
            string Test(string name, params string[] body) =>
                "        [Fact]\n        public void " + name + "()\n        {\n" + string.Concat(body.Select(b => "            " + b + "\n")) + "        }\n\n";
            var source = Test("First", Guard, needsWindows) + Test("Without", "var x = 1;", needsWindows) + Test("Too_late", needsWindows, Guard) +
                         Test("Last", "// " + needsWindows, Guard, needsWindows) +
                         "        static extern int GetShortPathName(string path, StringBuilder text, int size);\n";
            var found = Unguarded(source);
            Assert.Equal(2, found.Count);
            Assert.StartsWith("public void Without()", found[0]);
            Assert.StartsWith("public void Too_late()", found[1]);
        }
    }
}

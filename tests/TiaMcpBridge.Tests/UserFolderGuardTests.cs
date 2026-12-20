using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// The user's folders are reached only through SetupPaths.Folder, which the tests point at a temporary folder
    /// (reviewer, 2026-12-10, after a1bd964: a test once wrote a cross-reference index into the real
    /// %LOCALAPPDATA%\TiaMcpBridge\xref). This fails when code under src/ reads them another way.
    /// </summary>
    public class UserFolderGuardTests
    {
        // folders of the machine, not of the user: nothing a test could write into
        static readonly string[] MachineFolders = { "ProgramFiles", "ProgramFilesX86", "Windows", "System", "SystemX86", "CommonApplicationData" };

        static string SourceDir()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var src = Path.Combine(dir.FullName, "src", "TiaMcpBridge");
                if (Directory.Exists(src)) return src;
            }
            throw new InvalidOperationException("src/TiaMcpBridge not found above " + AppContext.BaseDirectory);
        }

        /// <summary>Problems in one file's text: a direct read of a user folder, with its line.</summary>
        internal static List<string> DirectReads(string fileName, string text)
        {
            var found = new List<string>();
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var code = line.TrimStart();
                if (code.StartsWith("//")) continue;                                        // comments may name the folders
                void Add(string what) => found.Add(fileName + ":" + (i + 1) + ": " + what + ": " + code.Trim());

                foreach (Match call in Regex.Matches(line, @"GetFolderPath\s*\(\s*(?:Environment\.)?SpecialFolder\.(\w+)"))
                    if (!MachineFolders.Contains(call.Groups[1].Value)) Add("Environment.GetFolderPath(" + call.Groups[1].Value + ")");
                if (Regex.IsMatch(line, @"GetFolderPath\s*\(\s*(?!(?:Environment\.)?SpecialFolder\.)"))
                    Add("Environment.GetFolderPath with a folder chosen at run time");
                // the one place that may: SetupPaths.Folder's default
                if (Regex.IsMatch(line, @"GetFolderPath\b(?!\s*\()") && !(fileName == "SetupCore.cs" && line.Contains("Folder { get; set; } = Environment.GetFolderPath;")))
                    Add("Environment.GetFolderPath passed on");
                if (Regex.IsMatch(line, @"GetEnvironmentVariable\s*\(\s*""(LOCALAPPDATA|APPDATA|USERPROFILE|HOMEPATH|HOMEDRIVE)""", RegexOptions.IgnoreCase))
                    Add("a user folder from its environment variable");
                if (Regex.IsMatch(line, @"""[^""]*%(LOCALAPPDATA|APPDATA|USERPROFILE|HOMEPATH)%", RegexOptions.IgnoreCase))
                    Add("a user folder spelled as %VARIABLE%");
            }
            return found;
        }

        [Fact]
        public void No_code_reads_the_user_folders_outside_SetupPaths()
        {
            var src = SourceDir();
            var problems = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) &&
                            !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                .SelectMany(f => DirectReads(Path.GetFileName(f), File.ReadAllText(f)))
                .ToList();
            Assert.True(problems.Count == 0, "Reach the user's folders through SetupPaths.Folder (tests point it at a temporary folder):\n" +
                                             string.Join("\n", problems));
        }

        [Theory]
        [InlineData("var d = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);")]
        [InlineData("var d = Environment.GetFolderPath(SpecialFolder.ApplicationData);")]
        [InlineData("var d = Environment.GetFolderPath(folder);")]
        [InlineData("Func<Environment.SpecialFolder, string> f = Environment.GetFolderPath;")]
        [InlineData("var d = Environment.GetEnvironmentVariable(\"LOCALAPPDATA\");")]
        [InlineData("var d = Environment.ExpandEnvironmentVariables(\"%APPDATA%\\\\Claude\");")]
        public void Each_way_to_the_user_folders_is_caught(string line) =>
            Assert.Single(DirectReads("Other.cs", line));

        [Theory]
        [InlineData("var d = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);")]
        [InlineData("/// <summary>In %LOCALAPPDATA%\\TiaMcpBridge.</summary>")]
        [InlineData("var d = SetupPaths.Folder(Environment.SpecialFolder.LocalApplicationData);")]
        public void Machine_folders_comments_and_SetupPaths_are_fine(string line) =>
            Assert.Empty(DirectReads("Other.cs", line));
    }
}

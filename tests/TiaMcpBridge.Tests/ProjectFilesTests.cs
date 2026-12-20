using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>One project file, two spellings (reviewer, 2026-12-07).</summary>
    public class ProjectFilesTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-projectfiles", Guid.NewGuid().ToString("N"), "A Long Project Folder");
        readonly Func<string, string> before = ProjectFiles.DriveTarget;

        public ProjectFilesTests() => Directory.CreateDirectory(dir);

        public void Dispose()
        {
            ProjectFiles.DriveTarget = before;
            try { Directory.Delete(Path.GetDirectoryName(dir)!, true); } catch { }
        }

        [Fact]
        public void Case_a_trailing_separator_and_dots_are_the_same_file()
        {
            var file = Path.Combine(dir, "Line1.ap20");
            Assert.True(ProjectFiles.Same(file, file.ToUpperInvariant()));
            Assert.True(ProjectFiles.Same(file, file + Path.DirectorySeparatorChar));
            Assert.True(ProjectFiles.Same(file, Path.Combine(dir, "..", Path.GetFileName(dir), "Line1.ap20")));
            Assert.False(ProjectFiles.Same(file, Path.Combine(dir, "Line2.ap20")));
            Assert.False(ProjectFiles.Same(file, Path.Combine(Path.GetTempPath(), "Line1.ap20")));   // the same name in another folder
        }

        [Fact]
        public void An_8_3_short_name_is_the_same_file()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            var file = Path.Combine(dir, "Line1 Long Name.ap20");
            File.WriteAllText(file, "");
            var buffer = new StringBuilder(1024);
            var length = GetShortPathName(file, buffer, buffer.Capacity);
            var shortName = length > 0 ? buffer.ToString() : file;
            if (shortName == file) return;                       // 8.3 names switched off on this volume: nothing to compare
            Assert.Contains("~", shortName);
            Assert.True(ProjectFiles.Same(file, shortName));
            // a file that does not exist yet in a short-named folder: the folder is expanded
            var shortDir = Path.GetDirectoryName(shortName)!;
            Assert.True(ProjectFiles.Same(Path.Combine(dir, "New.ap20"), Path.Combine(shortDir, "New.ap20")));
        }

        [Fact]
        public void A_mapped_or_substituted_drive_is_the_same_file_as_its_target()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            ProjectFiles.DriveTarget = d => d == "Z:" ? @"\\server\share" : d == "S:" ? @"C:\Projects" : null;
            Assert.True(ProjectFiles.Same(@"Z:\Line1\Line1.ap20", @"\\server\share\Line1\Line1.ap20"));
            Assert.True(ProjectFiles.Same(@"z:\line1\LINE1.ap20", @"\\SERVER\share\Line1\Line1.ap20"));
            Assert.True(ProjectFiles.Same(@"S:\Line1\Line1.ap20", @"C:\Projects\Line1\Line1.ap20"));
            Assert.False(ProjectFiles.Same(@"Z:\Line1\Line1.ap20", @"\\server\other\Line1\Line1.ap20"));
            Assert.False(ProjectFiles.Same(@"Y:\Line1\Line1.ap20", @"\\server\share\Line1\Line1.ap20"));   // a local drive

            ProjectFiles.DriveTarget = d => throw new InvalidOperationException("network down");          // never a crash
            Assert.True(ProjectFiles.Same(@"Z:\Line1\Line1.ap20", @"z:\line1\line1.ap20"));
        }

        [Fact]
        public void Pending_changes_match_across_spellings()
        {
            ProjectFiles.DriveTarget = d => d == "Z:" ? @"\\server\share" : null;
            Assert.True(Staging.SameProject("Line1", @"Z:\Line1\Line1.ap20", "Line1", @"\\server\share\Line1\Line1.ap20") ||
                        !RuntimeInformation.IsOSPlatform(OSPlatform.Windows));
            Assert.False(Staging.SameProject("Line1", @"C:\A\Line1.ap20", "Line1", @"C:\B\Line1.ap20"));
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int GetShortPathName(string longPath, StringBuilder shortPath, int size);
    }
}

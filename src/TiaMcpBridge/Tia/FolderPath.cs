using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// A folder below Program blocks, PLC data types or PLC tags as one text: the names joined with '/'. TIA Portal also takes '/' and '\'
    /// inside a name: there they are written %2F and %5C, so "A%2FB" is one folder and "A/B" is B inside A. A '%' is written %25 only
    /// where it would otherwise read as one of these three. An escape and not a list of names: 'folder' stays one text in every
    /// tool, and '\' cannot be the sign, because it separates folders as '/' does.
    /// </summary>
    internal static class FolderPath
    {
        static readonly Regex Written = new Regex("%(2F|5C|25)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>One folder's name as it stands in a path.</summary>
        public static string Escape(string name) =>
            name == null ? null : Written.Replace(name, m => "%25" + m.Groups[1].Value).Replace("/", "%2F").Replace("\\", "%5C");

        /// <summary>The real names, from the outermost folder on.</summary>
        public static List<string> Names(string path) =>
            (path ?? "").Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0)
                .Select(p => Written.Replace(p, m => m.Groups[1].Value == "25" ? "%" : m.Groups[1].Value.Equals("2F", StringComparison.OrdinalIgnoreCase) ? "/" : "\\")).ToList();

        /// <summary>The path to a folder with this (real) name below another path.</summary>
        public static string Below(string path, string name) => string.IsNullOrEmpty(path) ? Escape(name) : path + "/" + Escape(name);

        /// <summary>The one way of writing this path that lists and answers use; "" for the top.</summary>
        public static string Normal(string path) => string.Join("/", Names(path).Select(Escape));

        public const string Hint = "names joined with '/'; a slash inside a name is written %2F";
    }
}

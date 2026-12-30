using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// The language whose comments and titles an export shows (backlog item 65, bug 190): the one somebody maintains. A language left
    /// over from a template repeats the same few texts, so the one with clearly more different texts is taken. In four real exports the
    /// German tag comments had 1.6 to 5 times as many different texts as the English ones; the blocks alone, full of library texts
    /// kept in both languages, only 1.2 times. So the tag tables decide, and everything together only when they say nothing.
    /// </summary>
    internal static class OfflineLanguage
    {
        internal sealed class Choice
        {
            public string Language;                 // de-DE; null: the first text of each object is shown, as nothing says more
            public string Why;                      // null when there was nothing to choose
        }

        const int Enough = 20;                      // fewer different texts say nothing
        const double Clearly = 1.25;

        static readonly Regex Item = new Regex(@"<MultilingualTextItem\b.*?</MultilingualTextItem>", RegexOptions.Singleline | RegexOptions.Compiled);
        static readonly Regex Culture = new Regex(@"<Culture>\s*([^<\s]+)\s*<", RegexOptions.Compiled);
        static readonly Regex Text = new Regex(@"<Text>([^<]*)<", RegexOptions.Compiled);
        static readonly Regex Inline = new Regex(@"<MultiLanguageText\b[^>]*\bLang=""([^""]+)""[^>]*>([^<]*)<", RegexOptions.Compiled);

        /// <summary>The different texts of each language in these files.</summary>
        internal static Dictionary<string, HashSet<string>> Count(IEnumerable<string> files)
        {
            var found = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            void Add(string culture, string text)
            {
                text = Regex.Replace(text.Trim(), @"\s+", " ");
                if (text.Length == 0) return;
                if (!found.TryGetValue(culture, out var texts)) found[culture] = texts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                texts.Add(text);
            }
            foreach (var file in files.Where(f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
            {
                string xml;
                try { xml = OfflineExport.ReadText(file); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { continue; }        // reading it says later what is wrong with it
                foreach (Match m in Item.Matches(xml))
                {
                    Match culture = Culture.Match(m.Value), text = Text.Match(m.Value);
                    if (culture.Success && text.Success) Add(culture.Groups[1].Value, text.Groups[1].Value);
                }
                foreach (Match m in Inline.Matches(xml)) Add(m.Groups[1].Value, m.Groups[2].Value);
            }
            return found;
        }

        /// <param name="configured">The language the export itself names (a VCI workspace), or null.</param>
        /// <param name="asked">What the user asked for: de-DE, de or German.</param>
        internal static Choice Choose(IList<string> files, string configured, string asked)
        {
            var tables = files.Where(f => Regex.IsMatch(f, @"[\\/]PLC tags[\\/]", RegexOptions.IgnoreCase)).ToList();
            var counts = Count(tables);
            if (!string.IsNullOrWhiteSpace(asked))
            {
                var hit = Named(asked, counts.Keys);
                if (hit == null) hit = Named(asked, (counts = Count(files)).Keys);
                if (hit == null)
                    throw new UserError("The export has no comments or titles in '" + asked.Trim() + "'" + (counts.Count == 0 ? ": it has none at all." : ". It has them in " + string.Join(", ", counts.Keys.Select(Name)) + "."));
                return new Choice { Language = hit, Why = "comments in " + Name(hit) + ", as asked" };
            }
            return Clear(counts, configured, "the tag tables") ?? Clear(tables.Count == files.Count ? counts : Count(files), configured, "all objects") ?? new Choice { Language = configured };
        }

        static Choice Clear(Dictionary<string, HashSet<string>> counts, string configured, string where)
        {
            var order = counts.OrderByDescending(c => c.Value.Count).ToList();
            if (order.Count < 2 || order[0].Value.Count < Enough || order[0].Value.Count < Clearly * order[1].Value.Count) return null;
            return new Choice
            {
                Language = order[0].Key,
                Why = "comments in " + Name(order[0].Key) + ": " + order[0].Value.Count.ToString("N0", CultureInfo.InvariantCulture) + " different texts in " + where + ", " +
                      string.Join(", ", order.Skip(1).Take(3).Select(c => Name(c.Key) + " " + c.Value.Count.ToString("N0", CultureInfo.InvariantCulture))) +
                      (configured != null && !Same(configured, order[0].Key) ? "; the export itself names " + Name(configured) : ""),
            };
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static string Named(string asked, IEnumerable<string> cultures)
        {
            asked = asked.Trim();
            return cultures.FirstOrDefault(c => Same(c, asked)) ?? cultures.FirstOrDefault(c => Same(c.Split('-')[0], asked) || Same(Name(c), asked) || Same(Native(c), asked));
        }

        /// <summary>"German" for de-DE; the code itself when Windows does not know it.</summary>
        internal static string Name(string culture)
        {
            try { var c = CultureInfo.GetCultureInfo(culture); return (c.IsNeutralCulture ? c : c.Parent).EnglishName; }
            catch (CultureNotFoundException) { return culture; }
        }

        static string Native(string culture)
        {
            try { var c = CultureInfo.GetCultureInfo(culture); return (c.IsNeutralCulture ? c : c.Parent).NativeName; }
            catch (CultureNotFoundException) { return culture; }
        }

        /// <summary>A comment there is only in another language than the one shown says so: "finished gluing [English]".</summary>
        internal static string Marked(string comment, string culture, string shown) =>
            comment == null || shown == null || culture == null || Same(culture, shown) ? comment : comment + " [" + Name(culture) + "]";

        /// <summary>offline_compare: while it runs both exports show one language, else every comment would differ by its translation.</summary>
        internal static readonly System.Threading.AsyncLocal<string> Both = new System.Threading.AsyncLocal<string>();
    }
}

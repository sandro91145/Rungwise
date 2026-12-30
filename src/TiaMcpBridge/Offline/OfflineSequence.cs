using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// A GRAPH sequence as a table to read or print (backlog item 54): what each step does, what it waits for, where it goes. One line for each way out of a step, so that
    /// an alternative branch is not read as one line after the other; parallel paths are named at the steps where they begin and end. The conditions are in the words of why_off.
    /// </summary>
    internal static partial class OfflineWhyOff
    {
        internal sealed class SheetRow
        {
            public string Step, From, Does, Waits, To, Guard, Names;
            /// <summary>The three cells of the short table (item 63).</summary>
            public string[] Short;
        }

        internal sealed class Sheet
        {
            public string Block, Folder, Title;
            public int Steps, Transitions;
            /// <summary>What the short table leaves out: counted, so that its last line can say it.</summary>
            public int Supervised, Interlocked, Commented, CutConditions, CutActions;
            /// <summary>The transitions whose condition the drawing shortens: it shows one signal more than the table.</summary>
            public readonly HashSet<string> CutDrawn = new HashSet<string>(StringComparer.Ordinal);
            public List<SheetRow> Rows = new List<SheetRow>();
            /// <summary>For the drawing (item 64): the sequence itself, and the words of the short table beside each step and transition.</summary>
            public Viewer.GraphSequence Sequence;
            public readonly Viewer.SequenceWords Words = new Viewer.SequenceWords();
            /// <summary>What runs in every cycle, whatever step is active; and what switches the sequence from outside.</summary>
            public List<string> Before = new List<string>(), After = new List<string>(), Outside = new List<string>();
        }

        const int ChatRows = 30, ShortChatRows = 60, ChatCell = 260, ChatChars = 14000;
        internal static readonly string[] SheetHeads = { "Step", "Comes from", "Does", "Waits for", "Goes to", "Supervision and interlock", "Names" }, ShortHeads = { "Step", "Does", "Goes on when" };

        public static Dictionary<string, object> Sequence(OfflineExport export, string plc, string name, string file, bool overwrite, bool full)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new UserError("'name' is missing: the GRAPH block, or a folder with GRAPH blocks.");
            if (!string.IsNullOrWhiteSpace(file)) file = Viewer.IoList.CheckPath(file, overwrite, ".html", ".csv");
            name = name.Trim().Trim('"').Trim('/');
            var graphs = export.Items.Where(i => i.Plc == plc && !i.IsLibraryLink && string.Equals(i.Language, "GRAPH", StringComparison.OrdinalIgnoreCase)).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
            bool Is(string a) => string.Equals(a, name, StringComparison.OrdinalIgnoreCase);
            var chosen = graphs.Where(i => Is(i.Name)).ToList();
            if (chosen.Count == 0) chosen = graphs.Where(i => Is(i.Folder) || (i.Folder ?? "").StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)).ToList();
            if (chosen.Count == 0) chosen = graphs.Where(i => (i.Folder ?? "").Split('/').Any(Is)).ToList();
            if (chosen.Count == 0)
                throw new UserError(graphs.Count == 0 ? "This PLC has no GRAPH block in the export." : "No GRAPH block and no folder with one is named '" + name + "'. The GRAPH blocks are: " +
                                    string.Join(", ", graphs.Take(20).Select(g => g.Name)) + (graphs.Count > 20 ? " and " + (graphs.Count - 20) + " more" : "") + ".");
            var usages = OfflineExports.AllUsages(export, plc);
            var c = new Context
            {
                Export = export, Plc = plc, Writes = usages.Where(u => u.Access == "W" || u.Access == "RW").ToList(),
                Instances = usages.Where(u => u.Access == "Call" && (u.Context ?? "").EndsWith(" (instance)", StringComparison.Ordinal)).ToList(), Addresses = Tags(export, plc),
            };
            var sheets = new List<Sheet>();
            var unread = new List<string>();
            foreach (var item in chosen)
                try { sheets.AddRange(SheetsOf(c, item)); }
                catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { unread.Add(item.Name + ": " + PlainWords.Why(e)); }
            if (sheets.Count == 0) throw new UserError("The sequence could not be read (" + string.Join("; ", unread) + "). Export it again.");
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["sequences"] = sheets.Select(s => s.Block + ": " + s.Steps + " steps, " + s.Transitions + " transitions").ToList(),
            };
            if (file != null)
            {
                var csv = file.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
                Viewer.IoList.SaveText(file, csv ? Csv(sheets, Viewer.IoList.Separator, full) : full ? Html(sheets, export.Name + "/" + plc) : Drawing(sheets, export.Name + "/" + plc), overwrite);
                answer["file"] = file;
            }
            else
            {
                var text = string.Concat(sheets.Select(s => full ? Markdown(s, ChatCell) : ShortMarkdown(s)));
                if (sheets.Sum(s => s.Rows.Count) > (full ? ChatRows : ShortChatRows) || text.Length > ChatChars)
                    throw new UserError((sheets.Count == 1 ? sheets[0].Block + " has " + sheets[0].Steps + " steps" : sheets.Count + " sequences with " + sheets.Sum(s => s.Steps) + " steps") +
                                        ": too long for a table in the chat. Ask the user where to write it and give 'file': a full path ending with .html (to read and print) or .csv (for Excel).");
                answer["table"] = text;
            }
            if (unread.Count > 0) answer["not_read"] = unread;
            answer["note"] = !full ? "Give the user the table as it is, with its last line. The program as it was exported, not what happens now. A text in “ ” is the comment of a tag. When several ways out are true at once, the first is taken."
                : "The program as it was exported, not what happens now. A text in “ ” is the comment somebody wrote for a tag; 'Names' gives the tag behind it. When several ways out are true at once, the leftmost is taken.";
            return OfflineIncomplete.Put(answer, OfflineIncomplete.Line(export, plc));
        }

        // ------------------------------------------------------------ names and comments

        /// <summary>Puts the comments in the place of the names. Two names with one comment both keep their name beside it.</summary>
        sealed class Wording
        {
            readonly Func<string, string> commentOf;
            readonly Dictionary<string, string> known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, HashSet<string>> operandsOf = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            readonly Func<string, string> address;
            /// <summary>What the row being written used: comment and name.</summary>
            public List<string> Used = new List<string>();
            /// <summary>The same in few words, for the short table and the drawing.</summary>
            public readonly Wording Brief;

            public Wording(Func<string, bool, string> commentOf, Func<string, string> address, bool brief = false)
            {
                this.commentOf = o => commentOf(o, brief);
                this.address = address;
                Brief = brief ? this : new Wording(commentOf, address, true);
            }

            public string Say(string text, IEnumerable<string> operands)
            {
                if (text == null) return null;
                var put = new List<string>();
                var whole = text;
                var used = new List<(int at, string line)>();
                foreach (var o in operands.Where(o => !string.IsNullOrEmpty(o)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(o => o.Length))
                {
                    if (!known.TryGetValue(o, out var comment)) known[o] = comment = commentOf(o);
                    if (comment == null || text.IndexOf(o, StringComparison.Ordinal) < 0) continue;
                    var own = comment[0] == '\u0001';                                         // GRAPH's own value: in words already, nothing to look up
                    if (own) comment = comment.Substring(1);
                    else
                    {
                        if (!operandsOf.TryGetValue(comment, out var same)) operandsOf[comment] = same = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        same.Add(o);
                        var at = address(o);
                        var line = "“" + comment + "” = " + o + (at == null ? "" : " " + at);
                        var beside = same.Count > 1;                                         // its name stands in the text already
                        if (!beside || at != null) used.Add((whole.IndexOf(o, StringComparison.Ordinal), line));
                        comment = "“" + comment + "”" + (beside ? " (" + o + ")" : "");
                    }
                    text = Regex.Replace(text, Regex.Escape(o) + @"(?![\w""]|\.[\w""]|\[)", _ => "\u0002" + (char)(0xE000 + put.Count) + "\u0003");
                    put.Add(comment);
                }
                foreach (var (_, line) in used.OrderBy(u => u.at)) if (!Used.Contains(line)) Used.Add(line);
                return Regex.Replace(text, "\u0002(.)\u0003", m => put[m.Groups[1].Value[0] - 0xE000]);
            }
        }

        static List<string> Parts(string operand)
        {
            var parts = new List<string>();
            foreach (Match m in Regex.Matches(operand, @"""(?<q>[^""]+)""(\[[^\]]*\])?|(?<p>[^.\[""#]+)(\[[^\]]*\])?")) parts.Add((m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["p"].Value).Trim());
            return parts.Where(p => p.Length > 0).ToList();
        }

        /// <summary>The comment of a member: through structures and PLC data types. Null when nobody wrote one.</summary>
        static string MemberComment(Func<string, Viewer.BlockDocument> doc, string block, List<string> path, string language)
        {
            var list = doc(block)?.Interface.Where(m => !m.IsSection).ToList();
            int from = 0, depth = 1, to = list?.Count ?? 0;
            for (var i = 0; i < path.Count; i++)
            {
                if (list == null) return null;
                var at = -1;
                for (var n = from; n < to && list[n].Depth >= depth; n++) if (list[n].Depth == depth && string.Equals(list[n].Name, path[i], StringComparison.OrdinalIgnoreCase)) { at = n; break; }
                if (at < 0) return null;
                if (i == path.Count - 1) 
                {
                    var comment = list[at].Comment;
                    if (string.IsNullOrWhiteSpace(comment)) return null;
                    // the same words at many members of one structure say nothing about any of them: then the name stays
                    if (list.Where(m => string.Equals(m.Comment, comment, StringComparison.OrdinalIgnoreCase)).Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= OfflineTagNotes.SaysNothing) return null;
                    return OfflineLanguage.Marked(Regex.Replace(comment.Trim(), @"\s+", " "), list[at].CommentLanguage, language);
                }
                var end = at + 1;
                while (end < to && list[end].Depth > depth) end++;
                if (end > at + 1) { from = at + 1; to = end; depth++; continue; }
                var type = Regex.Match(list[at].Datatype ?? "", @"""([^""]+)""");
                list = type.Success ? doc(type.Groups[1].Value)?.Interface.Where(m => !m.IsSection).ToList() : null;
                from = 0; depth = 1; to = list?.Count ?? 0;
            }
            return null;
        }

        static Wording WordingFor(Context c, OfflineItem item, Viewer.BlockDocument own)
        {
            var docs = new Dictionary<string, Viewer.BlockDocument>(StringComparer.OrdinalIgnoreCase);
            Viewer.BlockDocument DocOf(string name)
            {
                if (docs.TryGetValue(name, out var d)) return d;
                var i = Block(c, name);
                if (i != null && i.InstanceOf != null) return docs[name] = DocOf(i.InstanceOf);
                try { d = i == null || i.Lines.HasValue ? null : string.Equals(i.Name, item.Name, StringComparison.OrdinalIgnoreCase) ? own : Viewer.SimaticMl.Parse(OfflineExport.ReadText(i.FullPath), i.TextLanguage); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { d = null; }      // only a comment is missing then: the name stays
                return docs[name] = d;
            }
            var comments = OfflineTagNotes.CommentsOf(c.Export, c.Plc);
            var empty = OfflineTagNotes.EmptyWords(c.Export, c.Plc);
            var names = OfflineTagNotes.ShortNames(c.Export, c.Plc);
            var language = item.TextLanguage;
            string CommentOf(string operand, bool brief)
            {
                var parts = Parts(operand);
                if (parts.Count == 0) return null;
                if (operand[0] == '#') return GraphValue(own, operand) is string value ? "\u0001" + value : MemberComment(DocOf, item.Name, parts, language);
                if (operand[0] != '"') return null;
                if (!comments.TryGetValue(parts[0], out var tag)) return parts.Count == 1 ? null : MemberComment(DocOf, parts[0], parts.Skip(1).ToList(), language);
                if (parts.Count == 1) return tag.comment == null || empty.Contains(tag.comment) ? null : tag.comment;
                var type = Regex.Match(tag.type ?? "", @"""([^""]+)""");
                return type.Success && MemberComment(DocOf, type.Groups[1].Value, parts.Skip(1).ToList(), language) is string member
                    ? brief || tag.comment == null ? (names.TryGetValue(parts[0], out var device) ? device : parts[0]) + ": " + member : tag.comment + ", " + member : null;
            }
            return new Wording(CommentOf, o => o[0] == '"' && Parts(o).Count == 1 && c.Addresses.TryGetValue(Parts(o)[0], out var a) ? a : null);
        }

        /// <summary>"#Fill.X", "#Fill.U", "#T3.TT": what GRAPH keeps for its own steps and transitions, in a few words.</summary>
        static string GraphValue(Viewer.BlockDocument doc, string operand)
        {
            var m = Regex.Match(operand, @"^#(.+)\.(X|T|U|TT)$", RegexOptions.IgnoreCase);
            if (!m.Success || doc.Graph == null) return null;
            var name = m.Groups[1].Value.Trim('"');
            var step = doc.Graph.Sequences.SelectMany(q => q.Steps).FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            var transition = doc.Graph.Sequences.SelectMany(q => q.Transitions).FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            switch (m.Groups[2].Value.ToUpperInvariant())
            {
                case "X": return step == null ? null : "[" + Named(step) + " is active]";
                case "T": return step == null ? null : "[time in " + Named(step) + "]";
                case "U": return step == null ? null : "[time in " + Named(step) + " without disturbance]";
                default: return transition == null ? null : "[condition of " + Named(transition) + " is fulfilled]";
            }
        }

        // ------------------------------------------------------------ the sheets

        static IEnumerable<Sheet> SheetsOf(Context c, OfflineItem item)
        {
            var doc = Viewer.SimaticMl.Parse(OfflineExport.ReadText(item.FullPath), item.TextLanguage);
            if (doc.Graph == null) throw new InvalidOperationException("it holds no sequence");
            var words = WordingFor(c, item, doc);
            List<Sheet> All()
            {
                var many = doc.Graph.Sequences.Count > 1;
                var sheets = doc.Graph.Sequences.Select(q => SheetOf(q, words, item.Name + (many ? ", sequence " + q.Index : ""))).ToList();
                foreach (var s in sheets) { s.Folder = item.Folder; s.Title = doc.Title; }
                if (sheets.Count == 0) return sheets;
                sheets[0].Before = doc.Graph.PreOperations.Select(n => Always(n, words)).ToList();
                sheets[sheets.Count - 1].After = doc.Graph.PostOperations.Select(n => Always(n, words)).ToList();
                sheets[0].Outside = Outside(c, item);
                return sheets;
            }
            All();                    // the first time only to learn which names share a comment
            return All();
        }

        static Sheet SheetOf(Viewer.GraphSequence q, Wording words, string block)
        {
            var sheet = new Sheet
            {
                Sequence = q, Block = block, Steps = q.Steps.Count, Transitions = q.Transitions.Count, Commented = q.Steps.Count(s => !string.IsNullOrWhiteSpace(s.Comment)),
                Supervised = q.Steps.Count(s => s.Supervisions.Any(v => Guards(v, "SvCoil"))), Interlocked = q.Steps.Count(s => s.Interlocks.Any(v => Guards(v, "IlCoil"))),
            };
            var steps = q.Steps.GroupBy(s => "S" + s.Number).ToDictionary(g => g.Key, g => g.First());
            var transitions = q.Transitions.GroupBy(t => "T" + t.Number).ToDictionary(g => g.Key, g => g.First());
            // through branches to what stands on that side, in the order it is drawn
            List<(string key, bool jump)> Beside(string from, bool forward)
            {
                var result = new List<(string key, bool jump)>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                void Go(string key, bool jump)
                {
                    foreach (var link in q.Connections.Where(l => (forward ? l.From : l.To).Key == key).OrderBy(l => forward ? l.From.Port : l.To.Port))
                    {
                        var next = (forward ? link.To : link.From).Key;
                        if (next[0] != 'B') { if (!result.Any(r => r.key == next)) result.Add((next, jump || link.Jump)); }
                        else if (seen.Add(next)) Go(next, jump || link.Jump);
                    }
                }
                Go(from, false);
                return result;
            }
            string Name(string key) => steps.TryGetValue(key, out var s) ? Named(s) : key == "END" ? "the end of the sequence" : key;
            string List(IEnumerable<string> keys) => string.Join(" and ", keys.Select(Name));

            var waits = steps.Keys.ToDictionary(k => k, k => Beside(k, true).Where(t => transitions.ContainsKey(t.key)).Select(t => t.key).ToList());
            var into = steps.Keys.ToDictionary(k => k, k => Beside(k, false).Where(t => transitions.ContainsKey(t.key)).ToList());
            var sources = transitions.Keys.ToDictionary(k => k, k => Beside(k, false).Where(s => steps.ContainsKey(s.key)).Select(s => s.key).ToList());
            var targets = transitions.Keys.ToDictionary(k => k, k => Beside(k, true));

            (string text, string names) Row(Func<string> say) { words.Used = new List<string>(); words.Brief.Used = new List<string>(); var text = say(); return (text, string.Join("; ", words.Used)); }
            string Said(string transition, string step)
            {
                var (needs, operands) = Needs(transitions[transition].Condition, "TrCoil");
                var with = sources[transition].Where(s => s != step).ToList();
                return (needs == null ? "no condition is programmed: check in TIA Portal what it does" : needs == "TRUE" ? "nothing, it goes on at once" : needs == "FALSE" ? "never true: a fixed FALSE"
                        : needs == "(open)" ? "never true: its input is open" : words.Say(needs, operands)) + (with.Count > 0 ? "; and " + List(with) + (with.Count == 1 ? " must" : " must all") + " be active too (parallel paths end here)" : "");
            }
            string To(string transition)
            {
                var to = targets[transition];
                return Named(transitions[transition]) + " → " + (to.Count == 0 ? "no step" : string.Join(" and ", to.Select(t => Name(t.key) + (t.jump ? " (jump)" : "")))) + (to.Count > 1 ? " (parallel paths, all at the same time)" : "");
            }
            string From(string step)
            {
                var lines = new List<string>();
                if (steps[step].Init) lines.Add("initial step");
                foreach (var (t, jump) in into[step])
                {
                    var beside = targets[t].Select(x => x.key).Where(k => k != step).ToList();
                    lines.Add((sources[t].Count == 0 ? "no step" : List(sources[t])) + " by T" + transitions[t].Number + (jump ? " (jump)" : "") + (beside.Count > 0 ? ", at the same time as " + List(beside) : ""));
                }
                return lines.Count == 0 ? "no transition leads to it: it never becomes active" : string.Join("; ", lines);
            }

            // the short table: the next step is named only when it is not simply the next line
            string GoesOn(string transition, string step, string below)
            {
                var (needs, operands) = Needs(transitions[transition].Condition, "TrCoil");
                var text = needs == null ? "no condition is programmed" : needs == "TRUE" ? "at once" : needs == "FALSE" ? "never true: a fixed FALSE" : needs == "(open)" ? "never true: its input is open" : null;
                if (text == null)
                {
                    var whole = words.Brief.Say(needs, operands);
                    text = Shorten(whole, out var cut);
                    if (cut) sheet.CutConditions++;
                    sheet.Words.When[transition] = (InBoxes(whole, out var cutDrawn), false);
                    if (cutDrawn) sheet.CutDrawn.Add(transition);
                }
                else sheet.Words.When[transition] = (Viewer.ConditionPart.One(text), needs == "FALSE" || needs == "(open)");
                var with = sources[transition].Where(s => s != step).ToList();
                if (with.Count > 0) text += "; and " + string.Join(", ", with) + " active too (parallel paths end)";
                var to = targets[transition];
                if (to.Count == 1 && !to[0].jump && to[0].key == below) return text;
                return text + " → " + (to.Count == 0 ? "no step" : string.Join(" and ", to.Select(t => (t.key == "END" ? "end" : t.key) + (t.jump ? " (jump)" : "")))) + (to.Count > 1 ? " (parallel, at the same time)" : "");
            }

            var order = Order(steps, waits, targets, into, sources);
            for (var n = 0; n < order.Count; n++)
            {
                var key = order[n];
                var step = steps[key];
                var below = n + 1 < order.Count ? order[n + 1] : null;
                var brief = key + (string.IsNullOrEmpty(step.Name) || step.Name == key ? "" : " " + step.Name) + (step.Init || into[key].Count > 0 ? "" : " (never active: no transition leads to it)");
                var doing = new List<string>();
                Row(() => { doing = ShortDoes(step, words.Brief, sheet); return ""; });
                var does = doing.Count == 0 ? "waits" : string.Join("; ", doing);
                sheet.Words.Does[key] = doing;
                var (text, names) = Row(() => Does(step, words) + "\u0001" + Guard(step, words));
                var parts = text.Split('\u0001');
                var name = Named(step) + (string.IsNullOrWhiteSpace(step.Comment) ? "" : ": " + Regex.Replace(step.Comment.Trim(), @"\s+", " "));
                var ways = waits[key];
                if (ways.Count == 0) sheet.Rows.Add(new SheetRow { Step = name, From = From(key), Does = parts[0], Guard = parts[1], Waits = "", To = "no transition follows: once active it stays active", Names = names,
                                                                     Short = new[] { brief, does, "never: no transition follows, once active it stays active" } });
                for (var i = 0; i < ways.Count; i++)
                {
                    var (needs, more) = Row(() => Said(ways[i], key));
                    var which = ways.Count == 1 ? "" : "Way " + (i + 1) + " of " + ways.Count + ": ";
                    var on = Row(() => GoesOn(ways[i], key, ways.Count == 1 ? below : null)).text;
                    sheet.Rows.Add(new SheetRow
                    {
                        Short = new[] { i == 0 ? brief : key + ", other way", i == 0 ? does : "", on },
                        Step = i == 0 ? name : Named(step) + " (other way out)", From = i == 0 ? From(key) : "", Does = i == 0 ? parts[0] : "", Guard = i == 0 ? parts[1] : "", Waits = which + needs, To = To(ways[i]),
                        Names = string.Join("; ", (i == 0 ? new[] { names, more } : new[] { more }).Where(n => n.Length > 0).SelectMany(n => n.Split(new[] { "; “" }, StringSplitOptions.None).Select((x, k) => k == 0 ? x : "“" + x)).Distinct()),
                    });
                }
            }
            foreach (var t in transitions.Keys.Where(t => sources[t].Count == 0))
            {
                var (needs, names) = Row(() => Said(t, null));
                sheet.Rows.Add(new SheetRow { Step = "(no step before it)", From = "", Does = "", Guard = "", Waits = needs, To = To(t), Names = names, Short = new[] { "(no step before it)", "", Row(() => GoesOn(t, null, null)).text } });
            }
            return sheet;
        }

        /// <summary>As it runs: a step comes after all steps that lead to it without a jump, and a path is listed to its end before the one beside it.</summary>
        static List<string> Order(Dictionary<string, Viewer.GraphStep> steps, Dictionary<string, List<string>> waits, Dictionary<string, List<(string key, bool jump)>> targets, Dictionary<string, List<(string key, bool jump)>> into, Dictionary<string, List<string>> sources)
        {
            var done = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            List<string> Next(string s) => waits[s].SelectMany(t => targets[t].Where(x => !x.jump && steps.ContainsKey(x.key)).Select(x => x.key)).Distinct().ToList();
            List<string> Previous(string s) => into[s].Where(t => !t.jump).SelectMany(t => sources[t.key]).Where(p => p != s).Distinct().ToList();
            var ready = new Stack<string>(steps.Values.Where(s => s.Init).OrderByDescending(s => s.Number).Select(s => "S" + s.Number));
            while (done.Count < steps.Count)
            {
                if (ready.Count == 0)
                {
                    var left = steps.Values.OrderBy(s => s.Number).Select(s => "S" + s.Number).Where(k => !seen.Contains(k)).ToList();
                    ready.Push(left.FirstOrDefault(k => Previous(k).Any(seen.Contains)) ?? left.FirstOrDefault(k => Previous(k).Count == 0) ?? left[0]);
                }
                var step = ready.Pop();
                if (!seen.Add(step)) continue;
                done.Add(step);
                foreach (var n in Next(step).AsEnumerable().Reverse().Where(n => !seen.Contains(n) && Previous(n).All(seen.Contains))) ready.Push(n);
            }
            return done;
        }

        /// <summary>A tag, member or local in the text of an action, with names in quotes at every place.</summary>
        static readonly Regex InAction = new Regex(@"(""[^""]+""|#(""[^""]+""|\w+))(\.(""[^""]+""|\w+)|\[[^\]]*\])*", RegexOptions.Compiled);

        const string Nothing = "nothing, it only waits";

        static string Does(Viewer.GraphStep step, Wording words)
        {
            var lines = new List<string>();
            foreach (var a in step.Actions)
            {
                var text = Regex.Replace((a.Text ?? "").Trim(), @"\s*[\r\n]+\s*", " ");         // blanks can belong to a text constant
                text = Regex.Replace(text, @"('[^']*')|\s*:=\s*", m => m.Groups[1].Success ? m.Value : " := ");
                if (text.Length == 0) text = string.Join(", ", a.Operands.Select(o => o.Text));
                if (text.Length == 0 && string.IsNullOrEmpty(a.Qualifier)) continue;
                var said = words.Say(text, InAction.Matches(text).Cast<Match>().Select(m => m.Value).Concat(a.Operands.Select(o => o.Text)));
                var q = (a.Qualifier ?? "").Trim();
                said = q == "" ? said : q == "N" ? (text.Contains(":=") ? "while active: " : "on while active: ") + said : q == "S" ? "sets, and it stays on: " + said : q == "R" ? "resets: " + said : q == "CALL" ? "calls " + said : q + " " + said;
                lines.Add((string.IsNullOrEmpty(a.Event) ? "" : "at event " + a.Event + ": ") + said + (a.Interlock ? " (only with the interlock)" : ""));
            }
            return lines.Count == 0 ? Nothing : string.Join("; ", lines);
        }

        /// <summary>The first three actions in few words. One that needs the interlock says so, also when it is among those not shown.</summary>
        static List<string> ShortDoes(Viewer.GraphStep step, Wording words, Sheet sheet)
        {
            var said = new List<(string text, bool interlock)>();
            foreach (var a in step.Actions)
            {
                var text = Does(new Viewer.GraphStep { Actions = { a } }, words);
                if (text == Nothing) continue;
                text = Regex.Replace(text, "^(at event [^:]+: )?(on while active: |while active: |sets, and it stays on: |resets: )", m => m.Groups[1].Value + (m.Groups[2].Value[0] == 's' ? "set " : m.Groups[2].Value[0] == 'r' ? "reset " : ""));
                said.Add((text.Replace(" (only with the interlock)", " (with interlock)"), a.Interlock));
            }
            var more = said.Skip(Shown).ToList();
            if (more.Count > 0) sheet.CutActions++;
            var locked = more.Count(m => m.interlock);
            var lines = said.Take(Shown).Select(x => x.text).ToList();
            if (more.Count > 0) lines.Add("+ " + more.Count + " more" + (locked == 0 ? "" : " (" + locked + " with interlock)"));
            return lines;
        }

        const int Shown = 3;

        /// <summary>
        /// A condition with at most three signals. Of an AND the first ones stay and the rest is counted; an OR, or a group in brackets, is never shown in part, because
        /// its sense would change: "one of 5 conditions". A NOT always stays in front of what it turns round. What cannot be taken apart for sure stays whole.
        /// </summary>
        internal static string Shorten(string text, out bool cut)
        {
            cut = false;
            var all = Signals(text);
            if (all <= Shown) return text;
            var (op, terms) = Split(text);
            if (op == null) { var group = Group(text); cut = group != text; return group; }
            cut = true;
            if (op != "AND") return Counted(op, terms);
            var said = new List<string>();
            int used = 0, left = all;
            foreach (var term in terms)
            {
                if (used >= Shown) break;
                var n = Signals(term);
                var whole = used + n <= Shown;
                said.Add(whole ? term : Group(term));
                used += whole ? n : 1;
                left -= n;
            }
            return string.Join(" AND ", said) + (left == 0 ? "" : ", + " + left + " more");
        }

        const int Drawn = 8;

        /// <summary>
        /// For the drawing (item 67): the condition as FBD boxes, at most a box in a box; what is deeper is counted in words. At most eight signals: each part of the outer box
        /// gets one line, then the groups fill up in turn. What a box does not show it says itself, so nobody takes the shown ones of an OR for all.
        /// </summary>
        internal static Viewer.ConditionPart InBoxes(string text, out bool cut)
        {
            var counted = new HashSet<Viewer.ConditionPart>();
            var sizes = new Dictionary<Viewer.ConditionPart, int>();
            string Said(string op, int parts, int signals) => op == "&" ? "all of " + signals + " signals" : op == "X" ? "an odd number of " + parts + " conditions" : "one of " + parts + " conditions" + (signals > parts ? " with " + signals + " signals" : "");
            Viewer.ConditionPart Tree(string term, int depth)
            {
                var part = new Viewer.ConditionPart();
                sizes[part] = Signals(term);
                while (true)
                {
                    var inner = Bare(term);
                    if (Split(inner).op == null && inner.StartsWith("NOT ", StringComparison.Ordinal)) { part.Not = !part.Not; inner = inner.Substring(4).Trim(); }
                    if (inner == term) break;
                    term = inner;
                }
                var (op, terms) = Split(term);
                if (op == null) { part.Text = term; return part; }
                IEnumerable<string> Flat(string t) { var (o, inner) = Split(Bare(t)); return o == op && op != "XOR" ? inner.SelectMany(Flat) : new[] { t }; }     // a AND (b AND c) is one box
                terms = terms.SelectMany(Flat).ToList();
                var box = op == "AND" ? "&" : op == "OR" ? "≥1" : "X";
                if (depth > 2) { counted.Add(part); part.Text = Said(box, terms.Count, sizes[part]); return part; }
                part.Box = box;
                part.Parts = terms.Select(t => Tree(t, depth + 1)).ToList();
                if (depth == 2 && part.Parts.All(counted.Contains)) { counted.Add(part); part.Text = Said(box, part.Parts.Count, sizes[part]); part.Box = null; part.Parts.Clear(); }      // "all of 2 signals" six times says less than one line
                return part;
            }
            var root = Tree(text, 1);
            var lines = root.Parts.Select(p => Math.Max(1, p.Parts.Count)).ToList();
            cut = counted.Count > 0 || lines.Sum() > Drawn;
            if (lines.Sum() <= Drawn) return root;
            var given = lines.Select((_, i) => i < Drawn ? 1 : 0).ToList();
            for (var left = Drawn - given.Sum(); left > 0;)
                for (var i = 0; i < given.Count && left > 0; i++) if (given[i] > 0 && given[i] < lines[i]) { given[i]++; left--; }
            root.More = root.Parts.Skip(Drawn).Sum(p => sizes[p]);
            root.Parts = root.Parts.Take(Drawn).ToList();
            for (var i = 0; i < root.Parts.Count; i++)
            {
                var p = root.Parts[i];
                if (p.Box == null || given[i] >= p.Parts.Count) continue;
                if (given[i] == 1) { p.Text = Said(p.Box, p.Parts.Count, sizes[p]); p.Box = null; p.Parts.Clear(); continue; }      // one signal of a group says nothing: the group in words
                p.More = p.Parts.Skip(given[i]).Sum(x => sizes[x]);
                p.Parts = p.Parts.Take(given[i]).ToList();
            }
            return root;
        }

        /// <summary>"NOT (a OR b OR c OR d)" as "NOT (one of 4 conditions)".</summary>
        static string Group(string term)
        {
            var not = term.StartsWith("NOT ", StringComparison.Ordinal) ? "NOT " : "";
            var inner = Bare(term.Substring(not.Length));
            var (op, terms) = Split(inner);
            return op == null ? term : not + "(" + Counted(op, terms) + ")";
        }

        static string Counted(string op, List<string> terms)
        {
            List<string> Flat(string term) { var (o, inner) = Split(Bare(term)); return o == op ? inner.SelectMany(Flat).ToList() : new List<string> { term }; }
            terms = terms.SelectMany(Flat).ToList();                                  // (a OR b) OR c are three
            var signals = terms.Sum(Signals);
            return op == "AND" ? "all of " + signals + " signals" : op == "XOR" ? "an odd number of " + terms.Count + " conditions" : "one of " + terms.Count + " conditions" + (signals > terms.Count ? " with " + signals + " signals" : "");
        }

        static int Signals(string text)
        {
            var (op, terms) = Split(text);
            if (op != null) return terms.Sum(Signals);
            var inner = Bare(text.StartsWith("NOT ", StringComparison.Ordinal) ? text.Substring(4) : text);
            return inner == text ? 1 : Signals(inner);
        }

        /// <summary>Without the brackets round the whole of it.</summary>
        static string Bare(string text)
        {
            text = text.Trim();
            if (text.Length < 2 || text[0] != '(') return text;
            var plain = Masked(text);
            return plain != null && plain.IndexOf('\u0001') == 0 && plain.All(x => x == '\u0001') ? text.Substring(1, text.Length - 2) : text;
        }

        /// <summary>The same text with everything in quotes or brackets blanked out, so that an AND in a comment is no operator. Null when the brackets do not match.</summary>
        static string Masked(string text)
        {
            var b = new StringBuilder(text.Length);
            var depth = 0;
            var end = '\0';
            foreach (var x in text)
            {
                if (end != '\0') { b.Append('\u0001'); if (x == end) end = '\0'; continue; }
                var opens = x == '“' ? '”' : x == '"' || x == '\'' ? x : x == '[' ? ']' : '\0';
                if (opens != '\0') { end = opens; b.Append('\u0001'); continue; }
                if (x == ')') { depth--; b.Append(depth == 0 && b.Length < text.Length - 1 ? '\u0002' : '\u0001'); if (depth < 0) return null; continue; }
                if (x == '(') depth++;
                b.Append(depth > 0 ? '\u0001' : x);
            }
            return depth == 0 && end == '\0' ? b.ToString() : null;
        }

        /// <summary>The parts of the operator that binds least, OR before XOR before AND; no operator for one signal.</summary>
        static (string op, List<string> terms) Split(string text)
        {
            var plain = Masked(text);
            if (plain != null)
                foreach (var op in new[] { "OR", "XOR", "AND" })
                {
                    var at = Regex.Matches(plain, " " + op + " ").Cast<Match>().Select(m => m.Index).ToList();
                    if (at.Count == 0) continue;
                    var terms = new List<string>();
                    var from = 0;
                    foreach (var a in at) { terms.Add(text.Substring(from, a - from).Trim()); from = a + op.Length + 2; }
                    terms.Add(text.Substring(from).Trim());
                    return (op, terms);
                }
            return (null, null);
        }

        static string Guard(Viewer.GraphStep step, Wording words)
        {
            var lines = new List<string>();
            foreach (var s in step.Supervisions)
                if (Needs(s, "SvCoil") is var (needs, operands) && needs != null && needs != "TRUE" && needs != "(open)") lines.Add("Error while " + words.Say(needs, operands));
            foreach (var s in step.Interlocks)
                if (Needs(s, "IlCoil") is var (needs, operands) && needs != null && needs != "TRUE" && needs != "(open)") lines.Add("Interlock fulfilled while " + words.Say(needs, operands));
            if (!string.IsNullOrWhiteSpace(step.MaximumStepTime)) lines.Add("Step time: at most " + step.MaximumStepTime + (string.IsNullOrWhiteSpace(step.WarningTime) ? "" : ", warning after " + step.WarningTime));
            return string.Join("; ", lines);
        }

        static readonly HashSet<string> Logic = new HashSet<string>(StringComparer.Ordinal) { "Contact", "PContact", "NContact", "A", "O", "X", "Not", "PBox", "NBox", "Gt", "Lt", "Ge", "Le", "Eq", "Ne" };

        /// <summary>A permanent instruction in a line: what it writes and when, and every box in it.</summary>
        static string Always(Viewer.Network n, Wording words)
        {
            var net = n.Graph;
            var title = Regex.Replace((n.Title ?? "").Trim(), @"\s+", " ");
            if (net == null) return title + ": " + (string.IsNullOrWhiteSpace(n.Text) ? "empty" : "program text, read it in the block");
            var said = new List<string>();
            string Value(string uid, string pin, List<string> operands)
            {
                var feed = Feeding(net, uid, pin);
                if (feed == null || feed.Kind == Viewer.EndpointKind.Open) return null;
                var (text, used) = Fbd(net, null, "", feed);
                operands.AddRange(used);
                return net.Elements.TryGetValue(uid, out var e) && Inverted(e, pin) ? Not(text) : text;
            }
            foreach (var e in net.Elements.Values.Where(e => !Logic.Contains(e.Name) || e.IsCall))
            {
                var operands = new List<string>();
                var when = Value(e.UId, "en", operands);
                var into = net.Wires.Where(w => w.Source.Kind == Viewer.EndpointKind.Pin && w.Source.UId == e.UId).SelectMany(w => w.Targets).Where(t => t.Kind == Viewer.EndpointKind.Operand && net.Operands.ContainsKey(t.UId)).Select(t => net.Operands[t.UId].Text).Distinct().ToList();
                var target = Feeding(net, e.UId, "operand") is Viewer.Endpoint o && o.Kind == Viewer.EndpointKind.Operand && net.Operands.TryGetValue(o.UId, out var written) ? written.Text : null;
                string text;
                if (e.IsCall) text = "calls \"" + e.Name + "\"" + (string.IsNullOrEmpty(e.Instance) ? "" : " (" + e.Instance + ")") + (into.Count > 0 ? ", writes " + string.Join(", ", into) : "");
                else if (target != null) { var (condition, used) = Fbd(net, target, e.Name); operands.AddRange(used); text = target + " " + condition; }
                else if (e.Name == "Move") text = string.Join(", ", into) + " := " + (Value(e.UId, "in", operands) ?? "(open)");
                else text = e.Name + (into.Count > 0 ? " writes " + string.Join(", ", into) : "") + (string.IsNullOrEmpty(e.Instance) ? "" : " (" + e.Instance + ")");
                operands.AddRange(into);
                if (target != null) operands.Add(target);
                said.Add(words.Say(text + (when == null || when == "TRUE" ? "" : ", when " + when), operands));
            }
            return title + ": " + (said.Count == 0 ? "nothing is written" : string.Join("; ", said));
        }

        // ------------------------------------------------------------ three ways to write it

        static string[] Cells(SheetRow r) => new[] { r.Step, r.From, r.Does, r.Waits, r.To, r.Guard, r.Names };

        static IEnumerable<(string head, List<string> lines)> Around(Sheet s)
        {
            if (s.Before.Count > 0) yield return ("Always, before the sequence", s.Before);
            if (s.After.Count > 0) yield return ("Always, after the sequence", s.After);
            if (s.Outside.Count > 0) yield return ("Switched from outside", s.Outside);
        }

        static string Markdown(Sheet s, int longest)
        {
            var cut = false;
            string Cell(string text)
            {
                text = text ?? "";
                if (text.Length > longest) { cut = true; text = text.Substring(0, longest).TrimEnd() + " …"; }
                return text.Replace("\\", "\\\\").Replace("|", "\\|").Replace("<", "&lt;").Replace("\n", " ");
            }
            var b = new StringBuilder("## " + Cell(s.Block) + (string.IsNullOrWhiteSpace(s.Title) ? "" : ": " + Cell(s.Title)) + "\n\n| " + string.Join(" | ", SheetHeads) + " |\n|" + string.Concat(SheetHeads.Select(_ => "---|")) + "\n");
            foreach (var r in s.Rows) b.Append("| " + string.Join(" | ", Cells(r).Select(Cell)) + " |\n");
            foreach (var (head, lines) in Around(s)) b.Append("\n**" + head + "**\n" + string.Concat(lines.Select(l => "- " + Cell(l) + "\n")));
            if (cut) b.Append("\nA text that ends with … was cut. The whole one is in the file ('file') or in offline_check what='why_off' operand='" + s.Block.Split(new[] { ", sequence " }, StringSplitOptions.None)[0] + "#S…'.\n");
            return b.Append('\n').ToString();
        }

        static bool Guards(Viewer.Network n, string coil) => Needs(n, coil).text is string needs && needs != "TRUE" && needs != "(open)";

        /// <summary>The last line of a short table: what is not in it, and how to get it.</summary>
        static string LeftOut(Sheet s, int? cutConditions = null)
        {
            string Count(int n, string one, string many) => n == 0 ? null : n + " " + (n == 1 ? one : many);
            var parts = new[]
            {
                Count(cutConditions ?? s.CutConditions, "condition is shortened", "conditions are shortened"), Count(s.CutActions, "step does more than is shown", "steps do more than is shown"),
                Count(s.Supervised, "step has a supervision", "steps have a supervision"), Count(s.Interlocked, "step has an interlock", "steps have an interlock"), Count(s.Commented, "step has a comment", "steps have a comment"),
                Count(s.Before.Count + s.After.Count, "permanent instruction", "permanent instructions"), Count(s.Outside.Count, "line on what switches it from outside", "lines on what switches it from outside"), "the step times",
            };
            return "Not shown here: " + string.Join(", ", parts.Where(p => p != null)) + ". Ask for the full table (full=true).";
        }

        static string ShortMarkdown(Sheet s)
        {
            string Cell(string text) => (text ?? "").Replace("\\", "\\\\").Replace("|", "\\|").Replace("<", "&lt;").Replace("\n", " ");
            var b = new StringBuilder("## " + Cell(s.Block) + (string.IsNullOrWhiteSpace(s.Title) ? "" : ": " + Cell(s.Title)) + "\n\n| " + string.Join(" | ", ShortHeads) + " |\n|---|---|---|\n");
            foreach (var r in s.Rows) b.Append("| " + string.Join(" | ", r.Short.Select(Cell)) + " |\n");
            return b.Append("\n" + LeftOut(s) + "\n\n").ToString();
        }

        static string Csv(List<Sheet> sheets, char separator, bool full)
        {
            var b = new StringBuilder();
            void Line(IEnumerable<string> cells) => b.Append(string.Join(separator.ToString(), cells.Select(x => Viewer.IoList.Cell(x != null && x.Length > 30000 ? x.Substring(0, 30000) + " … (cut: Excel takes no more; the .html file has all)" : x, separator, true)))).Append("\r\n");
            Line(new[] { "Block" }.Concat(full ? SheetHeads : ShortHeads));
            foreach (var s in sheets)
            {
                if (!full)
                {
                    foreach (var r in s.Rows) Line(new[] { s.Block }.Concat(r.Short));
                    Line(new[] { s.Block, "", LeftOut(s), "" });
                    continue;
                }
                foreach (var l in s.Before) Line(new[] { s.Block, "always, before the sequence", "", l, "", "", "", "" });
                foreach (var r in s.Rows) Line(new[] { s.Block }.Concat(Cells(r)));
                foreach (var l in s.After) Line(new[] { s.Block, "always, after the sequence", "", l, "", "", "", "" });
                foreach (var l in s.Outside) Line(new[] { s.Block, "switched from outside", "", l, "", "", "", "" });
            }
            return b.ToString();
        }

        /// <summary>The sequences drawn as in the GRAPH editor, with the words of the short table.</summary>
        static string Drawing(List<Sheet> sheets, string export)
        {
            var pages = new List<(string svg, float height)>();
            for (var i = 0; i < sheets.Count; i++)
            {
                var s = sheets[i];
                pages.AddRange(Viewer.SequenceDrawing.Draw(s.Sequence, s.Words, s.Block + (string.IsNullOrWhiteSpace(s.Title) ? "" : ": " + s.Title), s.Steps + " steps, as exported in " + export + ", not live. A text in “ ” is the comment of a tag.",
                                                           LeftOut(s, s.CutDrawn.Count), (sheets.Count == 1 ? "" : "q" + (i + 1) + "-"), pages.Count + 1));
            }
            return Viewer.SequenceDrawing.Html(sheets.Count == 1 ? sheets[0].Block : sheets.Count + " sequences", pages);
        }

        static string Html(List<Sheet> sheets, string export)
        {
            string E(string text) => System.Net.WebUtility.HtmlEncode(text ?? "");
            var b = new StringBuilder("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>" + E(sheets.Count == 1 ? sheets[0].Block : sheets.Count + " sequences") + "</title><style>" +
                "body{font:13px/1.4 'Segoe UI',Arial,sans-serif;color:#111;background:#fff;margin:24px}h1{font-size:18px;margin:0 0 4px}h2{font-size:14px;margin:18px 0 4px}p,li{max-width:110ch}table{border-collapse:collapse;width:100%;table-layout:fixed}" +
                "th,td{border:1px solid #999;padding:4px 6px;text-align:left;vertical-align:top;overflow-wrap:anywhere;white-space:pre-wrap}li{overflow-wrap:anywhere;white-space:pre-wrap}th{background:#eee}td:first-child{font-weight:600}td:last-child{font-size:11px;color:#444}" +
                "section+section{break-before:page;margin-top:40px}thead{display:table-header-group}tr{break-inside:avoid}@page{size:A4 landscape;margin:10mm}@media print{body{margin:0;font-size:10px}}</style></head><body>\n");
            foreach (var s in sheets)
            {
                b.Append("<section><h1>" + E(s.Block) + (string.IsNullOrWhiteSpace(s.Title) ? "" : ": " + E(s.Title)) + "</h1>\n<p>" + s.Steps + " steps, " + s.Transitions + " transitions. From the export " + E(export) +
                         ": the program as it was exported, not what happens now. A text in “ ” is the comment of a tag; the last column gives the tag. One line for each way out of a step; when several are true at once, the leftmost is taken.</p>\n");
                foreach (var (head, lines) in Around(s).Where(a => a.head == "Always, before the sequence")) b.Append("<h2>" + E(head) + "</h2><ul>" + string.Concat(lines.Select(l => "<li>" + E(l) + "</li>")) + "</ul>\n");
                b.Append("<h2>The steps</h2><table><colgroup>" + string.Concat(new[] { 11, 11, 16, 25, 12, 10, 15 }.Select(w => "<col style=\"width:" + w + "%\">")) + "</colgroup><thead><tr>" + string.Concat(SheetHeads.Select(h => "<th>" + E(h) + "</th>")) + "</tr></thead><tbody>\n");
                foreach (var r in s.Rows) b.Append("<tr>" + string.Concat(Cells(r).Select((x, i) => "<td>" + E(i == 6 ? x.Replace("; “", "\n“") : x) + "</td>")) + "</tr>\n");
                b.Append("</tbody></table>\n");
                foreach (var (head, lines) in Around(s).Where(a => a.head != "Always, before the sequence")) b.Append("<h2>" + E(head) + "</h2><ul>" + string.Concat(lines.Select(l => "<li>" + E(l) + "</li>")) + "</ul>\n");
                b.Append("</section>\n");
            }
            return b.Append("</body></html>\n").ToString();
        }
    }
}

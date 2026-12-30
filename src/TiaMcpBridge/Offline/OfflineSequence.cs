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
        internal sealed class SheetRow { public string Step, From, Does, Waits, To, Guard, Names; }

        internal sealed class Sheet
        {
            public string Block, Folder, Title;
            public int Steps, Transitions;
            public List<SheetRow> Rows = new List<SheetRow>();
            /// <summary>What runs in every cycle, whatever step is active; and what switches the sequence from outside.</summary>
            public List<string> Before = new List<string>(), After = new List<string>(), Outside = new List<string>();
        }

        const int ChatRows = 30, ChatCell = 260, ChatChars = 14000;
        internal static readonly string[] SheetHeads = { "Step", "Comes from", "Does", "Waits for", "Goes to", "Supervision and interlock", "Names" };

        public static Dictionary<string, object> Sequence(OfflineExport export, string plc, string name, string file, bool overwrite)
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
                Viewer.IoList.SaveText(file, csv ? Csv(sheets, Viewer.IoList.Separator) : Html(sheets, export.Name + "/" + plc), overwrite);
                answer["file"] = file;
            }
            else
            {
                var text = string.Concat(sheets.Select(s => Markdown(s, ChatCell)));
                if (sheets.Sum(s => s.Rows.Count) > ChatRows || text.Length > ChatChars)
                    throw new UserError((sheets.Count == 1 ? sheets[0].Block + " has " + sheets[0].Steps + " steps" : sheets.Count + " sequences with " + sheets.Sum(s => s.Steps) + " steps") +
                                        ": too long for a table in the chat. Ask the user where to write it and give 'file': a full path ending with .html (to read and print) or .csv (for Excel).");
                answer["table"] = text;
            }
            if (unread.Count > 0) answer["not_read"] = unread;
            answer["note"] = "The program as it was exported, not what happens now. A text in “ ” is the comment somebody wrote for a tag; 'Names' gives the tag behind it. When several ways out are true at once, the leftmost is taken.";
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
            public Wording(Func<string, string> commentOf, Func<string, string> address) { this.commentOf = commentOf; this.address = address; }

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
        static string MemberComment(Func<string, Viewer.BlockDocument> doc, string block, List<string> path)
        {
            var list = doc(block)?.Interface.Where(m => !m.IsSection).ToList();
            int from = 0, depth = 1, to = list?.Count ?? 0;
            for (var i = 0; i < path.Count; i++)
            {
                if (list == null) return null;
                var at = -1;
                for (var n = from; n < to && list[n].Depth >= depth; n++) if (list[n].Depth == depth && string.Equals(list[n].Name, path[i], StringComparison.OrdinalIgnoreCase)) { at = n; break; }
                if (at < 0) return null;
                if (i == path.Count - 1) return string.IsNullOrWhiteSpace(list[at].Comment) ? null : Regex.Replace(list[at].Comment.Trim(), @"\s+", " ");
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
            string CommentOf(string operand)
            {
                var parts = Parts(operand);
                if (parts.Count == 0) return null;
                if (operand[0] == '#') return GraphValue(own, operand) is string value ? "\u0001" + value : MemberComment(DocOf, item.Name, parts);
                if (operand[0] != '"') return null;
                if (!comments.TryGetValue(parts[0], out var tag)) return parts.Count == 1 ? null : MemberComment(DocOf, parts[0], parts.Skip(1).ToList());
                if (parts.Count == 1 || tag.comment == null) return parts.Count == 1 ? tag.comment : null;
                var type = Regex.Match(tag.type ?? "", @"""([^""]+)""");
                return type.Success && MemberComment(DocOf, type.Groups[1].Value, parts.Skip(1).ToList()) is string member ? tag.comment + ", " + member : null;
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
            var sheet = new Sheet { Block = block, Steps = q.Steps.Count, Transitions = q.Transitions.Count };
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

            (string text, string names) Row(Func<string> say) { words.Used = new List<string>(); var text = say(); return (text, string.Join("; ", words.Used)); }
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

            foreach (var key in Order(steps, waits, targets, into, sources))
            {
                var step = steps[key];
                var (text, names) = Row(() => Does(step, words) + "\u0001" + Guard(step, words));
                var parts = text.Split('\u0001');
                var name = Named(step) + (string.IsNullOrWhiteSpace(step.Comment) ? "" : ": " + Regex.Replace(step.Comment.Trim(), @"\s+", " "));
                var ways = waits[key];
                if (ways.Count == 0) sheet.Rows.Add(new SheetRow { Step = name, From = From(key), Does = parts[0], Guard = parts[1], Waits = "", To = "no transition follows: once active it stays active", Names = names });
                for (var i = 0; i < ways.Count; i++)
                {
                    var (needs, more) = Row(() => Said(ways[i], key));
                    var which = ways.Count == 1 ? "" : "Way " + (i + 1) + " of " + ways.Count + ": ";
                    sheet.Rows.Add(new SheetRow
                    {
                        Step = i == 0 ? name : Named(step) + " (other way out)", From = i == 0 ? From(key) : "", Does = i == 0 ? parts[0] : "", Guard = i == 0 ? parts[1] : "", Waits = which + needs, To = To(ways[i]),
                        Names = string.Join("; ", (i == 0 ? new[] { names, more } : new[] { more }).Where(n => n.Length > 0).SelectMany(n => n.Split(new[] { "; “" }, StringSplitOptions.None).Select((x, k) => k == 0 ? x : "“" + x)).Distinct()),
                    });
                }
            }
            foreach (var t in transitions.Keys.Where(t => sources[t].Count == 0))
            {
                var (needs, names) = Row(() => Said(t, null));
                sheet.Rows.Add(new SheetRow { Step = "(no step before it)", From = "", Does = "", Guard = "", Waits = needs, To = To(t), Names = names });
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
            return lines.Count == 0 ? "nothing, it only waits" : string.Join("; ", lines);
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

        static string Csv(List<Sheet> sheets, char separator)
        {
            var b = new StringBuilder();
            void Line(IEnumerable<string> cells) => b.Append(string.Join(separator.ToString(), cells.Select(x => Viewer.IoList.Cell(x != null && x.Length > 30000 ? x.Substring(0, 30000) + " … (cut: Excel takes no more; the .html file has all)" : x, separator, true)))).Append("\r\n");
            Line(new[] { "Block" }.Concat(SheetHeads));
            foreach (var s in sheets)
            {
                foreach (var l in s.Before) Line(new[] { s.Block, "always, before the sequence", "", l, "", "", "", "" });
                foreach (var r in s.Rows) Line(new[] { s.Block }.Concat(Cells(r)));
                foreach (var l in s.After) Line(new[] { s.Block, "always, after the sequence", "", l, "", "", "", "" });
                foreach (var l in s.Outside) Line(new[] { s.Block, "switched from outside", "", l, "", "", "", "" });
            }
            return b.ToString();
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// "Why does the sequence stand still?" (item 45): for one step of a GRAPH block the transitions after it, what each needs in
    /// words, and where each operand of it comes from, with the tracing of why_off. Also what holds the step besides: its
    /// supervision, its interlock, and the inputs that switch the sequence from outside. No live values: what must be true, never what is.
    /// </summary>
    internal static partial class OfflineWhyOff
    {
        /// <summary>The inputs of a GRAPH block that switch its sequence from outside, whatever the transitions say.</summary>
        static readonly HashSet<string> FromOutside = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OFF_SQ", "INIT_SQ", "ACK_EF", "REG_EF", "ACK_S", "REG_S", "HALT_SQ", "HALT_TM", "ZERO_OP", "EN_IL", "EN_SV", "EN_ACKREQ", "EN_SSKIP", "DISP_SACT", "DISP_SEF", "DISP_SALL",
            "S_PREV", "S_NEXT", "SW_AUTO", "SW_TAP", "SW_TOP", "SW_MAN", "S_SEL", "S_SELOK", "S_ON", "S_OFF", "T_PREV", "T_NEXT", "T_PUSH",
        };

        /// <summary>"Sequence_A#S12", "Sequence_A#12" or "Sequence_A#Close gripper": the step of that GRAPH block; null when the operand means no step.</summary>
        static (OfflineItem item, Viewer.GraphSequence sequence, Viewer.GraphStep step)? StepOf(Context c, string block, string operand)
        {
            if (block == null || operand.Length < 2 || operand[0] != '#') return null;
            var item = Block(c, block);
            if (item == null || !string.Equals(item.Language, "GRAPH", StringComparison.OrdinalIgnoreCase)) return null;
            Viewer.BlockDocument doc;
            try { doc = Doc(c, item); }
            catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { throw new UserError("The sequence \"" + item.Name + "\" could not be read (" + PlainWords.Why(e) + "): export the block again."); }
            if (doc.Graph == null) return null;
            var name = operand.Substring(1).Trim().Trim('"');
            var steps = doc.Graph.Sequences.SelectMany(q => q.Steps.Select(s => (sequence: q, step: s))).ToList();
            if (steps.Count == 0) return null;
            var found = steps.Where(s => string.Equals(s.step.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            var number = Regex.Match(name, @"^S?(\d+)$", RegexOptions.IgnoreCase);
            if (found.Count == 0 && number.Success) found = steps.Where(s => s.step.Number.ToString() == number.Groups[1].Value.TrimStart('0')).ToList();
            if (found.Count > 0) return (item, found[0].sequence, found[0].step);
            if (c.Writes.Any(u => Same(u.Operand, operand) && InScope(u, operand, item.Name))) return null;                     // a tag of the block itself
            throw new UserError("The sequence \"" + item.Name + "\" has no step " + name + ". Give one of its steps by number or name, e.g. " + item.Name + "#S" + steps.Min(s => s.step.Number) + ": " + string.Join(", ", steps.OrderBy(s => s.step.Number).Take(60).Select(s => Named(s.step))) + (steps.Count > 60 ? ", …" : "") + ".");
        }

        static string Named(Viewer.GraphStep s) => "S" + s.Number + (string.IsNullOrEmpty(s.Name) || s.Name == "S" + s.Number ? "" : " '" + s.Name + "'");
        static string Named(Viewer.GraphTransition t) => "T" + t.Number + (string.IsNullOrEmpty(t.Name) || t.Name == "T" + t.Number ? "" : " '" + t.Name + "'");

        static Dictionary<string, object> Waits(Context c, OfflineItem item, Viewer.GraphSequence sequence, Viewer.GraphStep step, System.Diagnostics.Stopwatch watch)
        {
            var steps = sequence.Steps.GroupBy(s => "S" + s.Number).ToDictionary(g => g.Key, g => g.First());
            var transitions = sequence.Transitions.GroupBy(t => "T" + t.Number).ToDictionary(g => g.Key, g => g.First());
            // through branches to the first steps, transitions or ends on that side
            List<string> Beside(string from, bool forward)
            {
                var result = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                void Go(string key)
                {
                    foreach (var link in sequence.Connections.Where(l => (forward ? l.From : l.To).Key == key).OrderBy(l => forward ? l.From.Port : l.To.Port))
                    {
                        var next = (forward ? link.To : link.From).Key;
                        if (!seen.Add(next)) continue;
                        if (next[0] == 'B') Go(next); else result.Add(next);
                    }
                }
                Go(from);
                return result;
            }
            string Steps(IEnumerable<string> keys) => string.Join(" and ", keys.Select(k => steps.TryGetValue(k, out var s) ? Named(s) : k == "END" ? "the end of the sequence" : k));

            var after = Beside("S" + step.Number, true).Where(transitions.ContainsKey).Select(k => transitions[k]).ToList();
            var goesOn = new List<string>();
            var heldBy = new List<string>();
            var all = new List<string>();                                                       // operands to trace, once each
            foreach (var t in after)
            {
                var (needs, operands) = Needs(t.Condition, "TrCoil");
                var with = Beside("T" + t.Number, false).Where(k => k != "S" + step.Number && steps.ContainsKey(k)).ToList();
                var to = Beside("T" + t.Number, true);
                goesOn.Add(Named(t) + ", to " + (to.Count == 0 ? "no step" : Steps(to)) + ": " +
                          (needs == null ? "no condition is programmed: check in TIA Portal what it does" : needs == "TRUE" ? with.Count > 0 ? "always true, it has no condition of its own" : "always true, it switches at once" : needs == "FALSE" ? "a fixed FALSE: never true" : needs == "(open)" ? "its input is open: never true" : "needs " + needs) +
                          (with.Count > 0 ? "; it switches only when " + Steps(with) + (with.Count == 1 ? " is" : " are") + " active too" : ""));
                all.AddRange(operands);
            }
            // a condition that is true holds the step, though its transition is fulfilled
            for (var i = 0; i < step.Supervisions.Count; i++)
            {
                var (needs, operands) = Needs(step.Supervisions[i], "SvCoil");
                if (needs == null || needs == "TRUE" || needs == "(open)") continue;
                heldBy.Add("Supervision: a supervision error while " + needs + "; the sequence then does not go on from this step");
                all.AddRange(operands);
            }
            for (var i = 0; i < step.Interlocks.Count; i++)
            {
                var (needs, operands) = Needs(step.Interlocks[i], "IlCoil");
                if (needs == null || needs == "TRUE" || needs == "(open)") continue;
                var held = step.Actions.Where(a => a.Interlock).Select(a => ((a.Qualifier ?? "") + " " + (a.Text ?? "")).Trim()).ToList();
                heldBy.Add("Interlock: fulfilled while " + needs + (held.Count > 0 ? "; without it these actions do not run: " + string.Join(", ", held.Take(6)) + (held.Count > 6 ? " and " + (held.Count - 6) + " more" : "")
                                                                                  : "; no action of this step depends on it"));
                all.AddRange(operands);
            }
            var untraced = new List<string>();
            foreach (var o in all.Distinct(StringComparer.OrdinalIgnoreCase))
                if (c.Cut) untraced.Add(o); else Trace(c, o, item.Name, 1);
            var answer = new Dictionary<string, object>
            {
                ["export"] = c.Export.Name + "/" + c.Plc,
                ["check"] = "why_off",
                ["step"] = item.Name + ", " + Named(step) + (step.Init ? " (initial step)" : ""),
                ["result"] = after.Count == 0 ? "No transition follows this step: once active it stays active."
                    : after.Count == 1 ? "The sequence leaves this step through one transition. 'goes_on' says what it needs, 'trace' where each condition comes from."
                    : "The sequence leaves this step through one of " + after.Count + " transitions, whichever is true first (when several are, the leftmost). 'goes_on' says what each needs, 'trace' where each condition comes from.",
                ["goes_on"] = goesOn,
            };
            if (heldBy.Count > 0) answer["held_by"] = heldBy;
            if (c.Lines.Count > 0) answer["trace"] = c.Lines.Select(l => l.Substring(2)).ToList();
            if (!string.IsNullOrWhiteSpace(step.MaximumStepTime)) answer["supervision_time"] = step.MaximumStepTime + (string.IsNullOrWhiteSpace(step.WarningTime) ? "" : ", warning after " + step.WarningTime);
            var outside = Outside(c, item);
            if (outside.Count > 0) answer["switched_from_outside"] = outside;
            var called = Called(c, item.Name);
            if (called != null) answer["called"] = new List<string> { called };
            answer["no_live_values"] = "The export holds no live values: this shows what must be true, not what is true now, nor whether this step is active. Look online in TIA Portal.";
            answer["read_only"] = "Read from the exported files, without TIA Portal.";
            if (c.Cut) answer["left_out"] = "The trace is cut at " + MaxLines + " lines; trace a condition on its own with operand=… ." + (untraced.Count > 0 ? " Not traced at all: " + string.Join(", ", untraced.Take(15)) + (untraced.Count > 15 ? " and " + (untraced.Count - 15) + " more" : "") + "." : "");
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return answer;
        }

        /// <summary>What arrives at the coil that ends a condition; null when there is none.</summary>
        static (string text, List<string> operands) Needs(Viewer.Network condition, string coilName)
        {
            var net = condition?.Graph;
            var coil = net?.Elements.Values.FirstOrDefault(e => e.Name == coilName);
            var feed = coil == null ? null : Feeding(net, coil.UId, "in");
            if (feed == null) return (null, new List<string>());
            var (text, operands) = Fbd(net, null, "", feed);
            bool Is(string value) => string.Equals(text, value, StringComparison.OrdinalIgnoreCase);
            // only a constant: a tag that is merely called "TRUE" (a real PLC has one) keeps its quotes and is traced
            if (Is("TRUE") || Is("FALSE")) return (Is("TRUE") != Inverted(coil, "in") ? "TRUE" : "FALSE", new List<string>());
            return (Inverted(coil, "in") && text != "(open)" ? Not(text) : text, operands);
        }

        /// <summary>The places that call a block in LAD or FBD, with what is wired to each of its parameters.</summary>
        static IEnumerable<(Viewer.Usage at, Viewer.FlgNet net, Viewer.Element box)> CallsOf(Context c, string name)
        {
            foreach (var u in OfflineExports.AllUsages(c.Export, c.Plc).Where(u => u.Access == "Call" && Same(u.Operand, "\"" + name + "\"")).GroupBy(u => u.Block + "|" + u.Where).Select(g => g.First()))
            {
                var item = Block(c, u.Block);
                if (item == null || item.Lines.HasValue || u.Network == 0) continue;
                Viewer.FlgNet net;
                try { net = Doc(c, item).Networks.FirstOrDefault(n => n.Index == u.Network)?.Graph; }
                catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { continue; }
                if (net == null) continue;
                foreach (var box in net.Elements.Values.Where(e => e.IsCall && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))) yield return (u, net, box);
            }
        }

        /// <summary>What GRAPH itself keeps for each step and transition ("#Fill.U"), or a stored value of the sequence that no network writes; null for anything else.</summary>
        static string OwnValue(Context c, string operand, string inBlock)
        {
            var item = inBlock == null || !operand.StartsWith("#", StringComparison.Ordinal) ? null : Block(c, inBlock);
            if (item == null || !string.Equals(item.Language, "GRAPH", StringComparison.OrdinalIgnoreCase)) return null;
            var doc = Doc(c, item);
            var part = Regex.Match(operand, @"^#(.+)\.(X|T|U|S1|L1|V1|A1|R1|S0|L0|V0|TT|TV)$", RegexOptions.IgnoreCase);
            if (part.Success && doc.Graph != null)
            {
                var name = part.Groups[1].Value.Trim('"');
                var kind = part.Groups[2].Value.ToUpperInvariant();
                var step = doc.Graph.Sequences.SelectMany(q => q.Steps).FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                var transition = doc.Graph.Sequences.SelectMany(q => q.Transitions).FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                if (step != null && kind == "X") return "true while step " + Named(step) + " is active";
                if (step != null && kind == "T") return "how long step " + Named(step) + " has been active";
                if (step != null && kind == "U") return "how long step " + Named(step) + " has been active without a disturbance";
                if (transition != null && kind == "TT") return "true while the condition of transition " + Named(transition) + " is fulfilled";
                if (step != null || transition != null) return "kept by the sequence itself for " + (step != null ? "step " + Named(step) : "transition " + Named(transition));
            }
            var member = doc.Interface.FirstOrDefault(m => !m.IsSection && m.Depth == 0 && Same("#" + m.Name, operand));
            return member != null && member.Section == "Static" ? "a stored value of the block" + (string.IsNullOrEmpty(member.StartValue) ? "" : " (start value " + member.StartValue + ")") + " that its own networks do not write" : null;
        }

        static List<string> Outside(Context c, OfflineItem item)
        {
            var lines = new List<string>();
            foreach (var (at, net, box) in CallsOf(c, item.Name))
            {
                var wired = box.Parameters.Where(p => FromOutside.Contains(p.Name ?? "")).Select(p => (p.Name, feed: Feeding(net, box.UId, p.Name)))
                    .Where(p => p.feed != null && p.feed.Kind != Viewer.EndpointKind.Open)
                    .Select(p => p.Name + " = " + (Inverted(box, p.Name) ? Not(Fbd(net, null, "", p.feed).Item1) : Fbd(net, null, "", p.feed).Item1)).ToList();
                if (wired.Count > 0) lines.Add(at.Block + ", " + at.Where + ": " + string.Join(", ", wired));
            }
            // the same inputs, written into the instance DB instead of wired at the call
            foreach (var db in c.Instances.Where(u => string.Equals(u.Context, item.Name + " (instance)", StringComparison.OrdinalIgnoreCase)).Select(u => u.Operand).Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (var w in c.Writes.Where(u => (u.Operand ?? "").StartsWith(db + ".", StringComparison.OrdinalIgnoreCase) && FromOutside.Contains(u.Operand.Substring(db.Length + 1).Trim('"')))
                                          .GroupBy(u => u.Operand + "|" + u.Block + "|" + u.Where).Select(g => g.First()))
                    lines.Add(w.Block + ", " + w.Where + ": " + w.Operand + " " + Condition(c, w, w.Operand).text);
            return lines.Count > 8 ? lines.Take(8).Concat(new[] { "and " + (lines.Count - 8) + " more places" }).ToList() : lines;
        }

        /// <summary>For an input of a block that the block itself does not write: what each call wires to it.</summary>
        static List<(Viewer.Usage at, string text, List<string> operands)> WiredTo(Context c, string operand, string inBlock)
        {
            var result = new List<(Viewer.Usage, string, List<string>)>();
            var name = Regex.Match(operand, @"^#([^.\[]+)");
            if (inBlock == null || !name.Success) return result;
            foreach (var (at, net, box) in CallsOf(c, inBlock))
            {
                var pin = box.Parameters.FirstOrDefault(p => (p.Section == "Input" || p.Section == "InOut") && string.Equals(p.Name, name.Groups[1].Value.Trim('"'), StringComparison.OrdinalIgnoreCase));
                var feed = pin == null ? null : Feeding(net, box.UId, pin.Name);
                if (feed == null || feed.Kind == Viewer.EndpointKind.Open) continue;
                var (text, operands) = Fbd(net, null, "", feed);
                var member = operand.Substring(name.Length);                                      // #station.ready: the member of what is wired
                if (member.Length > 0) { if (operands.Count != 1 || operands[0] != text) continue; text += member; operands = new List<string> { text }; }
                result.Add((at, Inverted(box, pin.Name) ? Not(text) : text, operands));
            }
            return result;
        }
    }
}

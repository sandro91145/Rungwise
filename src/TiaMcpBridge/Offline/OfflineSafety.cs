using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// The safety program at a glance (reviewer, 2026-12-18): a read-only overview of the F-part of an export: the safety OB
    /// and main block, the F-blocks they call, the ESTOP, FDBACK, ACK and muting boxes with the tags on their pins, and where
    /// acknowledgement comes from. Always labelled for review only.
    /// </summary>
    internal static class OfflineSafety
    {
        public const string ReviewOnly = "For review only; the bridge never changes safety blocks. A person changes them in TIA Portal with the safety password.";

        public const string NoSignature = "an export holds no safety signature or checksum: the collective F-signature is in TIA Portal's Safety Administration";

        /// <summary>
        /// Did the safety program change, and in which blocks (what a technician checks first after a change; reviewer, 2026-12-18)?
        /// By content, as an export holds no signature. kind: 0 the same, 1 only comments or titles, 2 changed. Null without F-blocks.
        /// </summary>
        public static string Changed(Dictionary<string, OfflineItem> left, Dictionary<string, OfflineItem> right, Func<string, int> kind)
        {
            var both = left.Keys.Where(right.ContainsKey).ToList();
            var safe = both.Where(k => left[k].IsSafety || right[k].IsSafety).ToList();
            string Names(IEnumerable<string> names, string what)
            {
                var all = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                return all.Count == 0 ? null : all.Count + " " + what + ": " + string.Join(", ", all.Take(10)) + (all.Count > 10 ? " and " + (all.Count - 10) + " more" : "");
            }
            var onlyLeft = left.Where(i => i.Value.IsSafety && !right.ContainsKey(i.Key)).Select(i => i.Value.Name).ToList();
            var onlyRight = right.Where(i => i.Value.IsSafety && !left.ContainsKey(i.Key)).Select(i => i.Value.Name).ToList();
            if (safe.Count + onlyLeft.Count + onlyRight.Count == 0) return null;
            var parts = new[]
            {
                Names(safe.Where(k => kind(k) == 2).Select(k => left[k].Name), "changed"),
                Names(onlyRight, "only on the right (added)"),
                Names(onlyLeft, "only on the left (removed)"),
            }.Where(p => p != null).ToList();
            var texts = Names(safe.Where(k => kind(k) == 1).Select(k => left[k].Name), "only in comments or titles");
            // a library block is only a link in an export: it does not say whether the block behind it is a safety block
            var links = both.Count(k => kind(k) == 2 && left[k].IsLibraryLink && right[k].IsLibraryLink);
            // a VCI export holds links, one made block by block the blocks themselves: that is no other version (2026-12-23)
            var mixed = both.Count(k => left[k].IsLibraryLink != right[k].IsLibraryLink);
            return (parts.Count > 0 ? "CHANGED. " + string.Join("; ", parts) + (texts == null ? "" : "; " + texts)
                                    : "not changed: all " + safe.Count + " safety blocks and F-DBs in the exports hold the same code and values on both sides" + (texts == null ? "" : " (" + texts + ")")) +
                   (links > 0 ? ". " + links + " library blocks have another version, and an export does not say whether they are safety blocks" : "") +
                   (mixed > 0 ? ". " + mixed + (mixed == 1 ? " library block is" : " library blocks are") + " only a link in one of the exports, so whether " + (mixed == 1 ? "it" : "they") + " changed cannot be seen" : "") +
                   ". Compared by content: " + NoSignature;
        }

        static readonly HashSet<string> Boxes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "ESTOP1", "FDBACK", "ACK_GL", "ACK_OP", "MUTING", "MUT_P", "TWO_HAND", "TWO_H_EN", "SFDOOR", "EV1oo2DI", "F_TON", "F_TOF", "F_TP" };
        static readonly HashSet<string> AckPins = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ACK", "ACK_GLOB", "ACK_REI", "IN" };

        public static Dictionary<string, object> Check(OfflineExport export, string plc, int? limit)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var items = export.Items.Where(i => i.Plc == plc && i.IsSafety).ToList();
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "safety",
                ["review_only"] = ReviewOnly,
            };
            if (items.Count == 0)
            {
                answer["result"] = "No safety (F) block in this PLC's export.";
                return answer;
            }
            var blocks = items.Where(i => i.Type == "OB" || i.Type == "FB" || i.Type == "FC").ToList();
            var dbs = items.Where(i => i.Type == "GlobalDB" || i.Type == "InstanceDB").ToList();
            answer["result"] = blocks.Count + " safety blocks and " + dbs.Count + " F-DBs.";
            answer["signature"] = "Not in the export: " + NoSignature + ". To see whether the safety program changed, compare two exports with offline_compare: its answer says it first.";
            var rows = limit ?? 100;
            string Row(OfflineItem i) => i.Name + " (" + (i.Type == "GlobalDB" || i.Type == "InstanceDB" ? "DB" : i.Type) + (i.Number == null ? "" : " " + i.Number) + ", " + i.Language +
                                         (i.InstanceOf == null ? "" : ", instance of " + i.InstanceOf) + ")";
            void List(string key, List<OfflineItem> of)
            {
                if (of.Count == 0) return;
                answer[key] = of.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Take(rows).Select(Row).ToList();
                if (of.Count > rows) answer[key + "_left_out"] = (of.Count - rows) + " more: limit=" + of.Count + " lists all.";
            }
            List("safety_blocks", blocks);
            List("f_dbs", dbs);

            // the safety OB and the safety program's main block, with what they call: the safety part of the call tree
            var tree = (List<string>)OfflineCallTree.Check(export, plc, 100000, null)["tree"];
            var safetyTree = new List<string>();
            var inSafety = false;
            foreach (var line in tree)
            {
                if (!line.StartsWith(" ", StringComparison.Ordinal)) inSafety = line.Contains("safety block");
                if (inSafety) safetyTree.Add(line);
            }
            var max = limit ?? 100;
            answer["calls"] = safetyTree.Take(max).ToList();
            if (safetyTree.Count > max) answer["calls_left_out"] = (safetyTree.Count - max) + " more lines: offline_check what='call_tree' shows all.";
            var shown = new HashSet<string>(safetyTree.Select(l => l.Trim().Split(' ')[0]), StringComparer.OrdinalIgnoreCase);
            var apart = blocks.Where(b => !shown.Contains(b.Name)).Select(b => b.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (apart.Count > 0)
                answer["not_in_the_calls"] = string.Join(", ", apart) + ": no OB or safety main block of the export calls " + (apart.Count == 1 ? "it" : "them") +
                                             " (called by a block outside the export, or not used).";
            var outside = UsedButNotExported(export, plc, blocks);
            if (outside.Count > 0)
            {
                answer["result"] = blocks.Count + " safety blocks and " + dbs.Count + " F-DBs in the export; the safety blocks also use " + outside.Count +
                                   (outside.Count == 1 ? " DB that is" : " DBs that are") + " not in it (used_but_not_exported).";
                answer["used_but_not_exported"] = outside.Take(rows).ToList();
                answer["used_but_not_exported_why"] = Tia.Safety.SystemBlocks + ", and an export made block by block does not hold them (or the export " +
                                                      "lacks a block): a change to them does not show in a compare. Check them in TIA Portal.";
                if (outside.Count > rows) answer["used_but_not_exported_left_out"] = (outside.Count - rows) + " more: limit=" + outside.Count + " lists all.";
            }
            answer["runtime_group"] = "The F-runtime group (which OB calls the safety main block, its cycle time and F-DBs) is in TIA Portal's Safety Administration, not in an export.";

            // the safety boxes, block by block, with the tags on their pins
            var boxes = new Dictionary<string, object>();
            var ackOperands = new List<(string operand, string where, OfflineItem block)>();
            var docs = new List<(OfflineItem item, Viewer.BlockDocument doc)>();
            var count = 0;
            foreach (var item in blocks.Where(b => !b.IsLibraryLink && !b.Lines.HasValue).OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase))
            {
                Viewer.BlockDocument doc;
                try { doc = Viewer.SimaticMl.Parse(OfflineExport.ReadText(item.FullPath), item.TextLanguage); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { continue; }
                docs.Add((item, doc));
                var lines = new List<string>();
                foreach (var net in doc.Networks)
                    foreach (var box in Viewer.FbdChanges.BoxesNamed(net, Boxes))
                    {
                        count++;
                        lines.Add("network " + net.Index + ": " + box.kind + (string.IsNullOrEmpty(box.instance) ? "" : " (" + box.instance + ")") + ": " +
                                  string.Join(", ", box.inputs) + (box.outputs.Count > 0 ? "; " + string.Join(", ", box.outputs) : ""));
                        foreach (var pin in box.inputs)
                        {
                            var name = pin.Substring(0, pin.IndexOf(" = ", StringComparison.Ordinal));
                            var value = pin.Substring(name.Length + 3);
                            if ((AckPins.Contains(name) && (box.kind.StartsWith("ACK", StringComparison.OrdinalIgnoreCase) || name != "IN")) && value.Length > 0 && (value[0] == '"' || value[0] == '%' || value[0] == '#'))
                                ackOperands.Add((value, item.Name + ", network " + net.Index + ", " + box.kind + " " + name, item));
                        }
                    }
                if (lines.Count > 0) boxes[item.Name] = lines;
            }
            answer["boxes"] = boxes.Count == 0 ? (object)"No ESTOP1, FDBACK, ACK_GL, ACK_OP, MUTING, TWO_HAND or SFDOOR box in the exported safety blocks." : boxes;
            answer["boxes_count"] = count;

            // where acknowledgement comes from: each operand on an ACK pin, and what writes it
            if (ackOperands.Count > 0)
            {
                var writes = OfflineExports.AllUsages(export, plc).Where(u => u.Access == "W" || u.Access == "RW").ToList();
                var tags = TagAddresses(export, plc);
                string Source(string operand)
                {
                    var by = writes.Where(u => string.Equals(u.Operand, operand, StringComparison.OrdinalIgnoreCase)).Select(u => u.Block + ", " + u.Where).Distinct().Take(5).ToList();
                    var address = operand.StartsWith("%", StringComparison.Ordinal) ? operand : tags.TryGetValue(operand.Trim('"'), out var a) ? a : null;
                    return by.Count > 0 ? "written in " + string.Join("; ", by)
                         : address != null && (address.StartsWith("%I", StringComparison.OrdinalIgnoreCase) || address.StartsWith("%E", StringComparison.OrdinalIgnoreCase)) ? "an input (" + address + "): a button or key in the plant"
                         : "not written by the PLC program here (the HMI, another PLC, or online)";
                }
                // a local belongs to its block: #ack of two blocks are two operands
                answer["acknowledgement"] = ackOperands.GroupBy(a => a.operand + (a.operand[0] == '#' ? "|" + a.block.Name : ""), StringComparer.OrdinalIgnoreCase).Select(g =>
                {
                    var operand = g.First().operand;
                    return operand + " (" + string.Join("; ", g.Select(x => x.where).Distinct()) + "): " + (FromCalls(docs, g.First().block, operand, Source) ?? Source(operand));
                }).ToList();
            }
            answer["not_in_export"] = OfflineExports.SafetyNote;
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return answer;
        }

        /// <summary>
        /// An acknowledgement that is an input of its block comes from the block's calls: what each wires to it, and what writes that. It was
        /// "not written by the PLC program" (a real safety program, 2026-12-22). Null when the operand is no input of the block.
        /// </summary>
        static string FromCalls(List<(OfflineItem item, Viewer.BlockDocument doc)> docs, OfflineItem block, string operand, Func<string, string> source)
        {
            var pin = operand.TrimStart('#').Trim('"');
            var own = docs.First(d => d.item == block).doc;
            if (operand[0] != '#' || !own.Interface.Any(m => m.Depth == 1 && (m.Section == "Input" || m.Section == "InOut") && string.Equals(m.Name, pin, StringComparison.OrdinalIgnoreCase))) return null;
            var wired = new List<(string what, string where)>();
            foreach (var (item, doc) in docs)
                foreach (var net in doc.Networks.Where(n => n.Graph != null))
                    foreach (var call in net.Graph.Elements.Values.Where(e => e.IsCall && string.Equals(e.Name, block.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        var from = net.Graph.Wires.FirstOrDefault(w => w.Targets.Any(t => t.Kind == Viewer.EndpointKind.Pin && t.UId == call.UId && string.Equals(t.Pin, pin, StringComparison.OrdinalIgnoreCase)))?.Source;
                        var what = from == null || from.Kind == Viewer.EndpointKind.Open ? "nothing (left open)"
                                 : from.Kind == Viewer.EndpointKind.Operand && net.Graph.Operands.TryGetValue(from.UId, out var o) ? o.Text
                                 : "logic in that network";
                        wired.Add((what, item.Name + ", network " + net.Index + (string.IsNullOrEmpty(call.Instance) ? "" : " (" + call.Instance + ")")));
                    }
            if (wired.Count == 0) return "an input of the block: its calls give it, but none is in the exported safety blocks";
            var groups = wired.GroupBy(w => w.what, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ToList();
            return "an input of the block, given by its " + (wired.Count == 1 ? "call" : wired.Count + " calls") + ": " + string.Join("; ", groups.Take(5).Select(g =>
                g.Key + (g.Key[0] == '"' || g.Key[0] == '%' ? " [" + source(g.Key) + "]" : "") + " in " + string.Join(", ", g.Select(w => w.where).Take(3)) + (g.Count() > 3 ? " and " + (g.Count() - 3) + " more" : ""))) +
                (groups.Count > 5 ? "; and " + (groups.Count - 5) + " other sources" : "");
        }

        /// <summary>
        /// DBs the safety blocks use that the export lacks: an F-instruction's instance DB (F_TON, ACK_GL, RCVDP) or a DB whose members they read or
        /// write (an F-I/O DB's QBAD, ACK_REQ). TIA Portal keeps both under System blocks (Line1, V20, 2026-12-21). A whole tag is not a DB.
        /// </summary>
        static List<string> UsedButNotExported(OfflineExport export, string plc, List<OfflineItem> blocks)
        {
            var safety = new HashSet<string>(blocks.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
            var there = new HashSet<string>(export.Items.Where(i => i.Plc == plc && !i.IsTagTable).Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
            var tags = TagAddresses(export, plc);
            var found = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in OfflineExports.AllUsages(export, plc))
            {
                if (u.Block == null || !safety.Contains(u.Block)) continue;
                var op = (u.Operand ?? "").Trim();
                var end = op.StartsWith("\"", StringComparison.Ordinal) ? op.IndexOf('"', 1) : -1;
                if (end <= 1) continue;
                var name = op.Substring(1, end - 1);
                var context = u.Context ?? "";
                var instance = context.EndsWith(" (instance)", StringComparison.Ordinal);
                if (!instance && (end + 1 >= op.Length || op[end + 1] != '.')) continue;
                if (there.Contains(name) || tags.ContainsKey(name)) continue;
                if (instance) found[name] = "instance DB of " + context.Substring(0, context.Length - " (instance)".Length);
                else if (!found.ContainsKey(name)) found[name] = null;
            }
            return found.Select(f => f.Key + (f.Value == null ? "" : " (" + f.Value + ")")).ToList();
        }

        /// <summary>
        /// The DBs under System blocks that the safety blocks of this PLC use (names only): a compare cannot see a change to them, so its safety line
        /// says so instead of a plain "not changed" (reviewer, 2026-12-21). Empty without safety blocks.
        /// </summary>
        internal static List<string> SystemBlockDbs(OfflineExport export, string plc)
        {
            var blocks = export.Items.Where(i => i.Plc == plc && i.IsSafety && (i.Type == "OB" || i.Type == "FB" || i.Type == "FC")).ToList();
            if (blocks.Count == 0) return new List<string>();
            return UsedButNotExported(export, plc, blocks).Select(n => { var cut = n.IndexOf(" (", StringComparison.Ordinal); return cut < 0 ? n : n.Substring(0, cut); }).ToList();
        }

        /// <summary>The words for SystemBlockDbs in a compare; the same as the online answer for a block there.</summary>
        internal static string NotSeen(List<string> dbs) =>
            "Not seen by this compare: " + dbs.Count + (dbs.Count == 1 ? " DB" : " DBs") + " the safety blocks use that the exports do not hold (" +
            string.Join(", ", dbs.Take(5)) + (dbs.Count > 5 ? " and " + (dbs.Count - 5) + " more" : "") + "). " + Tia.Safety.SystemBlocks + ", and an export does not hold them: a change to them " +
            "(an F-parameter, a module's F-address) does not show here; check them in TIA Portal";

        static Dictionary<string, string> TagAddresses(OfflineExport export, string plc)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in export.Items.Where(i => i.Plc == plc && i.IsTagTable && !i.IsLibraryLink))
                try
                {
                    foreach (var t in OfflineExport.LoadXml(table.FullPath).Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcTag"))
                    {
                        var list = t.Elements().FirstOrDefault(x => x.Name.LocalName == "AttributeList");
                        var name = list?.Elements().FirstOrDefault(x => x.Name.LocalName == "Name")?.Value;
                        var address = list?.Elements().FirstOrDefault(x => x.Name.LocalName == "LogicalAddress")?.Value?.Replace(" ", "");
                        if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(address)) result[name] = address;
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException)) { }
            return result;
        }
    }
}

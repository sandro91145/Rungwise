using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// What hangs on a port (backlog item 44): the addresses of the partner device, or of the IO-Link port itself, the tags of the PLC they belong to, and, in a second step
    /// because its index can take a minute, where those are used. Reads only.
    /// </summary>
    internal static class PortSignals
    {
        internal sealed class Found
        {
            /// <summary>Why there is nothing to list, in words; null when there is.</summary>
            public string Why;
            public List<SignalRow> Rows = new List<SignalRow>();
            public int Ranges;
            /// <summary>The PLCs whose tags these are: two for a shared device.</summary>
            public List<string> Plcs = new List<string>();
        }

        internal sealed class Uses
        {
            public Dictionary<SignalRow, List<Usage>> ByRow = new Dictionary<SignalRow, List<Usage>>();
            /// <summary>What could not be read, grouped by reason: a use in it is not seen.</summary>
            public List<string> NotRead = new List<string>();
        }

        /// <param name="ioLink">The key of an IO-Link port or a socket of this device; null: the whole device.</param>
        public static Found Read(TiaSession session, object device, string ioLink)
        {
            var found = new Found();
            var name = Late.Str(device, "Name");
            var modules = Hardware.ModulesOf(device);
            var ranges = new List<SignalRange>();
            List<string> sockets = null;
            if (ioLink != null && ioLink.StartsWith(PortPictures.SocketKey, StringComparison.Ordinal))
            {
                var at = PortPictures.SocketAt(device, ioLink);
                if (at == null) { found.Why = "This socket is not in the project any more. Read the devices again."; return found; }
                sockets = at.Value.addresses;
                if (sockets.Count == 0) { found.Why = "The addresses of this module are not as its manual says, so none is given for a single socket."; return found; }
                ranges.AddRange(RangesOf(session, at.Value.module.Slot + "  " + Late.Str(at.Value.module.Item, "Name"), at.Value.module.Parts, at.Value.module.IsFailSafe));
            }
            else if (ioLink != null && ioLink.StartsWith(PortPictures.ModuleKey, StringComparison.Ordinal))
            {
                var module = modules.FirstOrDefault(m => !m.IsRack && PortPictures.ModuleKey + m.Slot == ioLink);
                if (module == null) { found.Why = "This module is not in the project any more. Read the devices again."; return found; }
                foreach (var part in PortPictures.Inside(modules.Where(m => !m.IsRack).ToList(), module)) ranges.AddRange(RangesOf(session, part.Slot + "  " + Late.Str(part.Item, "Name"), part.Parts, part.IsFailSafe));
                if (ranges.Count == 0) found.Why = "This module has no addresses of its own.";
            }
            else if (ioLink != null)
            {
                var port = IoLink.Of(device).Masters.SelectMany(m => m.Ports.Select(p => (key: PortPictures.KeyOf(m, p), port: p))).FirstOrDefault(p => p.key == ioLink).port;
                if (port == null) { found.Why = "This IO-Link port is not in the project any more. Read the devices again."; return found; }
                ranges.AddRange(RangesOf(session, port.Set, new[] { port.Item }, _ => port.FailSafe == true));
                if (ranges.Count == 0) found.Why = "This IO-Link port has no addresses of its own.";
            }
            else
            {
                var head = Hardware.Head(modules.Where(m => !m.IsRack).ToList());
                if (head != null && Hardware.IsA(head.Item, "CPU")) { found.Why = name + " is a PLC. The tags are at the ports of its devices."; return found; }
                foreach (var module in modules)
                    ranges.AddRange(RangesOf(session, (module.IsRack || module.Slot == null ? "" : module.Slot + "  ") + Late.Str(module.Item, "Name"), module.Parts, module.IsFailSafe));
                if (ranges.Count == 0) found.Why = name + " has no input or output addresses of its own.";
            }
            found.Ranges = ranges.Count;
            found.Plcs = ranges.Select(r => r.Plc).Where(p => p != null).Distinct().ToList();
            found.Rows = RowsOf(session, ranges);
            if (sockets != null) found.Rows = Signals.OnBits(found.Rows, sockets);
            Comments(session, found.Rows);
            return found;
        }

        static List<SignalRow> RowsOf(TiaSession session, List<SignalRange> ranges)
        {
            var sizes = new Dictionary<string, TypeSizes>();
            return Signals.Rows(ranges, plc => TagsOf(session.ResolvePlc(plc)), (plc, type) =>
            {
                if (!sizes.TryGetValue(plc, out var of)) sizes[plc] = of = TypeSizes.For(session.ResolvePlc(plc));
                return of.Bytes(type);
            });
        }

        static void Comments(TiaSession session, List<SignalRow> rows)
        {
            string culture = null;
            try { culture = session.EditingCulture(); } catch { /* optional */ }
            foreach (var tag in rows.Select(r => r.Tag).Where(t => t != null).Distinct()) tag.Comment = PlcOps.ReadComment(Late.TryGet(tag.Item, "Comment"), culture);
        }

        /// <summary>The tags on every channel of the sockets of a device (item 41), by address, the one that means the channel itself first. An address without a PLC is not in it.</summary>
        public static Dictionary<string, List<ChannelTag>> OfSockets(TiaSession session, object device)
        {
            var found = new Dictionary<string, List<ChannelTag>>();
            var ranges = new List<SignalRange>();
            var channels = new List<string>();
            foreach (var module in Hardware.ModulesOf(device).Where(m => !m.IsRack))
            {
                if (!(ModuleFront.For(Late.Str(module.Item, "TypeIdentifier")) is ModuleFront front) || front.Spots.All(s => s.Pins.Length == 0)) continue;
                ranges.AddRange(RangesOf(session, module.Slot, module.Parts, module.IsFailSafe));
                var own = Hardware.Ranges(module);
                channels.AddRange(front.Spots.SelectMany(s => s.Pins.Select(p => front.AddressOf(s, p.bit, own))).Where(a => a != null));
            }
            var rows = RowsOf(session, ranges);
            var on = channels.Distinct().ToDictionary(c => c, c => Signals.OnBits(rows, new List<string> { c }).Where(r => r.Plc != null).ToList());
            Comments(session, on.Values.SelectMany(r => r).ToList());
            foreach (var channel in on.Where(c => c.Value.Count > 0))
                found[channel.Key] = channel.Value.Where(r => r.Tag != null && !r.Unsure).OrderBy(r => r.To - r.From)
                    .Select(r => new ChannelTag { Name = r.Tag.Name, Address = r.Tag.Address, Comment = r.Tag.Comment }).ToList();
            return found;
        }

        public static Uses Where(TiaSession session, Found found, Action<string> progress)
        {
            var uses = new Uses();
            foreach (var label in found.Plcs)
            {
                var plc = session.ResolvePlc(label);
                var index = XrefIndex.Update(session, plc, progress);
                foreach (var row in Signals.UsesOf(found.Rows, label, index.Usages)) uses.ByRow[row.Key] = row.Value;
                foreach (var use in uses.ByRow.Where(r => r.Key.Plc == label).SelectMany(r => r.Value)) use.Plc = label;
                uses.NotRead.AddRange((XrefIndex.NotIndexed(index.Failed) ?? new List<string>()).Select(f => (found.Plcs.Count > 1 ? label + ", " : "") + f));
            }
            return uses;
        }

        /// <summary>Tags, program and hardware of a whole PLC against each other (item 46). The first time the uses are read this takes as long as a search.</summary>
        public static (AddressCheck check, List<string> notRead) Check(TiaSession session, PlcRef plc, Action<string> progress = null)
        {
            var ranges = new List<SignalRange>();
            var notRead = new List<string>();
            var devices = Hardware.Devices(session.Project).ToList();
            var n = 0;
            foreach (var (device, _) in devices)
            {
                var name = Late.Str(device, "Name") ?? "(no name)";
                var say = "Reading the addresses of " + name + " (" + ++n + " of " + devices.Count + ")";
                if (progress != null) progress(say); else JobProgress.Set(say);
                try
                {
                    var modules = Hardware.ModulesOf(device);
                    var head = Hardware.Head(modules.Where(m => !m.IsRack).ToList());
                    var stations = new List<string> { name };
                    if (head != null) stations.Add(Late.Str(head.Item, "Name"));
                    if (head != null && Hardware.IsA(head.Item, "CPU")) stations.Add("Local");
                    foreach (var module in modules)
                        foreach (var range in RangesOf(session, (module.IsRack || module.Slot == null ? "" : "slot " + module.Slot + ", ") + Late.Str(module.Item, "Name"), module.Parts, module.IsFailSafe).Where(r => r.Plc == null || r.Plc == plc.Label))
                        {
                            range.Device = name;
                            range.Item = Late.Str(module.Item, "Name");
                            range.Stations = stations;
                            range.Names = module.Parts.Select(p => Late.Str(p, "Name")).Where(p => p != null).ToList();
                            ranges.Add(range);
                        }
                }
                catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { notRead.Add(name + ": its addresses could not be read (" + Offline.PlainWords.Why(e) + "), so tags on them are listed as outside"); }
            }
            var index = XrefIndex.Update(session, plc, progress);
            var sizes = TypeSizes.For(plc);
            var check = AddressCheck.Of(plc.Label, ranges, TagsOf(plc), index.Usages.ToList(), sizes.Bytes);
            notRead.AddRange((XrefIndex.NotIndexed(index.Failed) ?? new List<string>()).Select(f => f + " (a use in it is not seen)"));
            return (check, notRead);
        }

        /// <summary>The same as an answer: the numbers first, then the rows.</summary>
        public static Dictionary<string, object> CheckAnswer(TiaSession session, string plcName, int? from, int? limit)
        {
            var plc = session.ResolvePlc(plcName);
            var before = JobProgress.Current;
            AddressCheck check;
            List<string> notRead;
            try { (check, notRead) = Check(session, plc); }
            finally { JobProgress.Restore(before); }
            var kinds = new[]
            {
                (kind: AddressCheck.Kind.TagOutside, key: "tags_outside_every_module"), (kind: AddressCheck.Kind.UseOutside, key: "addresses_used_without_a_module"),
                (kind: AddressCheck.Kind.SameBits, key: "tags_on_the_same_bits"), (kind: AddressCheck.Kind.ModuleUnused, key: "modules_without_tag_or_use"),
            };
            var answer = new Dictionary<string, object>
            {
                ["plc"] = plc.Label,
                ["result"] = check.Tags + " input and output tags and " + check.Modules + " modules with addresses compared: " + string.Join(", ", kinds.Select(k => check.Of(k.kind).Count() + " " + k.key.Replace('_', ' '))) + ".",
            };
            var skip = Math.Max(1, from ?? 1) - 1;
            var rows = kinds.ToDictionary(k => k.key, k => check.Of(k.kind).Skip(skip).Take(limit ?? 40).Select(AddressCheck.Line).ToList());
            foreach (var k in kinds) answer[k.key] = rows[k.key];
            var left = new List<string>();
            if (check.FailSafeLeftOut > 0) left.Add(check.FailSafeLeftOut + " fail-safe modules without a tag: the safety program can reach them through their F-I/O data block");
            if (check.ByIdentifier > 0) left.Add(check.ByIdentifier + " modules without a tag whose hardware identifier the program uses");
            if (check.OwnerNotKnown > 0) left.Add(check.OwnerNotKnown + " tags or addresses on modules for which TIA Portal names no PLC");
            if (check.SizeNotKnown > 0) left.Add(check.SizeNotKnown + " tags whose size is not known: a module behind one of them is not called unused");
            if (left.Count > 0) answer["not_listed"] = left;
            if (notRead.Count > 0) answer["not_read"] = notRead;
            answer["note"] = "A list to check, not a verdict: an address can be kept for a later station, or be exchanged with another PLC. Not seen: addresses reached by pointer, and modules a library block reads by their hardware identifier.";
            while (limit == null && Mcp.McpServer.AnswerChars(answer) > PlcOps.MaxListChars && rows.Values.Max(r => r.Count) > 5)
            {
                var longest = rows.Values.OrderByDescending(r => r.Sum(l => l.Length)).First();
                longest.RemoveRange(Math.Max(5, longest.Count * 3 / 4), longest.Count - Math.Max(5, longest.Count * 3 / 4));
            }
            var more = kinds.Where(k => check.Of(k.kind).Count() > skip + rows[k.key].Count).Select(k => k.key + ": next from=" + (skip + rows[k.key].Count + 1)).ToList();
            if (more.Count > 0) answer["more"] = more;
            return answer;
        }

        /// <summary>The input and output bytes of these device items, once for each PLC that has them.</summary>
        static List<SignalRange> RangesOf(TiaSession session, string module, IList<object> parts, Func<int, bool> failSafe)
        {
            var found = new List<SignalRange>();
            bool Safe(int i) { try { return failSafe(i); } catch (Exception) { return false; } }      // only a remark in the window
            for (var n = 0; n < parts.Count; n++)
            {
                var part = parts[n];
                foreach (var address in Late.Has(part, "Addresses") ? Late.Items(Late.Get(part, "Addresses")) : new List<object>())
                {
                    var io = Late.Str(address, "IoType");
                    var area = io == "Input" ? 'I' : io == "Output" ? 'Q' : '\0';      // Diagnosis and Substitute have no I/O bytes
                    if (area == '\0' || !(Late.TryGet(address, "StartAddress") is int start) || start < 0) continue;
                    var bytes = Late.TryGet(address, "Length") is int bits ? Math.Max(1, (bits + 7) / 8) : 1;
                    var plcs = Late.Items(Late.TryGet(address, "AddressControllers")).Select(c => PlcOf(session, Late.TryGet(c, "OwnedBy") ?? c)).Where(p => p != null).Distinct().ToList();
                    if (plcs.Count == 0) plcs.Add(null);
                    foreach (var plc in plcs)
                        if (!found.Any(r => r.Plc == plc && r.Area == area && r.Start == start && r.Bytes == bytes)) found.Add(new SignalRange { Module = module, Plc = plc, Area = area, Start = start, Bytes = bytes, FailSafe = Safe(n) });
                }
            }
            return found;
        }

        /// <summary>The PLC an address controller belongs to: the CPU itself, or one of its items (its PROFINET interface).</summary>
        static string PlcOf(TiaSession session, object controller)
        {
            var path = Safety.PathOf(controller);
            return session.Plcs.FirstOrDefault(p => Safety.PathOf(p.DeviceItem) is var own && own.Length > 0 && (path == own || path.StartsWith(own + "/", StringComparison.Ordinal)))?.Label;
        }

        static List<SignalTag> TagsOf(PlcRef plc) =>
            PlcOps.AllTagTables(plc).SelectMany(t => Late.Items(Late.TryGet(t.item, "Tags")))
                  .Select(t => new SignalTag { Item = t, Address = Late.TryGet(t, "LogicalAddress") as string }).Where(t => Signals.At(t.Address) != null)
                  .Select(t => { t.Name = Late.Str(t.Item, "Name"); t.Type = Late.TryGet(t.Item, "DataTypeName") as string; return t; }).ToList();
    }
}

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
            if (ioLink == PortPictures.HousingKey) ioLink = null;                 // one housing: all of the device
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
                if (PortPictures.Bits(module, Hardware.Ranges(module)) is List<ChannelPicture> bits)
                {
                    ranges.AddRange(RangesOf(session, module.Slot, module.Parts, module.IsFailSafe));
                    channels.AddRange(bits.Select(b => b.Address));
                    continue;
                }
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
            var (ranges, notRead) = RangesOf(session, plc, Hardware.Devices(session.Project).Select(d => d.device).ToList(), false, progress);
            var index = XrefIndex.Update(session, plc, progress);
            var sizes = TypeSizes.For(plc);
            var check = AddressCheck.Of(plc.Label, ranges, TagsOf(plc), index.Usages.ToList(), sizes.Bytes);
            notRead.AddRange((XrefIndex.NotIndexed(index.Failed) ?? new List<string>()).Select(f => f + " (a use in it is not seen)"));
            return (check, notRead);
        }

        /// <summary>The addresses of these devices that belong to the PLC, or whose PLC is not named; with <paramref name="sockets"/> also where each is on the device.</summary>
        static (List<SignalRange> ranges, List<string> notRead) RangesOf(TiaSession session, PlcRef plc, List<object> devices, bool sockets, Action<string> progress)
        {
            var ranges = new List<SignalRange>();
            var notRead = new List<string>();
            var n = 0;
            foreach (var device in devices)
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
                    var links = sockets ? PortPictures.LinkSockets(device) : null;
                    foreach (var module in modules)
                    {
                        var pins = sockets && !module.IsRack ? PortPictures.Pins(module) : null;
                        foreach (var range in RangesOf(session, (module.IsRack || module.Slot == null ? "" : "slot " + module.Slot + ", ") + Late.Str(module.Item, "Name"), module.Parts, module.IsFailSafe).Where(r => r.Plc == null || r.Plc == plc.Label))
                        {
                            range.Device = name;
                            range.Item = Late.Str(module.Item, "Name");
                            range.Stations = stations;
                            range.Names = module.Parts.Select(p => Late.Str(p, "Name")).Where(p => p != null).ToList();
                            if (sockets)
                            {
                                range.Slot = module.Slot;
                                range.Order = Hardware.OrderNumber(module.Item).order;
                                range.Sockets = pins;
                                range.Socket = links.TryGetValue(range.Text, out var at) ? at : null;
                            }
                            ranges.Add(range);
                        }
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { notRead.Add(name + ": its addresses could not be read (" + Offline.PlainWords.Why(e) + "), so tags on them are listed as outside"); }
            }
            return (ranges, notRead);
        }

        /// <summary>The I/O list of a PLC, or of its addresses on one station (item 53), written to a CSV file. The numbers and what could not be read come back, not the rows.</summary>
        public static (string file, IoList list, List<string> notRead) WriteList(TiaSession session, PlcRef plc, string station, string file, bool overwrite, Action<string> progress = null)
        {
            file = IoList.CheckPath(file, overwrite);
            var devices = Hardware.Choose(Hardware.Devices(session.Project).ToList(), station).Select(d => d.device).ToList();
            var (ranges, notRead) = RangesOf(session, plc, devices, true, progress);
            var whole = string.IsNullOrWhiteSpace(station);
            if (!whole && ranges.Count == 0) throw new UserError("'" + station + "' has no inputs or outputs of " + plc.Label + ", so no file was written.");
            var tags = TagsOf(plc);
            var sizes = TypeSizes.For(plc);
            var rows = Signals.Rows(IoList.Join(ranges), _ => tags, (_, type) => sizes.Bytes(type)).Where(r => !r.Unsure).ToList();
            var index = XrefIndex.Update(session, plc, progress);
            var blocks = XrefIndex.NotIndexed(index.Failed) ?? new List<string>();
            var say = "Reading the comments of the tags";
            if (progress != null) progress(say); else JobProgress.Set(say);
            Comments(session, whole ? tags.Select(t => new SignalRow { Tag = t }).ToList() : rows);
            var list = IoList.Of(plc.Label, rows, whole ? tags : null, index.Usages.ToList(), blocks.Count);
            list.Save(file, overwrite);
            notRead.AddRange(blocks.Select(f => f + " (a use in it is not seen)"));
            return (file, list, notRead);
        }

        public static Dictionary<string, object> WriteListAnswer(TiaSession session, string plcName, string station, string file, bool overwrite)
        {
            IoList.CheckPath(file, overwrite);
            var plc = session.ResolvePlc(plcName);
            var before = JobProgress.Current;
            try
            {
                var (path, list, notRead) = WriteList(session, plc, station, file, overwrite);
                var answer = new Dictionary<string, object>
                {
                    ["file"] = path, ["plc"] = plc.Label, ["lines"] = list.Rows.Count, ["stations"] = list.Stations, ["tags"] = list.Tags, ["without_tag"] = list.FreeLines, ["tags_without_module"] = list.TagsWithoutModule,
                    ["note"] = "The project as it is, not what is wired. A socket is empty where it is not known. An apostrophe before a text such as '-KF1 keeps Excel from taking it for a formula or a date.",
                };
                if (!string.IsNullOrWhiteSpace(station)) answer["tags_without_module"] = "only in a list of the whole PLC";
                if (notRead.Count > 0) answer["not_read"] = notRead.Take(20).ToList();
                return answer;
            }
            finally { JobProgress.Restore(before); }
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
                (kind: AddressCheck.Kind.TagOutside, key: "tags_outside_every_module"), (kind: AddressCheck.Kind.TagPast, key: "tags_past_the_end_of_a_module"), (kind: AddressCheck.Kind.UseOutside, key: "addresses_used_without_a_module"),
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
            var left = check.LeftOut().ToList();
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
                    var length = Late.TryGet(address, "Length") is int bits ? bits : 0;
                    var bytes = Math.Max(1, (length + 7) / 8);
                    var plcs = Late.Items(Late.TryGet(address, "AddressControllers")).Select(c => PlcOf(session, Late.TryGet(c, "OwnedBy") ?? c)).Where(p => p != null).Distinct().ToList();
                    if (plcs.Count == 0) plcs.Add(null);
                    foreach (var plc in plcs)
                        if (!found.Any(r => r.Plc == plc && r.Area == area && r.Start == start && r.Bytes == bytes)) found.Add(new SignalRange { Module = module, Plc = plc, Area = area, Start = start, Bytes = bytes, Bits = length, FailSafe = Safe(n) });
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
            PlcOps.AllTagTables(plc).SelectMany(t => Late.Items(Late.TryGet(t.item, "Tags")).Select(tag => (tag, table: Late.Str(t.item, "Name"))))
                  .Select(t => new SignalTag { Item = t.tag, Table = t.table, Address = Late.TryGet(t.tag, "LogicalAddress") as string }).Where(t => Signals.At(t.Address) != null)
                  .Select(t => { t.Name = Late.Str(t.Item, "Name"); t.Type = Late.TryGet(t.Item, "DataTypeName") as string; return t; }).ToList();
    }
}

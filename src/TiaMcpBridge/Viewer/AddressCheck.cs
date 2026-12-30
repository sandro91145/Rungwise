using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Viewer
{
    /// <summary>
    /// Tags, program and hardware of one PLC that do not fit together (item 46): tags and addresses outside every module, tags on the same bits, and modules nobody uses.
    /// By bits, as in <see cref="Signals"/>. What is not known is never counted as missing.
    /// </summary>
    internal sealed class AddressCheck
    {
        internal enum Kind { TagOutside, TagPast, UseOutside, SameBits, ModuleUnused }

        internal sealed class Finding
        {
            public Kind Kind;
            public string Address, What, Note;
            /// <summary>Tags of the finding, or none.</summary>
            public List<SignalTag> Tags = new List<SignalTag>();
            public List<Usage> Uses = new List<Usage>();
            /// <summary>The device to show, for a module; null otherwise.</summary>
            public string Device;
            internal char Area;
            internal long From;

            public string UsedIn => Uses.Count == 0 ? "no use found" : Uses[0].Block + ", " + Uses[0].Where + (Uses.Count > 1 ? " and " + (Uses.Count - 1) + " more" : "");
        }

        public readonly List<Finding> Findings = new List<Finding>();
        public int Tags, Modules;
        /// <summary>Left out on purpose, each with its number: fail-safe modules without a tag, modules addressed by their hardware identifier.</summary>
        public int FailSafeLeftOut, ByIdentifier;
        /// <summary>Tags of unknown size, tags on modules whose PLC TIA Portal does not name: neither right nor wrong.</summary>
        public int SizeNotKnown, OwnerNotKnown;

        /// <summary>What is left out, in words.</summary>
        public IEnumerable<string> LeftOut()
        {
            if (FailSafeLeftOut > 0) yield return FailSafeLeftOut + " fail-safe modules without a tag: the safety program can reach them through their F-I/O data block";
            if (ByIdentifier > 0) yield return ByIdentifier + " modules without a tag whose hardware identifier the program uses";
            if (OwnerNotKnown > 0) yield return OwnerNotKnown + " tags or addresses on modules for which TIA Portal names no PLC";
            if (SizeNotKnown > 0) yield return SizeNotKnown + " tags have a size that is not known: a module behind one of them is not called unused";
        }

        public IEnumerable<Finding> Of(Kind kind) => Findings.Where(f => f.Kind == kind);

        /// <param name="ranges">The modules of this PLC, and those whose PLC is not named (Plc null).</param>
        /// <param name="sizeOf">Bytes of a data type, -1 when not known; 0 for a Bool.</param>
        internal static AddressCheck Of(string plc, List<SignalRange> ranges, List<SignalTag> tags, List<Usage> usages, Func<string, int> sizeOf)
        {
            var check = new AddressCheck();
            var mine = ranges.Where(r => r.Plc == plc).ToList();
            var open = ranges.Where(r => r.Plc == null).ToList();
            bool On(IEnumerable<SignalRange> on, char area, long from, long to) => on.Any(r => r.Area == area && r.From < to && from < r.To);
            var used = usages.Where(u => u.BlockType != "PlcTagTable" && u.Access != "Declaration" && !string.IsNullOrEmpty(u.Operand)).ToList();

            var placed = new List<(SignalTag tag, char area, long from, long bits)>();                       // bits -1: not known
            foreach (var tag in tags)
            {
                if (!(Signals.At(tag.Address) is var at) || at == null) continue;
                check.Tags++;
                var bytes = at.Value.bits > 0 ? at.Value.bits / 8 : string.IsNullOrEmpty(tag.Type) || tag.Type.Equals("Bool", StringComparison.OrdinalIgnoreCase) ? 0 : sizeOf(tag.Type);
                if (bytes < 0) check.SizeNotKnown++;
                placed.Add((tag, at.Value.area, at.Value.from, bytes < 0 ? -1 : bytes == 0 ? 1 : bytes * 8L));
            }

            // (1) tags outside every module; one of unknown size counts by its first bit, and is said to
            var outside = new List<SignalRow>();
            foreach (var p in placed)
            {
                var to = p.from + Math.Max(1, p.bits);
                if (On(mine, p.area, p.from, to)) continue;
                if (On(open, p.area, p.from, to)) { check.OwnerNotKnown++; continue; }
                outside.Add(new SignalRow { Plc = plc, Tag = p.tag, Address = p.tag.Address, Area = p.area, From = p.from, To = to, Note = p.bits < 0 ? "the size of " + p.tag.Type + " is not known: it may reach a module" : null });
            }
            var uses = Signals.UsesOf(outside, plc, used);
            foreach (var row in outside)
                check.Findings.Add(new Finding { Kind = Kind.TagOutside, Address = row.Address, What = row.Tag.Name, Note = row.Note, Tags = { row.Tag }, Uses = uses[row], Area = row.Area, From = row.From });

            // (1b) a word that begins on a module and ends where none is (planted fault 39). Not a structure: one over a telegram can be longer on purpose
            foreach (var p in placed.Where(p => p.bits >= 16 && p.bits <= 64 && On(mine, p.area, p.from, p.from + p.bits)))
            {
                var missing = Enumerable.Range(0, (int)(p.bits / 8)).Select(i => p.from + i * 8L).Where(b => !On(mine, p.area, b, b + 8) && !On(open, p.area, b, b + 8)).ToList();
                if (missing.Count == 0) continue;
                var row = new SignalRow { Plc = plc, Tag = p.tag, Address = p.tag.Address, Area = p.area, From = p.from, To = p.from + p.bits };
                check.Findings.Add(new Finding { Kind = Kind.TagPast, Address = row.Address, What = p.tag.Name, Note = "no module at " + string.Join(", ", missing.Select(b => "%" + p.area + "B" + b / 8)), Tags = { p.tag },
                                                 Uses = Signals.UsesOf(new List<SignalRow> { row }, plc, used)[row], Area = p.area, From = p.from });
            }

            // (2) addresses written in the program without a tag, where no module is
            foreach (var group in used.Where(u => u.Operand[0] == '%').Select(u => (use: u, at: Signals.At(u.Operand))).Where(u => u.at != null).GroupBy(u => (u.at.Value.area, u.at.Value.from, bits: Math.Max(1, u.at.Value.bits))))
            {
                var (area, from, bits) = group.Key;
                if (On(mine, area, from, from + bits)) continue;
                if (On(open, area, from, from + bits)) { check.OwnerNotKnown++; continue; }
                check.Findings.Add(new Finding { Kind = Kind.UseOutside, Address = group.First().use.Operand, What = "no tag", Uses = group.Select(g => g.use).OrderBy(u => u.Block, StringComparer.OrdinalIgnoreCase).ToList(), Area = area, From = from });
            }

            // (3) two names for exactly the same bits; a word over single bits is common and is not in it
            foreach (var group in placed.GroupBy(p => (p.area, p.from, p.bits, type: p.bits < 0 ? p.tag.Type : null)).Where(g => g.Count() > 1))
                check.Findings.Add(new Finding { Kind = Kind.SameBits, Address = group.First().tag.Address, What = string.Join(", ", group.Select(g => g.tag.Name)), Tags = group.Select(g => g.tag).ToList(), Area = group.Key.area, From = group.Key.from });

            // (4) modules without any tag on them and without any use; one that a program block reaches by its hardware identifier is no finding
            var identifiers = used.Where(u => u.Operand[0] == '"' && u.Operand.IndexOf('~') > 0).Select(u => u.Operand.Trim('"')).Distinct(StringComparer.OrdinalIgnoreCase).Select(n => n.Split('~').Select(Plain).ToArray()).ToList();
            bool ByName(SignalRange r)
            {
                foreach (var path in identifiers.Where(i => r.Stations.Any(s => Plain(s) == i[0])))
                {
                    if (path.Skip(1).Any(p => r.Names.Any(n => Plain(n) == p))) return true;
                    // it names something of this station that has no addresses of its own: which module it means is not known, so none is called unused.
                    // "Local" is the PLC's own station and always has such names (Local~Common)
                    if (path[0] != "local" && !mine.Any(o => o.Device == r.Device && path.Skip(1).Any(p => o.Names.Any(n => Plain(n) == p)))) return true;
                }
                return false;
            }
            var bare = used.Where(u => u.Operand[0] == '%').Select(u => Signals.At(u.Operand)).Where(a => a != null).Select(a => a.Value).ToList();
            foreach (var module in mine.GroupBy(r => (r.Device, r.Module)))
            {
                check.Modules++;
                bool Touched(SignalRange r) => placed.Any(p => p.area == r.Area && p.from < r.To && (p.bits < 0 ? p.from >= r.From || r.From - p.from < Signals.MaxStructure : r.From < p.from + p.bits)) ||
                                               bare.Any(a => a.area == r.Area && a.from < r.To && r.From < a.from + Math.Max(1, a.bits));
                if (module.Any(Touched)) continue;
                if (module.Any(r => r.FailSafe)) { check.FailSafeLeftOut++; continue; }
                if (module.Any(ByName)) { check.ByIdentifier++; continue; }
                var first = module.OrderBy(r => r.Area).ThenBy(r => r.Start).First();
                check.Findings.Add(new Finding { Kind = Kind.ModuleUnused, Address = string.Join(", ", module.OrderBy(r => r.Area).ThenBy(r => r.Start).Select(r => r.Text).Distinct()), What = module.Key.Device + ", " + module.Key.Module.Trim(), Device = module.Key.Device, Area = first.Area, From = first.From });
            }
            check.Findings.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : a.Area != b.Area ? a.Area.CompareTo(b.Area) : a.From != b.From ? a.From.CompareTo(b.From) : string.Compare(a.What, b.What, StringComparison.OrdinalIgnoreCase));
            return check;
        }

        /// <summary>A name as TIA Portal writes it in a hardware identifier: "IN/OUT 12 Byte" is IN_OUT_12_Byte there.</summary>
        static string Plain(string name) => new string((name ?? "").Trim().Select(c => char.IsLetterOrDigit(c) || c == '-' ? char.ToLowerInvariant(c) : '_').ToArray());

        /// <summary>One line for an answer or a list.</summary>
        internal static string Line(Finding f) =>
            f.Kind == Kind.ModuleUnused ? f.What + ": " + f.Address
            : f.Kind == Kind.SameBits ? f.Address + ": " + string.Join(", ", f.Tags.Select(t => t.Name + " (" + t.Type + ")"))
            : f.Kind == Kind.UseOutside ? f.Address + ": " + f.UsedIn
            : f.Address + " " + f.What + " (" + f.Tags[0].Type + "): " + f.UsedIn + (f.Note == null ? "" : "; " + f.Note);
    }
}

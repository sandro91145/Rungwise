using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_add_module (backlog item 26, step 1): plugs one standard module into a free slot of a station. Nothing that is there is replaced:
    /// a taken slot is refused, and when an address of another module moves, the module is taken out again. Undone by deleting the module
    /// (V20, tools/HwProbe plug: the station is then as before). Fail-safe modules are refused by what the hardware catalogue says about
    /// them, before anything is plugged.
    /// </summary>
    internal static class ModulePlug
    {
        const string Prefix = "OrderNumber:";

        /// <summary>What waits for review: everything is settled, so the one applied is the one that was shown.</summary>
        internal sealed class Plan
        {
            public string Station, Type, Name, What;
            public int Slot;
            /// <summary>Empty slots in front of it: TIA Portal does not compile the hardware with them.</summary>
            public string Gap;

            public string Json() => new JsonObject { ["station"] = Station, ["type_identifier"] = Type, ["slot"] = Slot, ["name"] = Name, ["what"] = What, ["gap"] = Gap }.ToJsonString();

            public static Plan Read(string json)
            {
                var o = JsonNode.Parse(json).AsObject();
                return new Plan { Station = o["station"].GetValue<string>(), Type = o["type_identifier"].GetValue<string>(), Slot = o["slot"].GetValue<int>(), Name = o["name"].GetValue<string>(), What = o["what"]?.GetValue<string>(), Gap = o["gap"]?.GetValue<string>() };
            }
        }

        public static object Add(TiaSession session, string station, string orderNumber, string firmware, int? slot, string name, bool review)
        {
            var project = session.Project;
            var device = Station(project, station);
            var stationName = Late.Str(device, "Name");
            RefuseSafety(device, stationName);
            var entries = Entries(session, orderNumber, ref firmware);

            // what already waits for this station counts as plugged
            var waiting = Waiting(project).Where(p => Same(p.Station, stationName)).ToList();
            var modules = Hardware.ModulesOf(device);
            var racks = Racks(device);
            if (racks.Count == 0) throw new UserError("Nothing was added: '" + stationName + "' has no rack to plug a module into.");
            var free = racks.SelectMany(r => Free(r)).Distinct().Where(s => waiting.All(p => p.Slot != s)).OrderBy(s => s).ToList();
            if (slot is int asked)
            {
                var there = modules.FirstOrDefault(m => !m.IsRack && m.Slot == asked.ToString(CultureInfo.InvariantCulture));
                var pending = waiting.FirstOrDefault(p => p.Slot == asked);
                if (!free.Contains(asked))
                    throw new UserError("Nothing was added: slot " + asked + " of '" + stationName + "' " +
                                        (pending != null ? "is taken by '" + pending.Name + "', which waits for review" : there != null ? "is taken by '" + Late.Str(there.Item, "Name") + "'" : "is not free or does not exist") +
                                        ". Free: " + Slots(free) + ".");
            }
            var server = ServerSlot(modules, waiting);
            if (slot is int behind && Behind(behind, server)) throw new UserError(BehindServer(stationName, server.Value));
            var after = int.TryParse(Hardware.Head(modules.Where(m => !m.IsRack).ToList())?.Slot, out var h) ? h : 0;
            // behind the CPU or interface module first; a power supply in front of it only when nothing else fits
            var order = slot != null ? new List<int> { slot.Value } : free.Where(s => s > after).Concat(free.Where(s => s <= after)).ToList();
            var closed = order.Where(s => Behind(s, server)).ToList();
            order = order.Except(closed).ToList();

            var names = new HashSet<string>(AllNames(device).Concat(waiting.Select(p => p.Name)), StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(name))
            {
                name = name.Trim();
                if (names.Contains(name)) throw new UserError("Nothing was added: '" + stationName + "' has a module '" + name + "' already" + (waiting.Any(p => Same(p.Name, name)) ? " (it waits for review)" : "") + ". Choose another name.");
            }
            foreach (var entry in entries)          // the newest firmware this station takes
            {
                var type = Late.Str(entry, "TypeIdentifier");
                var called = name;
                for (var n = 1; called == null || (name == null && names.Contains(called)); n++) called = Late.Str(entry, "TypeName") + "_" + n;
                foreach (var s in order)
                {
                    if (!racks.Any(r => Fits(r, type, called, s))) continue;
                    var plan = new Plan { Station = stationName, Type = type, Slot = s, Name = called, What = Late.Str(entry, "TypeName") };
                    var empty = s < Special ? free.Where(x => x > after && x < s).ToList() : new List<int>();
                    if (empty.Count > 0) plan.Gap = Slots(empty);
                    if (!review) return Plug(session, plan);
                    var staged = Staging.Staged(Staging.Stage(session, null, "tia_add_module", Staging.Kinds.Module, plan.Json(), i =>
                    {
                        i.Targets = new List<string> { called };
                        i.Summary = stationName + ": " + plan.What + " (" + type.Substring(Prefix.Length) + ") into slot " + s + " as '" + called + "'" + (plan.Gap == null ? "" : ", leaves a gap: " + plan.Gap);
                    }));
                    staged["module"] = Described(plan);
                    if (plan.Gap != null) staged["gap"] = Gap(plan);
                    return staged;
                }
            }
            if (closed.Count > 0 && entries.Any(e => racks.Any(r => closed.Any(s => Fits(r, Late.Str(e, "TypeIdentifier"), "ZZ_fits", s))))) throw new UserError(BehindServer(stationName, server.Value));
            throw new UserError("Nothing was added: '" + orderNumber.Trim() + "'" + (firmware == null ? "" : " " + firmware) + " does not fit " + (slot == null ? "into any free slot" : "into slot " + slot) + " of '" + stationName +
                                "' (" + (Hardware.Head(modules.Where(m => !m.IsRack).ToList()) is Hardware.Module head ? Hardware.Text(head.Item, "TypeName") ?? "?" : "?") + "). It may belong to another system, or the slot is for another kind of module.");
        }

        /// <summary>Plugs it, reads it back, and takes it out again when it is not what was meant or something else in the station moved.</summary>
        internal static Dictionary<string, object> Plug(TiaSession session, Plan plan)
        {
            var project = session.Project;
            var device = Station(project, plan.Station, exactly: true);
            RefuseSafety(device, plan.Station);
            var firmware = plan.Type.Split('/').Skip(1).FirstOrDefault();
            Entries(session, plan.Type, ref firmware);                                     // refuses a fail-safe one here too
            var server = ServerSlot(Hardware.ModulesOf(device), new List<Plan>());
            if (Behind(plan.Slot, server)) throw new UserError(BehindServer(plan.Station, server.Value));
            var before = Addresses(device);
            var rack = Racks(device).FirstOrDefault(r => Fits(r, plan.Type, plan.Name, plan.Slot)) ??
                throw new UserError("Nothing was added: slot " + plan.Slot + " of '" + plan.Station + "' does not take " + plan.What + " (" + plan.Type.Substring(Prefix.Length) + ") any more. Free: " + Slots(Racks(device).SelectMany(Free).Distinct().OrderBy(s => s).ToList()) + ".");
            object module;
            try { module = Late.Call(rack, "PlugNew", plan.Type, plan.Name, plan.Slot); }
            catch (Exception e) when (!(e is LateBindingException) && !(e is OperationCanceledException))
            { throw new UserError("Nothing was added: TIA Portal did not take the module: " + Offline.PlainWords.Said(e)); }
            string wrong = null;
            try
            {
                if (Parts(module).Any(Safety.IsFModule)) wrong = "it is a fail-safe module";
                else
                {
                    var now = Addresses(device);
                    var moved = before.Where(b => !now.TryGetValue(b.Key, out var a) || a != b.Value).Select(b => "'" + b.Key.name + "' from " + b.Value + " to " + (now.TryGetValue(b.Key, out var a) ? a : "nothing")).ToList();
                    if (moved.Count > 0) wrong = "it moved the addresses of " + PlcOps.FirstTen(moved) + ", and tags would no longer fit";
                }
            }
            catch (Exception e) { wrong = "the station could not be read back (" + Offline.PlainWords.Said(e) + ")"; }
            if (wrong != null)
            {
                try { Late.Call(module, "Delete"); }
                catch (Exception e)
                {
                    WhatChanged.Object(plan.Name, true);
                    throw new UserError("The module '" + plan.Name + "' is in slot " + plan.Slot + " of '" + plan.Station + "', but " + wrong + ", and it could not be taken out again (" + Offline.PlainWords.Said(e) + "). Ask the user to delete it in TIA Portal.");
                }
                throw new UserError("Nothing was added: the module was taken out again, because " + wrong + ". Ask the user to add it in TIA Portal.");
            }
            WhatChanged.Object(plan.Name, true);
            Safety.ForgetIo(project);
            var answer = new Dictionary<string, object> { ["added"] = true, ["station"] = plan.Station, ["module"] = Described(plan) };
            var addresses = Hardware.ModulesOf(device).Where(m => Same(Late.Str(m.Item, "Name"), plan.Name) && m.Slot == plan.Slot.ToString(CultureInfo.InvariantCulture)).SelectMany(m => Hardware.Addresses(m)).ToList();
            if (addresses.Count > 0) answer["addresses"] = addresses;
            else answer["addresses_note"] = "No I/O addresses yet: a distributed station gets them when it is assigned to an IO system.";
            answer["other_modules"] = "unchanged, with their addresses";
            if (plan.Gap != null) answer["gap"] = Gap(plan);
            answer["undo"] = "Delete the module in slot " + plan.Slot + " in TIA Portal's device view.";
            answer["next"] = "The hardware has to be compiled in TIA Portal, and it reaches the PLC only when the user downloads it.";
            return answer;
        }

        /// <summary>For the review page: the station's modules by slot, as they are and with the new one.</summary>
        internal static (string before, string after) Preview(TiaSession session, Plan plan)
        {
            var rows = Hardware.ModulesOf(Station(session.Project, plan.Station, exactly: true)).Where(m => !m.IsRack).Select(m =>
            {
                var (number, firmware) = Hardware.OrderNumber(m.Item);
                return (slot: m.Slot ?? "", line: Line(m.Slot, Late.Str(m.Item, "Name"), Hardware.Text(m.Item, "TypeName"), number, firmware, string.Join(" ", Hardware.Addresses(m))));
            }).ToList();
            var type = plan.Type.Substring(Prefix.Length).Split('/');
            var at = rows.TakeWhile(r => !int.TryParse(r.slot.Split('.')[0], out var s) || s <= plan.Slot).Count();
            var before = rows.Select(r => r.line).ToList();
            var after = before.ToList();
            after.Insert(at, Line(plan.Slot.ToString(CultureInfo.InvariantCulture), plan.Name, plan.What, type[0], type.Length > 1 ? type[1] : null, ""));
            return (string.Join("\n", before), string.Join("\n", after));
        }

        /// <summary>From here on slots are not places in a row: 127 the bus adapter of an ET 200SP, 300 (V20).</summary>
        const int Special = 100;

        /// <summary>The slot of an ET 200SP's server module, by its order number. It closes the station; TIA Portal still takes a module behind it.</summary>
        static int? ServerSlot(List<Hardware.Module> modules, List<Plan> waiting) =>
            modules.Where(m => IsServer(Hardware.OrderNumber(m.Item).Item1)).Select(m => int.TryParse(m.Slot, out var s) ? (int?)s : null)
                .Concat(waiting.Where(p => IsServer(p.Type.Substring(Prefix.Length))).Select(p => (int?)p.Slot)).Where(s => s != null).Min();

        static bool IsServer(string number) => Key(number).StartsWith("6ES7193-6PA", StringComparison.Ordinal);
        static bool Behind(int slot, int? server) => slot < Special && slot > server;
        static string BehindServer(string station, int server) => "Nothing was added: the server module in slot " + server + " of '" + station +
            "' closes the station, so no module can go behind it. Ask the user to move the server module further along in TIA Portal's device view; then the slot in front of it is free.";
        static string Gap(Plan plan) => "In front of it these slots are empty: " + plan.Gap + ". TIA Portal does not compile the hardware with a gap in the rack: fill them, or use the first free slot. Tell the user.";

        static string Line(string slot, string name, string type, string number, string firmware, string addresses) =>
            ("slot " + slot + "  :  " + name + "  :  " + type + "  " + number + " " + firmware + (string.IsNullOrEmpty(addresses) ? "" : "  @ " + addresses)).TrimEnd();

        static Dictionary<string, object> Described(Plan plan)
        {
            var type = plan.Type.Substring(Prefix.Length).Split('/');
            return new Dictionary<string, object> { ["station"] = plan.Station, ["slot"] = plan.Slot, ["name"] = plan.Name, ["type"] = plan.What, ["order_number"] = type[0], ["firmware"] = type.Length > 1 ? type[1] : null };
        }

        static object Station(object project, string name, bool exactly = false)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new UserError("'station' is required. tia_list_hardware lists the stations.");
            var all = Hardware.Devices(project).ToList();
            var found = exactly ? all.Where(d => Same(Late.Str(d.device, "Name"), name)).ToList() : Hardware.Choose(all, name);
            if (found.Count == 1) return found[0].device;
            throw new UserError(found.Count == 0 ? "Nothing was added: the project has no station '" + name + "' any more."
                : "Nothing was added: '" + name + "' fits " + found.Count + " stations: " + PlcOps.FirstTen(found.Select(d => "'" + Late.Str(d.device, "Name") + "'").ToList()) + ". Give the full name of one.");
        }

        /// <summary>A station with a fail-safe CPU or module is left alone; what cannot be read counts as fail-safe.</summary>
        static void RefuseSafety(object device, string station)
        {
            string why = null;
            try
            {
                foreach (var part in Hardware.ModulesOf(device).SelectMany(m => m.Parts))
                {
                    if (Safety.IsFModule(part)) { why = "'" + Late.Str(part, "Name") + "' in it is fail-safe"; break; }
                    if (Late.Str(part, "Classification") == "CPU" && FCpu(part)) { why = "its CPU has a safety program"; break; }
                }
            }
            catch (Exception e) when (!(e is LateBindingException)) { why = "the bridge could not read whether it is part of a safety program (" + Offline.PlainWords.Said(e) + ")"; }
            if (why != null) throw new UserError("Nothing was added: the bridge does not change the station '" + station + "', because " + why + ". Ask the user to add the module in TIA Portal.");
        }

        static bool FCpu(object cpu)
        {
            try { return Convert.ToString(Late.Call(cpu, "GetAttribute", "Failsafe_FCapabilityActivated"), CultureInfo.InvariantCulture) == "True"; }
            catch (Exception e)
            {
                for (var i = e; i != null; i = i.InnerException) if (i.GetType().Name == "EngineeringNotSupportedException") return false;   // a standard CPU
                throw;
            }
        }

        /// <summary>The catalogue's entries for this order number, the newest firmware first; a fail-safe one is refused here.</summary>
        static List<object> Entries(TiaSession session, string text, ref string firmware)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new UserError("'order_number' is required, e.g. 6ES7 521-1BH00-0AB0.");
            var parts = Regex.Replace(text.Trim(), "^" + Prefix, "", RegexOptions.IgnoreCase).Split('/');
            var number = parts[0].Trim();
            if (string.IsNullOrWhiteSpace(firmware)) firmware = parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : null;
            if (firmware != null && !firmware.Trim().StartsWith("V", StringComparison.OrdinalIgnoreCase)) firmware = "V" + firmware.Trim();
            var catalog = Late.Get(session.Portal, "HardwareCatalog");
            List<object> Find(string what) => Late.Items(Late.Call(catalog, "Find", what)).ToList();
            // an entry from a GSD file can have an order number too, but is not plugged by it
            var found = Find(number).Where(e => Key(Late.Str(e, "ArticleNumber")) == Key(number) && (Late.Str(e, "TypeIdentifier") ?? "").StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 0)
            {
                // the nearest ones: the same beginning, shorter each time
                var near = new List<string>();
                for (var length = number.Length - 3; near.Count == 0 && length >= 8; length -= 2)
                    near = Find(number.Substring(0, length)).Where(e => FailSafe(e) == null && Key(Late.Str(e, "ArticleNumber")).StartsWith(Key(number.Substring(0, length)), StringComparison.Ordinal))
                        .Select(e => Late.Str(e, "ArticleNumber") + " (" + Late.Str(e, "TypeName") + ")").Distinct().Take(5).ToList();
                throw new UserError("Nothing was added: TIA Portal's hardware catalogue has no '" + number + "'." + (near.Count == 0 ? "" : " The nearest: " + string.Join(", ", near) + "."));
            }
            var refused = found.Select(FailSafe).FirstOrDefault(f => f != null);
            if (refused != null) throw new UserError("Nothing was added: " + number + " (" + refused + ") is a fail-safe module, and the bridge never adds one. Ask the user to add it in TIA Portal.");
            if (firmware != null)
            {
                var wanted = firmware.Trim();
                var one = found.Where(e => Same(Late.Str(e, "Version"), wanted)).ToList();
                if (one.Count == 0) throw new UserError("Nothing was added: the hardware catalogue has " + number + " only with firmware " + string.Join(", ", found.Select(e => Late.Str(e, "Version"))) + ", not " + wanted + ".");
                return one;
            }
            return found.OrderByDescending(e => Version.TryParse((Late.Str(e, "Version") ?? "").TrimStart('V', 'v'), out var v) ? v : new Version(0, 0)).ToList();
        }

        /// <summary>The name of a fail-safe type, else null. "F-DI 16x24V DC", "Digital input module ..., PROFIsafe V2, fail-safe" (V20).</summary>
        static string FailSafe(object entry)
        {
            var name = Late.Str(entry, "TypeName") ?? "";
            var all = name + "\n" + Late.Str(entry, "CatalogPath") + "\n" + Late.Str(entry, "Description");
            return Regex.IsMatch(all, @"fail-?\s?safe|PROFIsafe|fehlersicher|(?<![A-Za-z0-9])F-(?:D|A|P|C|R|S|T)[A-Z]", RegexOptions.IgnoreCase) ? (name.Length == 0 ? "?" : name) : null;
        }

        static string Key(string number) => Regex.Replace(number ?? "", @"\s", "").ToUpperInvariant();
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static string Slots(List<int> free) => free.Count == 0 ? "none" : string.Join(", ", free.Take(12)) + (free.Count > 12 ? ", ..." : "");

        /// <summary>What modules are plugged into: the rail of an S7-1500, the rack of an ET 200SP, not the CPU or interface module itself.</summary>
        static List<object> Racks(object device) =>
            Late.Items(Late.Get(device, "DeviceItems")).Where(i => !(Late.Str(i, "Classification") is string c && (c == "CPU" || c == "HM")) && Free(i).Count > 0).ToList();

        static List<int> Free(object rack) => Late.Items(Late.Call(rack, "GetPlugLocations")).Select(l => (int)Late.Get(l, "PositionNumber")).ToList();

        static bool Fits(object rack, string type, string name, int slot) => Late.Call(rack, "CanPlugNew", type, name, slot) is bool can && can;

        static IEnumerable<object> Parts(object item)
        {
            yield return item;
            foreach (var child in Late.Items(Late.Get(item, "DeviceItems")))
                foreach (var part in Parts(child)) yield return part;
        }

        static IEnumerable<string> AllNames(object device) => Late.Items(Late.Get(device, "DeviceItems")).SelectMany(Parts).Select(i => Late.Str(i, "Name")).Where(n => n != null);

        static Dictionary<(string slot, string name), string> Addresses(object device)
        {
            var found = new Dictionary<(string, string), string>();
            foreach (var m in Hardware.ModulesOf(device)) found[(m.Slot, Late.Str(m.Item, "Name"))] = string.Join(" ", Hardware.Addresses(m));
            return found.ToDictionary(f => (slot: f.Key.Item1, name: f.Key.Item2), f => f.Value);
        }

        static IEnumerable<Plan> Waiting(object project)
        {
            var name = Late.Str(project, "Name");
            var path = TiaSession.ProjectPath(project);
            foreach (var i in Staging.List(pendingOnly: true).Where(i => i.Kind == Staging.Kinds.Module && Staging.SameProject(i.Project, i.ProjectPath, name, path)))
            {
                Plan plan;
                try { plan = Plan.Read(Staging.Payload(i)); }
                catch (Exception e) { Log.Warn("Pending module " + i.Id + " not read: " + e.Message); continue; }
                yield return plan;
            }
        }
    }
}

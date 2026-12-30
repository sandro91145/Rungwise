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
    /// them, before anything is plugged. A standard module may go into a station with a safety side (step 1b, the owner, 2026-12-29): its fail-safe
    /// values are read before and after, and a difference or a value that cannot be read takes the module out again. V20, F-CPU copy, compiled without
    /// and with the module (tools/HwProbe fbeside compile): 0 differences in 3,424 values, in the F-CPU's rack and in an ET 200SP with F modules.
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
            /// <summary>The new module goes into the slot of the server module, which moves here first (step 1c, the owner, 2026-12-29).</summary>
            public int? ServerTo;

            public string Json() => new JsonObject { ["station"] = Station, ["type_identifier"] = Type, ["slot"] = Slot, ["name"] = Name, ["what"] = What, ["gap"] = Gap, ["server_to"] = ServerTo }.ToJsonString();

            public static Plan Read(string json)
            {
                var o = JsonNode.Parse(json).AsObject();
                return new Plan { Station = o["station"].GetValue<string>(), Type = o["type_identifier"].GetValue<string>(), Slot = o["slot"].GetValue<int>(), Name = o["name"].GetValue<string>(), What = o["what"]?.GetValue<string>(), Gap = o["gap"]?.GetValue<string>(), ServerTo = o["server_to"]?.GetValue<int>() };
            }
        }

        public static object Add(TiaSession session, string station, string orderNumber, string firmware, int? slot, string name, bool review)
        {
            var project = session.Project;
            var device = Station(project, station);
            var stationName = Late.Str(device, "Name");
            var safety = SafetySide(device, stationName);
            var entries = Entries(session, orderNumber, ref firmware);

            // what already waits for this station counts as plugged
            var waiting = Waiting(project).Where(p => Same(p.Station, stationName)).ToList();
            var modules = Hardware.ModulesOf(device);
            var racks = Racks(device);
            if (racks.Count == 0) throw new UserError("Nothing was added: '" + stationName + "' has no rack to plug a module into.");
            var free = racks.SelectMany(r => Free(r)).Distinct().Where(s => waiting.All(p => p.Slot != s)).OrderBy(s => s).ToList();
            var server = ServerSlot(modules, waiting);
            // the server module's own slot is free for the new one when the server module can go one on; one that only waits for review cannot be moved
            var closing = ServerItem(modules);
            var next = server + 1;
            var makesRoom = closing != null && server != null && waiting.All(p => p.Slot != next) && racks.Any(r => CanMove(r, closing, next.Value));
            if (slot is int asked && !(makesRoom && asked == server))
            {
                var there = modules.FirstOrDefault(m => !m.IsRack && m.Slot == asked.ToString(CultureInfo.InvariantCulture));
                var pending = waiting.FirstOrDefault(p => p.Slot == asked);
                if (!free.Contains(asked))
                    throw new UserError("Nothing was added: slot " + asked + " of '" + stationName + "' " +
                                        (pending != null ? "is taken by '" + pending.Name + "', which waits for review" : there != null ? "is taken by '" + Late.Str(there.Item, "Name") + "'" : "is not free or does not exist") +
                                        ". Free: " + Slots(free) + ".");
            }
            if (slot is int behind && Behind(behind, server)) throw new UserError(BehindServer(stationName, server.Value, makesRoom));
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
                // last of all the server module's slot; it is taken until the server module has moved, so the slot behind it says whether the module fits
                foreach (var s in slot == null && makesRoom && !order.Contains(server.Value) ? order.Concat(new[] { server.Value }) : order)
                {
                    var moves = makesRoom && s == server;
                    if (!racks.Any(r => Fits(r, type, called, moves ? next.Value : s))) continue;
                    var plan = new Plan { Station = stationName, Type = type, Slot = s, Name = called, What = Late.Str(entry, "TypeName"), ServerTo = moves ? next : null };
                    var empty = s < Special ? free.Where(x => x > after && x < s).ToList() : new List<int>();
                    if (empty.Count > 0) plan.Gap = Slots(empty);
                    if (!review) return Plug(session, plan);
                    var staged = Staging.Staged(Staging.Stage(session, null, "tia_add_module", Staging.Kinds.Module, plan.Json(), i =>
                    {
                        i.Targets = new List<string> { called };
                        i.Summary = stationName + ": " + plan.What + " (" + type.Substring(Prefix.Length) + ") into slot " + s + " as '" + called + "'" + (plan.Gap == null ? "" : ", leaves a gap: " + plan.Gap) + (plan.ServerTo == null ? "" : "; the server module moves from slot " + s + " to " + plan.ServerTo) + (safety == null ? "" : ". The station has a safety side: " + safety);
                    }));
                    staged["module"] = Described(plan);
                    if (plan.Gap != null) staged["gap"] = Gap(plan);
                    if (plan.ServerTo != null) staged["server_module"] = "moves from slot " + s + " to " + plan.ServerTo + ". Tell the user.";
                    if (safety != null) staged["safety"] = WillCompare(safety);
                    return staged;
                }
            }
            if (closed.Count > 0 && entries.Any(e => racks.Any(r => closed.Any(s => Fits(r, Late.Str(e, "TypeIdentifier"), "ZZ_fits", s))))) throw new UserError(BehindServer(stationName, server.Value, makesRoom));
            throw new UserError("Nothing was added: '" + orderNumber.Trim() + "'" + (firmware == null ? "" : " " + firmware) + " does not fit " + (slot == null ? "into any free slot" : "into slot " + slot) + " of '" + stationName +
                                "' (" + (Hardware.Head(modules.Where(m => !m.IsRack).ToList()) is Hardware.Module head ? Hardware.Text(head.Item, "TypeName") ?? "?" : "?") + "). It may belong to another system, or the slot is for another kind of module.");
        }

        /// <summary>Plugs it, reads it back, and takes it out again when it is not what was meant or something else in the station moved.</summary>
        internal static Dictionary<string, object> Plug(TiaSession session, Plan plan)
        {
            var project = session.Project;
            var device = Station(project, plan.Station, exactly: true);
            var safety = SafetySide(device, plan.Station);
            var firmware = plan.Type.Split('/').Skip(1).FirstOrDefault();
            Entries(session, plan.Type, ref firmware);                                     // refuses a fail-safe one here too
            var server = ServerSlot(Hardware.ModulesOf(device), new List<Plan>());
            if (Behind(plan.Slot, server)) throw new UserError(BehindServer(plan.Station, server.Value, false));
            var closing = plan.ServerTo == null ? null : ServerItem(Hardware.ModulesOf(device));
            if (plan.ServerTo is int to && (closing == null || server != plan.Slot || !Racks(device).Any(r => CanMove(r, closing, to))))
                throw new UserError("Nothing was added: the server module of '" + plan.Station + "' cannot go from slot " + plan.Slot + " to " + to + " any more" + (server == null ? "; there is none." : "; it is in slot " + server + "."));
            var before = Addresses(device);
            Dictionary<string, string> safeBefore = null;
            if (safety != null)
                try { safeBefore = SafeValues(device, null); }
                catch (Exception e) when (!(e is LateBindingException) && !(e is OperationCanceledException))
                { throw new UserError("Nothing was added: '" + plan.Station + "' has a safety side (" + safety + "), and its fail-safe values could not be read to compare them afterwards (" + Offline.PlainWords.Said(e) + "). Ask the user to add the module in TIA Portal."); }
            string wrong = null;
            object module = null;
            if (plan.ServerTo is int target)
                try { Late.Call(Racks(device).First(r => CanMove(r, closing, target)), "PlugMove", closing, target); }
                catch (Exception e) { wrong = "the server module could not be moved: " + Offline.PlainWords.Said(e); }
            var rack = wrong != null ? null : Racks(device).FirstOrDefault(r => Fits(r, plan.Type, plan.Name, plan.Slot));
            if (wrong == null && rack == null && plan.ServerTo != null) wrong = "slot " + plan.Slot + " does not take " + plan.What;
            if (wrong == null && rack == null)
                throw new UserError("Nothing was added: slot " + plan.Slot + " of '" + plan.Station + "' does not take " + plan.What + " (" + plan.Type.Substring(Prefix.Length) + ") any more. Free: " + Slots(Racks(device).SelectMany(Free).Distinct().OrderBy(s => s).ToList()) + ".");
            if (wrong == null)
                try { module = Late.Call(rack, "PlugNew", plan.Type, plan.Name, plan.Slot); }
                catch (Exception e) when (plan.ServerTo != null || !(e is LateBindingException) && !(e is OperationCanceledException))
                {
                    wrong = "TIA Portal did not take the module: " + Offline.PlainWords.Said(e);
                    if (plan.ServerTo == null) throw new UserError("Nothing was added: " + wrong);
                }
            if (wrong == null) try
            {
                if (Parts(module).Any(Safety.IsFModule)) wrong = "it is a fail-safe module";
                else
                {
                    var now = Addresses(device);
                    // the server module has another slot now, on purpose; it is looked for there
                    if (plan.ServerTo != null && ServerSlot(Hardware.ModulesOf(device), new List<Plan>()) != plan.ServerTo) wrong = "the server module is not in slot " + plan.ServerTo;
                    (string slot, string name) Now((string slot, string name) k) => closing != null && k.slot == plan.Slot.ToString(CultureInfo.InvariantCulture) ? (plan.ServerTo.Value.ToString(CultureInfo.InvariantCulture), k.name) : k;
                    var moved = before.Where(b => !now.TryGetValue(Now(b.Key), out var a) || a != b.Value).Select(b => "'" + b.Key.name + "' from " + b.Value + " to " + (now.TryGetValue(Now(b.Key), out var a) ? a : "nothing")).ToList();
                    if (moved.Count > 0) wrong = "it moved the addresses of " + PlcOps.FirstTen(moved) + ", and tags would no longer fit";
                    if (wrong == null && safety != null)
                    {
                        var safeNow = SafeValues(device, module);
                        var differ = Differences(safeBefore, safeNow);
                        if (differ.Count > 0) wrong = "it changed fail-safe values of the station: " + PlcOps.FirstTen(differ);
                    }
                }
            }
            catch (Exception e) { wrong = "the station could not be read back (" + Offline.PlainWords.Said(e) + ")"; }
            if (wrong != null)
            {
                try { if (module != null) Late.Call(module, "Delete"); }
                catch (Exception e)
                {
                    WhatChanged.Object(plan.Name, true);
                    throw new UserError("The module '" + plan.Name + "' is in slot " + plan.Slot + " of '" + plan.Station + "', but " + wrong + ", and it could not be taken out again (" + Offline.PlainWords.Said(e) + "). Ask the user to " + (plan.ServerTo == null ? "delete it in TIA Portal." : "close the project without saving, or to delete it in TIA Portal and move the server module from slot " + plan.ServerTo + " back to " + plan.Slot + "."));
                }
                var done = module == null ? "everything was put back" : "the module was taken out again";
                if (plan.ServerTo != null)
                {
                    string stuck = null;
                    try
                    {
                        var at = ServerSlot(Hardware.ModulesOf(device), new List<Plan>());
                        if (at != plan.Slot) Late.Call(Racks(device).First(r => CanMove(r, ServerItem(Hardware.ModulesOf(device)), plan.Slot)), "PlugMove", ServerItem(Hardware.ModulesOf(device)), plan.Slot);
                        var now = Addresses(device);
                        if (ServerSlot(Hardware.ModulesOf(device), new List<Plan>()) != plan.Slot || now.Count != before.Count || before.Any(b => !now.TryGetValue(b.Key, out var a) || a != b.Value)) stuck = "the station does not read as before";
                    }
                    catch (Exception e) { stuck = Offline.PlainWords.Said(e); }
                    if (stuck != null)
                    {
                        WhatChanged.Object(plan.Station, true);
                        throw new UserError("The module was not added, because " + wrong + ". But the server module of '" + plan.Station + "' could not be put back for certain from slot " + plan.ServerTo + " to " + plan.Slot + " (" + stuck + "). Tell the user to close the project without saving, or to check both slots in TIA Portal.");
                    }
                    done += module == null ? "" : " and the server module put back";
                }
                if (safety != null)
                {
                    // taking it out must have brought the fail-safe values back too
                    string left;
                    try { left = Differences(safeBefore, SafeValues(device, null)) is var still && still.Count > 0 ? "still differ: " + PlcOps.FirstTen(still) : null; }
                    catch (Exception e) { left = "cannot be read (" + Offline.PlainWords.Said(e) + ")"; }
                    if (left != null)
                    {
                        WhatChanged.Object(plan.Station, true);
                        throw new UserError(char.ToUpperInvariant(done[0]) + done.Substring(1) + ", because " + wrong + ". But the fail-safe values of '" + plan.Station + "' " + left + ". Tell the user to close the project without saving, or to check these values in TIA Portal.");
                    }
                }
                throw new UserError("Nothing was added: " + done + ", because " + wrong + ". Ask the user to add it in TIA Portal.");
            }
            WhatChanged.Object(plan.Name, true);
            Safety.ForgetIo(project);
            var answer = new Dictionary<string, object> { ["added"] = true, ["station"] = plan.Station, ["module"] = Described(plan) };
            var addresses = Hardware.ModulesOf(device).Where(m => Same(Late.Str(m.Item, "Name"), plan.Name) && m.Slot == plan.Slot.ToString(CultureInfo.InvariantCulture)).SelectMany(m => Hardware.Addresses(m)).ToList();
            if (addresses.Count > 0) answer["addresses"] = addresses;
            else answer["addresses_note"] = "No I/O addresses yet: a distributed station gets them when it is assigned to an IO system.";
            answer["other_modules"] = "unchanged, with their addresses";
            if (plan.Gap != null) answer["gap"] = Gap(plan);
            if (safety != null) answer["safety"] = "This station has a safety side: " + safety + ". Its " + safeBefore.Count + " fail-safe values and all its I/O addresses were read before and after: nothing changed. " + Check;
            if (plan.ServerTo != null) answer["server_module"] = "moved from slot " + plan.Slot + " to " + plan.ServerTo + ". Tell the user: on the real station it has to be moved too.";
            answer["undo"] = "Delete the module in slot " + plan.Slot + (plan.ServerTo == null ? "" : " and move the server module from slot " + plan.ServerTo + " back to " + plan.Slot) + " in TIA Portal's device view.";
            answer["next"] = "The hardware has to be compiled in TIA Portal, and it reaches the PLC only when the user downloads it.";
            return answer;
        }

        /// <summary>For the review page: the station's modules by slot, as they are and with the new one.</summary>
        internal static (string before, string after) Preview(TiaSession session, Plan plan)
        {
            var device = Station(session.Project, plan.Station, exactly: true);
            var rows = Hardware.ModulesOf(device).Where(m => !m.IsRack).Select(m =>
            {
                var (number, firmware) = Hardware.OrderNumber(m.Item);
                return (slot: m.Slot ?? "", line: Line(m.Slot, Late.Str(m.Item, "Name"), Hardware.Text(m.Item, "TypeName"), number, firmware, string.Join(" ", Hardware.Addresses(m))));
            }).ToList();
            var type = plan.Type.Substring(Prefix.Length).Split('/');
            var at = rows.TakeWhile(r => !int.TryParse(r.slot.Split('.')[0], out var s) || (plan.ServerTo == null ? s <= plan.Slot : s < plan.Slot)).Count();
            var before = rows.Select(r => r.line).ToList();
            var after = rows.Select(r => plan.ServerTo != null && r.slot == plan.Slot.ToString(CultureInfo.InvariantCulture) ? "slot " + plan.ServerTo + r.line.Substring(("slot " + r.slot).Length) : r.line).ToList();
            after.Insert(at, Line(plan.Slot.ToString(CultureInfo.InvariantCulture), plan.Name, plan.What, type[0], type.Length > 1 ? type[1] : null, ""));
            if (plan.ServerTo != null) after.AddRange(new[] { "", "The server module moves from slot " + plan.Slot + " to " + plan.ServerTo + " to make room; no other module moves. If something is wrong afterwards, both are put back." });
            if (SafetySide(device, plan.Station) is string safety) after.AddRange(new[] { "", WillCompare(safety) });
            return (string.Join("\n", before), string.Join("\n", after));
        }

        /// <summary>From here on slots are not places in a row: 127 the bus adapter of an ET 200SP, 300 (V20).</summary>
        const int Special = 100;

        /// <summary>The slot of an ET 200SP's server module, by its order number. It closes the station; TIA Portal still takes a module behind it.</summary>
        static int? ServerSlot(List<Hardware.Module> modules, List<Plan> waiting) =>
            modules.Where(m => IsServer(Hardware.OrderNumber(m.Item).Item1)).Select(m => int.TryParse(m.Slot, out var s) ? (int?)s : null)
                .Concat(waiting.Where(p => IsServer(p.Type.Substring(Prefix.Length))).Select(p => (int?)p.Slot)).Where(s => s != null).Min() is int now
                // where the changes that wait will have moved it to
                ? waiting.Select(p => p.ServerTo).Where(s => s != null).Concat(new[] { (int?)now }).Max() : null;

        /// <summary>The one server module that is plugged; null when there is none, or more than one.</summary>
        static object ServerItem(List<Hardware.Module> modules)
        {
            var found = modules.Where(m => IsServer(Hardware.OrderNumber(m.Item).Item1)).ToList();
            return found.Count == 1 ? found[0].Item : null;
        }

        static bool CanMove(object rack, object item, int slot) => slot < Special && Late.Call(rack, "CanPlugMove", item, slot) is bool can && can;

        static bool IsServer(string number) => Key(number).StartsWith("6ES7193-6PA", StringComparison.Ordinal);
        static bool Behind(int slot, int? server) => slot < Special && slot > server;
        static string BehindServer(string station, int server, bool makesRoom) => "Nothing was added: the server module in slot " + server + " of '" + station +
            "' closes the station, so no module can go behind it. " + (makesRoom ? "Slot " + server + " itself is possible: the bridge then moves the server module one slot on." : "Ask the user to move the server module further along in TIA Portal's device view; then the slot in front of it is free.");
        static string Gap(Plan plan) => "In front of it these slots are empty: " + plan.Gap + ". TIA Portal does not compile the hardware with a gap in the rack: fill them, or use the first free slot. Tell the user.";

        static string Line(string slot, string name, string type, string number, string firmware, string addresses) =>
            ("slot " + slot + "  :  " + name + "  :  " + type + "  " + number + " " + firmware + (string.IsNullOrEmpty(addresses) ? "" : "  @ " + addresses)).TrimEnd();

        static Dictionary<string, object> Described(Plan plan)
        {
            var type = plan.Type.Substring(Prefix.Length).Split('/');
            return new Dictionary<string, object> { ["station"] = plan.Station, ["slot"] = plan.Slot, ["name"] = plan.Name, ["type"] = plan.What, ["order_number"] = type[0], ["firmware"] = type.Length > 1 ? type[1] : null };
        }

        internal static object Station(object project, string name, bool exactly = false, string done = "added")
        {
            if (string.IsNullOrWhiteSpace(name)) throw new UserError("'station' is required. tia_list_hardware lists the stations.");
            var all = Hardware.Devices(project).ToList();
            var found = exactly ? all.Where(d => Same(Late.Str(d.device, "Name"), name)).ToList() : Hardware.Choose(all, name);
            if (found.Count == 1) return found[0].device;
            throw new UserError(found.Count == 0 ? "Nothing was " + done + ": the project has no station '" + name + "' any more."
                : "Nothing was " + done + ": '" + name + "' fits " + found.Count + " stations: " + PlcOps.FirstTen(found.Select(d => "'" + Late.Str(d.device, "Name") + "'").ToList()) + ". Give the full name of one.");
        }

        internal const string Check = "Tell the user: compile in TIA Portal and check the collective F-signature there before downloading; the bridge cannot read it.";

        static string WillCompare(string safety) => "This station has a safety side: " + safety + ". When the module is added, the bridge reads the station's fail-safe values (F-addresses and F-parameters) and I/O addresses before and after, " +
            "and takes the module out again if one differs or cannot be read. " + Check;

        /// <summary>What is fail-safe in the station, null for a standard one. A station that does not say is refused.</summary>
        internal static string SafetySide(object device, string station, string done = "added")
        {
            try
            {
                foreach (var part in Hardware.ModulesOf(device).SelectMany(m => m.Parts))
                {
                    if (Safety.IsFModule(part)) return "'" + Late.Str(part, "Name") + "' in it is fail-safe";
                    if (Hardware.IsA(part, "CPU") && FCpu(part)) return "its CPU has a safety program";
                }
                return null;
            }
            catch (Exception e) when (!(e is LateBindingException))
            { throw new UserError("Nothing was " + done + ": the bridge does not change the station '" + station + "', because it could not read whether it is part of a safety program (" + Offline.PlainWords.Said(e) + "). Ask the user to do it in TIA Portal."); }
        }

        internal static List<string> Differences(Dictionary<string, string> before, Dictionary<string, string> now) =>
            before.Keys.Union(now.Keys).Where(k => !before.TryGetValue(k, out var a) || !now.TryGetValue(k, out var b) || a != b)
                .Select(k => k + " from " + (before.TryGetValue(k, out var a) ? a : "nothing") + " to " + (now.TryGetValue(k, out var b) ? b : "nothing")).ToList();

        /// <summary>
        /// Every attribute of the station's fail-safe items, and the Failsafe_ ones of its F-CPU, without <paramref name="added"/>. A value that cannot be read is an error, never left out:
        /// the caller must not take it for "unchanged" (V20, 62 F items: all 2,309 readable).
        /// </summary>
        internal static Dictionary<string, string> SafeValues(object device, object added)
        {
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            var inCpu = Hardware.ModulesOf(device).SelectMany(m => m.Parts).Where(p => Hardware.IsA(p, "CPU") && FCpu(p)).SelectMany(p => Parts(p)).ToList();
            foreach (var part in Late.Items(Late.Get(device, "DeviceItems")).SelectMany(i => Parts(i, added)))
            {
                var safe = Safety.IsFModule(part);
                if (!safe && !inCpu.Any(c => c.Equals(part))) continue;
                foreach (var name in Late.Items(Late.Call(part, "GetAttributeInfos")).Select(i => Late.Str(i, "Name")))
                {
                    if (!safe && !name.StartsWith("Failsafe_", StringComparison.Ordinal)) continue;
                    var key = "'" + Late.Str(part, "Name") + "' " + name;
                    while (found.ContainsKey(key)) key += " (another)";
                    found[key] = Convert.ToString(Late.Call(part, "GetAttribute", name), CultureInfo.InvariantCulture);
                }
            }
            return found;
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
            Late.Items(Late.Get(device, "DeviceItems")).Where(i => !Hardware.IsA(i, "CPU") && !Hardware.IsA(i, "HM") && Free(i).Count > 0).ToList();

        static List<int> Free(object rack) => Late.Items(Late.Call(rack, "GetPlugLocations")).Select(l => (int)Late.Get(l, "PositionNumber")).ToList();

        static bool Fits(object rack, string type, string name, int slot) => Late.Call(rack, "CanPlugNew", type, name, slot) is bool can && can;

        static IEnumerable<object> Parts(object item) => Parts(item, null);

        static IEnumerable<object> Parts(object item, object without)
        {
            if (item.Equals(without)) yield break;
            yield return item;
            foreach (var child in Late.Items(Late.Get(item, "DeviceItems")))
                foreach (var part in Parts(child, without)) yield return part;
        }

        static IEnumerable<string> AllNames(object device) => Late.Items(Late.Get(device, "DeviceItems")).SelectMany(i => Parts(i)).Select(i => Late.Str(i, "Name")).Where(n => n != null);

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

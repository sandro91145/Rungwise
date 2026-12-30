using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_set_port (backlog item 26, step 4): one setting of one PROFINET port, or its partner in the topology; names and values as tia_list_ports prints them.
    /// As seen on V20 and V21 (tools/HwProbe portset, 2026-12-30): TIA Portal refuses a speed the port cannot do, but there is no list to ask; a fixed speed can switch
    /// monitoring on, and it stays on; speed and monitoring change at the partner's port too; a port that is off, or has a partner, hides settings that come back later.
    /// All ports of the stations concerned are read before and after; when anything else changed, the old values are written back. Stations with a safety side are refused.
    /// </summary>
    internal static class PortSettings
    {
        internal sealed class Plan
        {
            public string Station, Port, Setting, Value;

            public string Json() => new JsonObject { ["station"] = Station, ["port"] = Port, ["setting"] = Setting, ["value"] = Value }.ToJsonString();

            public static Plan Read(string json)
            {
                var o = JsonNode.Parse(json).AsObject();
                return new Plan { Station = o["station"].GetValue<string>(), Port = o["port"].GetValue<string>(), Setting = o["setting"].GetValue<string>(), Value = o["value"].GetValue<string>() };
            }
        }

        const string Partner = "partner", None = "(none)";
        const string On = "PortActivation", Speed = "TransmissionRateAndDuplex", Auto = "TransmissionRateAutoNegotiation", Monitoring = "PortMonitoring", Topology = "EndOfTopologyDiscovery", Several = "AlternativePartnerPorts";

        /// <summary>What was tried in TIA Portal and came back. Cables, signal delay and alternative partners are not among them.</summary>
        static readonly string[] CanSet = { On, Speed, Monitoring, Topology, "EndOfDetectionOfAccessibleDevices", "EndOfSyncDomain" };

        /// <summary>The settings of one port as TIA Portal's own objects; one it does not have (now) is missing.</summary>
        sealed class State
        {
            public Ports.Port Port;
            public readonly Dictionary<string, object> Values = new Dictionary<string, object>(StringComparer.Ordinal);
            public List<string> Partners = new List<string>();
            public object this[string attribute] => Values.TryGetValue(attribute, out var v) ? v : null;
        }

        /// <summary>A plan that was checked, with the ports as they are.</summary>
        sealed class Checked
        {
            public Plan Plan;
            public string Attribute;                    // null: the partner
            public List<object> Devices = new List<object>();
            public List<State> Before;
            public State Target, Other;                 // Other: the partner to connect to or to take off
            public List<object> Wanted = new List<object>();
            public string Old, New;
        }

        public static object Set(TiaSession session, string station, string port, string setting, string value, bool review)
        {
            var plan = new Plan { Station = station, Port = (port ?? "").Trim(), Setting = (setting ?? "").Trim().ToLowerInvariant(), Value = (value ?? "").Trim() };
            var c = Check(session, plan, exactly: false);
            if (!review) return Write(session.Project, c);
            var staged = Staging.Staged(Stage(session, c));
            staged["change"] = new Dictionary<string, object> { [plan.Setting] = c.Old + " -> " + c.New };
            if (Notes(c) is var notes && notes.Count > 0) staged["notes"] = notes;
            return staged;
        }

        static Staging.Item Stage(TiaSession session, Checked c, bool byPerson = false) => Staging.Stage(session, null, "tia_set_port", Staging.Kinds.Port, c.Plan.Json(), i =>
        {
            i.ByPerson = byPerson;
            i.Targets = new List<string> { c.Plan.Station };
            i.Summary = Where(c.Target) + ": " + c.Plan.Setting + " " + c.Old + " -> " + c.New;
        });

        /// <summary>From the Ports tab: always as a change to review, also while Review first is off, so a person sees old and new value before it is applied.</summary>
        internal static Staging.Item Propose(TiaSession session, string station, string port, string setting, string value) =>
            Stage(session, Check(session, new Plan { Station = station, Port = port, Setting = setting, Value = value }, exactly: true), byPerson: true);

        /// <summary>The stations whose ports the change can touch, as far as the plan says.</summary>
        internal static IEnumerable<string> StationsOf(Plan plan)
        {
            yield return plan.Station;
            var cut = plan.Setting == Partner ? plan.Value.LastIndexOf(", ", StringComparison.Ordinal) : -1;
            if (cut > 0) yield return plan.Value.Substring(0, cut);
        }

        internal static bool Settable(string setting) => Ports.Settings.Any(s => s.name == setting && CanSet.Contains(s.attribute));

        /// <summary>The speeds TIA Portal knows, in the words of tia_list_ports, for a copper port without those of fibre; which of them the port can do is only known by trying.</summary>
        internal static List<string> Speeds(object service)
        {
            if (!(Value(service, Speed) is Enum now)) return new List<string>();
            var all = Enum.GetNames(now.GetType()).Where(n => n != "None");
            if (Text(Value(service, "MediumAttachmentType")) == "Copper") all = all.Where(n => !n.StartsWith("AUI", StringComparison.Ordinal) && !Ports.Speed(n).Contains("(fibre)"));
            return all.Select(Ports.Speed).Distinct().ToList();
        }

        internal static Dictionary<string, object> Apply(TiaSession session, Plan plan) => Write(session.Project, Check(session, plan, exactly: true));

        internal static (string before, string after) Preview(TiaSession session, Plan plan)
        {
            var c = Check(session, plan, exactly: true);
            string Page(string value) => "station  :  " + c.Target.Port.Station + "\nport  :  " + Name(c.Target.Port) + "\n" + plan.Setting + "  :  " + value;
            var notes = Notes(c);
            return (Page(c.Old), Page(c.New) + (notes.Count == 0 ? "" : "\n\n" + string.Join("\n", notes)));
        }

        // ---------------------------------------------------------------- the checks

        static Checked Check(TiaSession session, Plan plan, bool exactly)
        {
            var c = new Checked { Plan = plan };
            var known = Ports.Settings.Where(s => CanSet.Contains(s.attribute)).ToList();
            c.Attribute = known.FirstOrDefault(s => s.name == plan.Setting).attribute;
            if (c.Attribute == null && plan.Setting != Partner)
                throw Refused("'" + plan.Setting + "' is not a setting this tool changes. It changes: " + string.Join(", ", known.Select(s => s.name)) + ", " + Partner + ".");
            if (plan.Value.Length == 0) throw Refused("'value' is empty.");

            var project = session.Project;
            var device = Station(project, plan.Station, exactly, c);
            plan.Station = Late.Str(device, "Name");
            var here = Ports.Of(device);
            var target = One(here, plan.Station, plan.Port, "port");
            plan.Port = Name(target);

            Ports.Port wanted = null;
            if (c.Attribute == null && plan.Value != None)
            {
                // as tia_list_ports prints a partner: "ET_1, P1R (Port_1)"
                var cut = plan.Value.LastIndexOf(", ", StringComparison.Ordinal);
                if (cut <= 0) throw Refused("give the partner as '<station>, <port>', as tia_list_ports prints it, or '" + None + "'.");
                var its = Station(project, plan.Value.Substring(0, cut), exactly, c);
                var name = Late.Str(its, "Name");
                wanted = One(its.Equals(device) ? here : Ports.Of(its), name, plan.Value.Substring(cut + 2).Trim(), "value");
                plan.Value = name + ", " + Name(wanted);
            }
            // speed and monitoring change at the partner too, so its station is looked at as well
            foreach (var partner in target.Partners)
            {
                if (string.IsNullOrEmpty(partner.Station)) throw Refused("the station of its partner could not be read.");
                Station(project, partner.Station, true, c);
            }

            c.Before = c.Devices.SelectMany(Ports.Of).Select(Read).ToList();
            c.Target = c.Before.Single(s => s.Port.Path == target.Path);
            if (c.Attribute == null) ForPartner(c, wanted); else ForSetting(c);
            if (c.Old == c.New) throw Refused(Where(c.Target) + " has this setting already.");
            return c;
        }

        static void ForPartner(Checked c, Ports.Port wanted)
        {
            c.Old = c.Target.Partners.Count == 0 ? "none" : string.Join("; ", c.Target.Port.Partners.Select(p => p.Text));
            if (c.Target[Several] is true) throw Refused(Where(c.Target) + " may have alternative partners. Ask the user to change them in TIA Portal.");
            if (wanted == null)
            {
                c.New = "none";
                if (c.Target.Partners.Count > 1) throw Refused(Where(c.Target) + " has " + c.Target.Partners.Count + " partners. Ask the user to change them in TIA Portal.");
                if (c.Target.Partners.Count == 1)
                    c.Other = c.Before.FirstOrDefault(s => s.Port.Path == c.Target.Partners[0]) ?? throw Refused("the partner " + c.Old + " was not found again.");
                return;
            }
            c.Other = c.Before.Single(s => s.Port.Path == wanted.Path);
            c.New = c.Other.Port.Station + ", " + Name(c.Other.Port);
            if (c.Other == c.Target) throw Refused("a port cannot be its own partner.");
            if (c.Target.Partners.Contains(c.Other.Port.Path)) throw Refused(Where(c.Target) + " has this partner already.");
            if (c.Other[Several] is true) throw Refused(Where(c.Other) + " may have alternative partners. Ask the user to change them in TIA Portal.");
            foreach (var s in new[] { c.Target, c.Other })
                if (s.Partners.Count > 0) throw Refused(Where(s) + " has a partner already: " + s.Port.Partners[0].Text + ". Take it off first (setting='" + Partner + "', value='" + None + "').");
        }

        static void ForSetting(Checked c)
        {
            var old = c.Target[c.Attribute];
            if (old == null)
                throw Refused(Where(c.Target) + " has no setting '" + c.Plan.Setting + "'" + (c.Target[On] is false ? " while it is off" : c.Attribute == Topology && c.Target.Partners.Count > 0 ? " while it has a partner" : "") + ".");
            if (c.Attribute != Speed)
            {
                if (!(old is bool was)) throw Refused("the value of '" + c.Plan.Setting + "' could not be read.");
                if (!bool.TryParse(c.Plan.Value, out var on)) throw Refused("'" + c.Plan.Setting + "' is true or false.");
                c.Old = Word(was);
                c.New = Word(on);
                c.Wanted.Add(on);
                return;
            }
            var all = old.GetType().IsEnum ? Enum.GetValues(old.GetType()).Cast<object>().Where(v => v.ToString() != "None").ToList() : throw Refused("the speed could not be read.");
            // TIA Portal's own name, or the words of tia_list_ports; copper and others can share the words, so more than one can fit
            var own = all.Where(v => Same(v.ToString(), c.Plan.Value)).ToList();
            c.Wanted = own.Count > 0 ? own : all.Where(v => Same(Ports.Speed(v.ToString()), c.Plan.Value)).ToList();
            if (c.Wanted.Count == 0) throw Refused("'" + c.Plan.Value + "' is not a speed. Known: " + string.Join(", ", all.Select(v => Ports.Speed(v.ToString())).Distinct()) + ". TIA Portal takes only those the port can do.");
            c.Old = Ports.Speed(old.ToString());
            c.New = c.Wanted.Any(w => w.Equals(old)) ? c.Old : Ports.Speed(c.Wanted[0].ToString());
        }

        /// <summary>The station, with its safety side looked at; every station is read once.</summary>
        static object Station(object project, string name, bool exactly, Checked c)
        {
            var device = ModulePlug.Station(project, name, exactly, "changed");
            if (c.Devices.Any(d => d.Equals(device))) return device;
            var full = Late.Str(device, "Name");
            if (ModulePlug.SafetySide(device, full, "changed") is string safety) throw Refused("'" + full + "' has a safety side: " + safety + ". Ask the user to change it in TIA Portal.");
            c.Devices.Add(device);
            return device;
        }

        /// <summary>By the name tia_list_ports gives ("P1R (Port_1)"), a part of it (P1R, P1, Port_1), or with the interface in front ("X1 P1R").</summary>
        static Ports.Port One(List<Ports.Port> all, string station, string name, string argument)
        {
            if (all.Count == 0) throw Refused("'" + station + "' has no ports.");
            var fits = all.Where(p => Names(p).Any(n => Same(n, name) || p.Interface != null && Same(p.Interface + " " + n, name))).ToList();
            if (fits.Count == 1) return fits[0];
            throw Refused("'" + station + "' has " + (fits.Count == 0 ? "no" : "more than one") + " port '" + name + "'. Give '" + argument + "' with one of: " + string.Join(", ", all.Select(Name)) + ".");
        }

        static IEnumerable<string> Names(Ports.Port port)
        {
            yield return port.Name;
            var cut = port.Name.IndexOf(" (", StringComparison.Ordinal);
            var label = cut > 0 ? port.Name.Substring(0, cut) : port.Name;
            if (cut > 0) { yield return label; yield return port.Name.Substring(cut + 2).TrimEnd(')'); }
            if (label.EndsWith("R", StringComparison.Ordinal)) yield return label.Substring(0, label.Length - 1);
        }

        internal static string Name(Ports.Port port) => (port.Interface == null ? "" : port.Interface + " ") + port.Name;
        static string Where(State s) => "'" + s.Port.Station + "' " + Name(s.Port);

        static List<string> Notes(Checked c)
        {
            var notes = new List<string>();
            var partners = c.Before.Where(s => c.Target.Partners.Contains(s.Port.Path)).Select(Where).ToList();
            if (partners.Count > 0 && (c.Attribute == Speed || c.Attribute == Monitoring)) notes.Add("TIA Portal changes it at the partner " + string.Join(", ", partners) + " too.");
            if (c.Attribute == Speed && c.New != Ports.Speed("Automatic")) notes.Add("TIA Portal can switch monitoring on with a fixed speed.");
            if (c.Attribute == On && c.New == "false" && partners.Count > 0) notes.Add("It has a partner: compiling will warn that it is interconnected but disabled.");
            if (c.Attribute == null && c.New != "none" && new[] { c.Target, c.Other }.FirstOrDefault(s => s[On] is false) is State off) notes.Add(Where(off) + " is off: compiling will warn that it is interconnected but disabled.");
            return notes;
        }

        // ---------------------------------------------------------------- writing

        static Dictionary<string, object> Write(object project, Checked c)
        {
            var notes = Notes(c);
            var kept = NetworkSettings.KeepLine(new JsonObject
            {
                ["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), ["project"] = TiaSession.ProjectPath(project), ["station"] = c.Target.Port.Station,
                ["ports"] = new JsonArray(c.Before.Where(s => s == c.Target || s == c.Other || c.Target.Partners.Contains(s.Port.Path)).Select(s => (JsonNode)new JsonObject
                {
                    ["port"] = s.Port.Path, ["partners"] = new JsonArray(s.Port.Partners.Select(p => (JsonNode)p.Text).ToArray()),
                    ["settings"] = new JsonObject(s.Values.Select(v => new KeyValuePair<string, JsonNode>(v.Key, Text(v.Value)))),
                }).ToArray()),
            });
            string wrong = null;
            List<State> now = null;
            try
            {
                if (c.Attribute != null) Put(c);
                else if (c.New == "none") Late.Call(c.Target.Port.Service, "DisconnectFromPort", c.Other.Port.Service);
                else Late.Call(c.Target.Port.Service, "ConnectToPort", c.Other.Port.Service);
                now = Again(c);
                wrong = Wrong(c, now);
            }
            catch (Exception e) { wrong = "TIA Portal did not take it: " + Offline.PlainWords.Said(e); }
            if (wrong != null)
            {
                string left;
                try
                {
                    Back(c);
                    var differ = Differences(c, Again(c), meant: false);
                    left = differ.Count == 0 ? null : PlcOps.FirstTen(differ);
                }
                catch (Exception e) { left = Offline.PlainWords.Said(e); }
                if (left == null) throw NetworkSettings.PutBack("the port is as it was, because " + wrong + ".");
                foreach (var d in c.Devices) WhatChanged.Object(Late.Str(d, "Name"), true);
                throw new UserError(Where(c.Target) + " is not as it was: " + wrong + ", and not everything could be put back (" + left + "). Tell the user to close the project without saving, or to check it in TIA Portal.") { ProjectChecked = true };
            }

            var also = new List<string>();
            var touched = new HashSet<string>(StringComparer.Ordinal) { c.Target.Port.Station };
            for (var i = 0; i < c.Before.Count; i++)
                foreach (var (attribute, name) in Ports.Settings)
                {
                    object a = c.Before[i][attribute], b = now[i][attribute];
                    // hidden or shown again is no change; what was meant is said above
                    if (a == null || b == null || a.Equals(b) || c.Before[i] == c.Target && attribute == c.Attribute) continue;
                    also.Add(Where(c.Before[i]) + ": " + name + " " + Said(attribute, a) + " -> " + Said(attribute, b));
                    touched.Add(c.Before[i].Port.Station);
                }
            if (c.Attribute == null) touched.Add(c.Other.Port.Station);
            foreach (var station in touched) WhatChanged.Object(station, true);

            var answer = new Dictionary<string, object>
            {
                ["changed"] = true, ["station"] = c.Target.Port.Station, ["port"] = Name(c.Target.Port), ["change"] = new Dictionary<string, object> { [c.Plan.Setting] = c.Old + " -> " + c.New },
            };
            if (also.Count > 0) answer["changed_too"] = also;
            if (notes.Count > 0) answer["notes"] = notes;
            answer["other_ports"] = "unchanged (all ports of " + string.Join(", ", c.Devices.Select(d => "'" + Late.Str(d, "Name") + "'")) + " read before and after)";
            var monitoring = c.Attribute == Speed && c.Target[Monitoring] is bool was && now[c.Before.IndexOf(c.Target)][Monitoring] is bool isNow && was != isNow;
            answer["undo"] = "setting='" + c.Plan.Setting + "', value='" + (c.Attribute == null ? c.New == "none" ? c.Other.Port.Station + ", " + Name(c.Other.Port) : None : c.Attribute == Speed ? c.Target[Speed].ToString() : c.Old) + "'" +
                             (monitoring ? "; then setting='monitoring', value='" + Word((bool)c.Target[Monitoring]) + "'" : "") + ".";
            answer["old_values"] = kept;
            answer["next"] = "Compile the hardware in TIA Portal. It reaches the PLC only when the user downloads it.";
            return answer;
        }

        /// <summary>The first value TIA Portal takes: which speeds a port can do is only known by trying.</summary>
        static void Put(Checked c)
        {
            for (var i = 0; ; i++)
                try { Late.Call(c.Target.Port.Service, "SetAttribute", c.Attribute, c.Wanted[i]); return; }
                catch (Exception e) when (i + 1 < c.Wanted.Count && !(e is LateBindingException) && !(e is OperationCanceledException)) { Log.Info("Port speed " + c.Wanted[i] + " not taken: " + e.Message); }
        }

        static void Back(Checked c)
        {
            if (c.Attribute == null)
            {
                var connected = Read(Fresh(c.Target)).Partners.Contains(c.Other.Port.Path);
                if (connected && c.New != "none") Late.Call(c.Target.Port.Service, "DisconnectFromPort", c.Other.Port.Service);
                if (!connected && c.New == "none") Late.Call(c.Target.Port.Service, "ConnectToPort", c.Other.Port.Service);
            }
            // one setting can hide or change another (off hides all, the speed changes monitoring): the rest again, on/off and speed first
            for (var round = 0; round < 3; round++)
            {
                var left = false;
                foreach (var s in c.Before)
                    foreach (var (attribute, _) in Ports.Settings)
                    {
                        if (s[attribute] == null || s[attribute].Equals(Value(s.Port.Service, attribute))) continue;
                        left = true;
                        try { Late.Call(s.Port.Service, "SetAttribute", attribute, s[attribute]); }
                        catch (Exception e) when (!(e is LateBindingException) && !(e is OperationCanceledException)) { Log.Warn("Port put back: " + attribute + ": " + e.Message); }
                    }
                if (!left) return;
            }
        }

        static string Wrong(Checked c, List<State> now)
        {
            var target = now[c.Before.IndexOf(c.Target)];
            if (c.Attribute != null)
            {
                if (target[c.Attribute] == null || !c.Wanted.Any(w => w.Equals(target[c.Attribute]))) return "it reads back as " + Said(c.Attribute, target[c.Attribute]);
            }
            else if (target.Partners.Contains(c.Other.Port.Path) == (c.New == "none")) return c.New == "none" ? "it still has the partner" : "it does not have the partner";
            var others = Differences(c, now, meant: true);
            return others.Count == 0 ? null : "it changed something else: " + PlcOps.FirstTen(others);
        }

        /// <summary>What differs from before; with <paramref name="meant"/> without what this change brings with it.</summary>
        static List<string> Differences(Checked c, List<State> now, bool meant)
        {
            var found = new List<string>();
            for (var i = 0; i < c.Before.Count; i++)
            {
                State a = c.Before[i], b = now[i];
                bool target = a == c.Target, partner = a == c.Other || c.Target.Partners.Contains(a.Port.Path);
                if (!a.Partners.SequenceEqual(b.Partners) && !(meant && c.Attribute == null && (target || partner)))
                    found.Add(Where(a) + " partner from " + Listed(a) + " to " + Listed(b));
                foreach (var (attribute, name) in Ports.Settings)
                {
                    object x = a[attribute], y = b[attribute];
                    if (x == null ? y == null : x.Equals(y)) continue;
                    if (meant && target && attribute == c.Attribute) continue;
                    if (meant && (target || partner) && (c.Attribute == attribute && attribute != On || c.Attribute == Speed && (attribute == Monitoring || attribute == Auto))) continue;
                    // only hidden or shown again
                    if (meant && (x == null || y == null) && (c.Attribute == null ? target || partner : c.Attribute == On && target)) continue;
                    found.Add(Where(a) + " " + name + " from " + Said(attribute, x) + " to " + Said(attribute, y));
                }
            }
            return found;
        }

        static string Listed(State s) => s.Port.Partners.Count == 0 ? "none" : string.Join("; ", s.Port.Partners.Select(p => p.Text));

        // ---------------------------------------------------------------- reading

        static State Read(Ports.Port port)
        {
            var state = new State { Port = port, Partners = port.Partners.Select(p => p.Path).OrderBy(p => p, StringComparer.Ordinal).ToList() };
            foreach (var (attribute, _) in Ports.Settings)
                if (Value(port.Service, attribute) is object value) state.Values[attribute] = value;
            return state;
        }

        static List<State> Again(Checked c) => c.Before.Select(s => Read(Fresh(s))).ToList();

        /// <summary>The same port with the partners it has now.</summary>
        static Ports.Port Fresh(State s) => Ports.Again(s.Port);

        /// <summary>Null when the port does not have it (now); any other error is one: "not read" must not look like "not there".</summary>
        static object Value(object service, string attribute)
        {
            try { return Late.Call(service, "GetAttribute", attribute); }
            catch (Exception e)
            {
                for (var i = e; i != null; i = i.InnerException) if (i.GetType().Name == "EngineeringNotSupportedException") return null;
                throw;
            }
        }

        // ---------------------------------------------------------------- small things

        static string Said(string attribute, object value) => value == null ? "nothing" : attribute == Speed ? Ports.Speed(value.ToString()) : value is bool b ? Word(b) : Text(value);
        static string Word(bool on) => on ? "true" : "false";
        static string Text(object value) => Convert.ToString(value, CultureInfo.InvariantCulture);
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static UserError Refused(string why) => NetworkSettings.Refused(why);
    }
}

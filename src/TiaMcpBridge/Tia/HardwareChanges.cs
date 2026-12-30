using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_hardware_changes (backlog item 55): the hardware as it is now goes into a file, and later the project is compared with it: stations, modules,
    /// addresses, network, ports and cables. Reads only. The file holds plant data and goes nowhere but where the user names it.
    /// </summary>
    internal static class HardwareChanges
    {
        const string Kind = "Rungwise hardware";
        const int MostLines = 150, SameInMany = 4;

        // what the file holds: names and texts as tia_list_hardware and tia_list_ports say them
        internal sealed class Picture
        {
            public string What { get; set; }
            public int Format { get; set; } = 1;
            public string Project { get; set; }
            public string TiaVersion { get; set; }
            public string Saved { get; set; }
            public List<Station> Stations { get; set; } = new List<Station>();
        }

        internal sealed class Station
        {
            public string Name { get; set; }
            public string Group { get; set; }
            /// <summary>Why it could not be read; the rest is empty then.</summary>
            public string NotRead { get; set; }
            public List<Module> Modules { get; set; } = new List<Module>();
            public List<Port> Ports { get; set; } = new List<Port>();
            public List<LinkPort> IoLink { get; set; } = new List<LinkPort>();
        }

        internal sealed class Module
        {
            public string Slot { get; set; }
            public string Name { get; set; }
            public string Type { get; set; }
            public string Order { get; set; }
            public string Firmware { get; set; }
            /// <summary>TIA Portal's own identifier: tells two GSD files apart, and two types without an order number.</summary>
            public string Id { get; set; }
            /// <summary>Null: could not be read, which is not "standard".</summary>
            public bool? FailSafe { get; set; }
            public List<string> Addresses { get; set; } = new List<string>();
            public List<Dictionary<string, string>> Interfaces { get; set; } = new List<Dictionary<string, string>>();
        }

        internal sealed class Port
        {
            public string Name { get; set; }
            public Dictionary<string, string> Settings { get; set; } = new Dictionary<string, string>();
            public List<End> Partners { get; set; } = new List<End>();
        }

        /// <summary>One end of a cable.</summary>
        internal sealed class End
        {
            public string Station { get; set; }
            public string Port { get; set; }
        }

        internal sealed class LinkPort
        {
            public string Name { get; set; }
            public string SetTo { get; set; }
            public bool? FailSafe { get; set; }
            public List<string> Addresses { get; set; } = new List<string>();
        }

        // ---------------------------------------------------------------- the tool

        public static Dictionary<string, object> Answer(TiaSession session, string what, string file, bool overwrite, int? from, int? limit)
        {
            what = (what ?? "").Trim().ToLowerInvariant();
            if (what != "save" && what != "compare") throw new UserError("what must be save (keep the hardware as it is now in 'file') or compare (say what changed since 'file' was saved).");
            var project = session.Project;
            Picture old = null;
            if (what == "save") file = Viewer.IoList.CheckPath(file, overwrite, ".json");
            else old = Load(file);
            var before = JobProgress.Current;
            Picture now;
            try { now = Read(project, session.ProjectFile); }
            finally { JobProgress.Restore(before); }
            if (what == "save")
            {
                Viewer.IoList.SaveText(file, JsonSerializer.Serialize(now, new JsonSerializerOptions { WriteIndented = true }), overwrite);
                var saved = new Dictionary<string, object>
                {
                    ["file"] = file, ["project"] = now.Project, ["stations"] = now.Stations.Count, ["modules"] = now.Stations.Sum(s => s.Modules.Count), ["ports"] = now.Stations.Sum(s => s.Ports.Count),
                    ["note"] = "The hardware as the project has it now. Later what='compare' with this file says what changed. The file holds plant data: names, IP addresses and order numbers.",
                };
                if (NotRead(now) is List<string> missing && missing.Count > 0) saved["not_read"] = missing;
                return saved;
            }
            return Said(Compare(old, now), old, now, file, from, limit);
        }

        internal static Picture Load(string file)
        {
            file = (file ?? "").Trim().Trim('"');
            if (file.Length == 0) throw new UserError("'file' is missing: the .json file that what='save' wrote.");
            string text;
            try { text = File.ReadAllText(file); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                throw new UserError(file + " could not be read" + (e is FileNotFoundException || e is DirectoryNotFoundException ? ": there is no such file. Save the hardware first with what='save'." : " (" + Offline.PlainWords.Why(e) + ")."));
            }
            Picture picture = null;
            try { picture = JsonSerializer.Deserialize<Picture>(text); }
            catch (JsonException) { }
            if (picture == null || picture.What != Kind || picture.Stations == null) throw new UserError(file + " is not a file that what='save' wrote, or it was changed. Name the right one, or save the hardware again.");
            if (picture.Format > 1) throw new UserError(file + " was written by a newer Rungwise. Update Rungwise to compare with it.");
            return picture;
        }

        static List<string> NotRead(Picture p) => p.Stations.Where(s => s.NotRead != null).Select(s => s.Name + ": " + s.NotRead).ToList();

        // ---------------------------------------------------------------- reading

        internal static Picture Read(object project, string projectFile)
        {
            var extension = Path.GetExtension(projectFile ?? "").ToLowerInvariant();
            var picture = new Picture
            {
                What = Kind, Project = Late.Str(project, "Name"), Saved = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                TiaVersion = extension.StartsWith(".ap", StringComparison.Ordinal) ? "V" + extension.Substring(3).Replace('_', '.') : null,
            };
            var networks = OpennessRuntime.FindType(OpennessNames.NetworkInterface) != null;
            var portsOffered = OpennessRuntime.FindType(OpennessNames.NetworkPort) != null;
            var ends = new Dictionary<string, End>(StringComparer.Ordinal);                     // a port's path → what it is called here
            var cables = new List<(Port port, List<Ports.Partner> partners)>();
            foreach (var (device, group) in Hardware.Each(Hardware.Devices(project).ToList(), "Reading the hardware"))
            {
                var station = new Station { Name = Late.Str(device, "Name"), Group = group };
                var failed = new Dictionary<string, object>();
                Hardware.Guarded(failed, () =>
                {
                    foreach (var m in Hardware.ModulesOf(device))
                    {
                        var addresses = Hardware.Addresses(m);
                        var interfaces = new List<Dictionary<string, string>>();
                        if (networks)
                            foreach (var part in m.Parts)
                                if (Late.GetService(part, OpennessNames.NetworkInterface) is object net)
                                    interfaces.Add(Hardware.Interface(station.Name, part, net, out _, out _, out _).Where(x => x.Key != "station" && !Equals(x.Value, Hardware.NotAvailable) && x.Value != null)
                                                           .ToDictionary(x => x.Key, x => Convert.ToString(x.Value, CultureInfo.InvariantCulture)));
                        if (m.IsRack && addresses.Count == 0 && interfaces.Count == 0) continue;
                        var (order, firmware) = Hardware.OrderNumber(m.Item);
                        var row = new Module
                        {
                            Slot = m.Slot, Name = Late.Str(m.Item, "Name"), Type = Hardware.Text(m.Item, "TypeName"), Order = order, Firmware = firmware, Id = Late.Str(m.Item, "TypeIdentifier"),
                            Addresses = addresses, Interfaces = interfaces,
                        };
                        try { row.FailSafe = Hardware.IsFCpu(m.Item) || m.AnyFailSafe(); }
                        catch (Exception) { row.FailSafe = null; }
                        station.Modules.Add(row);
                    }
                    if (portsOffered)
                        foreach (var p in Ports.Of(device))
                        {
                            var port = new Port { Name = ((p.Interface ?? "") + " " + p.Name).Trim() };
                            foreach (var (name, value) in Ports.SettingsOf(p)) if (value != null) port.Settings[name] = value is bool on ? on ? "on" : "off" : Convert.ToString(value, CultureInfo.InvariantCulture);
                            station.Ports.Add(port);
                            ends[p.Path] = new End { Station = station.Name, Port = port.Name };
                            cables.Add((port, p.Partners));
                        }
                    foreach (var master in IoLink.Of(device).Masters)
                        station.IoLink.AddRange(master.Ports.Select(p => new LinkPort
                        {
                            Name = "slot " + master.Slot + ", IO-Link port " + (p.Number ?? "sub-slot " + (p.SubSlot ?? "?")), SetTo = p.Set, FailSafe = p.FailSafe, Addresses = p.Addresses.ToList(),
                        }));
                });
                if (failed.TryGetValue("not_read", out var why))
                    station = new Station { Name = station.Name, Group = group, NotRead = (string)why };       // half a station would look like modules taken out
                picture.Stations.Add(station);
            }
            foreach (var (port, partners) in cables)
                port.Partners = partners.Select(p => ends.TryGetValue(p.Path ?? "", out var end) ? end : new End { Station = p.Station, Port = p.Text }).ToList();
            if (picture.Stations.Count > 0 && picture.Stations.All(s => s.NotRead != null)) throw new UserError("The hardware could not be read. " + picture.Stations[0].NotRead);
            return picture;
        }

        // ---------------------------------------------------------------- comparing

        /// <summary>One change: the lower the kind the more important.</summary>
        internal sealed class Change
        {
            public int Kind;
            public string Station, Text;
            /// <summary>A fail-safe part is touched; null: TIA Portal did not say whether it is one.</summary>
            public bool? Safe = false;
        }

        internal static readonly string[] Kinds =
        {
            "stations gone", "stations new", "modules gone", "modules new", "modules replaced", "firmware", "I/O addresses", "network settings", "cables", "port settings", "modules moved", "names and groups",
        };
        const int StationGone = 0, StationNew = 1, ModuleGone = 2, ModuleNew = 3, Replaced = 4, NewFirmware = 5, IoAddress = 6, Network = 7, Cable = 8, PortSetting = 9, Moved = 10, Names = 11;

        static readonly (string key, string words)[] InterfaceWords =
        {
            ("ip", "IP address"), ("mask", "subnet mask"), ("router", "router"), ("ip_set_by", "IP address set by"), ("profinet_name", "PROFINET device name"), ("subnet", "subnet"), ("io_system", "IO system"),
            ("device_number", "device number"), ("controller_of", "controller of IO system"), ("address", "bus address"), ("type", "bus type"),
        };
        /// <summary>These come and go with a partner; the cable says it already.</summary>
        static readonly HashSet<string> OfTheCable = new HashSet<string>(StringComparer.Ordinal) { "medium", "cable", "cable_length", "signal_delay_by", "signal_delay_time" };

        internal static List<Change> Compare(Picture old, Picture now)
        {
            var changes = new List<Change>();
            var pairs = Pairs(old, now);
            var renamed = pairs.Where(p => p.was.Name != p.now.Name).ToDictionary(p => p.was, p => p.why);
            foreach (var s in old.Stations.Where(s => !pairs.Any(p => p.was == s)))
                changes.Add(new Change { Kind = StationGone, Station = s.Name, Safe = Safe(s.Modules), Text = "the station is gone: " + Summary(s) });
            foreach (var s in now.Stations.Where(s => !pairs.Any(p => p.now == s)))
                changes.Add(new Change { Kind = StationNew, Station = s.Name, Safe = Safe(s.Modules), Text = "the station is new: " + Summary(s) });
            foreach (var (was, s, _) in pairs)
            {
                void Add(int kind, string text, bool? safe = false) => changes.Add(new Change { Kind = kind, Station = s.Name, Text = text, Safe = safe });
                if (renamed.TryGetValue(was, out var why)) Add(Names, "the station was called '" + was.Name + "' before (recognized by the same " + why + ")", Safe(s.Modules));
                if (was.Group != s.Group) Add(Names, "group: " + Quoted(was.Group, "none") + " → " + Quoted(s.Group, "none"));
                if (was.NotRead != null || s.NotRead != null) continue;                             // said as not compared
                Modules(was, s, Add);
                PortsOf(was, s, old.TiaVersion == now.TiaVersion, Add);
                foreach (var (a, b) in Match(was.IoLink, s.IoLink, p => p.Name))
                {
                    if (a == null || b == null) { Add(PortSetting, (a ?? b).Name + (a == null ? ": new, " : ": gone, was ") + "set to " + (a ?? b).SetTo, (a ?? b).FailSafe); continue; }
                    var safe = Either(a.FailSafe, b.FailSafe);
                    if (a.SetTo != b.SetTo) Add(PortSetting, a.Name + ": set to " + a.SetTo + " → " + b.SetTo, safe);
                    if (!a.Addresses.SequenceEqual(b.Addresses)) Add(IoAddress, a.Name + ": " + Listed(a.Addresses) + " → " + Listed(b.Addresses), safe);
                }
            }
            Cables(old, now, pairs, changes);
            return Together(changes).OrderBy(c => c.Safe == false ? 1 : 0).ThenBy(c => c.Kind).ToList();
        }

        /// <summary>Which station is which: by name, then a renamed one by at least two other signs, and only when no other fits as well.</summary>
        static List<(Station was, Station now, string why)> Pairs(Picture old, Picture now)
        {
            var pairs = Match(old.Stations, now.Stations, s => s.Name).Where(p => p.was != null && p.now != null).Select(p => (p.was, p.now, why: (string)null)).ToList();
            var gone = old.Stations.Where(s => !pairs.Any(p => p.was == s)).ToList();
            var fresh = now.Stations.Where(s => !pairs.Any(p => p.now == s)).ToList();
            var candidates = gone.SelectMany(a => fresh.Select(b => (a, b, signs: Signs(a).Where(x => Signs(b).Any(y => y.sign == x.sign && y.value == x.value)).Select(x => x.sign).ToList()))).Where(c => c.signs.Count >= 2).ToList();
            foreach (var c in candidates)
                if (!candidates.Any(o => (o.a == c.a) != (o.b == c.b) && o.signs.Count >= c.signs.Count)) pairs.Add((c.a, c.b, string.Join(", ", c.signs)));
            return pairs;
        }

        static List<(string sign, string value)> Signs(Station s)
        {
            var signs = new List<(string, string)>();
            var nets = s.Modules.SelectMany(m => m.Interfaces).ToList();
            void Add(string sign, string value) { if (!string.IsNullOrEmpty(value)) signs.Add((sign, value)); }
            string Of(string key) => string.Join("|", nets.Where(n => n.ContainsKey(key)).Select(n => n[key]));
            Add("IP address", Of("ip").Replace("0.0.0.0", "").Trim('|'));
            Add("PROFINET device name", Of("profinet_name"));
            if (Of("device_number").Length > 0) Add("device number", Of("io_system") + "|" + Of("device_number"));
            Add("I/O addresses", string.Join("|", s.Modules.SelectMany(m => m.Addresses)));
            if (s.Modules.Count > 1) Add("modules", string.Join("|", s.Modules.Select(m => m.Slot + "=" + (m.Order ?? m.Id ?? m.Type))));
            return signs;
        }

        /// <summary>Pairs by a key; several with the same key in their order.</summary>
        static List<(T was, T now)> Match<T>(List<T> was, List<T> now, Func<T, string> key) where T : class
        {
            var free = now.ToList();
            var pairs = new List<(T, T)>();
            foreach (var a in was)
            {
                var b = free.FirstOrDefault(x => string.Equals(key(x), key(a), StringComparison.OrdinalIgnoreCase));
                if (b != null) free.Remove(b);
                pairs.Add((a, b));
            }
            pairs.AddRange(free.Select(b => ((T)null, b)));
            return pairs;
        }

        static void Modules(Station was, Station now, Action<int, string, bool?> add)
        {
            var before = was.Modules.ToList();
            var after = now.Modules.ToList();
            var pairs = new List<(Module a, Module b)>();
            void Take(Func<Module, Module, bool> same)
            {
                foreach (var a in before.ToList())
                {
                    var b = after.FirstOrDefault(x => same(a, x));
                    if (b == null) continue;
                    before.Remove(a); after.Remove(b);
                    pairs.Add((a, b));
                }
            }
            bool Slot(Module a, Module b) => a.Slot == b.Slot;
            bool Part(Module a, Module b) => Article(a) == Article(b);
            Take((a, b) => Slot(a, b) && a.Name == b.Name && Part(a, b));
            Take((a, b) => a.Name == b.Name && Part(a, b));                                          // moved, its name with it
            Take((a, b) => Slot(a, b) && Part(a, b));
            Take((a, b) => Slot(a, b) && a.Name == b.Name);
            Take(Slot);
            foreach (var m in before) add(ModuleGone, Place(m) + " is gone: " + Words(m), m.FailSafe);
            foreach (var m in after) add(ModuleNew, Place(m) + " is new: " + Words(m), m.FailSafe);
            foreach (var (a, b) in pairs)
            {
                var safe = Either(a.FailSafe, b.FailSafe);
                var replaced = !Part(a, b);
                if (replaced) add(Replaced, Place(b) + " is another module: " + Words(a, false) + " → " + Words(b, false), safe);
                else if (a.Firmware != b.Firmware) add(NewFirmware, Place(b) + ": firmware " + (a.Firmware ?? "not known") + " → " + (b.Firmware ?? "not known"), safe);
                else if (a.Id != b.Id && a.Order != null && (a.Id ?? "").StartsWith("GSD", StringComparison.OrdinalIgnoreCase)) add(NewFirmware, Place(b) + ": other GSD file or entry: " + a.Id + " → " + b.Id, safe);
                if (a.FailSafe != b.FailSafe && !replaced) add(Replaced, Place(b) + ": " + SafeWord(a.FailSafe) + " → " + SafeWord(b.FailSafe), true);
                if (a.Slot != b.Slot) add(Moved, "'" + b.Name + "' moved from slot " + a.Slot + " to slot " + b.Slot, safe);
                // a head module bears the station's name: said once, at the station
                if (a.Name != b.Name && !(a.Name == was.Name && b.Name == now.Name)) add(Names, "slot " + b.Slot + ": name '" + a.Name + "' → '" + b.Name + "'", safe);
                if (!a.Addresses.SequenceEqual(b.Addresses)) add(IoAddress, Place(b) + ": I/O addresses " + Listed(a.Addresses) + " → " + Listed(b.Addresses), safe);
                foreach (var (x, y) in Match(a.Interfaces, b.Interfaces, i => i.TryGetValue("interface", out var n) ? n : ""))
                {
                    if (x == null || y == null) { add(Network, Place(b) + ": interface " + Value(x ?? y, "interface") + (x == null ? " is new" : " is gone"), safe); continue; }
                    foreach (var (key, words) in InterfaceWords)
                        if (Value(x, key) != Value(y, key))
                            add(Network, (a.Interfaces.Count > 1 || now.Modules.Count(m => m.Interfaces.Count > 0) > 1 ? Place(b) + ", " : "") + "interface " + Value(y, "interface") + ": " + words + " " + Value(x, key) + " → " + Value(y, key), false);
                }
            }
        }

        static void PortsOf(Station was, Station now, bool sameVersion, Action<int, string, bool?> add)
        {
            // a port that came or went belongs to a module that did, which is said there
            foreach (var (a, b) in Match(was.Ports, now.Ports, p => p.Name).Where(p => p.was != null && p.now != null))
                foreach (var key in Ports.Settings.Select(s => s.name))
                {
                    var had = a.Settings.TryGetValue(key, out var x);
                    var has = b.Settings.TryGetValue(key, out var y);
                    if (x == y || had != has && (!sameVersion || OfTheCable.Contains(key))) continue;
                    add(PortSetting, "port " + b.Name + ": " + (key == "on" ? "" : key.Replace('_', ' ') + " ") + (x ?? "not offered") + " → " + (y ?? "not offered"), false);
                }
        }

        static void Cables(Picture old, Picture now, List<(Station was, Station now, string why)> pairs, List<Change> changes)
        {
            var names = pairs.GroupBy(p => p.was.Name).ToDictionary(g => g.Key, g => g.First().now.Name);
            // of a station that is new, gone or not read there is nothing to compare; its cables belong to its own line
            var both = new HashSet<string>(pairs.Where(p => p.was.NotRead == null && p.now.NotRead == null).Select(p => p.now.Name));
            HashSet<string> Of(Picture p, bool translate)
            {
                string Name(string s) => translate && s != null && names.TryGetValue(s, out var n) ? n : translate ? "\u0001" + s : s;
                var found = new HashSet<string>(StringComparer.Ordinal);
                foreach (var s in p.Stations)
                    foreach (var port in s.Ports)
                        foreach (var end in port.Partners)
                        {
                            string from = Name(s.Name), to = Name(end.Station);
                            if (!both.Contains(from) || !both.Contains(to)) continue;
                            var ends = new[] { from + "\n" + port.Name, to + "\n" + end.Port }.OrderBy(x => x, StringComparer.Ordinal).ToArray();
                            found.Add(ends[0] + "\t" + ends[1]);
                        }
                return found;
            }
            var before = Of(old, true);
            var after = Of(now, false);
            var gone = before.Except(after).ToList();
            var fresh = after.Except(before).ToList();
            string Say(string end) => end.Replace("\n", " ");
            foreach (var cable in gone.ToList())
            {
                // one end stayed: the cable went to another port
                var at = cable.Split('\t');
                var moved = fresh.Where(f => f.Split('\t').Intersect(at).Any()).ToList();
                if (moved.Count != 1 || gone.Count(g => g.Split('\t').Intersect(moved[0].Split('\t')).Any()) != 1) continue;
                var stayed = moved[0].Split('\t').Intersect(at).First();
                gone.Remove(cable); fresh.Remove(moved[0]);
                changes.Add(new Change { Kind = Cable, Station = stayed.Split('\n')[0], Text = "port " + stayed.Split('\n')[1] + " was connected to " + Say(at.First(x => x != stayed)) + ", now to " + Say(moved[0].Split('\t').First(x => x != stayed)) });
            }
            foreach (var (list, words) in new[] { (gone, "no longer connected to "), (fresh, "now connected to ") })
                foreach (var at in list.Select(c => c.Split('\t')))
                    changes.Add(new Change { Kind = Cable, Station = at[0].Split('\n')[0], Text = "port " + at[0].Split('\n')[1] + " is " + words + Say(at[1]) });
        }

        /// <summary>The same change in many stations (an IO system renamed) is one line.</summary>
        static IEnumerable<Change> Together(List<Change> changes) => changes.GroupBy(c => c.Kind + "\n" + c.Text + "\n" + c.Safe).SelectMany(g =>
        {
            var stations = g.Select(c => c.Station).Distinct().ToList();
            if (stations.Count < SameInMany) return g.AsEnumerable();
            return new[] { new Change { Kind = g.First().Kind, Safe = g.First().Safe, Station = stations.Count + " stations (" + string.Join(", ", stations) + ")", Text = g.First().Text } };
        });

        // ---------------------------------------------------------------- words

        internal static string Line(Change c) => (c.Safe == true ? "FAIL-SAFE: " : c.Safe == null ? "(fail-safe or not could not be read) " : "") + c.Station + ": " + c.Text;

        internal static Dictionary<string, object> Said(List<Change> changes, Picture old, Picture now, string file, int? from, int? limit)
        {
            var same = string.Equals(old.Project, now.Project, StringComparison.OrdinalIgnoreCase);
            if (!same && old.Stations.Count > 0)
            {
                var again = old.Stations.Count(s => now.Stations.Any(n => string.Equals(n.Name, s.Name, StringComparison.OrdinalIgnoreCase)));
                if (again * 2 < old.Stations.Count)
                    throw new UserError("This file is from another project: it was saved from '" + old.Project + "', the open one is '" + now.Project + "', and only " + again + " of its " + old.Stations.Count +
                                        " stations are in it. Name the file saved from this project, or open the other project.");
            }
            var first = Hardware.First(from);
            var shown = changes.Skip(first).Take(limit ?? MostLines).ToList();
            var answer = new Dictionary<string, object>
            {
                ["file"] = file, ["saved"] = old.Saved, ["project"] = now.Project,
                ["result"] = changes.Count == 0 ? "Nothing changed in what is compared." : changes.Count + (changes.Count == 1 ? " change" : " changes") + " since " + old.Saved + ": " +
                             string.Join(", ", changes.GroupBy(c => c.Kind).OrderBy(g => g.Key).Select(g => Kinds[g.Key] + " " + g.Count())) + (changes.Any(c => c.Safe != false) ? "; " + changes.Count(c => c.Safe != false) + " on fail-safe parts, listed first" : "") + ".",
            };
            if (!same) answer["other_project"] = "The file was saved from '" + old.Project + "', the open project is '" + now.Project + "': right for a copy or a renamed project, else name another file.";
            if (old.TiaVersion != null && now.TiaVersion != null && old.TiaVersion != now.TiaVersion) answer["other_version"] = "Saved in " + old.TiaVersion + ", compared in " + now.TiaVersion + ": port settings only one of them offers are left out.";
            var unread = old.Stations.Where(s => s.NotRead != null).Select(s => s.Name + ": could not be read when the file was saved").Concat(now.Stations.Where(s => s.NotRead != null).Select(s => s.Name + ": " + s.NotRead)).ToList();
            if (unread.Count > 0) answer["not_compared"] = unread;
            if (changes.Count > 0) answer["changes"] = shown.Select(Line).ToList();
            if (changes.Count > 0) Hardware.LeftOut(answer, "changes", first, shown.Count, changes.Count);
            if (answer.TryGetValue("left_out", out var text)) answer["left_out"] = ((string)text).Replace(", or name one station", "");
            answer["note"] = "Compared: stations, modules, order numbers, firmware, I/O addresses, network settings, ports, cables of the topology, IO-Link ports. Not compared: the parameters of the modules, F-addresses, the program, and what is really plugged in.";
            return answer;
        }

        static string Article(Module m) => m.Order ?? m.Id ?? m.Type ?? "";
        static string Value(Dictionary<string, string> of, string key) => of.TryGetValue(key, out var v) ? v : "none";
        static string Quoted(string name, string none) => name == null ? none : "'" + name + "'";
        static string Listed(List<string> addresses) => addresses.Count == 0 ? "none" : string.Join(" ", addresses);
        static string Place(Module m) => "slot " + (m.Slot ?? "?") + " '" + m.Name + "'";
        static string SafeWord(bool? safe) => safe == true ? "fail-safe" : safe == false ? "not fail-safe" : "fail-safe or not could not be read";
        static bool? Either(bool? a, bool? b) => a == true || b == true ? true : a == null || b == null ? (bool?)null : false;
        static bool? Safe(List<Module> modules) => modules.Aggregate((bool?)false, (s, m) => Either(s, m.FailSafe));

        static string Words(Module m, bool addresses = true) =>
            string.Join(", ", new[] { m.Type, m.Order, m.Firmware, addresses && m.Addresses.Count > 0 ? Listed(m.Addresses) : null }.Where(x => !string.IsNullOrEmpty(x)).DefaultIfEmpty(m.Id ?? "type not known"));

        static string Summary(Station s)
        {
            if (s.NotRead != null) return "it could not be read";
            var head = s.Modules.FirstOrDefault(m => m.Interfaces.Count > 0) ?? s.Modules.FirstOrDefault();
            var ip = s.Modules.SelectMany(m => m.Interfaces).Select(i => i.TryGetValue("ip", out var x) ? x : null).FirstOrDefault(x => x != null);
            var ends = s.Ports.SelectMany(p => p.Partners.Select(e => p.Name + " to " + e.Station + " " + e.Port)).ToList();
            return (head == null ? "without modules" : Words(head, false) + ", " + s.Modules.Count + (s.Modules.Count == 1 ? " module" : " modules")) + (ip == null ? "" : ", IP address " + ip) + (ends.Count == 0 ? "" : "; cables: " + string.Join(", ", ends));
        }
    }
}

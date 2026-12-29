using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// The bridge never changes the safety program: fail-safe blocks (F_LAD, F_FBD, F_STL, F_DB, F_CALL and the F library
    /// languages) and the blocks an F-runtime group names (its F-OB, the main safety block and its instance DB, the info DB,
    /// pre- and post-processing), which the safety program generates or calls. Changing them needs the safety password,
    /// changes the collective signature and is acceptance-relevant: a person does it in TIA Portal. Reading stays allowed.
    /// </summary>
    internal static class Safety
    {
        /// <summary>What every answer about a block under System blocks says, online and offline, in the same words (reviewer, 2026-12-21).</summary>
        internal const string SystemBlocks = "The blocks under System blocks (the F-I/O DBs, the instance DBs of F-instructions such as ACK_GL or F_TON, " +
                                             "the safety compiler's blocks) are made by TIA Portal itself";

        /// <summary>TIA Portal V20's fail-safe programming languages (Siemens.Engineering.SW.Blocks.ProgrammingLanguage).</summary>
        static readonly string[] FLanguages = { "F_STL", "F_LAD", "F_FBD", "F_DB", "F_LAD_LIB", "F_FBD_LIB", "F_CALL" };

        public static bool IsFLanguage(string language) =>
            language != null && FLanguages.Contains(language.Trim(), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Blocks the F-runtime groups of this PLC name, by block name (empty without a safety program). Fails closed: when
        /// the groups cannot be read but the PLC has F blocks, nothing can be told apart, so this refuses.
        /// </summary>
        public static Dictionary<string, string> RuntimeGroupBlocks(PlcRef plc) =>
            CallMemo.Get("runtime groups|" + plc?.Label, () => RuntimeGroupBlocksNow(plc));

        static Dictionary<string, string> RuntimeGroupBlocksNow(PlcRef plc)
        {
            var blocks = ReadGroups(plc, out _, out var problem);
            if (problem != null && HasFBlocks(plc))
                throw new UserError("Nothing was changed: " + plc.Label + " has a safety program, but its F-runtime groups could not be read (" +
                                    problem + "), so the bridge cannot tell which blocks belong to it. Ask the user to make this change in " +
                                    "TIA Portal, or check the connection with tia_status and try again.");
            return blocks;
        }

        /// <summary>
        /// Whether the PLC has a safety program: an F-runtime group, or (when the groups cannot be read) an F block.
        /// A PLC without the safety administration (a standard CPU) has none.
        /// </summary>
        public static bool HasSafetyProgram(PlcRef plc)
        {
            var groups = ReadGroups(plc, out var admin, out var problem);
            if (groups.Count > 0) return true;
            return problem != null && HasFBlocks(plc);
        }

        /// <summary>Whether a block of this PLC can belong to a safety program. Without the safety administration (a standard CPU) none can, and no block is asked.</summary>
        internal static bool MayHaveSafetyBlocks(PlcRef plc)
        {
            var groups = ReadGroups(plc, out var admin, out var problem);
            return groups.Count > 0 || ((admin != null || problem != null) && HasFBlocks(plc));
        }

        static Dictionary<string, string> ReadGroups(PlcRef plc, out object admin, out string problem)
        {
            var blocks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            admin = null;
            problem = null;
            // fails closed: without the type (e.g. V21's Siemens.Engineering.Safety.dll not loaded) GetService gives null, which
            // would read as "no safety program"
            if (Phases.Timed("safety: type lookup", () => OpennessRuntime.FindType(OpennessNames.SafetyAdministration)) == null)
            {
                problem = "the part of " + (OpennessRuntime.Loaded?.Label ?? "the loaded Openness API") + " that shows the safety program is missing: " +
                          OpennessNames.SafetyAdministration;
                return blocks;
            }
            foreach (var provider in new[] { plc?.Software, plc?.DeviceItem })
            {
                try { admin = Phases.Timed("safety: administration service", () => Late.GetService(provider, OpennessNames.SafetyAdministration)); }
                catch (Exception e) { problem = "TIA Portal did not show the safety administration: " + Inner(e).Message; Log.Warn("Safety administration not readable: " + Inner(e).Message); }
                if (admin != null) { problem = null; break; }
            }
            if (admin == null) return blocks;
            List<object> groups;
            var service = admin;
            try { groups = Phases.Timed("safety: runtime groups", () => Late.Items(Late.Get(service, "RuntimeGroups"))); }
            catch (Exception e)
            {
                problem = "F-runtime groups: " + Inner(e).Message;
                Log.Warn("F-runtime groups not readable: " + Inner(e).Message);
                return blocks;
            }
            foreach (var group in groups)
            {
                var groupName = Late.Str(group, "Name");
                foreach (var (property, role) in new[]
                {
                    ("FOBName", "F-OB"), ("MainSafetyBlockName", "main safety block"), ("MainSafetyBlockIDbName", "instance DB of the main safety block"),
                    ("InfoDbName", "F-runtime group information DB"), ("PreProcessingName", "pre-processing block"), ("PostProcessingName", "post-processing block"),
                })
                {
                    if (!Late.Has(group, property)) continue;   // not in this version
                    string name;
                    try { name = Phases.Timed("safety: group block names", () => Late.Get(group, property) as string); }
                    catch (Exception e)
                    {
                        // fails closed (reviewer, 2026-12-07): unread, this block (e.g. the F-OB) would pass for a standard one
                        problem = "TIA Portal did not name the " + role + " of " + (string.IsNullOrEmpty(groupName) ? "an F-runtime group" : "'" + groupName + "'") + ": " + Inner(e).Message;
                        Log.Warn("F-runtime group block name not readable: " + problem);
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(name)) blocks[name.Trim()] = role + " of " + (string.IsNullOrEmpty(groupName) ? "an F-runtime group" : "'" + groupName + "'");
                }
            }
            return blocks;
        }

        static Exception Inner(Exception e)
        {
            while (e is System.Reflection.TargetInvocationException && e.InnerException != null) e = e.InnerException;
            return e;
        }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Tuple<DateTime, bool>> FBlocksSeen =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, Tuple<DateTime, bool>>();

        /// <summary>Whether any program block is in an F language (all blocks are read: only when the groups cannot be read).</summary>
        static bool HasFBlocks(PlcRef plc)
        {
            var software = plc?.Software;
            if (software == null) return false;
            lock (FBlocksSeen)
                if (FBlocksSeen.TryGetValue(software, out var seen) && DateTime.UtcNow - seen.Item1 < CacheTime) return seen.Item2;
            bool any;
            try { any = Walk(Late.Get(software, "BlockGroup")).Any(b => IsFLanguage(Late.Get(b, "ProgrammingLanguage")?.ToString())); }
            catch (Exception e) { Log.Warn("Blocks not readable for the safety check: " + Inner(e).Message); any = true; }   // fail closed
            lock (FBlocksSeen)
            {
                FBlocksSeen.Remove(software);
                FBlocksSeen.Add(software, Tuple.Create(DateTime.UtcNow, any));
            }
            return any;
        }

        /// <summary>
        /// Refuses a tag at an I/O address when the PLC has a safety program but its fail-safe I/O is not known (reading the
        /// hardware failed, or no F module was found): the guard fails closed. Null ranges = the hardware could not be read.
        /// </summary>
        public static void RefuseUncheckedIo(PlcRef plc, List<FRange> ranges, string tag, string address)
        {
            if (ranges != null && ranges.Count > 0) return;
            if (!HasSafetyProgram(plc)) return;
            throw new UserError(UncheckedIo(plc, ranges) + " Nothing was changed: " + (tag != null ? "tag '" + tag + "'" : "a tag") +
                                (address != null ? " at " + address : "") + " could be on it. Ask the user to make this change in TIA Portal.");
        }

        /// <summary>Why the fail-safe I/O of a PLC with a safety program is not known.</summary>
        public static string UncheckedIo(PlcRef plc, List<FRange> ranges) =>
            plc.Label + " has a safety program, but its fail-safe I/O could not be checked (" +
            (ranges == null ? "reading the hardware failed" : "no fail-safe module was found in the hardware") + "), so the bridge " +
            "treats every %I/%Q address as possibly fail-safe.";

        /// <summary>Why this block belongs to the safety program, or null.</summary>
        public static string Why(PlcRef plc, object item, Dictionary<string, string> groupBlocks = null)
        {
            if (item == null) return null;
            var name = Late.Str(item, "Name");
            string language;
            try { language = Late.Has(item, "ProgrammingLanguage") ? Late.Get(item, "ProgrammingLanguage")?.ToString() : null; }
            catch (Exception e) { throw new UserError(Unchecked(name, "its programming language could not be read: " + Inner(e).Message)); }
            if (IsFLanguage(language)) return "a fail-safe block (" + language + ")";
            groupBlocks = groupBlocks ?? RuntimeGroupBlocks(plc);
            return name != null && groupBlocks.TryGetValue(name, out var role) ? "the " + role : null;
        }

        /// <summary>The block's part in an F-runtime group ("F-OB of 'RTG1'"), or null. For answers that only read: never throws.</summary>
        internal static string RoleOf(PlcRef plc, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            try { return RuntimeGroupBlocks(plc).TryGetValue(name.Trim(), out var role) ? role : null; }
            catch (Exception e) { Log.Warn("The F-runtime groups could not be read for an answer about " + name + ": " + Inner(e).Message); return null; }
        }

        /// <summary>
        /// What a read answer says about a block of the safety program, or null (reviewer, 2026-12-14: say it plainly; until then
        /// only the language "F_FBD" told it, and the hint even offered tia_edit_networks). The guards of the write tools do not use this.
        /// </summary>
        internal static string ReadNote(PlcRef plc, object item)
        {
            var name = Late.Str(item, "Name");
            string language = null;
            try { language = Late.Has(item, "ProgrammingLanguage") ? Late.Get(item, "ProgrammingLanguage")?.ToString() : null; } catch { /* only an answer */ }
            var role = RoleOf(plc, name);
            if (role == null && !IsFLanguage(language)) return null;
            var caller = role != null && role.StartsWith("main safety block of ", StringComparison.Ordinal)
                ? RuntimeGroupBlocks(plc).Where(b => b.Value == "F-OB of " + role.Substring("main safety block of ".Length)).Select(b => b.Key).FirstOrDefault() : null;
            return "a fail-safe block of the safety program" + (role != null ? ": the " + role : "") +
                   (caller != null ? ", called by its F-OB '" + caller + "'" : "") +
                   ". The bridge only reads it and never changes it; a person changes it in TIA Portal with the safety password.";
        }

        /// <summary>The F-OB, the information DB and the main safety block's instance DB. The main safety block, pre- and post-processing are the user's.</summary>
        static bool MadeByTiaPortal(string role) =>
            role.Replace("name of the ", "") is string r &&
            (r.StartsWith("F-OB of ", StringComparison.Ordinal) || r.StartsWith("F-runtime group information DB of ", StringComparison.Ordinal) || r.StartsWith("instance DB of ", StringComparison.Ordinal));

        /// <summary>
        /// Why a block that TIA Portal makes itself for the safety program cannot be read, or null. Seen on V20 (2026-12-14): the
        /// F-OB is know-how protected by TIA Portal, so "someone has to remove the protection" was wrong advice, and the
        /// information DB is not among the program blocks at all.
        /// </summary>
        internal static string GeneratedUnreadable(PlcRef plc, string name)
        {
            var role = RoleOf(plc, name);
            return role == null || !MadeByTiaPortal(role) ? null
                : "'" + name.Trim() + "' is the " + role + ". TIA Portal makes or protects this block itself for the safety program, so the bridge " +
                  "cannot read it. Look at it in TIA Portal; the main safety block and the blocks it calls can be read here.";
        }

        /// <summary>A guard that could not read what it needs refuses (reviewer, 2026-12-07): never "probably not a safety block".</summary>
        static string Unchecked(string name, string why) =>
            "Nothing was changed: the bridge could not check whether '" + name + "' belongs to the safety program (" + why + "). Ask the user " +
            "to make this change in TIA Portal, or check the connection with tia_status and try again.";

        public static string Refusal(string name, string why, string what) =>
            "Nothing was changed: '" + name + "' is " + why + " of the safety program. The bridge never " + what + " safety blocks: " +
            "that needs the safety password, changes the collective signature and has to be accepted again. Ask the user to make " +
            "this change in TIA Portal." + (MadeByTiaPortal(why.StartsWith("the ", StringComparison.Ordinal) ? why.Substring(4) : why) ? "" : " Reading it stays possible.");

        /// <summary>
        /// Refuses when the block or PLC data type of this name exists and belongs to the safety program, or when an F-runtime
        /// group names it (the info DB and the main safety block's I-DB are system blocks, not found among the program blocks).
        /// </summary>
        public static void RefuseExisting(PlcRef plc, string name, string what = "changes")
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            var found = Phases.Timed("safety: find block", () => PlcOps.FindBlockOrType(plc, name.Trim()));
            if (found == null)
            {
                // seen in the safety matrix: tia_write_source created a DB named like the runtime group's info DB
                if (what != "copies" && RuntimeGroupBlocks(plc).TryGetValue(name.Trim(), out var role))
                    throw new UserError(Refusal(name.Trim(), "the name of the " + role, what == "changes" ? "creates or changes" : what));
                // 2026-12-21: TIA Portal keeps the F-I/O DBs and the F-instructions' instance DBs under System blocks, where the bridge never looks for a block
                if (what != "copies" && PlcOps.SystemBlockFolder(plc, name.Trim()) is string folder)
                    throw new UserError("Nothing was changed: '" + name.Trim() + "' is a block under " + folder + ". " + SystemBlocks +
                                        ", and the bridge never creates or changes one. Ask the user to make this change in TIA Portal.");
                return;
            }
            if (what != "copies") Phases.Timed("safety: library type", () => RefuseLibraryTypeInstance(found.Item, what));   // a copy only reads the block
            if (found.IsType) return;
            var why = Phases.Timed("safety: block language and role", () => Why(plc, found.Item));
            if (why != null) throw new UserError(Refusal(Late.Str(found.Item, "Name"), why, what));
        }

        // ------------------------------------------------------------- library types

        /// <summary>
        /// "Type 'Motor' V1.0.2" when a block or PLC data type is an instance of a library type, else null. TIA Portal keeps such
        /// an instance write-protected: it changes only through its type in the library (edit the type, release a version).
        /// </summary>
        public static string LibraryTypeOf(object item, bool strict = false)
        {
            object info;
            try { info = Late.GetService(item, OpennessNames.LibraryTypeInstanceInfo); }
            catch (Exception e)
            {
                Log.Warn("Library type of " + Late.Str(item, "Name") + " not readable: " + Inner(e).Message);
                if (!strict) return null;   // a list only leaves the mark out
                // a write fails closed (reviewer, 2026-12-07): an unanswered question is no "not a type instance"
                throw new UserError("Nothing was changed: the bridge could not check whether '" + Late.Str(item, "Name") + "' is an instance of a " +
                                    "library type (" + Inner(e).Message + "). Ask the user to make this change in TIA Portal, or check the " +
                                    "connection with tia_status and try again.");
            }
            if (info == null) return null;
            var version = Late.TryGet(info, "LibraryTypeVersion");
            var type = version == null ? null : Late.Str(Late.TryGet(version, "TypeObject"), "Name");
            var number = version == null ? null : Late.TryGet(version, "VersionNumber")?.ToString();
            return "type " + (type != null ? "'" + type + "'" : "(unknown)") + (number != null ? " V" + number : "");
        }

        static void RefuseLibraryTypeInstance(object item, string what)
        {
            var type = LibraryTypeOf(item, strict: true);
            if (type == null) return;
            throw new UserError("Nothing was changed: '" + Late.Str(item, "Name") + "' is an instance of the library " + type + ". TIA Portal " +
                                "changes a type instance only through its type, so the bridge never " + what + " it. Ask the user to do it in " +
                                "TIA Portal: edit the type in the project library, then release the new version (or terminate the type " +
                                "connection first, if the block should no longer follow the type).");
        }

        static readonly Regex XmlLanguage = new Regex(@"<ProgrammingLanguage>\s*(?<l>[A-Za-z_]+)\s*</ProgrammingLanguage>");
        static readonly Regex XmlName = new Regex(@"<SW\.(?:Blocks|Types)\.\w+\b[^>]*>\s*<AttributeList>[\s\S]*?<Name>(?<n>[^<]+)</Name>");

        /// <summary>
        /// Refuses SimaticML that would create or replace a safety block: an F language anywhere in it (the block's or a
        /// network's), or the name of an existing safety block.
        /// </summary>
        public static void RefuseXml(PlcRef plc, string xml, string fallbackName)
        {
            if (string.IsNullOrEmpty(xml)) return;
            var name = XmlName.Match(xml) is var m && m.Success ? m.Groups["n"].Value.Trim() : fallbackName;
            var f = XmlLanguage.Matches(xml).Cast<Match>().Select(x => x.Groups["l"].Value).FirstOrDefault(IsFLanguage);
            if (f != null) throw new UserError(Refusal(name ?? "(this block)", "written in " + f + ", a fail-safe block", "creates or changes"));
            // the info DB and the main safety block's I-DB are system blocks (seen on V20: not among the program blocks), so a
            // block of that name is not found below; the F-runtime group still names it
            if (name != null && RuntimeGroupBlocks(plc).TryGetValue(name, out var role))
                throw new UserError(Refusal(name, "the name of the " + role, "creates or changes"));
            RefuseExisting(plc, name);
        }

        /// <summary>Refuses deleting a folder that holds safety blocks (also in its subfolders).</summary>
        public static void RefuseFolder(PlcRef plc, object group, string folder)
        {
            var groupBlocks = RuntimeGroupBlocks(plc);
            List<object> blocks;
            try { blocks = Walk(group).ToList(); }
            catch (Exception e) when (!(e is UserError))
            {
                // fails closed (reviewer, 2026-12-07): a folder whose blocks do not answer is not an empty one
                throw new UserError("Nothing was deleted: the blocks in folder '" + folder + "' could not be listed (" + Inner(e).Message + "), so the bridge " +
                                    "cannot check that none of them belongs to the safety program or is a library type instance. Ask the user " +
                                    "to do it in TIA Portal, or check the connection with tia_status and try again.");
            }
            foreach (var block in blocks)
            {
                var type = LibraryTypeOf(block, strict: true);
                if (type != null)
                    throw new UserError("Nothing was deleted: folder '" + folder + "' holds '" + Late.Str(block, "Name") + "', an instance of the library " +
                                        type + ". The bridge never deletes type instances; ask the user to do it in TIA Portal.");
                var why = Why(plc, block, groupBlocks);
                if (why != null)
                    throw new UserError("Nothing was deleted: folder '" + folder + "' holds '" + Late.Str(block, "Name") + "', " + why +
                                        " of the safety program. The bridge never deletes safety blocks; ask the user to do it in TIA Portal.");
            }
        }

        // ------------------------------------------------------------- F-I/O addresses (tags)

        /// <summary>An input or output range of a fail-safe module, in bytes of the process image.</summary>
        internal sealed class FRange
        {
            public char Area;          // 'I' or 'Q'
            public int Start;          // first byte
            public int Length;         // bytes
            public string Module;
            public override string ToString() => "%" + Area + Start + (Length > 1 ? "…" + (Start + Length - 1) : "") + " (" + Module + ")";
        }

        /// <summary>
        /// The I/O ranges of the fail-safe modules this PLC addresses. An F module is a device item with F-parameters
        /// (Failsafe_FDestinationAddress, the PROFIsafe address); its addresses and those of its submodules count.
        /// Openness gives Address.Length in bits.
        /// </summary>
        public static List<FRange> FIoRanges(TiaSession session, PlcRef plc)
        {
            if (session?.Project == null || plc == null) return new List<FRange>();
            var key = plc.Label ?? "";
            var perProject = Cached.GetValue(session.Project, _ => new Dictionary<string, (DateTime, List<FRange>)>());
            lock (perProject)
                if (perProject.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.at < CacheTime) return hit.ranges;
            // a change waits for a walk of its own, to its end: never for what a list has found so far
            var walk = new IoWalk(session, plc);
            var progressBefore = JobProgress.Current;
            try { walk.Go(null); }
            catch (Exception e)
            {
                Log.Warn("F-I/O of " + plc.Label + " not readable: " + Inner(e).Message);
                return null;                                    // unknown: the callers fail closed (not kept)
            }
            finally { JobProgress.Restore(progressBefore); }   // the call goes on with something else
            if (going != null && going.For(session, plc)) going = null;                        // this one is newer
            return walk.Keep(DateTime.UtcNow);
        }

        /// <summary>
        /// For marking tags in a list: what was found up to 15 minutes ago will do. Without that the list waits for the hardware only
        /// ListWait; then <paramref name="pending"/> says how far it is, what is found so far is returned, and the walk goes on between
        /// the calls (IdleWork). A change never uses this. null: not readable.
        /// </summary>
        public static List<FRange> FIoRangesForList(TiaSession session, PlcRef plc, out string pending)
        {
            pending = null;
            if (session?.Project == null || plc == null) return new List<FRange>();
            var perProject = Cached.GetValue(session.Project, _ => new Dictionary<string, (DateTime, List<FRange>)>());
            lock (perProject)
                if (perProject.TryGetValue(plc.Label ?? "", out var hit) && DateTime.UtcNow - hit.at < ListingCacheTime) return hit.ranges;
            if (going == null || !going.For(session, plc) || DateTime.UtcNow - going.Started > ListingCacheTime) going = new IoWalk(session, plc);
            var walk = going;
            var progressBefore = JobProgress.Current;
            try
            {
                if (walk.Go(ListWait)) { going = null; return walk.Keep(); }
            }
            catch (Exception e)
            {
                going = null;
                Log.Warn("F-I/O of " + plc.Label + " not readable: " + Inner(e).Message);
                return null;
            }
            finally { JobProgress.Restore(progressBefore); }
            pending = walk.Where;
            IdleWork.Next = () => GoOn(walk);
            return walk.Ranges.ToList();
        }

        /// <summary>One device of the walk a list has begun, on the TIA thread while no call waits. False: nothing left to do.</summary>
        static bool GoOn(IoWalk walk)
        {
            if (going != walk) return false;                                                    // a change was quicker, the hardware changed, or another list began anew
            try
            {
                if (!walk.StillOpen) { going = null; return false; }
                if (!walk.Go(TimeSpan.Zero)) return true;
                walk.Keep();
            }
            catch (Exception e) { Log.Info("F-I/O of " + walk.Plc.Label + ": the walk between the calls ended (" + Inner(e).Message + "); the next list begins anew"); }
            going = null;
            return false;
        }

        /// <summary>The walk a list has begun and not finished. Only used on the thread that talks to TIA Portal.</summary>
        static IoWalk going;
        /// <summary>How long a list waits for the hardware before it answers without the whole mark (tests set it).</summary>
        internal static TimeSpan ListWait = TimeSpan.FromSeconds(3);

        /// <summary>A walk through the hardware, one device at a time.</summary>
        sealed class IoWalk
        {
            readonly TiaSession session;
            readonly object project;
            readonly IEnumerator<(int done, int of)> steps;
            public readonly PlcRef Plc;
            /// <summary>Its result is as old as its beginning: a module added meanwhile may lie behind it.</summary>
            public readonly DateTime Started = DateTime.UtcNow;
            public readonly List<FRange> Ranges = new List<FRange>();
            public string Where = "";

            public IoWalk(TiaSession session, PlcRef plc)
            {
                (this.session, project, Plc) = (session, session.Project, plc);
                steps = WalkIo(project, plc, Ranges).GetEnumerator();
            }

            public bool StillOpen => ReferenceEquals(session.Project, project);
            public bool For(TiaSession s, PlcRef plc) => ReferenceEquals(s.Project, project) && string.Equals(plc.Label, Plc.Label, StringComparison.Ordinal);

            /// <summary>Goes on for this long, at least one device (null: to the end). True when it is through.</summary>
            public bool Go(TimeSpan? time)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var said = TimeSpan.Zero;
                if (time != TimeSpan.Zero) JobProgress.Set(Checking + " (looks through the hardware of every station; with much hardware this takes a while)");
                while (steps.MoveNext())
                {
                    var (done, of) = steps.Current;
                    Where = done + " of " + of + " devices so far";
                    if (time.HasValue && watch.Elapsed >= time.Value) return false;
                    if (watch.Elapsed - said < TiaSession.PlcProgressEvery) continue;
                    said = watch.Elapsed;
                    JobProgress.Set(Checking + ": device " + (done + 1) + " of " + of);
                }
                return true;
            }

            public List<FRange> Keep(DateTime? at = null)
            {
                var perProject = Cached.GetValue(project, _ => new Dictionary<string, (DateTime, List<FRange>)>());
                lock (perProject) perProject[Plc.Label ?? ""] = (at ?? Started, Ranges);
                return Ranges;
            }
        }

        // a list followed by a write would walk the hardware twice (about 20 s each on V20 with ~30 stations); a minute is
        // short enough that a module the user adds in TIA Portal is seen soon after (tia_add_device clears it at once).
        // Per project object, so another project (or a reopened one) starts empty.
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Dictionary<string, (DateTime at, List<FRange> ranges)>> Cached =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, Dictionary<string, (DateTime at, List<FRange> ranges)>>();
        internal static TimeSpan CacheTime = TimeSpan.FromSeconds(60);
        // on a project with 117 devices the walk takes 30 s, and every second list of a tag table waited for it (two hours of mixed calls, 2026-12-22)
        static readonly TimeSpan ListingCacheTime = TimeSpan.FromMinutes(15);
        /// <summary>A walk through the hardware longer than this is named in the answer of the list that waited for it (tests set it).</summary>
        internal static TimeSpan LongWalk = TimeSpan.FromSeconds(5);

        /// <summary>When the ranges a list used were read, if that is longer ago than a change would accept; otherwise null.</summary>
        public static DateTime? OlderIoCheck(TiaSession session, PlcRef plc)
        {
            if (session?.Project == null || plc == null || !Cached.TryGetValue(session.Project, out var perProject)) return null;
            lock (perProject) return perProject.TryGetValue(plc.Label ?? "", out var hit) && DateTime.UtcNow - hit.at >= CacheTime ? hit.at.ToLocalTime() : (DateTime?)null;
        }
        /// <summary>Forgets the F-I/O ranges found for this project (after a hardware change).</summary>
        public static void ForgetIo(object project)
        {
            going = null;
            if (project != null && Cached.TryGetValue(project, out var perProject)) lock (perProject) perProject.Clear();
        }

        public static bool IsIoAddress(string address) => !string.IsNullOrWhiteSpace(address) && TagAddress.IsMatch(address.Trim());

        // 12-19 s of the first tag list on V20 (1005 device items), after finding the PLCs (2026-12-14): say what it waits for
        const string Checking = "Checking which I/O addresses are fail-safe";

        /// <summary>Adds the ranges to the list; answers after each device how many are done.</summary>
        static IEnumerable<(int done, int of)> WalkIo(object project, PlcRef plc, List<FRange> ranges)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            int items = 0, fModules = 0, otherPlc = 0;
            // the controller may be the CPU or one of its items (its PROFINET interface)
            var own = new[] { plc.DeviceItem }.Concat(Items(Read(plc.DeviceItem, "DeviceItems"))).Where(x => x != null).ToList();
            var ownPaths = new HashSet<string>(own.Select(PathOf), StringComparer.Ordinal);
            var devices = Phases.Timed("F-I/O: devices", () => TiaSession.AllDevicesOf(project).ToList());
            for (var i = 0; i < devices.Count; i++)
            {
                var device = devices[i];
                foreach (var item in Phases.Timed("F-I/O: device items", () => Items(Read(device, "DeviceItems")).ToList()))
                {
                    items++;
                    if (!Phases.Timed("F-I/O: F-parameter check", () => IsFModule(item))) continue;
                    fModules++;
                    var parts = Phases.Timed("F-I/O: F module parts", () => new[] { item }.Concat(Items(Read(item, "DeviceItems"))).ToList());
                    foreach (var part in parts)
                        foreach (var address in Phases.Timed("F-I/O: addresses", () => Late.Items(Read(part, "Addresses"))))
                        {
                            var io = Read(address, "IoType")?.ToString();
                            var area = io == "Input" ? 'I' : io == "Output" ? 'Q' : '\0';
                            if (area == '\0' || !(Read(address, "StartAddress") is int start) || start < 0) continue;
                            var bits = Read(address, "Length") is int l ? l : 0;
                            // V20: AddressControllers holds AddressController objects; the device item is their OwnedBy
                            var controllers = Late.Items(Late.TryGet(address, "AddressControllers"))
                                                  .Select(c => Late.TryGet(c, "OwnedBy") ?? c).ToList();
                            if (controllers.Count > 0 && !controllers.Any(c => own.Any(o => Equals(c, o)) || ownPaths.Contains(PathOf(c))))
                            {
                                otherPlc++;
                                continue;   // another PLC's I/O
                            }
                            ranges.Add(new FRange { Area = area, Start = start, Length = Math.Max(1, (bits + 7) / 8),
                                                    Module = Late.Str(device, "Name") + "/" + Late.Str(item, "Name") });
                        }
                }
                if (i < devices.Count - 1) yield return (i + 1, devices.Count);
            }
            Log.Info("F-I/O of " + plc.Label + ": " + items + " device items, " + fModules + " F modules, " + ranges.Count + " ranges" +
                     (otherPlc > 0 ? ", " + otherPlc + " addressed by another PLC" : "") + " (" + watch.ElapsedMilliseconds + " ms)");
        }

        /// <summary>Names from the device down to this item, to recognise the same item behind two Openness objects.</summary>
        internal static string PathOf(object item) => string.Join("/", NamesTo(item));

        /// <summary>The station an item is in. Not the path up to its first "/": TIA Portal itself names one "S71500/ET200MP station_1".</summary>
        internal static string StationOf(object item) => NamesTo(item).FirstOrDefault() ?? "";

        static List<string> NamesTo(object item)
        {
            var names = new List<string>();
            for (var x = item; x != null && names.Count < 12; x = Late.TryGet(x, "Parent"))
            {
                var name = Late.TryGet(x, "Name") as string;
                if (name == null) break;
                names.Add(name);
                if (Late.Has(x, "DeviceItems") && !Late.Has(x, "PositionNumber")) break;   // the device itself
            }
            names.Reverse();
            return names;
        }

        // the F-address, and the safety level for a part that has fail-safe parameters but no address of its own (KP32F). Not every Failsafe_ attribute: the network interfaces
        // of an F-CPU have Failsafe_DefaultFmonitoringTimeDecentral, and all I/O would be fail-safe (V20, all 1,005 items of Line1, 2026-12-29)
        static readonly string[] FParameters = { "Failsafe_FDestinationAddress", "Failsafe_FSourceAddress", "Failsafe_FSIL" };

        internal static bool IsFModule(object item)
        {
            // Asking for the F-parameters is about 3x faster than GetAttributeInfos, which costs a call into TIA Portal per
            // attribute name (V20, Line1_Clean_Test, 1005 device items: 4.0 s against 11.5-13.2 s, the same 60 F modules;
            // tools/HwProbe). A missing attribute is EngineeringNotSupportedException; any other error is not an answer, so the
            // attribute list decides then, as before.
            var unsure = false;
            foreach (var attribute in FParameters)
            {
                // the attribute exists, whatever its value (as with the attribute list before): fail closed
                try { Late.Call(item, "GetAttribute", attribute); return true; }
                catch (Exception e) when (Inner(e).GetType().Name == "EngineeringNotSupportedException") { /* not on this item */ }
                catch (Exception) { unsure = true; }
            }
            try
            {
                if (CarriesSafetyData(item)) return true;
                if (!unsure) return false;
                var infos = Late.Call(item, "GetAttributeInfos");
                return infos != null && Late.Items(infos).Any(i => FParameters.Contains(Late.Str(i, "Name"), StringComparer.Ordinal));
            }
            catch (Exception e)
            {
                // neither way answered: unknown, not "standard" (reviewer, 2026-12-07); FIoRanges then gives null and the callers refuse
                throw new InvalidOperationException("whether device item '" + Late.Str(item, "Name") + "' is fail-safe could not be read: " + Inner(e).Message, e);
            }
        }

        /// <summary>
        /// A module of a GSD device that hands PROFIsafe data on without being fail-safe itself, so without an F-address: the "PROFIsafe IN/OUT 6 Byte / 12 Byte" modules of a
        /// PN/PN coupler between two F-CPUs (seen on V20 in three projects, 2026-12-29, bug 167). Their type name says it, not their identifier: "GETV4_6 Bytes Input / 12 Bytes Output"
        /// begins like the one of the coupler's normal modules, which stay standard (bug 168).
        /// </summary>
        static bool CarriesSafetyData(object item)
        {
            if (!(Read(item, "TypeIdentifier") is string type) || !type.StartsWith("GSD:", StringComparison.OrdinalIgnoreCase)) return false;
            bool Says(string text) => text != null && text.IndexOf("PROFIsafe", StringComparison.OrdinalIgnoreCase) >= 0;
            if (Says(type.Substring(type.IndexOf('/') + 1))) return true;                  // without the file's name, which is the same for every module
            try { return Says(Convert.ToString(Late.Call(item, "GetAttribute", "TypeName"))); }
            catch (Exception e) when (Inner(e).GetType().Name == "EngineeringNotSupportedException") { return false; }
        }

        /// <summary>A property the object has but that does not answer throws (Late.TryGet would give null: "nothing there").</summary>
        static object Read(object target, string name) => target != null && Late.Has(target, name) ? Late.Get(target, name) : null;

        static IEnumerable<object> Items(object items)
        {
            foreach (var item in Late.Items(items))
            {
                yield return item;
                foreach (var child in Items(Read(item, "DeviceItems"))) yield return child;
            }
        }

        static readonly Regex TagAddress = new Regex(@"^%?(?<area>I|E|Q|A)(?<size>B|W|D|L|X)?\s*(?<byte>\d+)(?:\.(?<bit>[0-7]))?(?::P)?$", RegexOptions.IgnoreCase);

        static int SizeOf(string dataType)
        {
            switch ((dataType ?? "").Trim().Trim('"').ToLowerInvariant())
            {
                case "bool": return 0;   // a bit: the byte of the address
                case "byte": case "sint": case "usint": case "char": return 1;
                case "word": case "int": case "uint": case "wchar": case "s5time": case "date": return 2;
                case "dword": case "dint": case "udint": case "real": case "time": case "tod": case "time_of_day": return 4;
                case "lword": case "lint": case "ulint": case "lreal": case "ltime": case "ltod": case "ldt": return 8;
                default: return -1;     // PLC data type, array, ...: its size is not known here
            }
        }

        /// <summary>The F range a tag at this address and of this type lies in or overlaps, or null.</summary>
        public static FRange Overlap(List<FRange> ranges, string address, string dataType) => Overlap(ranges, address, dataType, null, out _);

        /// <summary>
        /// The F range a tag at this address and of this type lies in or overlaps, or null. A PLC data type or array is measured with
        /// <paramref name="sizeOf"/> (reviewer, 2026-12-07); when its size cannot be worked out, the first F range in the same area at or
        /// after the tag's start counts (sizeUnknown): the tag may reach it.
        /// </summary>
        public static FRange Overlap(List<FRange> ranges, string address, string dataType, Func<string, int> sizeOf, out bool sizeUnknown)
        {
            sizeUnknown = false;
            if (ranges == null || ranges.Count == 0 || string.IsNullOrWhiteSpace(address)) return null;
            var m = TagAddress.Match(address.Trim());
            if (!m.Success) return null;   // %M, %DB, ... are no I/O
            var area = "IE".IndexOf(char.ToUpperInvariant(m.Groups["area"].Value[0])) >= 0 ? 'I' : 'Q';
            var start = int.Parse(m.Groups["byte"].Value, System.Globalization.CultureInfo.InvariantCulture);
            // Two answers that no size can change, given first, because the size of a PLC data type is an export from TIA Portal (40 of them for
            // one table of 142 tags, 2026-12-22): the tag starts inside an F range, or every F range of this area ends before it starts.
            var inside = ranges.FirstOrDefault(r => r.Area == area && start >= r.Start && start < r.Start + r.Length);
            if (inside != null) return inside;
            if (!ranges.Any(r => r.Area == area && start < r.Start + r.Length)) return null;
            var width = m.Groups["size"].Success ? "XBWDL".IndexOf(char.ToUpperInvariant(m.Groups["size"].Value[0])) : 0;
            var bytes = width <= 0 ? 1 : width == 4 ? 8 : 1 << (width - 1);
            var typeSize = SizeOf(dataType);
            if (typeSize < 0 && sizeOf != null) typeSize = sizeOf(dataType);   // a PLC data type or array
            if (typeSize > bytes) bytes = typeSize;
            var hit = ranges.FirstOrDefault(r => r.Area == area && start < r.Start + r.Length && r.Start < start + bytes);
            if (hit != null || typeSize >= 0) return hit;
            // size not known: it may reach any F range of this area that does not end before it starts
            hit = ranges.Where(r => r.Area == area && r.Start + r.Length > start).OrderBy(r => r.Start).FirstOrDefault();
            sizeUnknown = hit != null;
            return hit;
        }

        /// <summary>A tag whose size could not be worked out at an address in front of fail-safe I/O.</summary>
        public static string UnknownSizeRefusal(string tag, string address, string dataType, FRange range, string what) =>
            "Nothing was changed: the size of " + dataType + " could not be worked out, so " + (tag != null ? "tag '" + tag + "'" : "a tag") +
            (address != null ? " at " + address : "") + " may reach the fail-safe I/O " + range + " of the safety program. The bridge never " + what +
            " such tags. Ask the user to make this change in TIA Portal.";

        public static string TagRefusal(string tag, string address, FRange range, string what) =>
            "Nothing was changed: " + (tag != null ? "tag '" + tag + "'" : "a tag") + (address != null ? " at " + address : "") +
            " is on the fail-safe I/O " + range + " of the safety program. The bridge never " + what + " such tags: they are the safety " +
            "program's inputs and outputs. Ask the user to make this change in TIA Portal.";

        /// <summary>Every block of a folder and its subfolders. A folder that does not answer throws: it is never taken for an empty one.</summary>
        static IEnumerable<object> Walk(object group) =>
            Late.Items(Late.Get(group, "Blocks")).Concat(Late.Items(Late.Get(group, "Groups")).SelectMany(Walk));
    }
}

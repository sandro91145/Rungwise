using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>What Claude changed: the change log written by the tools, and the block compare.</summary>
    public class ChangeTrackingTests : IDisposable
    {
        readonly string workDir;

        public ChangeTrackingTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
        }

        public void Dispose()
        {
            ChangeLog.FilePath = null;
            try { Directory.Delete(workDir, true); } catch { }
        }

        static BlockDocument Fixture(string name) =>
            SimaticMl.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", name + ".xml")));

        // ------------------------------------------------------------- change log

        [Fact]
        public void Tools_record_created_changed_and_deleted_blocks()
        {
            using (var session = new TiaSession())
            {
                var server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
                string Call(string tool, JsonObject args)
                {
                    var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                    return server.HandleLine(request.ToJsonString())!.ToJsonString();
                }
                Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
                Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                const string v1 = "FUNCTION_BLOCK \"Pump\"\nVERSION : 0.1\nVAR_INPUT Start : Bool; END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n";
                Call("tia_write_source", new JsonObject { ["source"] = v1 });
                Call("tia_write_source", new JsonObject { ["source"] = v1.Replace("Start : Bool;", "Start : Bool; Stop : Bool;") });
                Call("tia_write_tags", new JsonObject { ["tags"] = new JsonArray(new JsonObject { ["name"] = "DI_Start", ["data_type"] = "Bool", ["address"] = "%I0.0" }) });
                Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Test", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_Flag", ["data_type"] = "Bool", ["address"] = "%M999.0" }) });
                Call("tia_delete_block", new JsonObject { ["name"] = "Pump" });
            }

            var changes = ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue);
            Assert.Equal(new[] { "created", "changed", "tags", "created", "deleted" }, changes.Select(c => c.Kind));
            Assert.Equal("ZZ_Test", changes[3].Block);            // a new tag table is "new", an existing one "changed"
            Assert.All(new[] { changes[0], changes[1], changes[4] }, c => Assert.Equal("Pump", c.Block));
            Assert.Null(changes[0].Backup);                       // new block: nothing before
            Assert.NotNull(changes[1].Backup);                    // the version before the change
            Assert.NotNull(Backups.Find(changes[1].Backup));
            Assert.NotNull(changes[4].Backup);
            Assert.Equal("Line1", changes[0].Project);
            Assert.Equal("PLC_1", changes[0].Plc);
            Assert.Equal("tia_write_source", changes[0].Tool);
        }

        [Fact]
        public void Changing_existing_tags_backs_the_table_up_and_logs_it_before_the_first_write()
        {
            // reviewer, 2026-12-07: tia_write_tags changed existing tags one by one with no backup and logged only at the end
            Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = null;
            try
            {
                using (var session = new TiaSession())
                {
                    var server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
                    JsonNode Call(string tool, JsonObject args)
                    {
                        var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                        var result = server.HandleLine(request.ToJsonString())!["result"]!;
                        var text = result["content"]![0]!["text"]!.GetValue<string>();
                        Assert.False(result["isError"]!.GetValue<bool>(), tool + " failed: " + text);
                        return JsonNode.Parse(text)!;
                    }
                    JsonObject Tag(string name, string address) => new JsonObject { ["name"] = name, ["data_type"] = "Bool", ["address"] = address };
                    Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
                    Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
                    Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });

                    var first = Call("tia_write_tags", new JsonObject { ["table"] = "Line", ["tags"] = new JsonArray(Tag("A", "%M10.0"), Tag("B", "%M10.1")) });
                    Assert.Null(first["backup"]);                                                  // new tags only: nothing to back up
                    first = Call("tia_write_tags", new JsonObject { ["table"] = "Line", ["tags"] = new JsonArray(Tag("C", "%M10.2")) });
                    Assert.Null(first["backup"]);                                                  // a new tag in an existing table neither

                    // the write fails half way: A is changed, then TIA Portal goes away while B is written
                    System.Collections.Generic.List<ChangeLog.Entry>? midway = null;
                    Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = (tag, value) =>
                    {
                        if (tag.Name != "B") return;
                        midway = ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue);   // what a killed bridge leaves
                        throw new InvalidOperationException("TIA Portal went away");
                    };
                    var answer = Call("tia_write_tags", new JsonObject { ["table"] = "Line", ["tags"] = new JsonArray(Tag("A", "%M20.0"), Tag("B", "%M20.1")) });
                    Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = null;
                    Assert.Equal(new[] { "updated", "error" }, answer["tags"]!.AsArray().Select(t => t!["status"]!.GetValue<string>()));
                    var backupId = answer["backup"]!["id"]!.GetValue<string>();

                    var started = Assert.Single(midway!, c => c.Block == "Line" && c.Status == ChangeLog.Started);
                    Assert.Equal(backupId, started.Backup);                                        // backed up before the first write
                    Assert.Equal(ChangeLog.Kinds.Tags, started.Kind);

                    var log = ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue).Where(c => c.Block == "Line").ToList();
                    Assert.DoesNotContain(log, c => c.Status != null);                             // finished: the "started" lines are gone
                    Assert.Equal(new[] { "created", "tags", "tags" }, log.Select(c => c.Kind));
                    Assert.Equal(backupId, log[2].Backup);

                    Call("tia_restore_backup", new JsonObject { ["id"] = backupId });
                    var tags = Call("tia_list_tags", new JsonObject { ["table"] = "Line" })["tables"]![0]!["tags"]!.AsArray();
                    Assert.Equal("%M10.0", tags.Single(t => t!["name"]!.GetValue<string>() == "A")!["address"]!.GetValue<string>());   // as before
                    Assert.Equal(3, tags.Count);
                }
            }
            finally { Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = null; }
        }

        [Fact]
        public void A_direct_write_stopped_half_way_is_in_the_change_log_with_its_backup_already_made()
        {
            // reviewer, 2026-12-07 (killed during a direct write): only tia_write_tags logged before touching TIA Portal. The fake's
            // hook runs at the moment TIA Portal is changed: what ChangeLog.Read gives there is what the next bridge would read if
            // this one were stopped right then
            using (var session = new TiaSession())
            {
                var server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
                (bool error, string text) Call(string tool, JsonObject args)
                {
                    var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                    var result = server.HandleLine(request.ToJsonString())!["result"]!;
                    return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
                }
                System.Collections.Generic.List<ChangeLog.Entry> Log() => ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue);
                Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
                Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                const string v1 = "FUNCTION_BLOCK \"Pump\"\nVERSION : 0.1\nVAR_INPUT Start : Bool; END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n";
                Assert.False(Call("tia_write_source", new JsonObject { ["source"] = v1 }).error);

                try
                {
                    foreach (var (tool, args, block, kind) in new (string, JsonObject, string, string)[]
                    {
                        ("tia_write_source", new JsonObject { ["source"] = v1.Replace("Start : Bool;", "Start : Bool; Stop : Bool;") }, "Pump", ChangeLog.Kinds.Changed),
                        ("tia_copy_block", new JsonObject { ["source"] = "Pump", ["new_name"] = "Pump2" }, "Pump2", ChangeLog.Kinds.Created),
                        ("tia_delete_block", new JsonObject { ["name"] = "Pump2" }, "Pump2", ChangeLog.Kinds.Deleted),
                    })
                    {
                        ChangeLog.Entry? cut = null;
                        Siemens.Engineering.FakeHooks.Changing = _ => cut ??= Log().LastOrDefault(e => e.Block == block);
                        var (error, text) = Call(tool, args);
                        Assert.False(error, tool + ": " + text);
                        Assert.NotNull(cut);
                        Assert.Equal((tool, ChangeLog.Started, kind), (cut!.Tool, cut.Status, cut.Kind));   // stopped there: the change log names the call
                        if (kind != ChangeLog.Kinds.Created)
                            Assert.Contains(Backups.List("Line1", "PLC_1", block), b => b.Id == cut.Backup);   // and the backup was made before
                        var done = Log().Where(e => e.Block == block && e.Tool == tool).ToList();
                        Assert.Equal((string?)null, Assert.Single(done.Skip(done.Count - 1)).Status);             // finished: closed
                        Assert.DoesNotContain(done, e => e.Status == ChangeLog.Started && e.Time >= cut.Time);
                    }

                    // a write TIA Portal refuses without changing anything leaves no mark
                    Siemens.Engineering.FakeHooks.Changing = null;
                    var count = Log().Count;
                    Assert.True(Call("tia_write_source", new JsonObject { ["source"] = v1.Replace("BEGIN", "BEGIN\nSYNTAX ERROR") }).error);
                    Assert.Equal(count, Log().Count);

                    // a write that failed after TIA Portal had changed the block is logged as a change
                    Siemens.Engineering.FakeHooks.Changing = what =>
                    {
                        var pump = PlcOps.FindBlockOrType(session.ResolvePlc(null), "Pump")!.Item;
                        pump.GetType().GetProperty("ModifiedDate")!.SetValue(pump, DateTime.Now.AddMinutes(1));
                        throw new InvalidOperationException("TIA Portal stopped answering");
                    };
                    Assert.True(Call("tia_import_xml", new JsonObject { ["kind"] = "block",
                        ["xml"] = "<Document><SW.Blocks.FB ID=\"0\"><AttributeList><Name>Pump</Name><Number>1</Number><ProgrammingLanguage>SCL</ProgrammingLanguage></AttributeList></SW.Blocks.FB></Document>" }).error);
                    var last = Log().Last(e => e.Block == "Pump");
                    Assert.Equal(("tia_import_xml", (string?)null, ChangeLog.Kinds.Changed), (last.Tool, last.Status, last.Kind));
                }
                finally { Siemens.Engineering.FakeHooks.Changing = null; }
            }
        }

        [Fact]
        public void A_change_that_was_cut_off_stays_in_the_change_log()
        {
            ChangeLog.Record(null, null, "Line", ChangeLog.Kinds.Tags, "TagTable", "b1", "tia_write_tags", ChangeLog.Started);   // killed: never completed
            ChangeLog.Record(null, null, "Other", ChangeLog.Kinds.Tags, "TagTable", "b2", "tia_write_tags", ChangeLog.Started);
            ChangeLog.Record(null, null, "Other", ChangeLog.Kinds.Tags, "TagTable", "b2", "tia_write_tags");
            var log = ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue);
            Assert.Equal(new[] { ("Line", "started"), ("Other", (string?)null) }, log.Select(c => (c.Block, c.Status)));
            Assert.Equal("b1", log[0].Backup);
        }

        [Fact]
        public void Backups_and_changes_of_another_copy_with_the_same_name_are_not_this_projects()
        {
            // reviewer, 2026-12-07: copies of a project share the name; their backups and change marks went by the name only
            using (var session = new TiaSession())
            {
                var server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
                (bool error, string text) Call(string tool, JsonObject args)
                {
                    var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                    var result = server.HandleLine(request.ToJsonString())!["result"]!;
                    return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
                }
                Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
                Call("tia_create_project", new JsonObject { ["directory"] = Path.Combine(workDir, "a"), ["name"] = "Line1" });
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                const string v1 = "FUNCTION_BLOCK \"Pump\"\nVERSION : 0.1\nVAR_INPUT Start : Bool; END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n";
                Call("tia_write_source", new JsonObject { ["source"] = v1 });
                Call("tia_write_source", new JsonObject { ["source"] = v1.Replace("Start : Bool;", "Start : Bool; Stop : Bool;") });
                var fileA = Path.Combine(workDir, "a", "Line1", "Line1.ap19");
                var backup = Assert.Single(Backups.List("Line1", "PLC_1", "Pump"));
                Assert.Equal(fileA, backup.ProjectPath);
                Assert.Equal(fileA, backup.Describe()["project_file"]);
                var log = ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue);
                Assert.All(log, e => Assert.Equal(fileA, e.ProjectPath));

                Call("tia_close_project", new JsonObject { ["save"] = false });
                Call("tia_create_project", new JsonObject { ["directory"] = Path.Combine(workDir, "b"), ["name"] = "Line1" });   // same name, other file
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                var fileB = Path.Combine(workDir, "b", "Line1", "Line1.ap19");
                Assert.Equal(0, JsonNode.Parse(Call("tia_list_backups", new JsonObject()).text)!["count"]!.GetValue<int>());
                Assert.Empty(ChangeLog.OwnEntries(log, "Line1", fileB));                    // the app marks nothing of the other copy
                Assert.Equal(log.Count, ChangeLog.OwnEntries(log, "Line1", fileA).Count);
                Assert.Equal(log.Count, ChangeLog.OwnEntries(log, "Line2", fileB).Count);   // another project's: listed under its own name

                var (refused, why) = Call("tia_restore_backup", new JsonObject { ["id"] = backup.Id });
                Assert.True(refused);
                Assert.Contains("belongs to project 'Line1' (" + fileA + "), but 'Line1' (" + fileB + ") is open", why);
                Assert.Contains("allow_other_project=true", why);
                var (failed, restored) = Call("tia_restore_backup", new JsonObject { ["id"] = backup.Id, ["allow_other_project"] = true });
                Assert.False(failed, restored);

                // backups and change log lines from before 2026-12-07 have no file: the name decides, as before
                var json = Path.ChangeExtension(backup.XmlPath, ".json");
                File.WriteAllText(json, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(json), "\"project_path\":\\s*\"[^\"]*\",?", ""));
                Assert.Null(Backups.Find(backup.Id).ProjectPath);
                Assert.Equal(1, JsonNode.Parse(Call("tia_list_backups", new JsonObject { ["block"] = "Pump" }).text)!["backups"]!.AsArray()
                                         .Count(b => b!["id"]!.GetValue<string>() == backup.Id));
                Assert.False(Call("tia_restore_backup", new JsonObject { ["id"] = backup.Id }).error);
                log.ForEach(e => e.ProjectPath = null);
                Assert.Equal(log.Count, ChangeLog.OwnEntries(log, "Line1", fileB).Count);
            }
        }

        // ------------------------------------------------------------- compare

        [Fact]
        public void Identical_versions_have_no_differences()
        {
            var diff = BlockDiff.Compare(Fixture("AlarmsContainer"), Fixture("AlarmsContainer"));
            Assert.False(diff.Any);
            Assert.All(diff.Parts, p => Assert.Equal(DiffKind.Same, p.Kind));
            Assert.Equal("no differences", diff.Summary);
        }

        [Fact]
        public void A_changed_operand_marks_its_network()
        {
            var after = Fixture("AlarmsContainer");
            after.Networks[1].Graph.Operands.Values.First().Text = "\"Other_Tag\"";
            var diff = BlockDiff.Compare(Fixture("AlarmsContainer"), after);
            var changed = Assert.Single(diff.Parts, p => p.Kind != DiffKind.Same);
            Assert.Equal(DiffKind.Changed, changed.Kind);
            Assert.Equal("N2", changed.NewKey);
            Assert.Equal(DiffKind.Changed, diff.NewMarks["N2"]);
            Assert.Equal("1 network changed", diff.Summary);
            Assert.Contains("\"Other_Tag\"", changed.AddedTexts);          // exactly what changed is highlighted
            Assert.Single(changed.RemovedTexts);
            Assert.DoesNotContain(changed.RemovedTexts, t => t.StartsWith("Network"));
        }

        [Fact]
        public void Added_and_removed_networks_are_found()
        {
            var before = Fixture("AlarmsContainer");
            var after = Fixture("AlarmsContainer");
            after.Networks.RemoveAt(0);                                  // network 1 removed
            after.Networks.Add(Fixture("Main").Networks.Last());         // a new network at the end
            var diff = BlockDiff.Compare(before, after);
            Assert.Equal(1, diff.Removed);
            Assert.Equal(1, diff.Added);
            Assert.Equal(0, diff.Changed);
            Assert.Equal("N1", diff.Parts.First(p => p.Kind == DiffKind.Removed).OldKey);
            Assert.Equal("N" + after.Networks.Count, diff.Parts.First(p => p.Kind == DiffKind.Added).NewKey);
            // the unchanged networks keep their place
            Assert.Equal(before.Networks.Count - 1, diff.Parts.Count(p => p.Kind == DiffKind.Same));
        }

        [Fact]
        public void New_block_is_all_added_and_a_deleted_block_all_removed()
        {
            var block = Fixture("AlarmsContainer");
            Assert.All(BlockDiff.Compare(null, block).Parts, p => Assert.Equal(DiffKind.Added, p.Kind));
            Assert.All(BlockDiff.Compare(block, null).Parts, p => Assert.Equal(DiffKind.Removed, p.Kind));
        }

        [Fact]
        public void Interface_members_are_compared()
        {
            var after = Fixture("AlarmsContainer");
            var member = after.Interface.First(m => !m.IsSection);
            member.Datatype = "Int";
            after.Interface.Add(new InterfaceMember { Section = "Static", Name = "NewFlag", Datatype = "Bool", Depth = 1 });
            var diff = BlockDiff.Compare(Fixture("AlarmsContainer"), after);
            Assert.Contains(diff.Interface, c => c.Kind == DiffKind.Changed && c.Path == member.Name && c.After.StartsWith("Int"));
            Assert.Contains(diff.Interface, c => c.Kind == DiffKind.Added && c.Path == "NewFlag");
        }

        [Fact]
        public void A_changed_LAD_network_is_named_by_its_contacts_and_coils()
        {
            // reviewer, 2026-12-18: some plants use LAD; a change is named like FBD: which contact or coil, normally open or
            // closed, the operand before and after, a branch added. The real LAD export AlarmsContainer.xml, changed by hand.
            var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "AlarmsContainer.xml"));
            System.Collections.Generic.List<string> Changes(string changed)
            {
                Network Pick(string x) => SimaticMl.Parse(x).Networks.First(n => n.Graph != null && n.Graph.Elements.TryGetValue("29", out var e) && e.Name == "Rs" &&
                                                                                 n.Graph.Elements.TryGetValue("26", out var c) && c.Name == "Contact");
                Assert.NotEqual(xml, changed);
                return FbdChanges.Lines(Pick(xml), Pick(changed));
            }
            const string reset = "\"InputValues_DB\".InputsDigital.Reset";
            const string stop = "\"InputValues_DB\".InputsDigital.EmergencyStop";

            Assert.Equal(new[] { "contact " + reset + ": normally open → normally closed" },
                         Changes(xml.Replace("<Part Name=\"Contact\" UId=\"26\" />", "<Part Name=\"Contact\" UId=\"26\"><Negated Name=\"operand\" /></Part>")));

            var start = Changes(xml.Replace("<Component Name=\"Reset\" />", "<Component Name=\"Start\" />"));
            Assert.Contains("contact " + reset + " → \"InputValues_DB\".InputsDigital.Start", start);

            // a contact added in series between the two
            var lines = Changes(Rewire(xml));
            Assert.Contains("contact \"Door_Closed\" added, after contact " + reset, lines);
            Assert.Contains("contact " + stop + ": now after contact \"Door_Closed\" (was after contact " + reset + ")", lines);

            // a parallel branch: "Door_Closed" from the power rail, joined with the first contact
            var branch = Changes(Branch(xml));
            Assert.Contains(branch, l => l.StartsWith("parallel branch added: joins contact " + reset + " and contact \"Door_Closed\"", StringComparison.Ordinal));
        }

        /// <summary>AlarmsContainer's contact network with a contact "Door_Closed" between contact 26 and contact 27.</summary>
        static string Rewire(string xml)
        {
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var net = doc.Descendants().Where(e => e.Name.LocalName == "FlgNet").First(n => n.Descendants().Any(p => p.Name.LocalName == "Part" && (string)p.Attribute("UId") == "29" && (string)p.Attribute("Name") == "Rs"));
            var ns = net.Name.Namespace;
            var parts = net.Element(ns + "Parts")!;
            parts.Add(new System.Xml.Linq.XElement(ns + "Access", new System.Xml.Linq.XAttribute("Scope", "GlobalVariable"), new System.Xml.Linq.XAttribute("UId", "39"),
                          new System.Xml.Linq.XElement(ns + "Symbol", new System.Xml.Linq.XElement(ns + "Component", new System.Xml.Linq.XAttribute("Name", "Door_Closed")))));
            parts.Add(new System.Xml.Linq.XElement(ns + "Part", new System.Xml.Linq.XAttribute("Name", "Contact"), new System.Xml.Linq.XAttribute("UId", "40")));
            var wires = net.Element(ns + "Wires")!;
            var w32 = wires.Elements().First(w => (string)w.Attribute("UId") == "32");
            w32.Elements().Last().SetAttributeValue("UId", "40");                                   // 26 out → 40 in
            wires.Add(Wire(ns, "41", Con(ns, "40", "out"), Con(ns, "27", "in")));
            wires.Add(Wire(ns, "42", new System.Xml.Linq.XElement(ns + "IdentCon", new System.Xml.Linq.XAttribute("UId", "39")), Con(ns, "40", "operand")));
            return doc.ToString();
        }

        /// <summary>AlarmsContainer's contact network with "Door_Closed" from the power rail in parallel with contact 26.</summary>
        static string Branch(string xml)
        {
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var net = doc.Descendants().Where(e => e.Name.LocalName == "FlgNet").First(n => n.Descendants().Any(p => p.Name.LocalName == "Part" && (string)p.Attribute("UId") == "29" && (string)p.Attribute("Name") == "Rs"));
            var ns = net.Name.Namespace;
            var parts = net.Element(ns + "Parts")!;
            parts.Add(new System.Xml.Linq.XElement(ns + "Access", new System.Xml.Linq.XAttribute("Scope", "GlobalVariable"), new System.Xml.Linq.XAttribute("UId", "39"),
                          new System.Xml.Linq.XElement(ns + "Symbol", new System.Xml.Linq.XElement(ns + "Component", new System.Xml.Linq.XAttribute("Name", "Door_Closed")))));
            parts.Add(new System.Xml.Linq.XElement(ns + "Part", new System.Xml.Linq.XAttribute("Name", "Contact"), new System.Xml.Linq.XAttribute("UId", "40")));
            parts.Add(new System.Xml.Linq.XElement(ns + "Part", new System.Xml.Linq.XAttribute("Name", "O"), new System.Xml.Linq.XAttribute("UId", "43"),
                          new System.Xml.Linq.XElement(ns + "TemplateValue", new System.Xml.Linq.XAttribute("Name", "Card"), new System.Xml.Linq.XAttribute("Type", "Cardinality"), "2")));
            var wires = net.Element(ns + "Wires")!;
            wires.Elements().First(w => (string)w.Attribute("UId") == "30").Add(Con(ns, "40", "in"));            // power rail → Door_Closed too
            var w32 = wires.Elements().First(w => (string)w.Attribute("UId") == "32");
            w32.Elements().Last().SetAttributeValue("UId", "43"); w32.Elements().Last().SetAttributeValue("Name", "in1");   // 26 out → O in1
            wires.Add(Wire(ns, "41", Con(ns, "40", "out"), Con(ns, "43", "in2")));
            wires.Add(Wire(ns, "44", Con(ns, "43", "out"), Con(ns, "27", "in")));
            wires.Add(Wire(ns, "42", new System.Xml.Linq.XElement(ns + "IdentCon", new System.Xml.Linq.XAttribute("UId", "39")), Con(ns, "40", "operand")));
            return doc.ToString();
        }

        static System.Xml.Linq.XElement Con(System.Xml.Linq.XNamespace ns, string uid, string pin) =>
            new System.Xml.Linq.XElement(ns + "NameCon", new System.Xml.Linq.XAttribute("UId", uid), new System.Xml.Linq.XAttribute("Name", pin));

        static System.Xml.Linq.XElement Wire(System.Xml.Linq.XNamespace ns, string uid, params System.Xml.Linq.XElement[] ends) =>
            new System.Xml.Linq.XElement(ns + "Wire", new System.Xml.Linq.XAttribute("UId", uid), ends);

        [Fact]
        public void The_compare_view_says_the_changes_in_words_each_with_its_row_in_the_drawing()
        {
            // reviewer, 2026-12-18: the same lines Claude gets, so the owner sees the change before finding it in the drawing
            var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "AlarmsContainer.xml"));
            var before = SimaticMl.Parse(xml);
            var after = SimaticMl.Parse(Rewire(xml));
            var diff = BlockDiff.Compare(before, after);
            var row = diff.Parts.FindIndex(p => p.Kind == DiffKind.Changed) + 1;
            var words = Offline.OfflineCompare.Words(before, after, diff);
            Assert.Equal(2, words.Count);
            Assert.All(words, w => Assert.Equal(row, w.row));
            Assert.Equal("network " + row + ": contact \"Door_Closed\" added, after contact \"InputValues_DB\".InputsDigital.Reset", words[0].line);

            // the network before it removed: the changed one has a new number, and the removed line points at the removed one
            after.Networks.RemoveAt(row - 2);
            diff = BlockDiff.Compare(before, after);
            words = Offline.OfflineCompare.Words(before, after, diff);
            var removed = Assert.Single(words, w => w.line == "network " + (row - 1) + " removed");
            Assert.Equal(DiffKind.Removed, diff.Parts[removed.row - 1].Kind);
            var changed = words.First(w => w.line.Contains("Door_Closed"));
            Assert.Equal(DiffKind.Changed, diff.Parts[changed.row - 1].Kind);
            Assert.StartsWith("network " + (row - 1) + ": ", changed.line);

            // GRAPH: by step and transition
            var graph = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Synthetic", "Tank_Sequence_GRAPH.xml"));
            var left = SimaticMl.Parse(graph);
            var right = SimaticMl.Parse(graph.Replace("\"Level_Low\"", "\"Level_Empty\""));
            diff = BlockDiff.Compare(left, right);
            var line = Assert.Single(Offline.OfflineCompare.Words(left, right, diff));
            Assert.Equal("transition 4 Empty: condition: normally closed contact \"Level_Low\" → \"Level_Empty\"", line.line);
            Assert.Equal("T4", diff.Parts[line.row - 1].NewKey);

            Assert.Empty(Offline.OfflineCompare.Words(null, after, BlockDiff.Compare(null, after)));      // a new block: nothing to compare
            Assert.Empty(Offline.OfflineCompare.Words(before, before, BlockDiff.Compare(before, before)));
        }

#if NETFRAMEWORK
        [Fact]
        public void Selecting_a_line_of_the_words_shows_its_network_in_the_compare_view()
        {
            var graph = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Synthetic", "Tank_Sequence_GRAPH.xml"));
            Exception failed = null;
            var ui = new System.Threading.Thread(() =>
            {
                try
                {
                    using (var form = new System.Windows.Forms.Form { ClientSize = new System.Drawing.Size(1200, 700) })
                    using (var view = new App.CompareView(SimaticMl.Parse(graph), SimaticMl.Parse(graph.Replace("\"Level_Low\"", "\"Level_Empty\"").Replace("\"Start\"", "\"Start_Button\"")), "a backup", "now")
                           { Dock = System.Windows.Forms.DockStyle.Fill })
                    {
                        form.Controls.Add(view);
                        form.CreateControl();
                        var list = (System.Windows.Forms.ListView)Assert.Single(view.Controls.Find("words", true));
                        _ = list.Handle;
                        Assert.Equal(new[] { "transition 1 Start_Fill: condition: contact \"Start\" → \"Start_Button\"", "transition 4 Empty: condition: normally closed contact \"Level_Low\" → \"Level_Empty\"" },
                                     list.Items.Cast<System.Windows.Forms.ListViewItem>().Select(i => i.Text));
                        list.Items[1].Selected = true;
                        Assert.Equal(1, view.CurrentChange);                  // the second change, as with Next change
                        list.Items[1].Selected = false;
                        list.Items[0].Selected = true;
                        Assert.Equal(0, view.CurrentChange);
                    }
                    using (var same = new App.CompareView(SimaticMl.Parse(graph), SimaticMl.Parse(graph), "a backup", "now"))
                        Assert.Empty(same.Controls.Find("words", true));       // no empty list
                }
                catch (Exception e) { failed = e; }
            });
            ui.SetApartmentState(System.Threading.ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
        }
#endif

        [Fact]
        public void A_contact_turned_into_a_normally_closed_one_is_marked_itself()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "AlarmsContainer.xml");
            var xml = File.ReadAllText(path);
            var negated = xml.Replace("<Part Name=\"Contact\" UId=\"26\" />", "<Part Name=\"Contact\" UId=\"26\"><Negated Name=\"operand\" /></Part>");
            Assert.NotEqual(xml, negated);
            var diff = BlockDiff.Compare(SimaticMl.Parse(xml), SimaticMl.Parse(negated));
            var changed = Assert.Single(diff.Parts, p => p.Kind != DiffKind.Same);
            Assert.Empty(changed.AddedTexts);                 // no name changed ...
            Assert.NotEmpty(changed.AddedPrims);              // ... but the drawing of the contact did: that element is highlighted
            Assert.True(changed.AddedPrims.Count < 4, "only the changed element, not the whole network: " + changed.AddedPrims.Count);
        }

        [Fact]
        public void A_few_changes_in_a_very_long_text_are_shown_as_those_few()
        {
            // a DB of 10,000 members on V20 (2026-12-24): 50 new start values and one difference at the top read "10648 lines changed"
            var old = Enumerable.Range(0, 10650).Select(i => "   Value" + i + " := " + i + ";").ToList();
            var now = old.ToList();
            now[0] += " // first";
            for (var i = 100; i < 10100; i += 200) now[i] = "   Value" + i + " := 9;";
            now.Insert(5000, "   Added := 1;");
            now.RemoveAt(9001);
            var lines = BlockDiff.Lines(string.Join("\n", old), string.Join("\n", now));
            Assert.Equal(51, lines.Count(l => l.kind == DiffKind.Changed));
            Assert.Equal("   Added := 1;", Assert.Single(lines, l => l.kind == DiffKind.Added).after);
            Assert.Equal("   Value9000 := 9000;", Assert.Single(lines, l => l.kind == DiffKind.Removed).before);
            Assert.Equal(old, lines.Where(l => l.before != null).Select(l => l.before));
            Assert.Equal(now, lines.Where(l => l.after != null).Select(l => l.after));

            // too many differences to follow: still no equal line is called changed
            for (var i = 1; i < now.Count; i++) now[i] = i % 2 == 0 && i < old.Count ? old[i] : "   Other" + i + " := 0;";
            lines = BlockDiff.Lines(string.Join("\n", old), string.Join("\n", now));
            Assert.DoesNotContain(lines, l => l.kind == DiffKind.Changed && l.before == l.after);
            Assert.True(lines.Count(l => l.kind == DiffKind.Same) > 5000);
        }

        [Fact]
        public void Following_the_few_differences_finds_as_many_equal_lines_as_the_exact_table()
        {
            var random = new Random(20261224);
            for (var round = 0; round < 400; round++)
            {
                int n = random.Next(0, 25), m = random.Next(0, 25), letters = random.Next(1, 6);
                var a = Enumerable.Range(0, n).Select(_ => random.Next(letters)).ToArray();
                var b = Enumerable.Range(0, m).Select(_ => random.Next(letters)).ToArray();
                var table = new int[n + 1, m + 1];
                for (var i = n - 1; i >= 0; i--)
                    for (var j = m - 1; j >= 0; j--)
                        table[i, j] = a[i] == b[j] ? table[i + 1, j + 1] + 1 : Math.Max(table[i + 1, j], table[i, j + 1]);
                var pairs = BlockDiff.FewDifferences(n, m, (i, j) => a[i] == b[j], 60);
                Assert.Equal(table[0, 0], pairs.Count);
                Assert.All(pairs, p => Assert.Equal(a[p.o], b[p.n]));
                for (var k = 1; k < pairs.Count; k++) Assert.True(pairs[k].o > pairs[k - 1].o && pairs[k].n > pairs[k - 1].n);
                var differences = n + m - 2 * table[0, 0];
                if (differences > 0) Assert.Null(BlockDiff.FewDifferences(n, m, (i, j) => a[i] == b[j], differences - 1));
            }
        }

        [Fact]
        public void Code_is_compared_line_by_line()
        {
            var lines = BlockDiff.Lines("a := 1;\nb := 2;\nc := 3;\n", "a := 1;\nb := 5;\nc := 3;\nd := 4;\n");
            Assert.Equal(new[] { DiffKind.Same, DiffKind.Changed, DiffKind.Same, DiffKind.Added }, lines.Select(l => l.kind));
            Assert.Equal("b := 2;", lines[1].before);
            Assert.Equal("b := 5;", lines[1].after);
        }

        [Fact]
        public void Graph_steps_are_compared_by_number()
        {
            BlockDocument Tank() => SimaticMl.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Synthetic", "Tank_Sequence_GRAPH.xml")));
            var after = Tank();
            after.Graph.Sequences[0].Steps.First(s => s.Number == 2).Actions[0].Text = "\"Valve_In_2\"";
            var diff = BlockDiff.Compare(Tank(), after);
            Assert.True(diff.IsGraph);
            Assert.Equal(DiffKind.Changed, diff.NewMarks["S2"]);
            Assert.DoesNotContain("S3", diff.NewMarks.Keys);
        }
    }
}

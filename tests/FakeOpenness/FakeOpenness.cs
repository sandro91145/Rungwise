// In-memory imitation of the parts of the TIA Portal Openness API the bridge uses.
// Type and member names follow the real Siemens.Engineering API so the late-bound code paths are exercised.
// Some members are deliberately implemented as explicit interface implementations (as the real API may do).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace Siemens.Engineering
{
    /// <summary>Tests: runs just before the fake changes a project (an import, a source generated, a block deleted): what a bridge
    /// stopped at that moment leaves behind can be looked at there, or the change can fail.</summary>
    public static class FakeHooks
    {
        public static Action<string> Changing;
        /// <summary>Tests: an opened project is marked as changed at once, as V20 does with some real projects.</summary>
        public static bool ChangedWhenOpened;
        /// <summary>Tests: runs each time the project's name is read: a slow TIA Portal.</summary>
        public static Action ProjectNameRead;
        internal static void Change(string what) => Changing?.Invoke(what);
        /// <summary>Like V20: a PLC data type offers a compiler of its own (false: a TIA Portal that does not).</summary>
        public static bool TypesCompileAlone = true;
        /// <summary>Tests: a data type was compiled on its own.</summary>
        public static Action<string> TypeCompiled;
        /// <summary>Tests: TIA Portal's error for a data type's compile, or null when it compiles.</summary>
        public static Func<string, string> TypeCompileError;
        /// <summary>Tests: runs each time a device item is asked for its software (how the bridge finds the PLCs): a slow project.</summary>
        public static Action SoftwareAsked;
        /// <summary>Tests: runs before a block is exported (throw to fail it).</summary>
        public static Action Exporting;
        /// <summary>Tests: runs when a block is compiled on its own (a compile that changes the block, or fails).</summary>
        public static Action<PlcBlock> Compiling;
    }

    public interface IEngineeringObject { }
    public interface IEngineeringService { }
    public interface IEngineeringServiceProvider
    {
        T GetService<T>() where T : class, IEngineeringService;
    }

    public interface INamed { string Name { get; } }

    public class EngineeringTargetInvocationException : Exception
    {
        public EngineeringTargetInvocationException(string message) : base(message) { }
    }

    /// <summary>Like Openness when nobody answers TIA Portal's "Openness access" window in time.</summary>
    public class EngineeringSecurityException : Exception
    {
        public EngineeringSecurityException(string message) : base(message) { }
    }

    /// <summary>Like V20 when the user logged on to a protected project lacks a right (see PlcTagTableComposition.RefusedRight).</summary>
    public class FunctionRightNotFoundException : Exception
    {
        public FunctionRightNotFoundException(string message) : base(message) { }
    }

    public enum TiaPortalMode { WithUserInterface, WithoutUserInterface }
    [Flags] public enum ExportOptions { None = 0, WithDefaults = 1, WithReadOnly = 2 }
    public enum ImportOptions { None = 0, Override = 1 }

    public class Composition<T> : IEnumerable<T> where T : class, INamed
    {
        internal readonly List<T> List = new List<T>();
        /// <summary>V20 finds tags whatever their case ("ZZ_CASE" finds "ZZ_case"); other compositions as written.</summary>
        protected virtual StringComparison NameComparison => StringComparison.Ordinal;
        public T Find(string name) => List.FirstOrDefault(x => string.Equals(x.Name, name, NameComparison));
        public IEnumerator<T> GetEnumerator() => List.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        internal void Remove(T item) => List.Remove(item);
    }

    public sealed class TiaPortal : IDisposable
    {
        internal static readonly List<TiaPortalProcess> Running = new List<TiaPortalProcess>();
        public TiaPortalMode Mode { get; }
        public ProjectComposition Projects { get; } = new ProjectComposition();
        public bool Disposed { get; private set; }

        public TiaPortal(TiaPortalMode mode) { Mode = mode; }
        public Siemens.Engineering.HW.HardwareCatalog.HardwareCatalog HardwareCatalog { get; } = new Siemens.Engineering.HW.HardwareCatalog.HardwareCatalog();

        public static IList<TiaPortalProcess> GetProcesses()
        {
            EnsureDemo();
            return Running.ToList();
        }

        static bool demoCreated;

        /// <summary>
        /// Demo mode for screenshots: with FAKE_TIA_DEMO_DIR set, a running "TIA Portal" with project Demo and PLC_1 appears,
        /// containing every SimaticML file of that directory as a program block.
        /// </summary>
        static void EnsureDemo()
        {
            var dir = Environment.GetEnvironmentVariable("FAKE_TIA_DEMO_DIR");
            if (demoCreated || string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            demoCreated = true;
            var portal = new TiaPortal(TiaPortalMode.WithUserInterface);
            var projectDir = Path.Combine(Path.GetTempPath(), "fake-tia-demo");
            Directory.CreateDirectory(projectDir);
            var file = Path.Combine(projectDir, "Demo.ap20");
            File.WriteAllText(file, "fake");
            var project = portal.Projects.Open(new FileInfo(file));
            project.Devices.CreateWithItem("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "PLC_1", "PLC_1");
            var software = (PlcSoftware)project.Devices.First().DeviceItems.First().DeviceItems.First().Software;
            var folder = software.BlockGroup.Groups.Create("Machine");
            foreach (var xml in Directory.GetFiles(dir, "*.xml").OrderBy(f => f))
            {
                var text = File.ReadAllText(xml);
                if (!text.Contains("<SW.Blocks.")) continue;
                var target = text.Contains("<SW.Blocks.OB") ? software.BlockGroup.Blocks : folder.Blocks;
                target.Import(new FileInfo(xml), ImportOptions.Override);
            }
            var tags = software.TagTableGroup.TagTables.Create("IO");
            tags.Tags.Create("DI_EmergencyStop", "Bool", "%I0.0");
            tags.Tags.Create("DI_Start", "Bool", "%I0.1");
            Running.Add(new TiaPortalProcess(4711, portal));
        }

        /// <summary>Test helper: the user (or Explorer) starts TIA Portal, optionally with a project file; TIA Portal handles the log on itself.</summary>
        public static TiaPortalProcess SimulateUserStart(string projectPath)
        {
            var portal = new TiaPortal(TiaPortalMode.WithUserInterface);
            if (projectPath != null) portal.Projects.OpenUnchecked(new FileInfo(projectPath));
            var p = new TiaPortalProcess(5000 + Running.Count, portal);
            Running.Add(p);
            return p;
        }

        /// <summary>Test helper: pretend a TIA Portal with UI is running.</summary>
        public static TiaPortalProcess SimulateRunningInstance(int id)
        {
            var p = new TiaPortalProcess(id, new TiaPortal(TiaPortalMode.WithUserInterface));
            Running.Add(p);
            return p;
        }

        public static void ResetSimulation() { FakeHooks.Changing = null; FakeHooks.Exporting = null; FakeHooks.Compiling = null; MultilingualTextItem.TextSet = null; SW.Tags.PlcTagComposition.Refuses = null; Running.Clear(); TiaPortalProcess.AccessNotAllowed = false; TiaPortalProcess.AccessRefused = false; TiaPortalProcess.AttachSecurityError = null; TiaPortalProcess.Attaching = null; SW.Tags.PlcTagTableComposition.RefusedRight = null; }

        public void Dispose() => Disposed = true;
    }

    public sealed class TiaPortalProcess
    {
        readonly TiaPortal portal;
        internal TiaPortalProcess(int id, TiaPortal portal) { Id = id; this.portal = portal; }
        public int Id { get; }
        public TiaPortalMode Mode => portal.Mode;
        public FileInfo ProjectPath => portal.Projects.FirstOrDefault()?.Path;
        /// <summary>Simulates an Openness access window nobody answered: Attach fails after TIA Portal's wait.</summary>
        public static bool AccessNotAllowed { get; set; }
        /// <summary>Simulates No or the X in that window: TIA Portal refuses at once (seen on V20, 2026-12-10).</summary>
        public static bool AccessRefused { get; set; }
        /// <summary>Any other message Openness gives when it does not let the program in (e.g. a user outside the group).</summary>
        public static string AttachSecurityError { get; set; }
        /// <summary>Runs first in Attach: a test blocks here as TIA Portal does until its access window is answered.</summary>
        public static Action Attaching { get; set; }
        public TiaPortal Attach()
        {
            Attaching?.Invoke();
            return AttachSecurityError != null ? throw new EngineeringSecurityException(AttachSecurityError) :
            AccessRefused ? throw new EngineeringSecurityException("Security error.\r\n\r\nThis process is not permitted to connect to TIA-Portal.")
            : AccessNotAllowed ? throw new EngineeringSecurityException("Security error. The operation has timed out.") : portal;
        }
    }

    /// <summary>Fake user management: a project file containing "protected:&lt;Project|Global&gt;:&lt;user&gt;:&lt;password&gt;" needs a log on.</summary>
    public enum UmacUserType { Project, Global }

    public sealed class UmacCredentials
    {
        public string Name { get; set; }
        public UmacUserType Type { get; set; }
        internal string Password;

        public void SetPassword(System.Security.SecureString password)
        {
            var ptr = System.Runtime.InteropServices.Marshal.SecureStringToGlobalAllocUnicode(password);
            try { Password = System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr); }
            finally { System.Runtime.InteropServices.Marshal.ZeroFreeGlobalAllocUnicode(ptr); }
        }
    }

    public delegate void UmacDelegate(UmacCredentials umacCredentials);

    public sealed class ProjectComposition : Composition<Project>
    {
        /// <summary>How often the last Open called the UMAC delegate (tests).</summary>
        public static int LogonRequests;

        public Project Open(FileInfo path) => Open(path, null);

        /// <summary>As TIA Portal V21 did (2026-12-06): the upgraded project goes to a new folder "&lt;folder&gt;_V21" next to the original, which stays.</summary>
        public Project OpenWithUpgrade(FileInfo path, UmacDelegate umacDelegate)
        {
            var original = Open(path, umacDelegate);
            List.Remove(original);
            var folder = path.Directory!;
            var target = Directory.CreateDirectory(Path.Combine(folder.Parent!.FullName, folder.Name + "_V21"));
            var file = new FileInfo(Path.Combine(target.FullName, target.Name + path.Extension));
            File.Copy(path.FullName, file.FullName, true);
            var upgraded = new Project(Path.GetFileNameWithoutExtension(file.Name), file, this);
            List.Add(upgraded);
            return upgraded;
        }

        internal Project OpenUnchecked(FileInfo path)
        {
            var p = new Project(Path.GetFileNameWithoutExtension(path.Name), path, this) { IsModified = FakeHooks.ChangedWhenOpened };
            List.Add(p);
            return p;
        }

        public Project Open(FileInfo path, UmacDelegate umacDelegate)
        {
            // as TIA Portal V20 (2026-12-29): it goes by the path the FileInfo was made with, and a listed one has only the name in the .NET Framework
            if (!Path.IsPathRooted(path.ToString())) throw new EngineeringTargetInvocationException("The argument 'path' cannot be a relative path");
            if (!path.Exists) throw new EngineeringTargetInvocationException("File not found");
            // the bridge reads a project file's first line (<Data Type="Project" ...>); the fake's own line may follow it
            var content = File.ReadAllLines(path.FullName).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("protected:"));
            if (content != null)
            {
                var parts = content.Split(':');
                if (umacDelegate == null) throw new EngineeringTargetInvocationException("The project is protected. Log on with valid credentials (UMAC).");
                var credentials = new UmacCredentials();
                LogonRequests++;
                umacDelegate(credentials);
                if (credentials.Type.ToString() != parts[1] || credentials.Name != parts[2] || credentials.Password != parts[3])
                    throw new EngineeringTargetInvocationException("Error when calling method 'Open' of type 'Siemens.Engineering.ProjectComposition'.\n\nUnable to open the project under path '" + path.FullName + "'.\n\nThe project is protected. Either login or authentication is failed with provided credentials. Either your credentials are incorrect or the user account you are trying to log in with is deactivated. Log in with correct credentials or contact a user who can activate your user account..");
            }
            var p = new Project(Path.GetFileNameWithoutExtension(path.Name), path, this) { IsModified = FakeHooks.ChangedWhenOpened };
            List.Add(p);
            return p;
        }

        /// <summary>Tests: retrieving stops with this error after the first file.</summary>
        public static string RetrieveStops;

        /// <summary>Unpacks into a folder named like the archive below the target, and opens the project file in it.</summary>
        public Project Retrieve(FileInfo sourcePath, DirectoryInfo targetDirectory, UmacDelegate umacDelegate)
        {
            var folder = Directory.CreateDirectory(Path.Combine(targetDirectory.FullName, Path.GetFileNameWithoutExtension(sourcePath.Name)));
            using (var stream = sourcePath.OpenRead())
            using (var zip = new System.IO.Compression.ZipArchive(stream))
                foreach (var entry in zip.Entries)
                {
                    var to = Path.Combine(folder.FullName, entry.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    using (var from = entry.Open()) using (var file = File.Create(to)) from.CopyTo(file);
                    if (RetrieveStops != null) throw new EngineeringTargetInvocationException(RetrieveStops);
                }
            return Open(new FileInfo(folder.GetFiles("*.ap*").Single().FullName), umacDelegate);   // a listed file has only its name in the .NET Framework
        }

        public Project RetrieveWithUpgrade(FileInfo sourcePath, DirectoryInfo targetDirectory, UmacDelegate umacDelegate)
        {
            var project = Retrieve(sourcePath, targetDirectory, umacDelegate);
            project.IsModified = true;
            return project;
        }

        public Project Create(DirectoryInfo targetDirectory, string name)
        {
            var dir = Directory.CreateDirectory(Path.Combine(targetDirectory.FullName, name));
            var file = new FileInfo(Path.Combine(dir.FullName, name + ".ap19"));
            File.WriteAllText(file.FullName, "fake");
            var p = new Project(name, file, this);
            List.Add(p);
            return p;
        }
    }

    public sealed class Project : INamed
    {
        readonly ProjectComposition owner;
        internal Project(string name, FileInfo path, ProjectComposition owner) { this.name = name; Path = path; this.owner = owner; }
        readonly string name;
        public string Name { get { FakeHooks.ProjectNameRead?.Invoke(); return name; } }
        public FileInfo Path { get; }
        public bool IsModified { get; internal set; }
        public int SaveCount { get; private set; }
        public LanguageSettings LanguageSettings { get; } = new LanguageSettings();
        public DeviceComposition Devices { get; } = new DeviceComposition();
        /// <summary>Tests: devices outside every group, and the subnets.</summary>
        public UngroupedDevices UngroupedDevicesGroup { get; } = new UngroupedDevices();
        public List<Subnet> Subnets { get; } = new List<Subnet>();
        public void Save() { SaveCount++; IsModified = false; }
        public void Close() => owner.Remove(this);
    }

    /// <summary>Empty unless a test calls Use: then the first language is the editing language.</summary>
    public sealed class LanguageSettings
    {
        public Language EditingLanguage { get; private set; }
        public List<Language> ActiveLanguages { get; } = new List<Language>();
        public void Use(string cultures)
        {
            foreach (var c in cultures.Split(',').Where(c => ActiveLanguages.All(l => l.Culture.Name != c))) ActiveLanguages.Add(new Language { Culture = new System.Globalization.CultureInfo(c) });
            EditingLanguage = ActiveLanguages.First(l => l.Culture.Name == cultures.Split(',')[0]);
        }
    }

    public sealed class MultilingualText
    {
        public List<MultilingualTextItem> Items { get; } = new List<MultilingualTextItem>
        {
            new MultilingualTextItem { Language = new Language { Culture = new System.Globalization.CultureInfo("de-DE") } },
            new MultilingualTextItem { Language = new Language { Culture = new System.Globalization.CultureInfo("en-US") } },
        };
    }

    public sealed class MultilingualTextItem
    {
        public Language Language { get; set; }
        string text;
        /// <summary>Set by a test: runs after a text was set (throw: TIA Portal set it and still gave an error).</summary>
        public static Action<string> TextSet;
        public string Text { get => text; set { text = value; TextSet?.Invoke(value); } }
    }

    public sealed class Language
    {
        public System.Globalization.CultureInfo Culture { get; set; }
    }
}

namespace Siemens.Engineering.HW
{
    public sealed class DeviceComposition : Composition<Device>
    {
        public Device CreateWithItem(string typeIdentifier, string name, string deviceName)
        {
            if (!typeIdentifier.StartsWith("OrderNumber:")) throw new EngineeringTargetInvocationException("Invalid type identifier");
            var device = new Device { Name = deviceName, TypeIdentifier = "System:Device.S71500" };
            var rack = new DeviceItem { Name = "Rail_0", TypeIdentifier = "System:Rack" };
            var cpu = new DeviceItem { Name = name, TypeIdentifier = typeIdentifier, Software = new PlcSoftware(name) };
            var hmiLike = new DeviceItem { Name = "PROFINET interface_1", TypeIdentifier = "System:Interface" };
            cpu.DeviceItems.List.Add(hmiLike);
            rack.DeviceItems.List.Add(cpu);
            device.DeviceItems.List.Add(rack);
            List.Add(device);
            return device;
        }

        /// <summary>
        /// Tests: an ET 200 station with one fail-safe module (it has F-parameters such as Failsafe_FDestinationAddress) whose
        /// inputs and outputs the controller addresses. Lengths in bits, like Openness.
        /// </summary>
        public Device CreateFailsafeStation(string name, DeviceItem controller, int inputStart, int inputBits, int outputStart, int outputBits)
        {
            var device = new Device { Name = name, TypeIdentifier = "System:Device.ET200SP" };
            var module = new DeviceItem { Name = "F-DI_1", TypeIdentifier = "OrderNumber:6ES7 136-6BA01-0CA0/V1.0" };
            module.Attributes["Failsafe_FDestinationAddress"] = 100;
            module.Addresses.List.Add(new Address { IoType = AddressIoType.Input, StartAddress = inputStart, Length = inputBits, Controller = controller });
            module.Addresses.List.Add(new Address { IoType = AddressIoType.Output, StartAddress = outputStart, Length = outputBits, Controller = controller });
            var standard = new DeviceItem { Name = "DI_1", TypeIdentifier = "OrderNumber:6ES7 131-6BF01-0BA0/V1.0" };
            standard.Addresses.List.Add(new Address { IoType = AddressIoType.Input, StartAddress = inputStart + 100, Length = 8, Controller = controller });
            device.DeviceItems.List.Add(module);
            device.DeviceItems.List.Add(standard);
            List.Add(device);
            return device;
        }
    }

    public sealed class Device : INamed
    {
        public string Name { get; set; }
        public string TypeIdentifier { get; set; }
        public DeviceItemComposition DeviceItems { get; } = new DeviceItemComposition();
        public DeviceItem Add(DeviceItem item) { DeviceItems.List.Add(item); item.Parent = this; return item; }
    }

    public sealed class DeviceItemComposition : Composition<DeviceItem> { }
    public sealed class UngroupedDevices { public string Name => "Ungrouped devices"; public List<Device> Devices { get; } = new List<Device>(); }
    /// <summary>The numbers are TIA Portal's own (tools/HwProbe portset).</summary>
    public enum TransmissionRateAndDuplex { None = 0, AUI10Mbps = 1, Automatic = 2, TP10MbpsHalfDuplex = 10, TP10MbpsFullDuplex = 11, TP100MbpsFullDuplex = 16, FO100MbpsFullDuplex = 18, X1000MbpsFullDuplex = 22, TP1000MbpsFullDuplex = 30 }

    public sealed class Subnet { public string Name { get; set; } public string NetType { get; set; } = "Ethernet"; public List<IoSystem> IoSystems { get; } = new List<IoSystem>(); internal readonly List<Siemens.Engineering.HW.Features.NetworkNode> Nodes = new List<Siemens.Engineering.HW.Features.NetworkNode>(); }
    public sealed class IoSystem
    {
        public string Name { get; set; }
        /// <summary>Tests: the controller's node; a device can only join in its subnet.</summary>
        public Siemens.Engineering.HW.Features.NetworkNode Controller { get; set; }
        internal readonly List<Siemens.Engineering.HW.Features.IoConnector> Members = new List<Siemens.Engineering.HW.Features.IoConnector>();
    }

    public sealed class DeviceItem : INamed, IEngineeringServiceProvider
    {
        internal object Software;
        internal readonly Dictionary<string, object> Attributes = new Dictionary<string, object>();
        readonly AddressComposition addresses = new AddressComposition();
        public AddressComposition Addresses => AddressesBusy ? throw new InvalidOperationException("TIA Portal is busy") : addresses;

        /// <summary>Tests: GetAttribute fails with another error than "not supported" (TIA Portal busy), GetAttributeInfos still answers.</summary>
        public bool AttributesBusy { get; set; }

        /// <summary>Like Openness: an attribute this kind of item does not have is an error.</summary>
        public object GetAttribute(string name) =>
            AttributesBusy ? throw new InvalidOperationException("TIA Portal is busy")
            : Attributes.TryGetValue(name, out var value) ? value : throw new EngineeringNotSupportedException("The attribute " + name + " is not supported");
        /// <summary>Tests: the attribute list and the addresses do not answer either.</summary>
        public bool AttributeInfosBusy { get; set; }
        public bool AddressesBusy { get; set; }
        public IList<Siemens.Engineering.EngineeringAttributeInfo> GetAttributeInfos() =>
            AttributeInfosBusy ? throw new InvalidOperationException("TIA Portal is busy") :
            Attributes.Keys.Select(k => new Siemens.Engineering.EngineeringAttributeInfo { Name = k }).ToList();
        public string Name { get; set; }
        public string TypeIdentifier { get; set; }
        public DeviceItemComposition DeviceItems { get; } = new DeviceItemComposition();

        public bool IsBuiltIn { get; set; }
        public bool IsPlugged { get; set; } = true;
        public int PositionNumber { get; set; }
        // as seen on V20 (tools/HwProbe kinds, 2026-12-29): every item with PLC software is a CPU
        string classification;
        public string Classification { get => classification ?? (Software is Siemens.Engineering.SW.PlcSoftware ? "CPU" : "None"); set => classification = value; }
        public NetworkInterface Interface { get; set; }
        public NetworkPort Port { get; set; }
        /// <summary>Tests: the item or device this one is in.</summary>
        public object Parent { get; set; }

        /// <summary>Tests: the slots modules can be plugged into (a rack).</summary>
        public int[] Slots { get; set; } = new int[0];
        /// <summary>Tests: called after a module was plugged into this rack.</summary>
        public Action<DeviceItem> Plugged { get; set; }

        // as seen on V20 (tools/HwProbe plug, 2026-12-29)
        public IList<Siemens.Engineering.HW.Extensions.PlugLocation> GetPlugLocations() =>
            Slots.Where(s => DeviceItems.List.All(i => i.PositionNumber != s)).Select(s => new Siemens.Engineering.HW.Extensions.PlugLocation { PositionNumber = s, Label = s.ToString() }).ToList();

        /// <summary>Tests: a slot that is free but takes no new module.</summary>
        public int? Refuses { get; set; }

        public bool CanPlugNew(string typeIdentifier, string name, int positionNumber) =>
            positionNumber != Refuses && GetPlugLocations().Any(l => l.PositionNumber == positionNumber) && HardwareCatalog.HardwareCatalog.Entries.Any(e => e.TypeIdentifier == typeIdentifier && e.Takes(TypeIdentifier, positionNumber));

        /// <summary>Tests: called after an item was moved in this rack (item, old slot).</summary>
        public Action<DeviceItem, int> Moved { get; set; }

        // as seen on V20 (tools/HwProbe fbeside compile, 2026-12-29): the server module of an ET 200SP goes one slot on
        public bool CanPlugMove(DeviceItem deviceItem, int positionNumber) => DeviceItems.List.Contains(deviceItem) && GetPlugLocations().Any(l => l.PositionNumber == positionNumber);
        public DeviceItem PlugMove(DeviceItem deviceItem, int positionNumber)
        {
            if (!CanPlugMove(deviceItem, positionNumber)) throw new EngineeringTargetInvocationException("Could not move the device item.");
            var old = deviceItem.PositionNumber;
            deviceItem.PositionNumber = positionNumber;
            Moved?.Invoke(deviceItem, old);
            return deviceItem;
        }

        public DeviceItem PlugNew(string typeIdentifier, string name, int positionNumber)
        {
            if (!CanPlugNew(typeIdentifier, name, positionNumber)) throw new EngineeringTargetInvocationException("Could not create the device item at the container.");
            var entry = HardwareCatalog.HardwareCatalog.Entries.First(e => e.TypeIdentifier == typeIdentifier);
            var item = new DeviceItem { Name = name, TypeIdentifier = typeIdentifier, PositionNumber = positionNumber };
            item.With("TypeName", entry.TypeName);
            entry.Plugged?.Invoke(item);
            Add(item);
            Plugged?.Invoke(item);
            return item;
        }

        /// <summary>Tests: its addresses begin somewhere else now.</summary>
        public void Move(int start) { foreach (var a in addresses.List) a.StartAddress = start; }

        /// <summary>Tests: TIA Portal does not take it out again.</summary>
        public bool Stays { get; set; }
        public void Delete()
        {
            if (Stays) throw new EngineeringTargetInvocationException("The object is in use.");
            ((DeviceItem)Parent).DeviceItems.List.Remove(this);
            Removed?.Invoke();
        }
        /// <summary>Tests: called after it was taken out.</summary>
        public Action Removed { get; set; }

        /// <summary>Tests: adds an item below this one.</summary>
        public DeviceItem Add(DeviceItem item) { DeviceItems.List.Add(item); item.Parent = this; return item; }
        public DeviceItem With(string attribute, object value) { Attributes[attribute] = value; return this; }
        /// <summary>Tests: several controllers for a shared device.</summary>
        public DeviceItem At(string io, int start, int bits, params DeviceItem[] controllers)
        {
            addresses.List.Add(new Address { IoType = (AddressIoType)Enum.Parse(typeof(AddressIoType), io), StartAddress = start, Length = bits, Controller = controllers.FirstOrDefault(), Others = controllers.Skip(1).ToArray() });
            return this;
        }

        public T GetService<T>() where T : class, IEngineeringService
        {
            if (typeof(T) == typeof(NetworkInterface)) return Interface as T;
            if (typeof(T) == typeof(NetworkPort)) return Port as T;
            if (typeof(T) == typeof(SoftwareContainer)) FakeHooks.SoftwareAsked?.Invoke();
            if (typeof(T) == typeof(SoftwareContainer) && Software != null) return new SoftwareContainer(Software) as T;
            return null;
        }
    }
}

namespace Siemens.Engineering.HW.Extensions
{
    public sealed class PlugLocation { public int PositionNumber { get; set; } public string Label { get; set; } }
}

namespace Siemens.Engineering.HW.HardwareCatalog
{
    public sealed class CatalogEntry
    {
        public string TypeIdentifier => "OrderNumber:" + ArticleNumber + "/" + Version;
        public string ArticleNumber { get; set; }
        public string Version { get; set; }
        public string TypeName { get; set; }
        public string CatalogPath { get; set; }
        public string Description { get; set; }
        /// <summary>Tests: which rack takes it, and what it is like when plugged.</summary>
        internal Func<string, int, bool> Takes = (rack, slot) => true;
        internal Action<DeviceItem> Plugged;
    }

    /// <summary>Texts as in V20's catalogue. It finds a part of an order number, with or without its blanks.</summary>
    public sealed class HardwareCatalog
    {
        static bool Rail(string rack, int slot) => rack == "System:Rack.Rail" && slot > 1;
        static CatalogEntry Di(string version) => new CatalogEntry
        {
            ArticleNumber = "6ES7 521-1BH00-0AB0", Version = version, TypeName = "DI 16x24VDC HF", CatalogPath = @"Root\Controllers\SIMATIC S7-1500\DI\DI 16x24VDC HF\6ES7 521-1BH00-0AB0",
            Description = "Digital input module DI16 x 24VDC; grouping 16; input delay 0.05..20ms", Takes = Rail, Plugged = i => i.At("Input", 4, 16),
        };
        internal static readonly List<CatalogEntry> Entries = new List<CatalogEntry>
        {
            Di("V1.0"), Di("V2.0"), Di("V2.10"), Di("V2.2"),
            new CatalogEntry { ArticleNumber = "6ES7 505-0KA00-0AB0", Version = "V1.0", TypeName = "PS 25W 24VDC", CatalogPath = @"Root\Controllers\SIMATIC S7-1500\PS", Description = "System power supply", Takes = (rack, slot) => rack == "System:Rack.Rail" && slot == 0 },
            new CatalogEntry { ArticleNumber = "6ES7 131-6BH01-0BA0", Version = "V0.0", TypeName = "DI 16x24VDC ST", CatalogPath = @"Root\Distributed I/O\ET 200SP\DI", Description = "Digital input module", Takes = (rack, slot) => rack == "System:Rack.ET200SP" && slot < 100 },
            new CatalogEntry { ArticleNumber = "6ES7 193-6PA00-0AA0", Version = "V1.1", TypeName = "Server module", CatalogPath = "Root", Description = "Server module", Takes = (rack, slot) => rack == "System:Rack.ET200SP" && slot < 100 },
            new CatalogEntry { ArticleNumber = "6ES7 526-1BH00-0AB0", Version = "V1.0", TypeName = "F-DI 16x24V DC", CatalogPath = @"Root\Controllers\SIMATIC S7-1500\DI\F-DI 16x24V DC", Description = "Digital input module DI 16x24VDC, PROFIsafe V2, fail-safe", Takes = Rail },
            new CatalogEntry { ArticleNumber = "6ES7 999-0AA00-0AA0", Version = "V1.0", TypeName = "DI 8 unlabelled", CatalogPath = "Root", Description = "Digital input module", Takes = Rail, Plugged = i => i.With("Failsafe_FDestinationAddress", 1) },
        };

        public IList<CatalogEntry> Find(string filter) => Entries.Where(e => (e.ArticleNumber + "|" + e.TypeName).Replace(" ", "").IndexOf(filter.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
    }
}

namespace Siemens.Engineering.HW.Features
{
    public sealed class SoftwareContainer : IEngineeringService
    {
        internal SoftwareContainer(object software) { Software = software; }
        public object Software { get; }
    }

    public sealed class NetworkInterface : IEngineeringService
    {
        public string InterfaceType { get; set; } = "Ethernet";
        public string InterfaceOperatingMode { get; set; } = "IoDevice";
        public List<NetworkNode> Nodes { get; } = new List<NetworkNode>();
        public List<IoController> IoControllers { get; } = new List<IoController>();
        public List<IoConnector> IoConnectors { get; } = new List<IoConnector>();
    }

    /// <summary>A port's settings are attributes too, and not every port has every one.</summary>
    public sealed class NetworkPort : IEngineeringService
    {
        public NetworkPort(Siemens.Engineering.HW.DeviceItem item) { Parent = item; }
        public Siemens.Engineering.HW.DeviceItem Parent { get; }
        public readonly Dictionary<string, object> Attributes = new Dictionary<string, object>();
        public object GetAttribute(string name) => Attributes.TryGetValue(name, out var value) && !Hidden(name) ? value : throw new EngineeringNotSupportedException("The attribute " + name + " is not supported");
        public List<NetworkPort> ConnectedPorts { get; } = new List<NetworkPort>();

        // As seen on V20 and V21 (tools/HwProbe portset, 2026-12-30), for ports made with Real(): a port that is off hides its other settings, a partner hides the
        // boundary of the topology and brings a cable length; speed and monitoring change at both ports; a fixed speed switches monitoring on, and it stays on.
        static readonly string[] AtBoth = { "TransmissionRateAndDuplex", "PortMonitoring" };
        public string[] Speeds { get; set; } = { "Automatic", "TP100MbpsFullDuplex" };
        /// <summary>Tests: called after a setting or the partner was written.</summary>
        public Action<string> Written { get; set; }

        public NetworkPort Real()
        {
            foreach (var (name, value) in new (string, object)[] { ("PortActivation", true), ("TransmissionRateAndDuplex", Siemens.Engineering.HW.TransmissionRateAndDuplex.Automatic), ("TransmissionRateAutoNegotiation", true), ("PortMonitoring", false),
                                                                   ("EndOfTopologyDiscovery", false), ("EndOfDetectionOfAccessibleDevices", false), ("EndOfSyncDomain", false), ("AlternativePartnerPorts", false), ("CableLength", "Length100m") })
                Attributes[name] = value;
            real = true;
            return this;
        }
        bool real;

        bool Hidden(string name) => real && (name == "CableLength" ? ConnectedPorts.Count == 0 : name != "PortActivation" && Attributes["PortActivation"] is false || name == "EndOfTopologyDiscovery" && ConnectedPorts.Count > 0);

        public void SetAttribute(string name, object value)
        {
            if (!Attributes.ContainsKey(name) || Hidden(name)) throw new EngineeringNotSupportedException("The attribute " + name + " is not supported");
            if (name == "TransmissionRateAndDuplex" && !Speeds.Contains(value.ToString())) throw new EngineeringTargetInvocationException("Transmission rate/duplex cannot be set to value \"" + (int)value + "\".");
            foreach (var port in AtBoth.Contains(name) ? ConnectedPorts.Concat(new[] { this }) : new[] { this })
            {
                port.Attributes[name] = value;
                if (name == "TransmissionRateAndDuplex" && value.ToString() != "Automatic") port.Attributes["PortMonitoring"] = true;
            }
            Written?.Invoke(name);
        }

        public void ConnectToPort(NetworkPort other)
        {
            if (other == this || ConnectedPorts.Count > 0 || other.ConnectedPorts.Count > 0) throw new EngineeringTargetInvocationException("No interconnection can be created between these ports.");
            ConnectedPorts.Add(other); other.ConnectedPorts.Add(this);
            Written?.Invoke("partner");
        }

        public void DisconnectFromPort(NetworkPort other)
        {
            if (!ConnectedPorts.Remove(other)) throw new EngineeringTargetInvocationException("Port interconnection cannot be deleted.");
            other.ConnectedPorts.Remove(this);
            Written?.Invoke("partner");
        }
    }

    /// <summary>Like Openness: address, mask and PROFINET name are attributes, not properties.</summary>
    public sealed class NetworkNode
    {
        public readonly Dictionary<string, object> Attributes = new Dictionary<string, object>();
        public object GetAttribute(string name) => Attributes.TryGetValue(name, out var value) ? value : throw new EngineeringNotSupportedException("The attribute " + name + " is not supported");
        Siemens.Engineering.HW.Subnet subnet;
        public Siemens.Engineering.HW.Subnet ConnectedSubnet { get => subnet; set { subnet?.Nodes.Remove(this); subnet = value; subnet?.Nodes.Add(this); } }

        // V20 and V21 (tools/HwProbe iosystem, 2026-12-30): in a new subnet a taken address becomes the next free one
        public void ConnectToSubnet(Siemens.Engineering.HW.Subnet to)
        {
            if (subnet != null) throw new EngineeringTargetInvocationException("The node is already connected to a subnet.");
            ConnectedSubnet = to;
            Free();
        }
        public void DisconnectFromSubnet() => ConnectedSubnet = null;

        internal void Free(string network = null)
        {
            var parts = ((string)Attributes["Address"]).Split('.');
            var net = network ?? string.Join(".", parts.Take(3));
            var last = int.Parse(parts[3]);
            while (subnet.Nodes.Any(n => n != this && (string)n.Attributes["Address"] == net + "." + last)) last++;
            Attributes["Address"] = net + "." + last;
        }
        /// <summary>Tests: called after an attribute was written.</summary>
        public Action<string, object> Written { get; set; }

        // as seen on V20 and V21 (tools/HwProbe names, 2026-12-29): the name only while it is not automatic, and nearly everything is taken
        public void SetAttribute(string name, object value)
        {
            if (!Attributes.ContainsKey(name) || name == "PnDeviceName" && Attributes.TryGetValue("PnDeviceNameAutoGeneration", out var on) && on is true)
                throw new EngineeringNotSupportedException("'set_" + name + "' is not supported by type 'Siemens.Engineering.HW.Node'.");
            if (name == "Address" && ((string)value).Split('.').Length != 4) throw new EngineeringTargetInvocationException(value + " is not a valid IP address");
            Attributes[name] = value;
            if (name == "PnDeviceName") Attributes["PnDeviceNameConverted"] = ((string)value).ToLowerInvariant().Replace("_", "xb").Replace(" ", "xa");
            if (name == "PnDeviceNameAutoGeneration" && value is true && Attributes.TryGetValue("Automatic name (tests)", out var made)) { Attributes["PnDeviceName"] = made; Attributes["PnDeviceNameConverted"] = ((string)made).Replace("_", "xb"); }
            Written?.Invoke(name, value);
        }
    }
    public sealed class IoController { public Siemens.Engineering.HW.IoSystem IoSystem { get; set; } }

    /// <summary>
    /// As seen on V20 and V21 (tools/HwProbe iosystem, 2026-12-30): it joins only in the controller's subnet and out of every other IO system, gets the lowest free
    /// device number, keeps its other settings (hidden while it is out), and its address follows into the controller's network. A device number that is taken is taken all the same.
    /// </summary>
    public sealed class IoConnector
    {
        Siemens.Engineering.HW.IoSystem system;
        readonly Dictionary<string, object> settings = new Dictionary<string, object>();
        public Siemens.Engineering.HW.IoSystem ConnectedToIoSystem { get => system; set { system?.Members.Remove(this); system = value; system?.Members.Add(this); } }
        public int PnDeviceNumber { get; set; }
        /// <summary>Tests: the node beside it, and what happens after it joined or left.</summary>
        public NetworkNode Node { get; set; }
        public Action Joined { get; set; }
        public Action Left { get; set; }

        public void ConnectToIoSystem(Siemens.Engineering.HW.IoSystem to)
        {
            if (system != null) throw new EngineeringTargetInvocationException("The io connector is already connected to an io system.");
            if (Node.ConnectedSubnet == null || Node.ConnectedSubnet != to.Controller.ConnectedSubnet) throw new EngineeringTargetInvocationException("The io connector is not connected to same subnet (as io system).");
            PnDeviceNumber = Enumerable.Range(1, 1000).First(n => to.Members.All(m => m.PnDeviceNumber != n));
            ConnectedToIoSystem = to;
            Defaults();
            Node.Free(string.Join(".", ((string)to.Controller.Attributes["Address"]).Split('.').Take(3)));
            Joined?.Invoke();
        }
        public void DisconnectFromIoSystem() { ConnectedToIoSystem = null; Left?.Invoke(); }

        void Defaults() { if (settings.Count == 0) { settings["PnUpdateTime"] = 2000000L; settings["PnUpdateTimeAutoCalculation"] = true; settings["PnWatchdogFactor"] = 3; } }
        public IList<Siemens.Engineering.EngineeringAttributeInfo> GetAttributeInfos()
        {
            var infos = new List<Siemens.Engineering.EngineeringAttributeInfo> { new Siemens.Engineering.EngineeringAttributeInfo { Name = "ConnectedToIoSystem", AccessMode = "Read" } };
            if (system == null) return infos;
            Defaults();
            return infos.Concat(new[] { "PnDeviceNumber" }.Concat(settings.Keys).Select(n => new Siemens.Engineering.EngineeringAttributeInfo { Name = n, AccessMode = "ReadWrite" })).ToList();
        }
        public object GetAttribute(string name)
        {
            if (system != null) Defaults();
            return name == "ConnectedToIoSystem" ? system : system != null && name == "PnDeviceNumber" ? PnDeviceNumber : system != null && settings.TryGetValue(name, out var v) ? v : throw new EngineeringNotSupportedException("The attribute " + name + " is not supported");
        }
        public void SetAttribute(string name, object value)
        {
            GetAttribute(name);
            if (name == "PnDeviceNumber") { PnDeviceNumber = (int)value; return; }
            if (name == "PnUpdateTime" && settings["PnUpdateTimeAutoCalculation"] is true) throw new EngineeringNotSupportedException("PnUpdateTime cannot be written while it is automatic");
            settings[name] = value;
        }
    }
}

namespace Siemens.Engineering.Compiler
{
    public interface ICompilable : IEngineeringService
    {
        CompilerResult Compile();
    }

    public enum CompilerResultState { Success, Information, Warning, Error }

    public sealed class CompilerResult
    {
        public CompilerResultState State { get; internal set; }
        public int ErrorCount { get; internal set; }
        public int WarningCount { get; internal set; }
        public List<CompilerResultMessage> Messages { get; } = new List<CompilerResultMessage>();
    }

    public sealed class CompilerResultMessage
    {
        public string Path { get; internal set; }
        public string Description { get; internal set; }
        public CompilerResultState State { get; internal set; }
        public List<CompilerResultMessage> Messages { get; } = new List<CompilerResultMessage>();
    }
}

namespace Siemens.Engineering.SW
{
    public sealed class PlcSoftware : INamed, IEngineeringServiceProvider
    {
        public PlcSoftware(string name)
        {
            Name = name;
            ExternalSourceGroup = new PlcExternalSourceSystemGroup(this);
            TagTableGroup.TagTables.Create("Default tag table").IsDefault = true;
        }

        public string Name { get; }
        public PlcBlockSystemGroup BlockGroup { get; } = new PlcBlockSystemGroup();
        public PlcTypeSystemGroup TypeGroup { get; } = new PlcTypeSystemGroup();
        public PlcTagTableSystemGroup TagTableGroup { get; } = new PlcTagTableSystemGroup();
        public PlcExternalSourceSystemGroup ExternalSourceGroup { get; }

        // Explicit implementation: only reachable through the interface.
        T IEngineeringServiceProvider.GetService<T>() =>
            typeof(T) == typeof(ICompilable) ? new SoftwareCompiler(this) as T
            : typeof(T) == typeof(Siemens.Engineering.Safety.SafetyAdministration)
                ? (SafetyUnreadable ? throw new EngineeringNotSupportedException("The safety administration is not available") : Safety as T)
                : null;

        /// <summary>Tests: the safety administration throws, like a broken connection or an unsupported version.</summary>
        public bool SafetyUnreadable { get; set; }

        /// <summary>Only a PLC with a safety program offers the safety administration (tests add one).</summary>
        internal Siemens.Engineering.Safety.SafetyAdministration Safety;

        /// <summary>Tests: a DB TIA Portal keeps under System blocks ("STEP 7 Safety/F-I/O data blocks"), as compiling a safety program makes it.</summary>
        public void AddSystemBlock(string folder, string name)
        {
            var parts = folder.Split('/');
            var group = BlockGroup.SystemBlockGroups.Find(parts[0]) ?? BlockGroup.SystemBlockGroups.Add(parts[0]);
            foreach (var part in parts.Skip(1)) group = group.Groups.Find(part) ?? group.Groups.Add(part);
            group.Blocks.Add(new GlobalDB { Name = name });
        }

        /// <summary>Tests: make a block or PLC data type an instance of a library type (as dragging a type from the library does).</summary>
        public void MakeTypeInstance(string name, string typeName, string version)
        {
            var info = new Siemens.Engineering.Library.Types.LibraryTypeInstanceInfo(typeName, new Version(version));
            var block = AllBlocks().FirstOrDefault(b => b.Name == name);
            if (block != null) { block.LibraryInfo = info; return; }
            IEnumerable<Siemens.Engineering.SW.Types.PlcType> Types(Siemens.Engineering.SW.Types.PlcTypeGroup g) => g.Types.Concat(g.Groups.SelectMany(Types));
            Types(TypeGroup).First(t => t.Name == name).LibraryInfo = info;
        }

        /// <summary>Tests: TIA Portal does not answer for the F-runtime groups' block names.</summary>
        public void RuntimeGroupNamesBusy() { foreach (var g in Safety.RuntimeGroups) g.NamesBusy = true; }

        /// <summary>Tests: a safety program with an F-runtime group like the one in the real project (FOB_RTG1 calls Main_Safety_RTG1).</summary>
        public void AddSafetyRuntimeGroup(string fob, string main, string mainIdb, string info)
        {
            Safety = Safety ?? new Siemens.Engineering.Safety.SafetyAdministration();
            Safety.RuntimeGroups.Add(new Siemens.Engineering.Safety.RuntimeGroup { Name = "F-runtime group 1", FOBName = fob, MainSafetyBlockName = main, MainSafetyBlockIDbName = mainIdb, InfoDbName = info });
        }

        internal IEnumerable<PlcBlock> AllBlocks()
        {
            IEnumerable<PlcBlock> Walk(PlcBlockGroup g) => g.Blocks.Concat(g.Groups.SelectMany(Walk));
            return Walk(BlockGroup);
        }
    }

    sealed class SoftwareCompiler : ICompilable
    {
        readonly PlcSoftware software;
        public SoftwareCompiler(PlcSoftware software) { this.software = software; }

        CompilerResult ICompilable.Compile()
        {
            var result = new CompilerResult();
            IEnumerable<Siemens.Engineering.SW.Types.PlcType> Types(Siemens.Engineering.SW.Types.PlcTypeGroup g) => g.Types.Concat(g.Groups.SelectMany(Types));
            foreach (var t in Types(software.TypeGroup)) t.IsConsistent = true;          // data types are checked with the whole software
            var root = new CompilerResultMessage { Path = software.Name, Description = "Compiling finished" };
            var blocks = new CompilerResultMessage { Path = "Program blocks" };
            root.Messages.Add(blocks);
            foreach (var b in software.AllBlocks())
            {
                var bm = new CompilerResultMessage { Path = b.Name + " (" + b.GetType().Name + b.Number + ")" };
                if (b.Source != null && b.Source.Contains("UNDEFINED_VAR"))
                {
                    bm.State = CompilerResultState.Error;
                    bm.Messages.Add(new CompilerResultMessage { State = CompilerResultState.Error, Description = "Network 1: Tag \"UNDEFINED_VAR\" is not defined." });
                    result.ErrorCount++;
                }
                blocks.Messages.Add(bm);
            }
            result.State = result.ErrorCount > 0 ? CompilerResultState.Error : CompilerResultState.Success;
            root.State = result.State;
            result.Messages.Add(root);
            // like TIA Portal: a summary line without path, carrying the overall state
            result.Messages.Add(new CompilerResultMessage { State = result.State, Description = "Compiling finished (errors: " + result.ErrorCount + "; warnings: 0)" });
            return result;
        }
    }
}

namespace Siemens.Engineering.SW.Blocks
{
    public enum ProgrammingLanguage { Undef, STL, LAD, FBD, SCL, DB, GRAPH, F_STL, F_LAD, F_FBD, F_DB, F_LAD_LIB, F_FBD_LIB, F_CALL }

    public abstract class PlcBlock : INamed, IGenerateSource, IEngineeringServiceProvider
    {
        T IEngineeringServiceProvider.GetService<T>() =>
            typeof(T) == typeof(Siemens.Engineering.Compiler.ICompilable) ? new BlockCompiler(this) as T
            : typeof(T) == typeof(Siemens.Engineering.Library.Types.LibraryTypeInstanceInfo) ? (LibraryInfoBusy ? throw new InvalidOperationException("TIA Portal is busy") : LibraryInfo as T)   // null unless a type instance
            : null;

        /// <summary>Set when this block is an instance of a library type (tests: PlcSoftware.MakeTypeInstance).</summary>
        internal Siemens.Engineering.Library.Types.LibraryTypeInstanceInfo LibraryInfo;

        internal PlcBlockComposition Owner;
        internal string Source;
        internal string RawXml;
        public string Name { get; internal set; }
        public int Number { get; internal set; }
        ProgrammingLanguage language;
        public ProgrammingLanguage ProgrammingLanguage
        {
            get => LanguageBusy ? throw new InvalidOperationException("TIA Portal is busy") : language;
            internal set => language = value;
        }
        /// <summary>Tests: reading the language or the library type information fails (TIA Portal busy).</summary>
        public bool LanguageBusy { get; set; }
        public bool LibraryInfoBusy { get; set; }
        public bool IsConsistent { get; internal set; } = true;
        internal bool FailedOnce;                      // FAILS_ALONE_ONCE: see BlockCompiler
        bool knowHow;
        public bool IsKnowHowProtected { get => KnowHowBusy ? throw new InvalidOperationException("TIA Portal is busy") : knowHow; set => knowHow = value; }   // tests set it
        /// <summary>Tests: reading the know-how protection fails (TIA Portal busy).</summary>
        public bool KnowHowBusy { get; set; }
        internal static long clock = DateTime.Now.Ticks;
        public DateTime ModifiedDate { get; internal set; } = new DateTime(System.Threading.Interlocked.Increment(ref clock));

        public void Export(FileInfo path, ExportOptions options)
        {
            FakeHooks.Exporting?.Invoke();
            if (path.Exists) throw new EngineeringTargetInvocationException("File already exists");
            if (Name.StartsWith("NoExport")) throw new EngineeringTargetInvocationException("Block cannot be exported");
            if (IsKnowHowProtected) throw new EngineeringTargetInvocationException("The export of block '" + Name + "' is not permitted.");   // as V20
            if (!IsConsistent) throw new EngineeringTargetInvocationException("Inconsistent blocks cannot be exported. Compile the block first.");
            // a block imported from a real SimaticML export is exported back unchanged, like TIA Portal does
            if (RawXml != null) { File.WriteAllText(path.FullName, RawXml); return; }
            // like a real export (the parts the bridge reads): name, number, language in the AttributeList
            File.WriteAllText(path.FullName, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Document><SW.Blocks." + GetType().Name + " ID=\"0\"><AttributeList><Name>" +
                System.Security.SecurityElement.Escape(Name) + "</Name><Number>" + Number + "</Number><ProgrammingLanguage>" + ProgrammingLanguage +
                "</ProgrammingLanguage></AttributeList></SW.Blocks." + GetType().Name + "></Document>");
        }

        public void Delete() { FakeHooks.Change("delete " + Name); Owner.Remove(this); }
    }

    sealed class BlockCompiler : Siemens.Engineering.Compiler.ICompilable
    {
        readonly PlcBlock block;
        public BlockCompiler(PlcBlock block) { this.block = block; }
        public Siemens.Engineering.Compiler.CompilerResult Compile()
        {
            FakeHooks.Compiling?.Invoke(block);
            // like TIA Portal compiling one block: the block's messages under "Program blocks"
            var error = block.Source != null && block.Source.Contains("UNDEFINED_VAR") || block.RawXml != null && block.RawXml.Contains("MAKE_INCONSISTENT");
            // seen on V20: an FC compiled on its own while the DB it uses had just been moved (not compiled yet) failed, and
            // compiled fine a moment later; FAILS_ALONE_ONCE stands for that: the first compile fails, later ones succeed
            if (block.Source != null && block.Source.Contains("FAILS_ALONE_ONCE") && !block.FailedOnce) { block.FailedOnce = true; error = true; }
            if (!error) block.IsConsistent = true;
            var result = new Siemens.Engineering.Compiler.CompilerResult
            {
                State = error ? Siemens.Engineering.Compiler.CompilerResultState.Error : Siemens.Engineering.Compiler.CompilerResultState.Success,
            };
            var blocks = new Siemens.Engineering.Compiler.CompilerResultMessage { Path = "Program blocks", State = result.State };
            var bm = new Siemens.Engineering.Compiler.CompilerResultMessage { Path = block.Name + " (" + block.GetType().Name + block.Number + ")", State = result.State };
            if (error)
            {
                bm.Messages.Add(new Siemens.Engineering.Compiler.CompilerResultMessage { State = Siemens.Engineering.Compiler.CompilerResultState.Error, Description = "Network 1: Tag \"UNDEFINED_VAR\" is not defined." });
                result.ErrorCount++;
            }
            blocks.Messages.Add(bm);
            result.Messages.Add(blocks);
            // like V20: every block's compile repeats the PLC's general warnings (here: a marker in the source)
            if (block.Source != null && block.Source.Contains("GENERAL_WARNING"))
            {
                var general = new Siemens.Engineering.Compiler.CompilerResultMessage { Path = "General warnings", State = Siemens.Engineering.Compiler.CompilerResultState.Warning };
                general.Messages.Add(new Siemens.Engineering.Compiler.CompilerResultMessage
                    { State = Siemens.Engineering.Compiler.CompilerResultState.Warning, Description = "Inputs or outputs are used that do not exist in the configured hardware." });
                result.Messages.Add(general);
                result.WarningCount++;
                if (!error) result.State = Siemens.Engineering.Compiler.CompilerResultState.Warning;
            }
            return result;
        }
    }

    public sealed class OB : PlcBlock { }
    public sealed class FB : PlcBlock { }
    public sealed class FC : PlcBlock { }
    public sealed class GlobalDB : PlcBlock { }
    /// <summary>An FB's instance DB, or (as on V20) a DB derived from a PLC data type: InstanceOfName names either.</summary>
    public sealed class InstanceDB : PlcBlock { public string InstanceOfName { get; internal set; } }
    /// <summary>An Array DB (S7-1500): its source has one line "Array[0..3] of \"Udt\";" before BEGIN.</summary>
    public sealed class ArrayDB : PlcBlock { }

    public sealed class PlcBlockComposition : Composition<PlcBlock>
    {
        internal void Add(PlcBlock b) { b.Owner = this; List.RemoveAll(x => x.Name == b.Name); List.Add(b); }

        public IList<PlcBlock> Import(FileInfo path, ImportOptions options)
        {
            FakeHooks.Change("import");
            var text = File.ReadAllText(path.FullName);
            if (text.Contains("IMPORTS NOTHING")) return new List<PlcBlock>();
            // real SimaticML: <SW.Blocks.OB> ... <Name>Main</Name> <Number>1</Number> <ProgrammingLanguage>LAD</...>; test XML: attributes
            var real = Regex.Match(text, "<Name>([^<]+)</Name>");
            var name = real.Success ? real.Groups[1].Value : Regex.Match(text, "Name=\"([^\"]+)\"").Groups[1].Value;
            var language = Regex.Match(text, "<ProgrammingLanguage>([A-Z_]+)</ProgrammingLanguage>");
            if (!language.Success) language = Regex.Match(text, "Language=\"([^\"]+)\"");
            var kind = Regex.Match(text, "<SW\\.Blocks\\.(OB|FB|FC|GlobalDB)\\b").Groups[1].Value;
            var number = Regex.Match(text, "<Number>(\\d+)</Number>");
            if (options != ImportOptions.Override && Find(name) != null) throw new EngineeringTargetInvocationException("exists");
            PlcBlock b = kind == "OB" ? new OB() : kind == "FC" ? new FC() : kind == "GlobalDB" ? (PlcBlock)new GlobalDB() : new FB();
            b.Name = name;
            b.Number = number.Success ? int.Parse(number.Groups[1].Value) : 99;
            ProgrammingLanguage lang;
            b.ProgrammingLanguage = language.Success && Enum.TryParse(language.Groups[1].Value, out lang) ? lang : ProgrammingLanguage.LAD;
            if (real.Success) b.RawXml = text;
            // like TIA Portal importing a network that does not compile: the block cannot be exported until it is fixed
            if (text.Contains("MAKE_INCONSISTENT")) b.IsConsistent = false;
            Add(b);
            return new List<PlcBlock> { b };
        }
    }

    public class PlcBlockGroup : INamed
    {
        public string Name { get; internal set; }
        readonly PlcBlockComposition blocks = new PlcBlockComposition();
        /// <summary>Tests: listing this folder's blocks fails (TIA Portal busy).</summary>
        public bool BlocksBusy { get; set; }
        public PlcBlockComposition Blocks => BlocksBusy ? throw new InvalidOperationException("TIA Portal is busy") : blocks;
        public PlcBlockUserGroupComposition Groups { get; } = new PlcBlockUserGroupComposition();
    }

    public sealed class PlcBlockSystemGroup : PlcBlockGroup { public PlcBlockSystemGroup() { Name = "Program blocks"; } 
        /// <summary>The folders TIA Portal fills itself (System blocks): F-I/O DBs, instance DBs of F-instructions, the safety compiler's blocks.</summary>
        public PlcSystemBlockGroupComposition SystemBlockGroups { get; } = new PlcSystemBlockGroupComposition();
    }
    public sealed class PlcSystemBlockGroup : INamed
    {
        public string Name { get; set; }
        public PlcBlockComposition Blocks { get; } = new PlcBlockComposition();
        public PlcSystemBlockGroupComposition Groups { get; } = new PlcSystemBlockGroupComposition();
    }
    public sealed class PlcSystemBlockGroupComposition : Composition<PlcSystemBlockGroup>
    {
        public PlcSystemBlockGroup Add(string name) { var g = new PlcSystemBlockGroup { Name = name }; List.Add(g); return g; }
    }
    public sealed class PlcBlockUserGroup : PlcBlockGroup
    {
        internal PlcBlockUserGroupComposition Owner;
        public void Delete() => Owner.List.Remove(this);
    }

    public sealed class PlcBlockUserGroupComposition : Composition<PlcBlockUserGroup>
    {
        public PlcBlockUserGroup Create(string name)
        {
            var g = new PlcBlockUserGroup { Name = name, Owner = this };
            List.Add(g);
            return g;
        }
    }
}

namespace Siemens.Engineering.SW.Types
{
    public sealed class PlcType : INamed, IGenerateSource, IEngineeringServiceProvider
    {
        T IEngineeringServiceProvider.GetService<T>() =>
            typeof(T) == typeof(Siemens.Engineering.Library.Types.LibraryTypeInstanceInfo) ? LibraryInfo as T
            : typeof(T) == typeof(Siemens.Engineering.Compiler.ICompilable) && Siemens.Engineering.FakeHooks.TypesCompileAlone ? new TypeCompiler(this) as T
            : null;
        internal Siemens.Engineering.Library.Types.LibraryTypeInstanceInfo LibraryInfo;
        internal PlcTypeComposition Owner;
        internal string Source;
        public string Name { get; internal set; }
        /// <summary>Like V20: a type generated from a source is marked consistent by a compile of the whole software or of the type alone.</summary>
        public bool IsConsistent { get; internal set; } = true;
        public DateTime ModifiedDate { get; internal set; } = new DateTime(System.Threading.Interlocked.Increment(ref PlcBlock.clock));
        public void Delete() { FakeHooks.Change("delete " + Name); Owner.List.Remove(this); }
        /// <summary>Tests: the members, as V20 exports them (&lt;Member Name=".." Datatype=".."/&gt;, a Struct's members nested).</summary>
        public string MembersXml { get; set; }
        public void Export(FileInfo path, ExportOptions options) => File.WriteAllText(path.FullName, MembersXml == null
            ? "<Document><SW.Types.PlcStruct Name=\"" + Name + "\" /></Document>"
            : "<Document><SW.Types.PlcStruct ID=\"0\"><AttributeList><Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"None\">" +
              MembersXml + "</Section></Sections></Interface><Name>" + Name + "</Name></AttributeList></SW.Types.PlcStruct></Document>");
    }

    public sealed class PlcTypeComposition : Composition<PlcType>
    {
        internal void Add(PlcType t) { t.Owner = this; List.RemoveAll(x => x.Name == t.Name); List.Add(t); }

        /// <summary>Like TIA Portal: a type exported as SimaticML imported into this folder (how the bridge moves a type).</summary>
        public IList<PlcType> Import(FileInfo path, ImportOptions options)
        {
            FakeHooks.Change("import");
            var text = File.ReadAllText(path.FullName);
            var real = System.Text.RegularExpressions.Regex.Match(text, "<Name>([^<]+)</Name>");
            var name = real.Success ? real.Groups[1].Value : System.Text.RegularExpressions.Regex.Match(text, "Name=\"([^\"]+)\"").Groups[1].Value;
            if (options != ImportOptions.Override && this.Any(t => t.Name == name)) throw new EngineeringTargetInvocationException("exists");
            var members = System.Text.RegularExpressions.Regex.Match(text, "<Section Name=\"None\">(.*)</Section>", System.Text.RegularExpressions.RegexOptions.Singleline);
            var type = new PlcType { Name = name, MembersXml = members.Success ? members.Groups[1].Value : null };
            Add(type);
            return new List<PlcType> { type };
        }
    }

    public class PlcTypeGroup : INamed
    {
        public string Name { get; internal set; }
        public PlcTypeComposition Types { get; } = new PlcTypeComposition();
        public PlcTypeUserGroupComposition Groups { get; } = new PlcTypeUserGroupComposition();
    }

    public sealed class PlcTypeSystemGroup : PlcTypeGroup { public PlcTypeSystemGroup() { Name = "PLC data types"; } }
    public sealed class PlcTypeUserGroup : PlcTypeGroup
    {
        internal PlcTypeUserGroupComposition Owner;
        public void Delete() => Owner.List.Remove(this);
    }

    public sealed class PlcTypeUserGroupComposition : Composition<PlcTypeGroup>
    {
        public PlcTypeUserGroup Create(string name)
        {
            var g = new PlcTypeUserGroup { Name = name, Owner = this };
            List.Add(g);
            return g;
        }
    }
}

namespace Siemens.Engineering.SW.Tags
{
    public sealed class PlcTag : INamed
    {
        public string Name { get; internal set; }
        public string DataTypeName { get; set; }
        string address;
        /// <summary>Set by a test: runs when an address is about to change (throw to fail it, or look at what is on disk mid-write).</summary>
        public static Action<PlcTag, string> SettingAddress;
        public string LogicalAddress { get => address; set { if (address != null) SettingAddress?.Invoke(this, value); address = value; Touched = new DateTime(System.Threading.Interlocked.Increment(ref PlcBlock.clock)); } }
        /// <summary>V20 moves the table's time stamp when only an address changes (tried 2026-12-20).</summary>
        internal DateTime Touched;
        public MultilingualText Comment { get; } = new MultilingualText();
    }

    public sealed class PlcTagComposition : Composition<PlcTag>
    {
        /// <summary>When a tag was last added: the table's ModifiedTimeStamp, as V20 has one.</summary>
        internal DateTime Changed = new DateTime(System.Threading.Interlocked.Increment(ref PlcBlock.clock));
        protected override StringComparison NameComparison => StringComparison.OrdinalIgnoreCase;
        /// <summary>Set by a test: tags TIA Portal refuses although the bridge's checks let them through.</summary>
        public static Func<string, bool> Refuses;
        public PlcTag Create(string name) => Create(name, "Bool", "%M0.0");

        public PlcTag Create(string name, string dataTypeName, string logicalAddress)
        {
            if (Find(name) != null) throw new EngineeringTargetInvocationException("Tag exists");
            if (string.IsNullOrEmpty(logicalAddress)) logicalAddress = "%M100.0";
            if (Refuses != null && Refuses(name)) throw new EngineeringTargetInvocationException("Error when calling method 'Create' of type 'Siemens.Engineering.SW.Tags.PlcTagComposition'.\r\n\r\nThe address is already used.");
            if (!logicalAddress.StartsWith("%")) throw new EngineeringTargetInvocationException("Invalid address '" + logicalAddress + "'");
            var t = new PlcTag { Name = name, DataTypeName = dataTypeName, LogicalAddress = logicalAddress };
            List.Add(t);
            Changed = new DateTime(System.Threading.Interlocked.Increment(ref PlcBlock.clock));
            return t;
        }
    }

    public sealed class PlcTagTable : INamed
    {
        internal PlcTagTableComposition Owner;
        public void Delete() { FakeHooks.Change("delete " + Name); Owner?.List.Remove(this); }
        public string Name { get; internal set; }
        public bool IsDefault { get; internal set; }
        public PlcTagComposition Tags { get; } = new PlcTagComposition();
        public PlcUserConstantComposition UserConstants { get; } = new PlcUserConstantComposition();
        public PlcTagTable() { UserConstants.Table = this; }
        public DateTime ModifiedTimeStamp => Tags.Select(t => t.Touched).Concat(new[] { Tags.Changed }).Max();
        static string CommentXml(MultilingualText comment) => comment.Items.All(i => string.IsNullOrEmpty(i.Text)) ? "" :
            "<ObjectList><MultilingualText ID=\"M\" CompositionName=\"Comment\"><ObjectList>" + string.Concat(comment.Items.Select(i => "<MultilingualTextItem ID=\"I\" CompositionName=\"Items\"><AttributeList><Culture>" +
            i.Language.Culture + "</Culture><Text>" + System.Security.SecurityElement.Escape(i.Text ?? "") + "</Text></AttributeList></MultilingualTextItem>")) + "</ObjectList></MultilingualText></ObjectList>";

        /// <summary>In TIA Portal's format (name and tags), so a backup of the table can be imported again.</summary>
        public void Export(FileInfo path, ExportOptions options)
        {
            string E(string s) => System.Security.SecurityElement.Escape(s ?? "");
            var tags = string.Concat(Tags.Select((t, i) => "<SW.Tags.PlcTag ID=\"" + (i + 1) + "\" CompositionName=\"Tags\"><AttributeList>" +
                "<DataTypeName>" + E(t.DataTypeName) + "</DataTypeName><LogicalAddress>" + E(t.LogicalAddress) + "</LogicalAddress>" +
                "<Name>" + E(t.Name) + "</Name></AttributeList>" + CommentXml(t.Comment) + "</SW.Tags.PlcTag>")) +
                string.Concat(UserConstants.Select((c, i) => "<SW.Tags.PlcUserConstant ID=\"C" + (i + 1) + "\" CompositionName=\"UserConstants\"><AttributeList>" +
                "<DataTypeName>" + E(c.DataTypeName) + "</DataTypeName><Name>" + E(c.Name) + "</Name><Value>" + E(c.Value) + "</Value></AttributeList>" + CommentXml(c.Comment) + "</SW.Tags.PlcUserConstant>"));
            File.WriteAllText(path.FullName, "<Document><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>" + E(Name) + "</Name></AttributeList>" +
                "<ObjectList>" + tags + "</ObjectList></SW.Tags.PlcTagTable></Document>");
        }
    }

    public sealed class PlcUserConstant : INamed
    {
        internal PlcUserConstantComposition Owner;
        public string Name { get; set; }
        public string DataTypeName { get; set; }
        public string Value { get; set; }                // V21 stores any text, "abc" for an Int as well (2026-12-29)
        public MultilingualText Comment { get; } = new MultilingualText();
        public void Delete() => Owner.List.Remove(this);
    }

    public sealed class PlcUserConstantComposition : Composition<PlcUserConstant>
    {
        internal PlcTagTable Table;
        protected override StringComparison NameComparison => StringComparison.OrdinalIgnoreCase;

        public PlcUserConstant Create(string name, string dataTypeName, string value)
        {
            if (Find(name) != null) throw new EngineeringTargetInvocationException("Constant exists");
            var c = new PlcUserConstant { Owner = this, Name = name, DataTypeName = dataTypeName, Value = value };
            List.Add(c);
            return c;
        }
    }

    public sealed class PlcTagTableComposition : Composition<PlcTagTable>
    {
        /// <summary>Set by a test: Create is refused as for a logged-on user without this right (V20's wording).</summary>
        public static string RefusedRight;

        public PlcTagTable Create(string name)
        {
            if (RefusedRight != null)
                throw new Siemens.Engineering.FunctionRightNotFoundException("Error when calling method 'Create' of type 'Siemens.Engineering.SW.Tags.PlcTagTableComposition'.\r\n\r\n" +
                    "The current user needs the function right '" + RefusedRight + "' to execute this operation.");
            var t = new PlcTagTable { Name = name, Owner = this };
            List.Add(t);
            return t;
        }

        /// <summary>A tag table in TIA Portal's format; with Override it replaces the table of that name.</summary>
        public IList<PlcTagTable> Import(FileInfo path, ImportOptions options)
        {
            FakeHooks.Change("import");
            var doc = System.Xml.Linq.XDocument.Load(path.FullName);
            string Value(System.Xml.Linq.XElement e, string n) =>
                e.Element("AttributeList")?.Elements().FirstOrDefault(x => x.Name.LocalName == n)?.Value;
            var tableElement = doc.Descendants().First(e => e.Name.LocalName == "SW.Tags.PlcTagTable");
            var name = Value(tableElement, "Name");
            var existing = Find(name);
            if (existing != null && options != ImportOptions.Override) throw new EngineeringTargetInvocationException("exists");
            if (existing != null) List.Remove(existing);
            var table = Create(name);
            foreach (var tag in tableElement.Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcTag"))
                Comments(tag, table.Tags.Create(Value(tag, "Name"), Value(tag, "DataTypeName"), Value(tag, "LogicalAddress")).Comment);
            foreach (var c in tableElement.Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcUserConstant"))
                Comments(c, table.UserConstants.Create(Value(c, "Name"), Value(c, "DataTypeName"), Value(c, "Value")).Comment);
            void Comments(System.Xml.Linq.XElement of, MultilingualText comment)
            {
                foreach (var item in of.Descendants().Where(e => e.Name.LocalName == "MultilingualTextItem"))
                    if (comment.Items.FirstOrDefault(i => i.Language.Culture.ToString() == Value(item, "Culture")) is MultilingualTextItem to) to.Text = Value(item, "Text");
            }
            return new List<PlcTagTable> { table };
        }
    }

    public class PlcTagTableGroup : INamed
    {
        public string Name { get; internal set; }
        public PlcTagTableComposition TagTables { get; } = new PlcTagTableComposition();
        public Composition<PlcTagTableGroup> Groups { get; } = new Composition<PlcTagTableGroup>();
    }

    public sealed class PlcTagTableSystemGroup : PlcTagTableGroup { public PlcTagTableSystemGroup() { Name = "PLC tags"; } }
}

namespace Siemens.Engineering.SW.ExternalSources
{
    public interface IGenerateSource { }

    public enum GenerateOptions { None = 0, WithDependencies = 1 }

    public enum GenerateBlockOption { None = 0, KeepOnError = 1 }

    public sealed class PlcExternalSourceSystemGroup
    {
        internal readonly PlcSoftware Software;
        internal PlcExternalSourceSystemGroup(PlcSoftware software)
        {
            Software = software;
            ExternalSources = new PlcExternalSourceComposition(this);
        }

        public PlcExternalSourceComposition ExternalSources { get; }

        public void GenerateSource(IEnumerable<IGenerateSource> plcBlocks, FileInfo sourceFile, GenerateOptions options)
        {
            if (plcBlocks.OfType<PlcBlock>().Any(b => b.IsKnowHowProtected))   // like the export: TIA Portal does not show protected code
                throw new EngineeringTargetInvocationException("Generating a source of a know-how protected block is not permitted.");
            var text = string.Join("\n\n", plcBlocks.Select(b => b is PlcBlock pb ? pb.Source : ((PlcType)b).Source));
            File.WriteAllText(sourceFile.FullName, text);
        }
    }

    public sealed class PlcExternalSourceComposition : Composition<PlcExternalSource>
    {
        readonly PlcExternalSourceSystemGroup group;
        internal PlcExternalSourceComposition(PlcExternalSourceSystemGroup group) { this.group = group; }

        public PlcExternalSource CreateFromFile(string name, string path)
        {
            if (Find(name) != null) throw new EngineeringTargetInvocationException("Source exists");
            var s = new PlcExternalSource(name, File.ReadAllText(path), group, this);
            List.Add(s);
            return s;
        }
    }

    public sealed class PlcExternalSource : INamed
    {
        /// <summary>Like TIA Portal: an existing block is replaced where it is (in its folder); new blocks go to the root.</summary>
        static void Place(PlcSoftware sw, PlcBlockUserGroup folder, PlcBlock block)
        {
            PlcBlockComposition Find(PlcBlockGroup g) =>
                g.Blocks.Find(block.Name) != null ? g.Blocks : g.Groups.Select(Find).FirstOrDefault(c => c != null);
            if (block.Source != null && block.Source.Contains("MAKE_INCONSISTENT")) block.IsConsistent = false;
            block.RawXml = ExportAs?.Invoke(block.Name, block.Source);
            var where = Find(sw.BlockGroup);
            var replaced = where?.Find(block.Name);
            if (replaced != null && replaced.GetType() == block.GetType()) block.Number = replaced.Number;   // V20 (2026-12-08): a replaced block keeps its number
            (where ?? (folder ?? (PlcBlockGroup)sw.BlockGroup).Blocks).Add(block);
        }

        static void PlaceType(PlcSoftware sw, PlcType type, Siemens.Engineering.SW.Types.PlcTypeGroup folder)
        {
            Siemens.Engineering.SW.Types.PlcTypeComposition Find(Siemens.Engineering.SW.Types.PlcTypeGroup g) =>
                g.Types.Find(type.Name) != null ? g.Types : g.Groups.Select(Find).FirstOrDefault(c => c != null);
            (Find(sw.TypeGroup) ?? (folder ?? sw.TypeGroup).Types).Add(type);
        }

        readonly string text;
        readonly PlcExternalSourceSystemGroup group;
        readonly PlcExternalSourceComposition owner;

        internal PlcExternalSource(string name, string text, PlcExternalSourceSystemGroup group, PlcExternalSourceComposition owner)
        {
            Name = name; this.text = text; this.group = group; this.owner = owner;
        }

        public string Name { get; }

        public void Delete() => owner.List.Remove(this);

        public void GenerateBlocksFromSource(GenerateBlockOption option) => Generate(null, null);

        /// <summary>Seen on V20 (tools/GenProbe, 2026-12-07): new blocks go into the folder, new data types to the root of PLC data types; existing ones stay where they are.</summary>
        public void GenerateBlocksFromSource(PlcBlockUserGroup blockFolder, GenerateBlockOption option) => Generate(blockFolder, null);

        /// <summary>Seen on V20: new data types go into the folder, new blocks to the root of Program blocks; existing ones stay where they are.</summary>
        public void GenerateBlocksFromSource(Siemens.Engineering.SW.Types.PlcTypeGroup typeFolder, GenerateBlockOption option) => Generate(null, typeFolder);

        /// <summary>Tests: how the last generation was called ("plain", "blocks:Folder", "types:Folder").</summary>
        public static string LastCall;

        /// <summary>Tests: what a generated block exports, by name and source (null: only its name and number).</summary>
        public static Func<string, string, string> ExportAs;

        /// <summary>Tests: the folder overloads put new objects in the root, as if this Openness could not generate into a folder.</summary>
        public static bool FolderIgnored;

        public void GenerateBlocksFromSource() => Generate(null, null);

        void Generate(PlcBlockUserGroup blockFolder, Siemens.Engineering.SW.Types.PlcTypeGroup typeFolder)
        {
            LastCall = blockFolder != null ? "blocks:" + blockFolder.Name : typeFolder != null ? "types:" + typeFolder.Name : "plain";
            if (FolderIgnored) { blockFolder = null; typeFolder = null; }
            FakeHooks.Change("generate");
            if (text.Contains("SYNTAX ERROR"))
                throw new EngineeringTargetInvocationException("Error in line 3: syntax error near 'ERROR'.");

            var units = Regex.Matches(text, "^\\s*(FUNCTION_BLOCK|FUNCTION|DATA_BLOCK|TYPE|ORGANIZATION_BLOCK)\\s+\"([^\"]+)\"", RegexOptions.Multiline);
            var consistent = !text.Contains("MAKE_INCONSISTENT");
            var sw = group.Software;
            var number = sw.AllBlocks().Select(b => b.Number).DefaultIfEmpty(0).Max() + 1;
            for (var i = 0; i < units.Count; i++)
            {
                var m = units[i];
                var name = m.Groups[2].Value;
                // like TIA Portal, each generated block keeps the source of its own unit only
                var unit = text.Substring(m.Index, (i + 1 < units.Count ? units[i + 1].Index : text.Length) - m.Index);
                // TIA Portal stops half way: the units before this one are generated already
                if (unit.Contains("STOPS HERE")) throw new EngineeringTargetInvocationException("Error in '" + name + "': generation stopped.");
                if (unit.Contains("GENERATES NOTHING")) continue;   // no error, no block
                switch (m.Groups[1].Value)
                {
                    case "TYPE": PlaceType(sw, new PlcType { Name = name, Source = unit, IsConsistent = false }, typeFolder); break;
                    case "FUNCTION_BLOCK": Place(sw, blockFolder, new FB { Name = name, Number = number++, ProgrammingLanguage = ProgrammingLanguage.SCL, Source = unit }); break;
                    case "FUNCTION": Place(sw, blockFolder, new FC { Name = name, Number = number++, ProgrammingLanguage = ProgrammingLanguage.SCL, Source = unit }); break;
                    case "ORGANIZATION_BLOCK": Place(sw, blockFolder, new OB { Name = name, Number = 1, ProgrammingLanguage = ProgrammingLanguage.SCL, Source = unit }); break;
                    case "DATA_BLOCK":
                        // DATA_BLOCK "X" ... "FB_or_UDT" BEGIN: TIA Portal makes it an InstanceDB (also for a data type)
                        var of = Regex.Match(unit.Split(new[] { "BEGIN" }, StringSplitOptions.None)[0], "^\\s*\"([^\"]+)\"\\s*$", RegexOptions.Multiline);
                        var array = Regex.IsMatch(unit.Split(new[] { "BEGIN" }, StringSplitOptions.None)[0], @"^\s*Array\s*\[", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                        Place(sw, blockFolder, array ? new ArrayDB { Name = name, Number = number++, ProgrammingLanguage = ProgrammingLanguage.DB, Source = unit }
                            : of.Success
                            ? new InstanceDB { Name = name, Number = number++, ProgrammingLanguage = ProgrammingLanguage.DB, Source = unit, InstanceOfName = of.Groups[1].Value }
                            : (PlcBlock)new GlobalDB { Name = name, Number = number++, ProgrammingLanguage = ProgrammingLanguage.DB, Source = unit });
                        break;
                }
            }
        }
    }
}

namespace Siemens.Engineering.Library.Types
{
    /// <summary>Like V20: GetService&lt;LibraryTypeInstanceInfo&gt;() on a block or data type is null unless it is a type instance.</summary>
    public sealed class LibraryTypeInstanceInfo : IEngineeringService
    {
        internal LibraryTypeInstanceInfo(string type, Version version) { LibraryTypeVersion = new LibraryTypeVersion(new LibraryType(type), version); }
        public LibraryTypeVersion LibraryTypeVersion { get; }
    }

    public sealed class LibraryTypeVersion
    {
        internal LibraryTypeVersion(LibraryType type, Version version) { TypeObject = type; VersionNumber = version; }
        public LibraryType TypeObject { get; }
        public Version VersionNumber { get; }
    }

    public sealed class LibraryType
    {
        internal LibraryType(string name) { Name = name; }
        public string Name { get; }
    }
}

namespace Siemens.Engineering.Safety
{
    public sealed class SafetyAdministration : IEngineeringService
    {
        public List<RuntimeGroup> RuntimeGroups { get; } = new List<RuntimeGroup>();
    }

    public sealed class RuntimeGroup
    {
        public string Name { get; internal set; }
        string fob;
        /// <summary>Tests: reading the F-OB's name fails (TIA Portal busy).</summary>
        public bool NamesBusy { get; set; }
        public string FOBName { get => NamesBusy ? throw new InvalidOperationException("TIA Portal is busy") : fob; internal set => fob = value; }
        public string MainSafetyBlockName { get; internal set; }
        public string MainSafetyBlockIDbName { get; internal set; }
        public string InfoDbName { get; internal set; }
        public string PreProcessingName { get; internal set; }
        public string PostProcessingName { get; internal set; }
    }
}

namespace Siemens.Engineering.HW
{
    public enum AddressIoType { None, Input, Output, Substitute, Diagnosis }

    public sealed class AddressComposition : IEnumerable<Address>
    {
        internal readonly List<Address> List = new List<Address>();
        public IEnumerator<Address> GetEnumerator() => List.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class Address
    {
        internal DeviceItem Controller;
        internal DeviceItem[] Others = new DeviceItem[0];
        public AddressIoType IoType { get; internal set; }
        public int StartAddress { get; set; }
        public int Length { get; internal set; }
        // like V20: AddressController objects (a feature of the controller), not the device items themselves
        public IEnumerable<Siemens.Engineering.HW.Features.AddressController> AddressControllers =>
            Controller == null ? new Siemens.Engineering.HW.Features.AddressController[0] : new[] { Controller }.Concat(Others).Select(c => new Siemens.Engineering.HW.Features.AddressController(c)).ToArray();
    }
}

namespace Siemens.Engineering
{
    public class EngineeringNotSupportedException : Exception
    {
        public EngineeringNotSupportedException(string message) : base(message) { }
    }
}

namespace Siemens.Engineering.HW.Features
{
    public sealed class AddressController
    {
        public AddressController(Siemens.Engineering.HW.DeviceItem owner) { OwnedBy = owner; }
        public Siemens.Engineering.HW.DeviceItem OwnedBy { get; }
    }
}

namespace Siemens.Engineering
{
    public sealed class EngineeringAttributeInfo
    {
        public string Name { get; internal set; }
        public string AccessMode { get; internal set; } = "ReadWrite";
    }
}

namespace Siemens.Engineering.SW.Types
{
    /// <summary>Like V20 (2026-12-09): compiling a data type on its own marks it consistent.</summary>
    sealed class TypeCompiler : Siemens.Engineering.Compiler.ICompilable
    {
        readonly PlcType type;
        public TypeCompiler(PlcType type) { this.type = type; }
        public Siemens.Engineering.Compiler.CompilerResult Compile()
        {
            Siemens.Engineering.FakeHooks.TypeCompiled?.Invoke(type.Name);
            var error = Siemens.Engineering.FakeHooks.TypeCompileError?.Invoke(type.Name);
            if (error == null) type.IsConsistent = true;
            var result = new Siemens.Engineering.Compiler.CompilerResult
            {
                State = error == null ? Siemens.Engineering.Compiler.CompilerResultState.Success : Siemens.Engineering.Compiler.CompilerResultState.Error,
                ErrorCount = error == null ? 0 : 1,
            };
            var types = new Siemens.Engineering.Compiler.CompilerResultMessage { Path = "PLC data types", State = result.State };
            var tm = new Siemens.Engineering.Compiler.CompilerResultMessage { Path = type.Name, State = result.State };
            if (error != null) tm.Messages.Add(new Siemens.Engineering.Compiler.CompilerResultMessage { State = result.State, Description = error });
            types.Messages.Add(tm);
            result.Messages.Add(types);
            return result;
        }
    }
}

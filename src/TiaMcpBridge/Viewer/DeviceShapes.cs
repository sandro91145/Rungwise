using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Viewer
{
    internal enum DeviceKind { Controller, IoStation, Switch, Drive, Other }

    /// <summary>A device as the drawing needs it (backlog item 29): from the project's data, or made up in a test.</summary>
    internal sealed class DevicePicture
    {
        public string Name, Type, Article;
        public DeviceKind Kind = DeviceKind.Other;
        /// <summary>What is plugged in beside the head, by slot.</summary>
        public List<ModulePicture> Modules = new List<ModulePicture>();
        public List<PortPicture> Ports = new List<PortPicture>();
        /// <summary>The order numbers of plug-in parts that are only ports (a BusAdapter, an SFP): not drawn as modules, but they decide where the sockets are.</summary>
        public List<string> PortParts = new List<string>();
        /// <summary>How many ranges of inputs and outputs it has, for the button that lists their tags (item 44).</summary>
        public int Addresses;
        /// <summary>What the drawing leaves out, in words; null when nothing.</summary>
        public string Note;
        /// <summary>By address ("%I100.3") the tags on the channels of its sockets (item 41); null until they were read.</summary>
        public Dictionary<string, List<ChannelTag>> Tags;
        /// <summary>Why they could not be read; null when they could, or nobody asked yet.</summary>
        public string TagsProblem;
    }

    internal sealed class ModulePicture
    {
        public string Slot, Name, Article;
        /// <summary>The words of the yellow mark: "F" (fail-safe), "F part" (only some of its addresses), "F ?" (could not be read). Null: standard, no mark.</summary>
        public string FailSafe;
        /// <summary>What its front looks like, with its sockets; null: not known.</summary>
        public ModuleFront Front;
        /// <summary>It has inputs or outputs.</summary>
        public bool HasIo;
    }

    internal sealed class PortPicture
    {
        /// <summary>Unique in the device: two interfaces can both have a P1.</summary>
        public string Key;
        public string Label;
        /// <summary>"Switch_1 P3", or null when nothing is connected.</summary>
        public string Partner;
        public bool Off, Check;
        /// <summary>Only for an IO-Link port (item 40): the master it is on, and what it is set to. It has no partner.</summary>
        public string Master, SetTo;
        /// <summary>Only for a socket of an I/O module (item 41): its signals. It is no port: nothing to switch and no partner.</summary>
        public List<ChannelPicture> Channels;
        public bool IsSocket => Channels != null;
        /// <summary>All inputs and outputs of a device that is one housing (item 49): one place, on no module.</summary>
        public bool IsHousing;
        /// <summary>Its place on the front of its module, when that front is known.</summary>
        public SocketSpot Spot;
        /// <summary>A whole I/O module whose sockets are not known here: its channels are its stretches of inputs and outputs.</summary>
        public bool IsModule;
        /// <summary>Only for an IO-Link port or a socket: the module it is on; null when that is the device itself.</summary>
        public ModulePicture On;
        /// <summary>Only for an IO-Link port: the sub-slot of its module.</summary>
        public string SubSlot;
        /// <summary>Only for an IO-Link port: how many ranges of inputs and outputs it has.</summary>
        public int Addresses;
        public bool IoLink => Master != null;
        /// <summary>For the settings beside the drawing: "X1, P1R (Port_1)", where the partner is, what to check, and each setting in words.</summary>
        public string Title, PartnerKey, PartnerDevice;
        public List<string> Checks = new List<string>();
        public readonly List<(string name, string value)> Settings = new List<(string, string)>();

        /// <summary>For a change (tia_set_port): the port as the tool finds it ("X1 P1R (Port_1)"), and by the name of a setting above what it can be set to, in words and as the tool takes it.</summary>
        public string Address;
        public readonly Dictionary<string, PortChoice> Choices = new Dictionary<string, PortChoice>();
        /// <summary>False for IO-Link and for a port that may have several partners.</summary>
        public bool PartnerCanChange;

        /// <summary>For a screen reader and the tip: everything the picture says, in words.</summary>
        public string InWords => IsHousing ? "All inputs and outputs, " + string.Join(", ", Channels.Select(c => c.Pin + " " + c.Address)) : IsModule ? "I/O module in " + Title + ", " + string.Join(", ", Channels.Select(c => c.Address)) + (On?.Front?.Whole != null ? ", the module as a whole" : ", its sockets are not known here") : IsSocket ? (Spot?.Terminal == true ? "Terminal " : "Socket ") + Label + " of slot " + On?.Slot + ", " + string.Join(", ", Channels.Select(c => (Spot?.Terminal == true ? "terminal " : "pin ") + c.Pin + " " + (c.Address ?? "address not known"))) : IoLink ? "Port " + Label + ", set to " + SetTo : "Port " + Label + (Partner == null ? ", free" : ", connected to " + Partner) + (Off ? ", off" : "") + (Check ? ", worth a look" : "");
    }

    internal sealed class PortChoice
    {
        public string Setting;
        public List<(string text, string value)> To = new List<(string, string)>();
    }

    /// <summary>
    /// One general shape, as data: sizes in units (about a pixel at 100 %), apart from the code that draws it, so a better drawing of one
    /// article can be added later by adding a shape (item 33). Never a photo, a logo or a picture out of TIA Portal or a GSD file.
    /// </summary>
    internal sealed class DeviceShape
    {
        public DeviceKind Kind;
        public string Words;
        /// <summary>Order number or GSD name begins with this: a shape for that article only. Null: the general shape of its kind.</summary>
        public string Article;
        /// <summary>The head: at least this big; it grows with its ports.</summary>
        public float Width, Height;
        /// <summary>Height above the ports that holds the name and, if any, the display.</summary>
        public float Top;
        public bool Display;
        public int PortsPerRow;
        /// <summary>Tall and narrow, its ports from top to bottom in two columns, as the field blocks in the plant (item 62).</summary>
        public bool Upright;
        /// <summary>One closed housing (a field block, a door module, a key panel): its slots are data areas that exist only in the project, so no modules are drawn beside it, every socket is on its front (item 40) and one place under it opens all its addresses (item 49).</summary>
        public bool Closed;

        // ---- a drawing of one article (item 33): everything below is in millimetres of its front, from the top left corner
        /// <summary>Drawn only when a module with this in its order number is plugged in too: the ports of a modular device sit on its bus node. That module is then the front itself.</summary>
        public string With;
        /// <summary>Drawn only when the type of the head ends with this, for two devices with one order number.</summary>
        public string TypeEnds;
        /// <summary>For a device whose GSD file gives no order number: Article is then the name of its type.</summary>
        public bool ByType;
        /// <summary>Drawn only when every network port names this, for a plug-in adapter that is known from the names of its ports only.</summary>
        public string PortsSay;
        /// <summary>Units per millimetre; Width and Height are then the front in millimetres times this.</summary>
        public float Scale;
        public List<PortSpot> Spots;
        public List<Mark> Marks = new List<Mark>();
        /// <summary>What it was drawn after, and when that was looked up.</summary>
        public string Source;
        /// <summary>A sentence for the line under the picture: what no document says, such as which of two sockets is port 1.</summary>
        public string NotKnown;
        /// <summary>For a closed housing with modules that are fail-safe: where the yellow mark covers nothing.</summary>
        public Box? FailSafeAt;

        /// <summary>For the line under the picture: is this the device, or a general shape?</summary>
        public string Says => Spots == null ? (Closed ? "General shape of a field block, one housing: on the real device the sockets are in other places." : "General shape: on the real device the ports may be in other places.") : "Drawn after the manual of " + Words + ", " + (With ?? Article) + "." + (NotKnown == null ? "" : " " + NotKnown);

        bool Fits(DevicePicture d) => (ByType ? string.IsNullOrEmpty(d.Article) && string.Equals(d.Type, Article, StringComparison.OrdinalIgnoreCase) : d.Article != null && d.Article.StartsWith(Article, StringComparison.OrdinalIgnoreCase)) &&
            (TypeEnds == null || (d.Type ?? "").EndsWith(TypeEnds, StringComparison.OrdinalIgnoreCase)) && (PortsSay == null || d.Ports.Where(p => !p.IoLink && !p.IsHousing && p.On == null).All(p => (p.Title ?? "").Contains(PortsSay))) &&
            (With == null || d.Modules.Any(m => Is(m, With)) || d.PortParts.Any(o => (o ?? "").IndexOf(With, StringComparison.OrdinalIgnoreCase) >= 0)) && (Spots == null || SpotsFit(d.Ports.Where(p => !p.IsHousing && (Closed || p.On == null)).ToList()));

        /// <summary>Every port has one place, and no name is missing: a combo port has two places, for its RJ45 socket and its SFP slot, and the project uses one of them.</summary>
        bool SpotsFit(List<PortPicture> ports) =>
            ports.Count(p => !p.IoLink) == Spots.Where(s => !s.Link).Select(s => s.Port).Distinct().Count() && ports.All(p => Spots.Count(s => s.Is(p)) == 1) && ports.Select(p => Spots.Find(s => s.Is(p)).Port).Distinct().Count() == ports.Count;

        internal static bool Is(ModulePicture module, string article) => (module.Article ?? "").IndexOf(article, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// SCALANCE XM416-4C, 140 x 148 mm. P1 to P4 are combo ports: each has an RJ45 socket (top) and an SFP slot (below), the port is where the project has it. The places of the ports are read from a photo at an angle, about 3 mm.
        /// </summary>
        static DeviceShape Xm416()
        {
            var shape = new DeviceShape
            {
                Article = "6GK5 416-4GS00-2AM2", Words = "SCALANCE XM416-4C", Kind = DeviceKind.Switch, Scale = 4.2f, Width = 140 * 4.2f, Height = 148 * 4.2f,
                Source = "Siemens, SCALANCE XM-400 Operating Instructions 09/2018, C79000-G8952-C306-08, page 31 (photo), page 79 (front view with sizes) (https://cache.industry.siemens.com/dl/files/042/79722042/att_962753/v1/BA_SCALANCE-XM400_52.pdf); 2026-12-29",
                Spots = new List<PortSpot>(),
                Marks = new List<Mark>
                {
                    Mark.Panel(0, 0, 54.5f, 74), Mark.Label(84, 0.5f, 55, 5.5f, "SCALANCE XM416-4C"),
                    Mark.Label(18, 86, 22, 5, "console"), Mark.Panel(40.5f, 82, 12, 14), Mark.Label(18, 104, 22, 5, "MGMT"), Mark.Panel(40.5f, 98.7f, 14.5f, 15.8f),
                    Mark.Label(22, 119, 18, 5, "fault"), Mark.Panel(40.5f, 116.5f, 11.5f, 10.5f), Mark.Label(4, 110, 20, 5, "24 V"), Mark.Panel(8, 116.5f, 11.5f, 20.5f),
                },
            };
            foreach (var x in new[] { 3.6f, 35.5f, 45 })
                for (var i = 0; i < 8; i++) shape.Marks.Add(Mark.Led(x, 9.8f + 6 * i, "", true));
            void Column(int first, float x, float w, float socket, float[] rows, int side, bool? sfp)
            {
                for (var i = 0; i < 4; i++)
                    shape.Spots.Add(new PortSpot { Port = "P" + (first + i), Printed = "P" + (first + i), Plain = true, Side = side, Sfp = sfp, Box = new Box(x, rows[i] - 7.5f, w, 15), Socket = new Box(socket, rows[i] - 6, 10, 12) });
            }
            var upper = new[] { 14, 31, 48.6f, 66 };
            var lower = new[] { 84, 100, 116, 131.7f };
            Column(1, 55.5f, 26, 57.5f, upper, 1, false);
            Column(9, 92, 27, 94, upper, 1, null);
            Column(1, 55.6f, 20, 56.1f, lower, 1, true);
            Column(5, 76, 26, 77.5f, lower, 1, null);
            Column(13, 111, 27, 125.5f, lower, -1, null);
            return shape;
        }

        /// <summary>
        /// SCALANCE XC216 and XC224, 120 x 147 mm: columns of eight ports, counted from the top, the name beside the socket as on the device. The sockets are drawn upright; on the device they lie on their side.
        /// </summary>
        static DeviceShape Xc200(string article, string words, int page, (float x, int side)[] columns)
        {
            var rows = new[] { 16.5f, 32.2f, 48, 63.8f, 83, 98.9f, 114.6f, 130.4f };                         // the middle of each socket; a gap after the fourth
            var shape = new DeviceShape
            {
                Article = article, Words = words, Kind = DeviceKind.Switch, Scale = 4, Width = 120 * 4, Height = 147 * 4,
                Source = "Siemens, SCALANCE XC-200 Operating Instructions 02/2020, C79000-G8976-C442-08, page " + page + " and figure 10-1 (https://cache.industry.siemens.com/dl/files/149/109743149/att_1013398/v1/BA_SCALANCE-XC-200_76.pdf); 2026-12-29",
                Spots = columns.SelectMany((column, c) => rows.Select((y, r) => new PortSpot
                {
                    Port = "P" + (c * 8 + r + 1), Printed = "P" + (c * 8 + r + 1), Plain = true, Side = column.side,
                    Box = new Box(column.x, y - 7.5f, 27, 15), Socket = new Box(column.side > 0 ? column.x + 2 : column.x + 14.5f, y - 6, 10.5f, 12),
                })).ToList(),
                Marks = new List<Mark>
                {
                    Mark.Panel(0, 0, 30, 74), Mark.Label(62, 1, 57, 6, words),
                    Mark.Label(1, 76, 28, 5, "console"), Mark.Panel(13.6f, 82, 12, 13.5f),                    // the serial interface: no network port
                    Mark.Label(0, 111, 13, 5, "fault"), Mark.Panel(13.6f, 108, 10, 11),
                    Mark.Label(0, 128, 13, 5, "24 V"), Mark.Panel(13.6f, 120.5f, 10, 21),
                },
            };
            foreach (var x in new[] { 3.5f, 8.2f, 17.6f, 22.4f })
                for (var i = 0; i < 8; i++) shape.Marks.Add(Mark.Led(x, 9.4f + 6 * i, "", true));
            return shape;
        }

        /// <summary>
        /// Euchner MGB-L2B-PNC, evaluation and bus module, 155 x 345 mm. The sockets are on the lower side of the bus module; that side is drawn below it, larger than it is, in the order of the device: PN2 is left of PN1.
        /// The right (123011) and the left version (123012) differ in the upper half and in where the buttons are; the sockets are the same. The places of the buttons are read from the photos, about 5 mm.
        /// </summary>
        static DeviceShape Mgb(string article, string words, float[] buttons, float stop)
        {
            var shape = new DeviceShape
            {
                Article = article, Words = words, Kind = DeviceKind.Other, Closed = true, Scale = 2, Width = 155 * 2, Height = 345 * 2,
                Source = "Euchner, product page https://www.euchner.com/en-us/a/" + article + "/ (photo of this number, dimension drawing); Operating Instructions MGB-L..B-PN.-... 2123622-06-03/24, page 20; all 2026-12-29",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P2", Printed = "X3 PN2", Box = new Box(78, 277, 37, 65), Socket = new Box(81.5f, 314, 30, 23) },
                    new PortSpot { Port = "P1", Printed = "X4 PN1", Box = new Box(116, 277, 37, 65), Socket = new Box(119.5f, 314, 30, 23) },
                },
                Marks = new List<Mark>
                {
                    Mark.Screw(17.5f, 20), Mark.Screw(139, 20), Mark.Line(0, 31.7f, 155, 31.7f), Mark.Label(30, 80, 95, 12, "MGB-L2B"),
                    Mark.Line(0, 143, 155, 143), Mark.Line(31, 143, 31, 263), Mark.Line(0, 263, 155, 263),
                    Mark.Button(stop, 230, 12, "E-stop"),
                    Mark.Label(2, 265, 100, 11, "lower side of the bus module:"),
                    Mark.Label(3, 290, 35, 12, "X1 24 V"), Mark.Panel(4, 312, 33, 24), Mark.Label(40, 290, 35, 12, "X2 24 V"), Mark.Panel(41, 312, 33, 24),
                },
            };
            foreach (var y in new[] { 170.5f, 175, 181, 185.5f, 190, 194.5f, 201, 205.5f }) shape.Marks.Add(Mark.Led(11, y, "", true));
            foreach (var x in buttons) shape.Marks.Add(Mark.Button(x, 176, 11, ""));
            return shape;
        }

        /// <summary>
        /// Euchner MGB-B-A1W2A2-PN, bus module on its mounting plate, 155 x 235 mm. Its sockets look down, as on the MGB-L2B: that side is drawn on the lower part of the plate, larger than it is, in the order of the device: PN2 is left of PN1.
        /// </summary>
        static DeviceShape MgbBus() => new DeviceShape
        {
            Article = "123759", Words = "bus module MGB-B-A1W2A2-PN", Kind = DeviceKind.Other, Closed = true, Scale = 2, Width = 155 * 2, Height = 235 * 2,
            Source = "Euchner, Operating Instructions MGB-B-...-PN 2124005-05-03/24, pages 7 (names 123759, figures 1 and 2) and 8 (figure 3, dimension drawing), https://assets2.euchner.de/files/67/13/ast_3186713.pdf; 2026-12-30",
            Spots = new List<PortSpot>
            {
                new PortSpot { Port = "P2", Printed = "X3 PN2", Box = new Box(78, 167, 37, 65), Socket = new Box(81.5f, 204, 30, 23) },
                new PortSpot { Port = "P1", Printed = "X4 PN1", Box = new Box(116, 167, 37, 65), Socket = new Box(119.5f, 204, 30, 23) },
            },
            Marks = new List<Mark>
            {
                Mark.Screw(17.8f, 19.6f), Mark.Screw(137.8f, 19.6f), Mark.Line(0, 32, 155, 32), Mark.Line(31, 32, 31, 152.6f), Mark.Line(0, 152.6f, 155, 152.6f),
                Mark.Button(60, 68.3f, 14, "H90"), Mark.Button(60, 121.7f, 14, "S92"), Mark.Panel(79.6f, 63, 64.7f, 64.7f), Mark.Button(112, 95.4f, 18, "S91"),
                Mark.Led(11.3f, 61, "", true), Mark.Led(11.3f, 65.5f, "", true), Mark.Led(11.3f, 71, "", true), Mark.Led(11.3f, 75.5f, "", true),
                Mark.Led(11.3f, 80, "", true), Mark.Led(11.3f, 84.5f, "", true), Mark.Led(11.3f, 90, "", true), Mark.Led(11.3f, 94.5f, "", true),
                Mark.Label(2, 154, 100, 11, "lower side of the bus module:"),
                Mark.Label(3, 180, 35, 12, "X1 24 V"), Mark.Panel(4, 202, 33, 24), Mark.Label(40, 180, 35, 12, "X2 24 V"), Mark.Panel(41, 202, 33, 24),
            },
        };

        /// <summary>
        /// Phoenix Contact CAPAROC PM PN, 24.8 x 132.4 mm: two RJ45 above each other. The figure of this number prints X2 at the lower one, and the photo of the sister model 1687559, the same housing, X1 above X2: port 1 is the upper one.
        /// </summary>
        static DeviceShape Caparoc() => new DeviceShape
        {
            Article = "1110986", Words = "power module CAPAROC PM PN", Kind = DeviceKind.IoStation, Scale = 4.4f, Width = 24.8f * 4.4f, Height = 132.4f * 4.4f,
            Source = "Phoenix Contact, user manual CAPAROC PROFINET 109745_en_02, 2023-06-19, page 18, figures 2-6 (design) and 2-7 (dimensional drawing), and page 34, figure 5-2 (front with its print, and the feed-in), https://docs.rs-online.com/9af9/A700000011065591.pdf; 2026-12-30",
            Spots = new List<PortSpot>
            {
                new PortSpot { Port = "P1", Printed = "", Plain = true, Box = new Box(1, 18, 17, 19.6f), Socket = new Box(3.4f, 25, 12.2f, 12.2f) },
                new PortSpot { Port = "P2", Printed = "", Plain = true, Box = new Box(1, 37.8f, 17, 19.6f), Socket = new Box(3.4f, 44.8f, 12.2f, 12.2f) },
            },
            Marks = new List<Mark>
            {
                Mark.Label(1, 3, 22.8f, 6, "PM PN"), Mark.Led(18.2f, 14, "PWR", false), Mark.Led(22.2f, 28.2f, "", true), Mark.Led(22.2f, 36.4f, "", true), Mark.Led(22.2f, 44.6f, "", true),
                Mark.Label(18.1f, 23, 6.6f, 3.6f, "BF"), Mark.Label(18.1f, 31.2f, 6.6f, 3.6f, "SF"), Mark.Label(18.1f, 39.4f, 6.6f, 3.6f, "RDY"),
                Mark.Line(0, 60, 24.8f, 60), Mark.Line(0, 69, 24.8f, 69), Mark.Button(18.4f, 87.5f, 5, "IN+"), Mark.Button(18.4f, 100.6f, 5, "IN-"), Mark.Panel(14.6f, 117.5f, 7.5f, 7),
            },
        };

        /// <summary>
        /// Murrelektronik MVK, 225 x 63 mm, with the network sockets at the top: X0 to X3 go down the right row, X4 to X7 down the left one. The places are read from the dimension drawing of 55516 at an angle,
        /// about 4 mm; the network sockets stand lower than on the device, so that their names have room. The other numbers have the same housing; what differs is which sockets are yellow and which are IO-Link.
        /// </summary>
        static DeviceShape Mvk(string article, string words, int yellow, string notKnown, string source, params (string port, string subSlot)[] links)
        {
            var shape = new DeviceShape
            {
                Article = article, Words = "field block " + words, Kind = DeviceKind.Other, Closed = true, Scale = 3, Width = 63 * 3, Height = 225 * 3, NotKnown = notKnown, Source = source, FailSafeAt = new Box(21, 90.5f, 21, 6),
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P1", Printed = "", Plain = true, Box = new Box(3, 10, 28, 33), Socket = new Box(9.5f, 21, 15, 19) },
                    new PortSpot { Port = "P2", Printed = "", Plain = true, Box = new Box(32, 10, 28, 33), Socket = new Box(38.5f, 21, 15, 19) },
                },
                Marks = new List<Mark>
                {
                    Mark.Screw(31.5f, 5.5f), Mark.Screw(31.5f, 222), Mark.Label(3, 45.5f, 57, 5, "24 V"), Mark.Panel(5, 51, 24, 38), Mark.Panel(34, 51, 24, 38),
                    Mark.Line(0, 98, 63, 98), Mark.Line(0, 111, 63, 111), Mark.Led(12, 104.5f, "", true), Mark.Led(22, 104.5f, "", true), Mark.Led(41, 104.5f, "", true), Mark.Led(51, 104.5f, "", true),
                },
            };
            for (var i = 0; i < links.Length; i++)
                shape.Spots.Add(new PortSpot { Port = links[i].port, SubSlot = links[i].subSlot, Link = true, Printed = "", Round = true, Box = new Box(5, 167 + i * 26.1f, 24, 25.9f), Socket = new Box(9.7f, 169.8f + i * 26.4f, 14.6f, 14.6f) });
            for (var i = 0; i < 8 - links.Length; i++)
            {
                float x = i < 4 ? 46 : 17, y = 123.5f + i % 4 * 26.5f;
                var socket = Mark.Round(x, y, 7);
                socket.Yellow = i < yellow;
                shape.Marks.Add(socket); shape.Marks.Add(Mark.Label(x - 8, y + 7.8f, 16, 5, "X" + i));
            }
            return shape;
        }

        const string PortOneNotKnown = "Which network socket is port 1 is not known.";

        static DeviceShape Mvk55516() => Mvk("55516", "MVK MPNIO DI6 DO6 IOL2", 0, "Which network socket is port 1, and which of X6 and X7 is IO-Link port 1, is not known.",
            "Murrelektronik, data sheet for article 55516, version 2022-11-13, page 1 (photo and dimension drawing of this number), https://appliedautomationstoragepublic.s3-us-west-1.amazonaws.com/PartAttachment/2162420/DataSheet.pdf, 2026-12-30; " +
            "the maker's product PDF of 2026-12-30 (connector table: X0 to X2 outputs, X3 to X5 inputs, X6 and X7 IO-Link); GSD file 0125 of 2020-04-17 (sub-slots 1 and 2 are IO-Link ports 1 and 2)",
            ("IO-Link 1", "1"), ("IO-Link 2", "2"));

        /// <summary>X6 and X7 are each a module of their own here, and named so by the maker.</summary>
        static DeviceShape Mvk55510() => Mvk("55510", "MVK FDI6/3 FDO2/1 DIO4 IOL2", 4, PortOneNotKnown,
            "Murrelektronik, product PDF of 55510 (photo, connector table: X0 to X2 fail-safe inputs, X3 fail-safe output, X4 and X5 inputs or outputs, X6 and X7 IO-Link), sent by the owner, 2026-12-30; GSD file 0126", ("X6", null), ("X7", null));

        /// <summary>The same housing with push-pull sockets for network and power. Its number is on the maker's picture page, but the numbers printed beside the eight sockets cannot be read there, so the drawing has none.</summary>
        static DeviceShape MvkIrt(string article, string words, string seen)
        {
            var shape = Mvk(article, words, 0, "Which network socket is port 1, and which numbers its eight sockets have, is not known.", seen);
            shape.Marks.RemoveAll(m => m.Kind == MarkKind.Label && m.Text.StartsWith("X", StringComparison.Ordinal));
            return shape;
        }

        /// <summary>
        /// Keyence SZ-V32N, safety laser scanner, 143 x 125 mm, seen from above: there its two RJ45 sockets are, left of the power connection. The other types of the series have no network.
        /// </summary>
        static DeviceShape SzV()
        {
            var shape = new DeviceShape
            {
                Article = "SZ-V", Words = "safety laser scanner SZ-V32N", Kind = DeviceKind.Other, Closed = true, Scale = 3, Width = 143 * 3, Height = 125 * 3, NotKnown = PortOneNotKnown,
                Source = "Keyence, SZ-V Series User's Manual, pages 16 (part names, SZ-V32N) and 129 (dimensions, SZ-V32N type, view from above), https://ventionavatars.s3.amazonaws.com/uploads/part_document/file/238/SZ-V_-_User_Manual.pdf, 2026-12-30",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P1", Printed = "", Plain = true, Box = new Box(23.8f, 4, 22.4f, 30), Socket = new Box(28, 17.2f, 14, 14) },
                    new PortSpot { Port = "P2", Printed = "", Plain = true, Box = new Box(46.8f, 4, 22.4f, 30), Socket = new Box(51, 17.2f, 14, 14) },
                },
                Marks = new List<Mark>
                {
                    Mark.Line(11.7f, 0, 11.7f, 68), Mark.Line(131.3f, 0, 131.3f, 68), Mark.Line(11.7f, 68, 131.3f, 68), Mark.Label(78, 11, 40, 6, "power"), Mark.Panel(75.4f, 20, 44, 40),
                    Mark.Panel(48.6f, 74.5f, 45.4f, 28), Mark.Panel(102.5f, 70.5f, 13, 23), Mark.Label(1, 118, 42, 6, "seen from above"),
                },
            };
            foreach (var y in new[] { 78.5f, 82.5f, 86.5f, 90.5f }) { shape.Marks.Add(Mark.Led(29.5f, y, "", true)); shape.Marks.Add(Mark.Led(34.8f, y, "", true)); }
            foreach (var x in new[] { 50.3f, 61.8f, 73.3f, 84.8f }) shape.Marks.Add(Mark.Panel(x, 108.5f, 7.5f, 4));
            for (var i = 0; i < 16; i++)
            {
                float X(int k) => 71.5f + 59.8f * (float)Math.Cos(Math.PI * k / 16);
                float Y(int k) => 68 + 56 * (float)Math.Sin(Math.PI * k / 16);
                shape.Marks.Add(Mark.Line(X(i), Y(i), X(i + 1), Y(i + 1)));
            }
            return shape;
        }

        static DeviceShape Mvk55562() => Mvk("55562", "MVK-MPNIO F DI16/8", 8, PortOneNotKnown, "Murrelektronik, product PDF of 55562 (photo, eight yellow sockets with two fail-safe inputs each), sent by the owner, 2026-12-30");

        static DeviceShape Mvk55563() => Mvk("55563", "MVK-MPNIO F DI8/4 F DO4", 8, PortOneNotKnown, "Murrelektronik, product PDF of 55563 (photo with the printed numbers, eight yellow sockets), sent by the owner, 2026-12-30");

        /// <summary>
        /// Siemens IM 155-6 PN/2 HF with the BusAdapter BA 2xRJ45, 50 x 117 mm: the adapter is the left part, its two sockets look down, one behind the other. They are drawn in the free space below it:
        /// port 1, the front one, above port 2. That follows from the print on the adapter (P1R above P2R, the latch on the left) and the view of its underside (Port 1 above Port 2, the latch on the left).
        /// </summary>
        static DeviceShape Im155() => new DeviceShape
        {
            Article = "6ES7 155-6AU01-0CN0", With = "6ES7 193-6AR00-0AA0", Words = "interface module 6ES7 155-6AU01-0CN0 with BusAdapter BA 2xRJ45", Kind = DeviceKind.IoStation, Scale = 4.4f, Width = 50 * 4.4f, Height = 117 * 4.4f,
            Source = "Siemens, Manual IM 155-6 PN/2 HF 10/2018, A5E03915895-AH, page 35 (figure 5-1, lamps) and figure A-1 (size), https://cache.industry.siemens.com/dl/files/046/73184046/att_863463/v1/et200sp_im_155_6_pn_2_hf_manual_en_US_en-US.pdf; " +
                     "Equipment Manual BusAdapter 02/2026, A5E41449003-AD, pages 19, 20 and 23, https://cache.industry.siemens.com/dl/files/716/109751716/att_942092/v3/et200sp_busadapter_manual_en-US_en-US.pdf; both 2026-12-30",
            Spots = new List<PortSpot>
            {
                new PortSpot { Port = "P1", Printed = "", Plain = true, Box = new Box(1, 74.4f, 21, 21), Socket = new Box(5.2f, 81.4f, 12.6f, 12.6f) },
                new PortSpot { Port = "P2", Printed = "", Plain = true, Box = new Box(1, 95.6f, 21, 21), Socket = new Box(5.2f, 102.6f, 12.6f, 12.6f) },
            },
            Marks = new List<Mark>
            {
                Mark.Line(23, 0, 23, 78), Mark.Line(0, 73.4f, 23, 73.4f), Mark.Line(23, 78, 50, 78), Mark.Screw(5, 7), Mark.Label(8.5f, 4.5f, 14, 5, "2xRJ45"),
                Mark.Led(20.6f, 53.6f, "LK1", false), Mark.Led(20.6f, 59, "LK2", false), Mark.Label(.5f, 65, 22, 5, "its lower side:"),
                Mark.Led(32, 11.4f, "", true), Mark.Led(35.4f, 11.4f, "", true), Mark.Led(38.8f, 11.4f, "", true), Mark.Label(24, 4, 25, 5, "RN ER MT"), Mark.Panel(33.5f, 15.8f, 12.8f, 32),
                Mark.Label(24, 51, 25.5f, 5, "IM 155-6"), Mark.Led(32, 66, "PWR", true), Mark.Label(30, 87.5f, 19, 5, "24 V"), Mark.Panel(35, 93.5f, 10, 22),
            },
        };

        /// <summary>
        /// Siemens PN/PN coupler with two BusAdapters BA 2xRJ45, 100 x 117 mm. The project has its two sides as two devices, so each is drawn as the whole coupler with its own sockets; those of the other side are blank.
        /// The adapter is the one of the IM 155-6: its sockets look down, port 1 is the front one, drawn above port 2.
        /// </summary>
        static DeviceShape Coupler(string side)
        {
            float at = side == "X1" ? 1.8f : 41.8f, other = side == "X1" ? 41.8f : 1.8f;
            return new DeviceShape
            {
                Article = "6ES7 158-3AD10-0XA0", TypeEnds = " " + side, PortsSay = "2xRJ45", Words = "PN/PN coupler, side " + side + ", with BusAdapter BA 2xRJ45", Kind = DeviceKind.Other, Closed = true, Scale = 4.4f, Width = 100 * 4.4f, Height = 117 * 4.4f,
                Source = "Siemens, PN/PN coupler, Hardware Installation and Operating Manual 09/2019, A5E00717043-AH, pages 18 (figure 2-5) and 21 (figure 2-6), https://docs.rs-online.com/48d8/A700000008774629.pdf; size from its data sheet; " +
                         "Equipment Manual BusAdapter 02/2026, A5E41449003-AD, pages 19, 20 and 23, https://cache.industry.siemens.com/dl/files/716/109751716/att_942092/v3/et200sp_busadapter_manual_en-US_en-US.pdf; both 2026-12-30",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P1", Printed = "", Plain = true, Box = new Box(at, 74.4f, 21, 21), Socket = new Box(at + 4.2f, 81.4f, 12.6f, 12.6f) },
                    new PortSpot { Port = "P2", Printed = "", Plain = true, Box = new Box(at, 95.6f, 21, 21), Socket = new Box(at + 4.2f, 102.6f, 12.6f, 12.6f) },
                },
                Marks = new List<Mark>
                {
                    Mark.Line(0, 73.4f, 100, 73.4f), Mark.Line(23, 0, 23, 73.4f), Mark.Line(42, 0, 42, 73.4f), Mark.Line(63, 0, 63, 73.4f),
                    Mark.Screw(6, 7), Mark.Label(9.2f, 4.5f, 13.5f, 5, "2xRJ45"), Mark.Screw(46, 7), Mark.Label(49.2f, 4.5f, 13.5f, 5, "2xRJ45"),
                    Mark.Label(1, 58, 21, 5, "X1"), Mark.Label(42.5f, 58, 20, 5, "X2"), Mark.Label(at, 66, 21, 5, "its lower side:"),
                    Mark.Led(21, 50, "LK1", false), Mark.Led(21, 53.6f, "LK2", false), Mark.Led(61, 50, "LK1", false), Mark.Led(61, 53.6f, "LK2", false),
                    Mark.Led(28, 11.4f, "", true), Mark.Led(31.4f, 11.4f, "", true), Mark.Led(34.8f, 11.4f, "", true), Mark.Panel(26, 15, 13, 33),
                    Mark.Label(64, 4.5f, 35, 5, "PN/PN coupler"), Mark.Led(81.8f, 11.4f, "", true), Mark.Led(84.6f, 11.4f, "", true), Mark.Led(87.4f, 11.4f, "", true),
                    Mark.Label(other, 84, 21, 5, "other side,"), Mark.Label(other, 89.5f, 21, 5, side == "X1" ? "X2" : "X1"),
                    Mark.Label(23.2f, 84.5f, 18, 5, "24 V"), Mark.Panel(25, 90.5f, 14, 22.5f), Mark.Label(63.2f, 84.5f, 18, 5, "24 V"), Mark.Panel(65, 90.5f, 14, 22.5f),
                },
            };
        }

        /// <summary>
        /// Lenze 8400 protec, 353 x 260 mm (up to 1.5 kW; the finned part is wider from 3 kW on, and the project does not say the power). Its connectors look down: that side is drawn below the front, larger than it is,
        /// in the order of the device: X31 is left of X32.
        /// </summary>
        static DeviceShape Protec()
        {
            var shape = new DeviceShape
            {
                Article = "E84D", Words = "drive 8400 protec", Kind = DeviceKind.Drive, Closed = true, Scale = 1.5f, Width = 353 * 1.5f, Height = 350 * 1.5f,
                NotKnown = "Port 1 is taken to be X31, the input. The project does not say the power, with which the width differs, nor whether the sockets are RJ45 or M12.",
                Source = "Lenze, Hardware Manual 8400 protec EDS84DPS424 EN 5.0, pages 25 (overview), 59 (names of the connectors), 71 (front view and sizes) and 100 (X31 input, X32 output, push-pull RJ45 or M12), " +
                         "https://nordicautomation.no/Nedlastinger/HW_E84Dxxxx__8400%20protec%20Hardware%20Manual.pdf, 2026-12-30; Mounting Instructions EDK84DPS424 5.1, 02/2015, pages 4 to 19, sent by the owner, 2026-12-30",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P1", Printed = "X31 in", Box = new Box(2, 273, 48, 76), Socket = new Box(11, 322, 30, 22) },
                    new PortSpot { Port = "P2", Printed = "X32 out", Box = new Box(51, 273, 48, 76), Socket = new Box(60, 322, 30, 22) },
                },
                Marks = new List<Mark>
                {
                    Mark.Screw(17.8f, 6), Mark.Screw(145, 6), Mark.Screw(11.3f, 254), Mark.Screw(150.6f, 254), Mark.Line(163, 0, 163, 260), Mark.Line(0, 260, 353, 260),
                    Mark.Panel(24.6f, 22, 116, 76), Mark.Button(82.8f, 60, 23, "0 Off"), Mark.Line(32.7f, 117, 132, 117), Mark.Line(32.7f, 117, 32.7f, 246), Mark.Line(132, 117, 132, 246), Mark.Line(32.7f, 246, 132, 246),
                    Mark.Label(35, 145, 95, 10, "display"), Mark.Panel(52, 157, 60, 16), Mark.Label(2, 262, 120, 10, "lower side of the drive:"),
                    Mark.Label(105, 276, 62, 10, "X41-X43, X50"), Mark.Round(122, 303, 10), Mark.Round(150, 303, 10), Mark.Round(122, 330, 10), Mark.Round(150, 330, 10),
                    Mark.Label(180, 285, 80, 10, "X21 motor"), Mark.Panel(185, 298, 70, 38), Mark.Label(268, 285, 80, 10, "X20 resistor"), Mark.Panel(280, 298, 56, 38),
                },
            };
            for (var x = 178f; x < 345; x += 14) shape.Marks.Add(Mark.Line(x, 10, x, 248));
            return shape;
        }

        /// <summary>Lenze i950 cabinet, 60 x 250 mm (up to 4 kW; larger ones are wider): the network option at the top of the front, X256 above X257. No document says which of them is port 1.</summary>
        static DeviceShape I950() => new DeviceShape
        {
            Article = "IOFW91ARXX", Words = "servo inverter i950", Kind = DeviceKind.Drive, Scale = 2.4f, Width = 60 * 2.4f, Height = 250 * 2.4f,
            NotKnown = "Its sockets are X256, the upper one, and X257; which of them is port 1 is not known. The project does not say the power, with which the size differs.",
            Source = "Lenze, i950 cabinet servo inverter, Project planning manual, 0.37 to 250 kW, pages 17 (overview), 56 and 76 (names of the connectors) and 162 (front view and sizes), https://s3.amazonaws.com/www.motionusa.com/lenze/i950_Cabinet.pdf; 2026-12-30",
            Spots = new List<PortSpot>
            {
                new PortSpot { Port = "P1", Printed = "", Plain = true, Side = 1, Box = new Box(8, 3, 50, 25), Socket = new Box(12, 6, 15, 19) },
                new PortSpot { Port = "P2", Printed = "", Plain = true, Side = 1, Box = new Box(8, 30, 50, 25), Socket = new Box(12, 33, 15, 19) },
            },
            Marks = new List<Mark>
            {
                Mark.Line(0, 59, 60, 59), Mark.Line(0, 179, 60, 179), Mark.Line(30, 179, 30, 250),
                Mark.Label(2, 66, 27, 8, "X236"), Mark.Panel(31, 63, 15, 14), Mark.Label(2, 88, 27, 8, "X237"), Mark.Panel(31, 85, 15, 14), Mark.Label(2, 108, 27, 8, "X1 STO"), Mark.Panel(29, 106, 15, 12),
                Mark.Label(2, 129, 27, 8, "X3"), Mark.Panel(29, 123, 15, 20), Mark.Label(2, 155, 27, 8, "X16"), Mark.Panel(31, 152, 15, 14),
                Mark.Label(2, 184, 26, 8, "A"), Mark.Panel(9, 200, 12, 30), Mark.Label(32, 184, 26, 8, "B"), Mark.Panel(39, 200, 12, 30),
            },
        };

        public static readonly List<DeviceShape> All = new List<DeviceShape>
        {
            new DeviceShape { Kind = DeviceKind.Controller, Words = "Controller", Width = 190, Height = 300, Top = 160, Display = true, PortsPerRow = 2 },
            new DeviceShape { Kind = DeviceKind.IoStation, Words = "I/O station", Width = 170, Height = 240, Top = 60, PortsPerRow = 2 },
            new DeviceShape { Kind = DeviceKind.Switch, Words = "Switch", Width = 380, Height = 220, Top = 46, PortsPerRow = 4 },
            new DeviceShape { Kind = DeviceKind.Drive, Words = "Drive", Width = 160, Height = 340, Top = 200, Display = true, PortsPerRow = 2 },
            new DeviceShape { Kind = DeviceKind.Other, Words = "Device", Width = 260, Height = 240, Top = 60, PortsPerRow = 3 },

            // https://shop.murrelektronik.com/index.php?anid=000000000000555280_1&cl=details&fnc=outputSpecSheet&lang=1
            MvkIrt("555280", "MVK+ MPNIO DI8 DI8 IRT", "Murrelektronik, product PDF of 555280 (photo and dimension drawing, 63 x 225 mm; eight black M12, push-pull RJ45 and power), from the maker's shop, 2026-12-30"),
            MvkIrt("555290", "MVK+ MPNIO DI8 DO8 IRT", "Murrelektronik, product PDF of 555290, 2024-04-08 (photo and dimension drawing, 63 x 225 mm; eight black M12, push-pull RJ45 and power), https://static.rapidonline.com/pdf/05-4922_v1.pdf, 2026-12-30"),
            SzV(),
            Mvk55516(), Mvk55510(), Mvk55562(), Mvk55563(),    // before the general blocks of these numbers, which stay for a use that does not fit the drawing
            // Murrelektronik MVK (225 x 63 mm; product PDFs of 55510, 55516, 55557, 55562, 55563 and 54600, sources in backlog item 33) and Siemens ET 200eco PN
            Block("55510"), Block("55516"), Block("55557"), Block("55562"), Block("55563"), Block("54600"), Block("555280"), Block("555290"), Block("6ES7 148-6"),

            new DeviceShape
            {
                // CPX terminal with the PROFINET bus node CPX-M-FB44: 50 x 107 mm, two RJ45 push-pull sockets TP1 and TP2
                Article = "TN 197330", With = "8110370", Words = "CPX terminal", Kind = DeviceKind.IoStation, Scale = 3.2f, Width = 50 * 3.2f, Height = 107 * 3.2f,
                Source = "Festo, operating instructions CPX(-M)-FB33/34/35/43/44/45, 2023-12g, fig. 1 (https://docs.rs-online.com/ae87/A700000014530459.pdf); size: data sheet 8110370; both 2026-12-29; compared with two photos from the owner, 2026-12-29",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P1", Printed = "TP 1", Box = new Box(1, 46, 23.6f, 52), Socket = new Box(3.2f, 80, 19.2f, 16) },
                    new PortSpot { Port = "P2", Printed = "TP 2", Box = new Box(25.4f, 46, 23.6f, 52), Socket = new Box(27.6f, 80, 19.2f, 16) },
                },
                Marks = new List<Mark>
                {
                    Mark.Screw(5, 6.5f), Mark.Screw(45, 6.5f), Mark.Screw(5, 101.5f), Mark.Screw(45, 101.5f),
                    Mark.Round(14.4f, 18.6f, 8),                                                             // the service interface: no network port
                    Mark.Led(33, 11, "NF", false), Mark.Led(33, 16, "M/P", false), Mark.Led(33, 21, "TP1", false), Mark.Led(33, 26, "TP2", false),
                    Mark.Led(38, 11, "PS", true), Mark.Led(38, 16, "PL", true), Mark.Led(38, 21, "SF", true), Mark.Led(38, 26, "M", true),
                    Mark.Panel(1, 32.5f, 48, 11.8f), Mark.Screw(5.9f, 38.4f), Mark.Screw(44, 38.4f), Mark.Switches(11, 35.8f, 11.4f, 5.4f, 4),
                    Mark.Line(25, 44.3f, 25, 98),
                },
            },
            new DeviceShape
            {
                // RFID reader RF685R, 258 x 258 mm; all its radio variants (-0AA0, -1AA0, -2AA0, -4AA0) have the one figure. The connectors are on its lower side, drawn below the front
                Article = "6GT2 811-6CA10", Words = "RFID reader RF685R", Kind = DeviceKind.Other, Scale = 1.6f, Width = 258 * 1.6f, Height = 336 * 1.6f,
                Source = "Siemens, SIMATIC RF600 System Manual 03/2021, page 187 and figure 5-49 (https://cache.industry.siemens.com/dl/files/324/109794324/att_1057209/v1/SYH_RF600_76_en-US.pdf); data sheet 6GT2811-6CA10-0AA0 with a photo; Getting Started C79000-G8976-C376; all 2026-12-29",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P1", Printed = "X1 P1", Round = true, Box = new Box(130, 264, 44, 68), Socket = new Box(140, 303, 24, 24) },
                    new PortSpot { Port = "P2", Printed = "X1 P2", Round = true, Box = new Box(176, 264, 44, 68), Socket = new Box(186, 303, 24, 24) },
                },
                Marks = new List<Mark>
                {
                    Mark.Line(0, 0, 50, 49), Mark.Line(258, 0, 206, 49), Mark.Line(0, 258, 50, 206), Mark.Line(258, 258, 206, 206),
                    Mark.Line(50, 49, 206, 49), Mark.Line(50, 206, 206, 206), Mark.Line(50, 49, 50, 206), Mark.Line(206, 49, 206, 206),
                    Mark.Panel(94, 53, 68, 149),
                    Mark.Led(104, 128, "", true), Mark.Led(110, 128, "", true), Mark.Led(116, 128, "", true), Mark.Led(122, 128, "", true), Mark.Led(128, 128, "", true),
                    Mark.Led(134, 128, "", true), Mark.Led(140, 128, "", true), Mark.Led(146, 128, "", true), Mark.Led(152, 128, "", true),
                    Mark.Label(94, 172, 68, 14, "RF685R"),
                    Mark.Line(0, 258, 258, 258), Mark.Label(2, 260, 124, 12, "lower side of the reader:"),
                    Mark.Label(38, 280, 46, 14, "X10 DI/DQ"), Mark.Round(61, 315, 14),                       // digital inputs and outputs, 12-pin
                    Mark.Label(84, 280, 44, 14, "X80 24 V"), Mark.Round(106, 315, 12),                       // power, 8-pin
                },
            },
            new DeviceShape
            {
                // SCALANCE XF204, 75 x 120 mm, with its cover open: P1 to P4 from the left, the plugs come from below
                Article = "6GK5 204-0BA00-2AF2", Words = "SCALANCE XF204", Kind = DeviceKind.Switch, Scale = 4.4f, Width = 75 * 4.4f, Height = 120 * 4.4f,
                Source = "Siemens, SCALANCE X-200 Operating Instructions 11/2014, C79000-G8976-C284-05, page 16 (photo of the XF204) and figure A-8 (https://cache.industry.siemens.com/dl/files/719/102048719/att_85798/v1/BA_SCALANCE-X-200_76_en-US.pdf); 2026-12-29",
                Spots = new[] { 1, 2, 3, 4 }.Select(i => new PortSpot
                {
                    Port = "P" + i, Printed = "P" + i, Plain = true, Box = new Box(4.5f + (i - 1) * 16.5f, 57, 16.4f, 29), Socket = new Box(5.7f + (i - 1) * 16.5f, 69, 14, 13),
                }).ToList(),
                Marks = new List<Mark>
                {
                    Mark.Led(12, 9.8f, "", true), Mark.Led(17, 9.8f, "", true), Mark.Led(22, 9.8f, "", true), Mark.Led(27, 9.8f, "", true),
                    Mark.Led(52, 9.8f, "", true), Mark.Led(57.5f, 9.8f, "", true), Mark.Led(63, 9.8f, "", true),
                    Mark.Line(0, 19.3f, 75, 19.3f), Mark.Line(0, 43, 75, 43), Mark.Label(10, 28, 55, 6, "SCALANCE XF204"),
                    Mark.Label(36, 91, 17, 5, "fault"), Mark.Panel(38, 98, 13, 9),                            // signalling contact
                    Mark.Label(54, 91, 18, 5, "24 V"), Mark.Panel(54, 98, 18, 9),
                },
            },
            new DeviceShape
            {
                // optical reader MV500, 68 x 123.8 mm; the project knows all of them as 6GF3 5**-*****. One network socket, bottom right
                Article = "6GF3 5", Words = "optical reader MV500", Kind = DeviceKind.Other, Scale = 3.2f, Width = 68 * 3.2f, Height = 123.8f * 3.2f,
                Source = "Siemens, SIMATIC MV500 Operating Instructions 06/2018, C79000-G8976-C494-01, figure 6-1 (page 79) and figure 12-1 (page 201) (https://cache.industry.siemens.com/dl/files/658/109759658/att_959009/v1/BA_MV500_76_en-US.pdf); 2026-12-29",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P1", Printed = "Ethernet", Round = true, Box = new Box(43.5f, 83, 23.4f, 39.5f), Socket = new Box(46.7f, 103.3f, 17, 17) },
                },
                Marks = new List<Mark>
                {
                    Mark.Button(33.8f, 33.6f, 33, ""), Mark.Button(33.8f, 33.6f, 27, ""), Mark.Button(33.8f, 33.6f, 14, "optics"),
                    Mark.Screw(8.6f, 76), Mark.Screw(58.5f, 76), Mark.Label(18, 73, 31, 6, "MV500"),
                    Mark.Label(1, 92, 34, 6, "power, I/O"), Mark.Round(12.4f, 111.8f, 8.5f),                   // 12-pin
                },
            },
            Xm416(),
            new DeviceShape
            {
                // Eaton gateway EU5C-SWD-PROFINET, made by Hilscher, 35 x 90 mm: LAN1 above LAN2
                Article = "9233.920", Words = "gateway EU5C-SWD-PROFINET", Kind = DeviceKind.Other, Scale = 6, Width = 35 * 6, Height = 90 * 6,
                Source = "Hilscher, User Manual EU5C-SWD-PROFINET, DOC120304UM07EN, 2015-06, page 27 (photo) and page 105 (part number 9233.920, size) (https://www.hilscher.com/fileadmin/cms_upload/zh-CHS/Resources/pdf/EU5C-SWD-PROFINET_UM_07_EN.pdf); 2026-12-29",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P1", Printed = "LAN1", Plain = true, Side = -1, Box = new Box(1, 43, 25, 15), Socket = new Box(14, 44.5f, 9, 12) },
                    new PortSpot { Port = "P2", Printed = "LAN2", Plain = true, Side = -1, Box = new Box(1, 59, 25, 15), Socket = new Box(14, 60.5f, 9, 12) },
                },
                Marks = new List<Mark>
                {
                    Mark.Label(0, 7, 11, 5, "AUX"), Mark.Panel(11, 5, 9, 9), Mark.Label(21, 7, 13, 5, "24 V"),
                    Mark.Led(13.5f, 17, "", true), Mark.Led(16.5f, 17, "", true), Mark.Led(19.5f, 17, "", true), Mark.Led(22.5f, 17, "", true),
                    Mark.Button(13.5f, 22.6f, 1.6f, ""), Mark.Label(16, 20, 14, 5, "Config."), Mark.Label(0, 28.5f, 11, 5, "USB"), Mark.Panel(11, 27, 4, 8),
                    Mark.Led(14, 39.5f, "", true), Mark.Led(17, 39.5f, "", true),
                    Mark.Label(0, 79, 11, 5, "POW"), Mark.Panel(11, 77.5f, 9, 8), Mark.Label(21, 79, 13, 5, "24 V"),
                },
            },
            new DeviceShape
            {
                // Hilscher gateway NT 100-RE-.., 52 x 100 mm: channel 0 above channel 1
                Article = "NT 100-RE/PNS", ByType = true, Words = "gateway netTAP NT 100-RE", Kind = DeviceKind.Other, Scale = 5, Width = 52 * 5, Height = 100 * 5,
                NotKnown = "Its sockets are channel 0, the upper one, and channel 1; that channel 0 is port 1 is taken from their order.",
                Source = "Hilscher, User manual netTAP NT 100 Gateway Devices, DOC081001UM20EN, revision 20, 2021-03, pages 30 and 31 (figures 4 and 5, the two halves of the front) and the technical data (size) (https://core.instrumart.com/assets/hilscher-nettap-nt100-protocol-coverter-manual.pdf); 2026-12-30",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P1", Printed = "CH0", Plain = true, Side = -1, Box = new Box(.6f, 63, 24.6f, 16), Socket = new Box(12, 65, 10, 12) },
                    new PortSpot { Port = "P2", Printed = "CH1", Plain = true, Side = -1, Box = new Box(.6f, 80.5f, 24.6f, 16), Socket = new Box(12, 82.5f, 10, 12) },
                },
                Marks = new List<Mark>
                {
                    Mark.Line(26, 0, 26, 100), Mark.Line(0, 61, 52, 61), Mark.Label(0, 1, 26, 5, "X1 24 V"), Mark.Panel(3.7f, 8, 2.3f, 23), Mark.Button(12.4f, 17.3f, 2.2f, ""), Mark.Button(12.4f, 24.4f, 2.2f, ""), Mark.Label(16, 18, 9, 5, "ADR"),
                    Mark.Led(5.6f, 37, "", true), Mark.Led(5.6f, 41.5f, "", true), Mark.Led(5.6f, 46, "", true), Mark.Led(5.6f, 50.5f, "", true), Mark.Panel(8.5f, 41, 5, 10), Mark.Label(14, 43, 11, 5, "DIAG"),
                    Mark.Led(35, 46, "", true), Mark.Led(35, 50.5f, "", true), Mark.Label(28, 62.5f, 22, 4, "X3"), Mark.Panel(32.5f, 67, 15, 26),
                },
            },
            Xc200("6GK5 216-0BA00-2AC2", "SCALANCE XC216", 30, new[] { (57f, -1), (88.3f, 1) }),
            Xc200("6GK5 224-0BA00-2AC2", "SCALANCE XC224", 32, new[] { (30.5f, 1), (58f, -1), (88.3f, 1) }),
            new DeviceShape
            {
                // key panel KP32F, 295 x 155 mm, seen from behind, where the sockets are: P2 is left of P1
                Article = "6AV3 688-3EH47-0AX0", Words = "key panel KP32F", Kind = DeviceKind.Other, Closed = true, Scale = 2.2f, Width = 295 * 2.2f, Height = 155 * 2.2f,
                Source = "Siemens, KP8, KP8F, KP32F Operating Instructions 11/2011, A5E03981918-01, pages 16 and 67 (photos of the back), page 106 (size) (https://assets.new.siemens.com/siemens/assets/api/uuid:421c93a6-602f-43d1-bf33-b5979fb916ad/hmi-keypanel-operating-instructions.pdf); 2026-12-29",
                Spots = new List<PortSpot>
                {
                    new PortSpot { Port = "P2", Printed = "X1 P2", Plain = true, Box = new Box(78.4f, 6, 33, 44), Socket = new Box(85, 28, 20, 18.6f) },
                    new PortSpot { Port = "P1", Printed = "X1 P1", Plain = true, Box = new Box(112, 6, 33, 44), Socket = new Box(118.5f, 28, 20, 18.6f) },
                },
                Marks = new List<Mark>
                {
                    Mark.Label(4, 143, 120, 9, "the back of the key panel KP32F"),
                    Mark.Screw(10, 41), Mark.Screw(284, 41), Mark.Screw(10, 114), Mark.Screw(284, 114),
                    Mark.Switches(140, 78, 20, 8, 10),
                    Mark.Label(190, 13, 25, 9, "24 V"), Mark.Panel(190, 24, 25, 12),
                    Mark.Label(208, 51, 40, 9, "inputs"), Mark.Panel(186, 40, 18, 32),
                    Mark.Label(208, 99, 60, 9, "inputs, outputs"), Mark.Panel(186, 77, 18, 53),
                },
            },
            Mgb("123011", "door safety system MGB-L2B-PNC-R", new[] { 65f, 100, 132 }, 113),
            Mgb("123012", "door safety system MGB-L2B-PNC-L", new[] { 52f, 83, 114 }, 74),
            MgbBus(),
            Caparoc(),
            Im155(),
            Coupler("X1"), Coupler("X2"),
            Protec(), I950(),
        };

        static DeviceShape Block(string article) =>
            new DeviceShape { Kind = DeviceKind.Other, Words = "field block", Article = article, Closed = true, Upright = true, Width = 182, Height = 420, Top = 60 };

        public static DeviceShape For(DevicePicture device) =>
            All.Where(s => s.Article != null && s.Fits(device))
               .OrderByDescending(s => s.Article.Length).FirstOrDefault() ?? All.First(s => s.Article == null && s.Kind == device.Kind);
    }

    /// <summary>Where one port of a drawn article is, in millimetres: what can be pressed, the socket in it, and what the device itself prints there.</summary>
    internal sealed class PortSpot
    {
        /// <summary>"P1": the project says "P1R (Port 1)", or "X1 P1R" when there are several interfaces.</summary>
        public string Port, Printed;
        /// <summary>An IO-Link port on the housing itself. One that the project does not use is only an outline.</summary>
        public bool Link;
        /// <summary>Which IO-Link port it is: by its sub-slot in the project, or, without one, by the name the maker gives its module (Port).</summary>
        public string SubSlot;
        public Box Box, Socket;
        /// <summary>A round M12 socket; otherwise a push-pull one.</summary>
        public bool Round;
        /// <summary>A plain RJ45 socket, without the housing of a push-pull plug.</summary>
        public bool Plain;
        /// <summary>For a combo port: true for its SFP slot, false for its RJ45 socket. The project names a plugged transceiver, "P1R (SFP992-1LD_1)".</summary>
        public bool? Sfp;
        /// <summary>Where the name stands: 0 above the socket, -1 left of it, 1 right of it.</summary>
        public int Side;

        public bool Is(PortPicture port)
        {
            var label = (port.Label ?? "").Split(' ').Last();
            if (Link || port.IoLink) return Link && port.IoLink && (SubSlot == null ? label == Port : port.SubSlot == SubSlot);
            return (label == Port || label == Port + "R") && (Sfp == null || Sfp == (port.Title ?? "").Contains("SFP"));
        }
    }

    internal enum MarkKind { Screw, Round, Led, Panel, Switches, Line, Label, Button }

    /// <summary>Something on the front that is no port, so that the person recognises the device.</summary>
    internal sealed class Mark
    {
        public MarkKind Kind;
        public Box Box;
        public string Text;
        public bool TextRight;
        /// <summary>A round socket for fail-safe signals: yellow, as on the device.</summary>
        public bool Yellow;
        public int Count;

        static Mark Around(MarkKind kind, float x, float y, float r) => new Mark { Kind = kind, Box = new Box(x - r, y - r, 2 * r, 2 * r) };
        public static Mark Screw(float x, float y) => Around(MarkKind.Screw, x, y, 2.8f);
        public static Mark Round(float x, float y, float r) => Around(MarkKind.Round, x, y, r);
        public static Mark Led(float x, float y, string text, bool right) { var m = Around(MarkKind.Led, x, y, 1.2f); m.Text = text; m.TextRight = right; return m; }
        public static Mark Button(float x, float y, float r, string text) { var m = Around(MarkKind.Button, x, y, r); m.Text = text; return m; }
        public static Mark Label(float x, float y, float w, float h, string text) => new Mark { Kind = MarkKind.Label, Box = new Box(x, y, w, h), Text = text };
        public static Mark Panel(float x, float y, float w, float h) => new Mark { Kind = MarkKind.Panel, Box = new Box(x, y, w, h) };
        public static Mark Switches(float x, float y, float w, float h, int count) => new Mark { Kind = MarkKind.Switches, Box = new Box(x, y, w, h), Count = count };
        public static Mark Line(float x, float y, float x2, float y2) => new Mark { Kind = MarkKind.Line, Box = new Box(x, y, x2 - x, y2 - y) };
    }

    internal struct Box
    {
        public float X, Y, W, H;
        public Box(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }
        public float Right => X + W;
        public float Bottom => Y + H;
        public bool Has(float x, float y) => x >= X && x < Right && y >= Y && y < Bottom;
        public bool Overlaps(Box o) => X < o.Right && o.X < Right && Y < o.Bottom && o.Y < Bottom;
        public bool Inside(Box o) => X >= o.X && Y >= o.Y && Right <= o.Right && Bottom <= o.Bottom;
    }

    /// <summary>Where everything of one device goes, in units. The painter only draws this; a click asks it which port is there.</summary>
    internal sealed class DeviceLayout
    {
        public const float Margin = 24, Depth = 34, Rise = 24;                 // room for the top and right side that give the depth
        const float PortW = 72, PortH = 80, Gap = 10, Pad = 14;
        internal const float ModuleW = 46, ModuleH = 236, RailGap = 50, SocketsLeft = 40, SocketsTop = 34, MarkH = 30;
        const float BesideHead = 14 * ModuleW, PerRail = 16 * ModuleW;         // more go on a rail below: 60 modules in one row would be unreadable

        public DevicePicture Device;
        public DeviceShape Shape;
        public Box Head;
        public Box? Display;
        /// <summary>The body behind each row of modules; the first one continues the head.</summary>
        public readonly List<Box> Rails = new List<Box>();
        /// <summary>The same rows for the painter, from left to right: a new part wherever the height changes, because a module with its real front keeps its size beside a higher one.</summary>
        public readonly List<Box> Bodies = new List<Box>();
        public readonly List<(ModulePicture module, Box box)> Modules = new List<(ModulePicture, Box)>();
        public readonly List<(PortPicture port, Box box)> Ports = new List<(PortPicture, Box)>();
        /// <summary>Above each row of modules but the first: that it is the same station and no other device.</summary>
        public readonly List<(string text, Box box)> Continues = new List<(string, Box)>();
        /// <summary>The yellow mark of a closed housing, which has no modules to carry it: "F" when all of them are fail-safe. Null: none.</summary>
        public string FailSafe;
        public Box FailSafeAt;
        /// <summary>The place under one housing that opens all its inputs and outputs.</summary>
        internal const float BarW = 180, BarH = 34;

        /// <summary>For the line under the picture.</summary>
        public string Says
        {
            get
            {
                var blank = Shape.Closed ? 0 : Modules.Count(m => m.module.HasIo && m.module.Front == null && !Device.Ports.Any(p => p.On == m.module && !p.IsModule));
                return Shape.Says + (Ports.Any(p => p.port.IoLink && p.port.On != null && !Shape.Closed && !ShowsFront(p.port.On)) ? " The IO-Link sockets are on their module; their places on it are not known." : "") +
                       (blank == 0 ? "" : blank == 1 ? " The sockets of 1 I/O module are not known here; press its I/O for addresses and tags." : " The sockets of " + blank + " I/O modules are not known here; press their I/O for addresses and tags.");
            }
        }

        /// <summary>From millimetres on the front of a module to units in the picture.</summary>
        public static Box OnFront(ModuleFront front, Box module, Box mm)
        {
            var scale = module.H / front.Height;
            return new Box(module.X + mm.X * scale, module.Y + mm.Y * scale, mm.W * scale, mm.H * scale);
        }

        /// <summary>Whether this module is drawn with its real front: not when it is lower than its sockets need to be told apart, or when a socket of it has no known place.</summary>
        public bool ShowsFront(ModulePicture module) => fronts.Contains(module);
        readonly HashSet<ModulePicture> fronts = new HashSet<ModulePicture>();
        /// <summary>The place to press on a module whose sockets are not known.</summary>
        internal const float WholeH = 48;
        public float Width, Height;
        /// <summary>The device's name: on the general shapes in the head, under a drawn article, whose front has no room for it.</summary>
        public Box Title;

        /// <summary>From millimetres on the front to units in the picture.</summary>
        public Box OnFront(Box mm) => new Box(Head.X + mm.X * Shape.Scale, Head.Y + mm.Y * Shape.Scale, mm.W * Shape.Scale, mm.H * Shape.Scale);

        public static DeviceLayout Of(DevicePicture device)
        {
            var shape = DeviceShape.For(device);
            var layout = new DeviceLayout { Device = device, Shape = shape };
            // on the front of the device: the network ports, then the IO-Link sockets that are not on a module of their own
            bool Network(PortPicture p) => !p.IoLink && !p.IsSocket;
            var network = device.Ports.Where(Network).Concat(device.Ports.Where(p => !Network(p) && !p.IsHousing && (shape.Closed || p.On == null))).ToList();
            var count = network.Count;
            var perRow = Math.Max(1, count > 16 ? Math.Max(8, shape.PortsPerRow) : count > 8 ? Math.Max(6, shape.PortsPerRow) : shape.PortsPerRow);
            if (shape.Upright) perRow = Columns(count);
            var rows = (count + perRow - 1) / perRow;
            var inRow = Math.Min(perRow, Math.Max(count, 1));
            var width = Math.Max(shape.Width, 2 * Pad + inRow * PortW + (inRow - 1) * Gap);
            var height = Math.Max(shape.Height, shape.Top + rows * (PortH + Gap) + Pad);
            var top = Margin + Rise;
            layout.Head = new Box(Margin, top, width, height);
            if (shape.Display) layout.Display = new Box(Margin + 20, top + 44, width - 40, Math.Min(96, shape.Top - 60));

            layout.Title = new Box(Margin + 12, top + 10, width - 20, 22);
            if (shape.Spots != null)
            {
                layout.Head = new Box(Margin, top, width = shape.Width, height = shape.Height);
                foreach (var spot in shape.Spots)
                    if (network.Find(spot.Is) is PortPicture there) layout.Ports.Add((there, layout.OnFront(spot.Box)));
                count = 0;
            }

            // ports from the bottom up, so that a controller has them where a hand would look for them; a last row that is not full starts at the left like the others
            for (var i = 0; i < count; i++)
            {
                var row = i / perRow;
                var left = Margin + (width - (inRow * PortW + (inRow - 1) * Gap)) / 2;
                layout.Ports.Add((network[i], shape.Upright ? new Box(left + i / rows * (PortW + Gap), top + shape.Top + i % rows * (PortH + Gap), PortW, PortH)
                                                            : new Box(left + (i - row * perRow) * (PortW + Gap), top + height - Pad - (rows - row) * (PortH + Gap) + Gap, PortW, PortH)));
            }

            var front = shape.With == null ? null : device.Modules.FirstOrDefault(m => DeviceShape.Is(m, shape.With));
            var modules = shape.Closed ? new List<ModulePicture>() : device.Modules.Where(m => m != front).ToList();
            if (shape.Closed && device.Modules.Any(m => m.FailSafe != null))
                layout.FailSafe = device.Modules.Any(m => m.FailSafe == "F ?") ? "F ?" : device.Modules.All(m => m.FailSafe == "F") ? "F" : "F part";
            var rowHeight = modules.Max(m => (float?)(m.Front == null ? ModuleH : (float)Math.Ceiling(m.Front.Height * m.Front.Scale))) ?? ModuleH;
            // terminals beside a head that only has its general shape: the modules are higher than it, or their terminals could not be read
            var beside = shape.Spots == null && modules.Any(m => m.Front?.Scale > 4) ? Math.Max(height, rowHeight) : height;
            var next = layout.Rail(modules, 0, layout.Head.Right, top, beside, BesideHead);
            var y = top + Math.Max(beside, layout.Rails.Count == 0 ? 0 : layout.Rails[0].H) + RailGap + (shape.Spots == null ? 0 : 26);
            while (next < modules.Count)
            {
                layout.Continues.Add(("continues with slot " + modules[next].Slot, new Box(Margin, y - Rise - 19, 300, 17)));
                next = layout.Rail(modules, next, Margin, y, rowHeight, PerRail);
                y += layout.Rails.Last().H + RailGap;
            }
            var bodies = layout.Rails.Concat(new[] { layout.Head }).ToList();
            layout.Width = bodies.Max(b => b.Right) + Depth + Margin;
            layout.Height = bodies.Max(b => b.Bottom) + Margin;
            // the inputs and outputs of one housing: under it, not on it, or they would look like one more socket
            var under = Math.Max(layout.Head.Bottom, layout.Rails.Count == 0 ? 0 : layout.Rails[0].Bottom) + 8;      // modules may reach further down than the head
            if (device.Ports.Find(p => p.IsHousing) is PortPicture io)
            {
                var bar = new Box(Margin, under, Math.Min(BarW, layout.Head.W), BarH);
                layout.Ports.Add((io, bar));
                under = bar.Bottom + 8;
                layout.Height = Math.Max(layout.Height, bar.Bottom + Margin);
            }
            if (layout.FailSafe != null)
            {
                layout.FailSafeAt = shape.FailSafeAt is Box own ? layout.OnFront(own) : shape.Spots == null ? new Box(layout.Head.X + 12, layout.Head.Y + 34, 60, 18) : new Box(Margin + Math.Min(BarW, layout.Head.W) + 10, layout.Head.Bottom + 8 + (BarH - 18) / 2, 60, 18);
                under = Math.Max(under, layout.FailSafeAt.Bottom + 8);
            }
            if (shape.Spots == null) return layout;
            layout.Title = new Box(Margin, under, layout.Width - 2 * Margin, 22);
            layout.Height = Math.Max(layout.Height, layout.Title.Bottom + Margin);
            return layout;
        }

        /// <summary>Ports whose places are not known stand upright, as on most real modules: one column, from the third port on two, and more only above 16, to stay readable.</summary>
        static int Columns(int ports) => ports <= 2 ? 1 : ports <= 16 ? 2 : (ports + 7) / 8;

        /// <summary>Modules side by side from this one on, as many as the row has room for, at least one. Gives the first that is left.</summary>
        int Rail(List<ModulePicture> modules, int first, float x, float y, float height, float room)
        {
            var left = x;
            var row = new List<(ModulePicture module, List<PortPicture> sockets, bool real, bool whole, float width, float needs)>();
            for (; first < modules.Count; first++)
            {
                var module = modules[first];
                var sockets = Device.Ports.Where(p => p.On == module).ToList();
                var whole = sockets.Count == 1 && sockets[0].IsModule;
                var real = module.Front != null && (sockets.Count > 0 || module.Front.Whole != null) && sockets.All(p => p.Spot != null || p.IsModule && module.Front.Whole != null) && height >= module.Front.Height * module.Front.Scale - 1;
                var plain = !real && !whole && sockets.Count > 0;
                var columns = Columns(sockets.Count);
                var width = real ? module.Front.Width * height / module.Front.Height : plain ? SocketsLeft + columns * (PortW + Gap) : ModuleW;
                if (row.Count > 0 && x + width > left + room) break;
                row.Add((module, sockets, real, whole, width, plain ? SocketsTop + (sockets.Count + columns - 1) / columns * (PortH + Gap) - Gap + Under(module) : 0));
                x += width;
            }
            if (row.Count == 0) return first;

            // the row is as high as its highest module needs; a real front keeps its size, and beside one (or a drawn head) only the module that needs it is higher
            var tallest = Math.Max(height, row.Max(m => m.needs));
            var exact = row.Any(m => m.real) || Shape.Spots != null && y == Head.Y;
            x = left;
            foreach (var (module, sockets, real, whole, width, needs) in row)
            {
                if (real) fronts.Add(module);
                var box = new Box(x, y, width, real ? height : exact ? Math.Max(height, needs) : tallest);
                Modules.Add((module, box));
                var rows = (sockets.Count + Columns(sockets.Count) - 1) / Columns(sockets.Count);
                for (var i = 0; i < sockets.Count; i++)
                    Ports.Add((sockets[i], real ? OnFront(module.Front, box, sockets[i].IsModule ? module.Front.Whole.Value : sockets[i].Spot.Box)
                                         : whole ? new Box(x + 3, box.Bottom - Under(module) - WholeH, ModuleW - 6, WholeH)
                                         : new Box(x + SocketsLeft + i / rows * (PortW + Gap), y + SocketsTop + i % rows * (PortH + Gap), PortW, PortH)));
                if (Bodies.Count > 0 && Bodies[Bodies.Count - 1] is Box last && last.Y == y && last.H == box.H) Bodies[Bodies.Count - 1] = new Box(last.X, y, box.Right - last.X, box.H);
                else Bodies.Add(box);
                x += width;
            }
            Rails.Add(new Box(left, y, x - left, tallest));
            return first;
        }

        /// <summary>What stays free below the sockets of a module: more when it carries the yellow mark.</summary>
        static float Under(ModulePicture module) => module.FailSafe == null ? Pad : MarkH;

        /// <summary>The port at a point (in units), or null.</summary>
        public PortPicture At(float x, float y) => Ports.Where(p => p.box.Has(x, y)).Select(p => p.port).FirstOrDefault();

        /// <summary>The port an arrow key goes to from this one: the nearest in that direction, or the same when there is none.</summary>
        public PortPicture Next(PortPicture from, int dx, int dy)
        {
            if (Ports.Count == 0) return null;
            var at = Ports.FirstOrDefault(p => p.port == from);
            if (at.port == null) return Ports[0].port;
            float Cx(Box b) => b.X + b.W / 2;
            float Cy(Box b) => b.Y + b.H / 2;
            var best = Ports.Where(p => p.port != from)
                .Select(p => (p.port, along: (Cx(p.box) - Cx(at.box)) * dx + (Cy(p.box) - Cy(at.box)) * dy, aside: Math.Abs((Cx(p.box) - Cx(at.box)) * dy) + Math.Abs((Cy(p.box) - Cy(at.box)) * dx)))
                .Where(p => p.along > 1 && (dy != 0 || p.aside < PortH / 2)).OrderBy(p => p.along + 2 * p.aside).ToList();
            return best.Count == 0 ? from : best[0].port;
        }
    }
}

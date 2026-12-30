using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Viewer
{
    /// <summary>One signal of a socket: the pin, the address it has in this project, and, once it was read, the tag there.</summary>
    internal sealed class ChannelPicture
    {
        public string Pin;
        /// <summary>"%I100.3"; null when the module's addresses are not as its manual says, or not there.</summary>
        public string Address;
    }

    /// <summary>A tag that lies on a channel, as the card shows it.</summary>
    internal sealed class ChannelTag
    {
        public string Name, Address, Comment;
    }

    /// <summary>One socket on the front of a module, in millimetres: what can be pressed, the socket in it, and which pin has which bit of the module.</summary>
    internal sealed class SocketSpot
    {
        public string Printed;
        public (string pin, int bit)[] Pins = new (string, int)[0];
        /// <summary>For the port of an IO-Link master: the sub-slot it is in the project. It has no pins here: its bytes belong to the device plugged in.</summary>
        public string SubSlot;
        public Box Box, Socket;
        /// <summary>'Q' or 'I' on a module that has both; else the area of the module.</summary>
        public char? Area;
        /// <summary>A terminal for one wire, not a round socket: its pin is the number of the terminal.</summary>
        public bool Terminal;
    }

    /// <summary>
    /// The front of one I/O module with its sockets (backlog item 41), as data. Only for a module whose sockets follow from the project: one that takes connection
    /// blocks with different sockets gets none, because the project does not name the block. Looked up in the maker's manual before it is drawn, never guessed.
    /// </summary>
    internal sealed class ModuleFront
    {
        /// <summary>The module's type in the project (TypeIdentifier), not its name, which anybody can change.</summary>
        public Regex Type;
        public string Words, Source;
        public char Area;
        /// <summary>The module has exactly this many bytes of that area, or the channels get no address.</summary>
        public int Bytes;
        /// <summary>For a module with inputs and outputs: how many bytes of outputs, beside those inputs.</summary>
        public int OutBytes;
        public float Width, Height;
        public List<SocketSpot> Spots;
        public List<Mark> Marks = new List<Mark>();
        /// <summary>For a module without sockets of its own: where its inputs and outputs are pressed as a whole, on a place that is blank on the device.</summary>
        public Box? Whole;

        public static readonly List<ModuleFront> All = new List<ModuleFront> { Cpx16(), CpxLink(), Breaker(4), Breaker(2), PowerF() };

        public static ModuleFront For(string type) => type == null ? null : All.FirstOrDefault(f => f.Type.IsMatch(type));

        /// <summary>
        /// Festo CPX-M-16DE-D, 50 x 107 mm: eight M12, X1 to X4 down the left, X5 to X8 down the right, two inputs each, pin 4 the first and pin 2 the second.
        /// Both connection blocks it can have (549335, 3606900) are alike. That "16DI-D" of the GSD file is this module: the manual gives it module code 16, the GSD file ident number 16.
        /// </summary>
        static ModuleFront Cpx16()
        {
            var front = new ModuleFront
            {
                Type = new Regex(@"^GSD:GSDML-[^/]*FESTO-CPX-[^/]*/M/CPX_016_000(_F)?$", RegexOptions.IgnoreCase), Words = "CPX-M-16DE-D", Area = 'I', Bytes = 2, Width = 50, Height = 107,
                Source = "Festo, manual Digital CPX I/O modules and connection blocks, 526440, P.BE-CPX-EA-EN 1105h, pages 2-29 and A-6 (https://docs.rs-online.com/4441/A700000014532587.pdf); " +
                         "catalogue Terminal CPX 2019/04, pages 168 (front) and 170 (pins) (https://ftp.festo.com/public/PNEUMATIC/SOFTWARE_SERVICE/Documentation/2019/EN/CPX_EN.PDF); both 2026-12-30",
                Spots = new List<SocketSpot>(),
                Marks = new List<Mark> { Mark.Screw(5, 6.4f), Mark.Screw(45, 6.4f), Mark.Led(37.5f, 9.8f, "", true) },
            };
            for (var i = 0; i < 8; i++)
            {
                float x = i < 4 ? 12.2f : 37.8f, y = 22 + i % 4 * 21.8f;
                front.Spots.Add(new SocketSpot { Printed = "X" + (i + 1), Pins = new[] { ("4", 2 * i), ("2", 2 * i + 1) }, Box = new Box(x - 9.8f, y - 9.6f, 19.6f, 21.4f), Socket = new Box(x - 6.6f, y - 8.4f, 13.2f, 13.2f) });
            }
            for (var row = 0; row < 4; row++)                                                                  // the lamps of the four inputs of a row, between its sockets
                foreach (var (x, y) in new[] { (23.4f, -4f), (26.6f, -4f), (23.4f, .6f), (26.6f, .6f) }) front.Marks.Add(Mark.Led(x, 22 + row * 21.8f + y, "", true));
            return front;
        }

        /// <summary>
        /// Festo CPX-CTEL-2-M12-5POL-LK, 50 x 107 mm: an IO-Link master with X1 above X2 on the left, and two capped sockets without a function on the right.
        /// Port 1 is X1 (manual); sub-slot 2 is channel 1 (GSD file). The device prints X2 above its socket, the drawing below it like all others.
        /// </summary>
        static ModuleFront CpxLink()
        {
            SocketSpot Port(string printed, string slot, float y) => new SocketSpot { Printed = printed, SubSlot = slot, Box = new Box(14.3f - 9.8f, y - 9.4f, 19.6f, 24), Socket = new Box(14.3f - 6.9f, y - 6.9f, 13.8f, 13.8f) };
            var front = new ModuleFront
            {
                Type = new Regex(@"^GSD:GSDML-[^/]*FESTO-CPX-[^/]*/M/CPX_194_001_\w+$", RegexOptions.IgnoreCase), Words = "CPX-CTEL-2-M12-5POL-LK", Width = 50, Height = 107,
                Source = "Festo, manual Electrical interface CPX-CTEL-2-M12-5POL-LK, P.BE-CPX-CTEL-LK-EN 1405NH, pages 10 (figure 2.2, sockets) and 11 (figure 2.3, lamps), https://docs.rs-online.com/97c5/A700000014532546.pdf; " +
                         "size from the data sheet of 2900543; GSD file of 2022-04-12 (sub-slots 2 and 3 are channels 1 and 2); 2026-12-30",
                Spots = new List<SocketSpot> { Port("X1", "2", 49.4f), Port("X2", "3", 82.6f) },
                Marks = new List<Mark> { Mark.Screw(5, 6.4f), Mark.Screw(45, 6.4f), Mark.Button(35.6f, 49.4f, 8, "cap"), Mark.Button(35.6f, 82.6f, 8, "cap"), Mark.Label(28, 58, 15, 6, "X3"), Mark.Label(28, 91.2f, 15, 6, "X4") },
            };
            var names = new[] { "X1", "X2", "X3", "X4" };
            var right = new[] { "PS", "PL", "", "SF" };
            for (var i = 0; i < 4; i++) { front.Marks.Add(Mark.Led(30, 13 + i * 5, names[i], false)); front.Marks.Add(Mark.Led(39.5f, 13 + i * 5, right[i], false)); }
            return front;
        }

        /// <summary>
        /// Phoenix Contact CAPAROC E2 and E4, circuit breakers with two or four channels, 12.4 x 132.4 mm: the lit buttons above, the load outputs below. On the E2 a rotary switch
        /// is under each button, and each channel has two outputs. The current in the name ("1-10A") does not change the housing.
        /// </summary>
        static ModuleFront Breaker(int channels)
        {
            var front = new ModuleFront
            {
                Type = new Regex(@"^GSD:GSDML-[^/]*CAPAROC[^/]*/M/IDM_CAPAROC_E" + channels + @"_\w+$", RegexOptions.IgnoreCase), Words = "CAPAROC E" + channels, Width = 12.4f, Height = 132.4f,
                Source = "Phoenix Contact, user manual CAPAROC PROFINET 109745_en_02, 2023-06-19, page " + (channels == 4 ? "22, figures 2-14 and 2-15" : "21, figures 2-12 and 2-13") + ", https://docs.rs-online.com/9af9/A700000011065591.pdf; 2026-12-30",
                Spots = new List<SocketSpot>(), Whole = new Box(1, 59.3f, 10.4f, 11),
                Marks = new List<Mark> { Mark.Line(0, 58.8f, 12.4f, 58.8f), Mark.Line(0, 70.8f, 12.4f, 70.8f), Mark.Label(.5f, 72, 11.4f, 5, "E" + channels) },
            };
            for (var i = 0; i < 4; i++)
            {
                var channel = (channels == 4 ? i + 1 : i / 2 + 1).ToString();
                float y = 14.4f + i * 12.2f, below = 84 + i * 12.5f;
                front.Marks.Add(channels == 2 && i % 2 == 1 ? Mark.Screw(5.9f, y) : Mark.Button(5.9f, y, 2.4f, channel));
                front.Marks.Add(Mark.Panel(.8f, below - 2.6f, 4.6f, 5.2f)); front.Marks.Add(Mark.Button(9, below, 2.6f, channel));
            }
            return front;
        }

        /// <summary>
        /// Siemens F-PM-E 24VDC/8A PPM ST, 20 x 72 mm: a fail-safe power module without sockets; its wires are on the BaseUnit C0 below it, odd terminals left, even ones right.
        /// The order of the terminals is the manual's, their size and distance are not: the manual has no figure of the BaseUnit.
        /// </summary>
        static ModuleFront PowerF()
        {
            const float first = 73.6f, row = 5.8f;
            Box At(int terminal) => new Box(terminal % 2 == 1 ? .6f : 10.2f, first + (terminal - 1) / 2 * row, 9.2f, row - .3f);
            SocketSpot Wire(int terminal, string printed, char area, int bit) =>
                new SocketSpot { Printed = printed, Terminal = true, Area = area, Pins = new[] { (terminal.ToString(), bit) }, Box = At(terminal), Socket = At(terminal) };
            var front = new ModuleFront
            {
                Type = new Regex(@"^OrderNumber:6ES7 ?136-6PA00-0BC0(/|$)", RegexOptions.IgnoreCase), Words = "F-PM-E 24VDC/8A PPM ST", Area = 'I', Bytes = 7, OutBytes = 5, Width = 20, Height = 117,
                Source = "Siemens, manual Power Module F-PM-E 24VDC/8A PPM ST, 07/2013, A5E03857933-01, pages 13 (terminals), 36 (addresses), 65 (figure 6-1, front and lamps) and 80 (size), at a distributor (adegis.com); 2026-12-30",
                Spots = new List<SocketSpot> { Wire(1, "DI0", 'I', 0), Wire(2, "DI1", 'I', 1), Wire(5, "DQ0", 'Q', 0) },
                Marks = new List<Mark>
                {
                    Mark.Led(1.6f, 12, "DIAG", true), Mark.Panel(4.2f, 20.7f, 12.4f, 28), Mark.Led(1.6f, 65.2f, "PWR", true), Mark.Line(0, 72, 20, 72),
                    Mark.Led(1.6f, 53, "", true), Mark.Led(1.6f, 55.8f, "", true), Mark.Led(5.4f, 53, "", true), Mark.Led(5.4f, 55.8f, "", true), Mark.Led(1.6f, 58.8f, "", true), Mark.Led(1.6f, 61.6f, "", true),
                },
            };
            foreach (var (terminal, text) in new[] { (3, "VS0"), (4, "VS1"), (6, "M0"), (7, "AUX"), (8, "AUX"), (9, "L+"), (10, "M"), (11, "L+"), (12, "M") })
            {
                var box = At(terminal);
                front.Marks.Add(Mark.Label(box.X, box.Y, box.W, box.H, text));
            }
            return front;
        }

        internal char AreaOf(SocketSpot spot) => spot?.Area ?? Area;

        /// <summary>The address of a bit of the module, or null when the module does not have the bytes this front stands for.</summary>
        internal string AddressOf(SocketSpot spot, int bit, List<(char area, int start, int bytes)> ranges)
        {
            var own = ranges.Where(r => r.area == Area).ToList();
            var others = ranges.Where(r => r.area != Area).ToList();
            if (own.Count != 1 || own[0].bytes != Bytes || (OutBytes == 0 ? others.Count > 0 : others.Count != 1 || others[0].area != 'Q' || others[0].bytes != OutBytes)) return null;
            var area = AreaOf(spot);
            return "%" + area + ((area == Area ? own : others)[0].start + bit / 8) + "." + bit % 8;
        }
    }
}

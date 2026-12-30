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
        public (string pin, int bit)[] Pins;
        public Box Box, Socket;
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
        public float Width, Height;
        public List<SocketSpot> Spots;
        public List<Mark> Marks = new List<Mark>();

        public static readonly List<ModuleFront> All = new List<ModuleFront> { Cpx16() };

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

        /// <summary>The address of a bit of the module, or null when the module does not have the bytes this front stands for.</summary>
        internal string AddressOf(int bit, List<(char area, int start, int bytes)> ranges) =>
            ranges.Count == 1 && ranges[0].area == Area && ranges[0].bytes == Bytes ? "%" + Area + (ranges[0].start + bit / 8) + "." + bit % 8 : null;
    }
}

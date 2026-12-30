using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Viewer
{
    /// <summary>One signal of a socket: the pin, the address it has in this project, and, once it was read, the tag there.</summary>
    internal sealed class ChannelPicture
    {
        /// <summary>One bit in the card of a whole housing: its tag stands below it, as at a socket.</summary>
        public bool HasTag;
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

        public static readonly List<ModuleFront> All = new List<ModuleFront> { Cpx16(), CpxLink(), Breaker(4), Breaker(2), PowerF(), Digital8(false), Digital8(true), ValveInterface(), Supply(20), Supply(40), Relay4(), EnergyMeter(), SmartWire4() };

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
        /// Festo VABA-S6-1-X...-F1-CB, 50 x 142.6 mm: the pneumatic interface between a CPX terminal and its valves, with the fail-safe module CPX-FVDA-P2 inside and three safe zones for the valves.
        /// Nothing is plugged into its front. The GSD file calls it VTSA-CB-IS; its VTSA-CB-IS-O has a safe output on an M12 instead of the third zone, and is not drawn.
        /// </summary>
        static ModuleFront ValveInterface() => new ModuleFront
        {
            Type = new Regex(@"^GSD:GSDML-[^/]*FESTO-CPX-[^/]*/M/CPX_193_008_CB_IS$", RegexOptions.IgnoreCase), Words = "VABA-S6-1-X...-F1-CB with CPX-FVDA-P2", Width = 50, Height = 142.6f, Least = 107 * 3.19f / 142.6f,
            Source = "Festo, manual CPX-FVDA-P2, 8022607, 2023-11e, pages 7 (versions), 22 (figure 2, front of version 2) and 24, https://docs.rs-online.com/6d2a/A700000014531283.pdf; size from the catalogue Valve terminals VTSA 2020/08, page 91, " +
                     "https://ftp.festo.com/public/PNEUMATIC/SOFTWARE_SERVICE/Documentation/2021/EN/TYP4445-G_EN.PDF; GSD file of 2022-04-12 (three safe zones, no output); 2026-12-30",
            Spots = new List<SocketSpot>(), Whole = new Box(9, 84, 32, 24),
            Marks = new List<Mark> { Mark.Screw(8, 11), Mark.Screw(42, 11), Mark.Panel(4, 25, 21, 42), Mark.Panel(25, 25, 21, 42), Mark.Led(21, 74, "", true), Mark.Line(0, 118, 50, 118) },
        };

        /// <summary>
        /// Phoenix Contact QUINT4-PS/3AC/24DC/20/IOL and /40/IOL, 70 or 120 x 130 mm: power supplies that a CAPAROC reads over IO-Link. The outputs are at the top, the mains at the bottom,
        /// the signals with their lamps in a frame on the right.
        /// </summary>
        static ModuleFront Supply(int ampere)
        {
            var big = ampere == 40;
            float frame = big ? 83 : 41, plug = big ? 97 : 55, lamp = big ? 87 : 45, first = 61;
            var front = new ModuleFront
            {
                Type = new Regex(@"^GSD:GSDML-[^/]*CAPAROC[^/]*/M/IDM_QUINT_4_PS_" + ampere + "A_3P$", RegexOptions.IgnoreCase), Words = "QUINT4-PS/3AC/24DC/" + ampere + "/IOL", Width = big ? 120 : 70, Height = 130,
                Source = "Phoenix Contact, data sheet " + (big
                    ? "1151047 of 2024-01-09, pages 1 (photo, the number is printed on the front) and 7 (size), https://res.cloudinary.com/sonepar-fr/raw/upload/s--ESq3-hP4--/v1/documents/126/phoenix-contact-1151047-FR.pdf"
                    : "1151048 of 2025-04-01, pages 1 (photo, the number is printed on the front) and 7 (size), https://docs.rs-online.com/022d/A700000013804729.pdf") + "; places read from the photo at an angle; 2026-12-30",
                Spots = new List<SocketSpot>(), SlotAt = new Box(1.5f, 2, big ? 16 : 14, 6), Whole = big ? new Box(32, 56, 32, 26) : new Box(6, 56, 30, 26),
                Marks = new List<Mark>
                {
                    Mark.Line(frame, 28, frame, 78), Mark.Line(frame, 28, big ? 120 : 70, 28), Mark.Line(frame, 78, big ? 120 : 70, 78), Mark.Panel(plug, 35, 9, 23), Mark.Label(big ? 40 : 15, 19, big ? 70 : 40, 6, "Output 24 V"),
                    Mark.Label(big ? 12 : 6, 108, 36, 6, "Input 400 V"),
                },
            };
            for (var i = 0; i < 5; i++) front.Marks.Add(Mark.Button((big ? 55 : 21.5f) + i * (big ? 10 : 6.8f), big ? 9 : 12, big ? 4 : 3, ""));
            for (var i = 0; i < 4; i++) front.Marks.Add(Mark.Button((big ? 20 : 14.5f) + i * 6.6f, 121, 3, ""));
            for (var i = 0; i < 5; i++) front.Marks.Add(Mark.Led(lamp, first + i * 3.4f, new[] { ">100%", ">75%", ">50%", "DC OK", "IO-Link" }[i], true));
            return front;
        }

        /// <summary>
        /// Siemens F-PM-E 24VDC/8A PPM ST, 20 x 72 mm, on a BaseUnit C0: a fail-safe power module with two inputs and one output.
        /// </summary>
        static ModuleFront PowerF()
        {
            var front = Wired("6ES7 ?136-6PA00-0BC0", "F-PM-E 24VDC/8A PPM ST", 20, 5.8f,
                "Siemens, manual Power Module F-PM-E 24VDC/8A PPM ST, 07/2013, A5E03857933-01, pages 13 (terminals), 36 (addresses), 65 (figure 6-1, front and lamps) and 80 (size), at a distributor (adegis.com); 2026-12-30",
                new[] { (1, "DI0", 'I', 0), (2, "DI1", 'I', 1), (5, "DQ0", 'Q', 0) }, "VS0", "VS1", "M0", "AUX", "AUX", "L+", "M", "L+", "M");
            front.Area = 'I'; front.Bytes = 7; front.OutBytes = 5;
            front.Marks.AddRange(new[]
            {
                Mark.Led(1.6f, 12, "DIAG", true), Mark.Panel(4.2f, 20.7f, 12.4f, 28), Mark.Led(1.6f, 65.2f, "PWR", true),
                Mark.Led(1.6f, 53, "", true), Mark.Led(1.6f, 55.8f, "", true), Mark.Led(5.4f, 53, "", true), Mark.Led(5.4f, 55.8f, "", true), Mark.Led(1.6f, 58.8f, "", true), Mark.Led(1.6f, 61.6f, "", true),
            });
            return front;
        }

        /// <summary>
        /// Siemens DI 8x24VDC HF and DQ 8x24VDC/0.5A HF, 15 x 73 mm, on a BaseUnit A0: channel n on terminal n + 1 and bit n. Only as one module of eight channels without value status:
        /// any other configuration has other bytes, and then no address is shown. Of the lamps only the eight of the channels are drawn, not the red one beside each.
        /// </summary>
        static ModuleFront Digital8(bool outputs)
        {
            var area = outputs ? 'Q' : 'I';
            var front = Wired(outputs ? "6ES7 ?132-6BF00-0CA0" : "6ES7 ?131-6BF00-0CA0", outputs ? "DQ 8x24VDC/0.5A HF" : "DI 8x24VDC HF", 15, 4.7f, outputs
                ? "Siemens, manual DQ 8x24VDC/0.5A HF, 12/2017, A5E03576680-AE, pages 15 and 16 (terminals), 21 (addresses) and 27 (figure 5-1, front and lamps), https://cache.industry.siemens.com/dl/files/554/66912554/att_882661/v1/et200sp_dq_8x24vdc_0_5a_hf_manual_en-US_en-US.pdf; 2026-12-30"
                : "Siemens, manual DI 8x24VDC HF, 12/2017, A5E03576305-AE, pages 15 (terminals), 23 (addresses) and 28 (figure 5-1, front and lamps), https://cache.industry.siemens.com/dl/files/542/66912542/att_882645/v1/et200sp_di_8x24vdc_hf_manual_en-US_en-US.pdf; 2026-12-30",
                Enumerable.Range(0, 8).Select(n => (n + 1, (outputs ? "DQ" : "DI") + n, area, n)).ToArray(), Enumerable.Repeat(outputs ? "M" : "L+", 8).Concat(new[] { "L+", "M" }).ToArray());
            front.Area = area; front.Bytes = 1;
            front.Marks.AddRange(new[] { Mark.Led(1.6f, 10.5f, "DIAG", true), Mark.Panel(2, 19.7f, 11, 29.5f), Mark.Led(1.6f, 65.9f, "PWR", true) });
            for (var n = 0; n < 8; n++) front.Marks.Add(Mark.Led(n % 2 == 0 ? 3 : 7, 52 + n / 2 * 3, "", true));
            return front;
        }

        /// <summary>
        /// Siemens RQ 4x120VDC-230VAC/5A NO ST, 20 x 73 mm: four relays, channel n between terminals n + 1 and n + 5. Terminal n + 1 is the one to press. The terminals below 12 are left out: they are
        /// others on a BaseUnit B0 than on a B1, and the project does not say which it is.
        /// </summary>
        static ModuleFront Relay4()
        {
            var front = Wired("6ES7 ?132-6HD01-0BB1", "RQ 4x120VDC-230VAC/5A NO ST", 20, 5.8f,
                "Siemens, manual RQ 4x120VDC-230VAC/5A NO ST, 06/2020, A5E03576775-AG, pages 11 and 12 (terminals), 15 (addresses) and 16 (figure 5-1, front and lamps), https://cache.industry.siemens.com/dl/files/566/66912566/att_837800/v1/et200sp_rq_4x120vdc_230vac_5a_no_st_manual_en-US_en-US.pdf; 2026-12-30",
                Enumerable.Range(0, 4).Select(n => (n + 1, "RQ" + n + "+", 'Q', n)).ToArray(), "RQ0-", "RQ1-", "RQ2-", "RQ3-", "RES", "RES", "RES", "RES");
            front.Area = 'Q'; front.Bytes = 1;
            front.Marks.AddRange(new[]
            {
                Mark.Led(1.6f, 12.2f, "DIAG", true), Mark.Panel(1.4f, 21, 17.2f, 28.5f), Mark.Led(1.6f, 66.2f, "PWR", true),
                Mark.Led(1.6f, 51.5f, "", true), Mark.Led(5.5f, 51.5f, "", true), Mark.Led(1.6f, 54.2f, "", true), Mark.Led(5.5f, 54.2f, "", true),
            });
            return front;
        }

        /// <summary>
        /// Siemens AI Energy Meter 480VAC/RC HF, 20 x 73 mm, on a BaseUnit U0. Its addresses hold the measured values that were chosen, not one for each terminal: it is pressed as a whole.
        /// Terminals without a name in the manual stay empty. Of the lamps the four green ones are drawn, not the red one below each.
        /// </summary>
        static ModuleFront EnergyMeter()
        {
            var front = Wired("6ES7 ?134-6PA20-0CU0", "AI Energy Meter 480VAC/RC HF", 20, 4.7f,
                "Siemens, manual AI Energy Meter 480VAC/RC HF, 03/2021, A5E42674880-AD, pages 22 (figure 3-1, terminals) and 119 (figure 14-1, front and lamps), https://cache.industry.siemens.com/dl/files/689/109759689/att_960967/v1/et200sp_ai_energymeter_480vac_rt_hf_manual_en-US_en-US.pdf; 2026-12-30",
                new (int, string, char, int)[0], "UL1", "IL1", "N", "IL1", "", "IL2", "UL2", "IL2", "", "IL3", "UL3", "IL3", "IN", "IN", "", "", "24 V", "M");
            front.Whole = new Box(6, 50.5f, 13, 14); front.Least = 4.4f;
            front.Marks.AddRange(new[] { Mark.Led(1.6f, 9.7f, "DIAG", true), Mark.Panel(1.4f, 19, 17.4f, 29.7f), Mark.Led(1.6f, 66, "PWR", true) });
            for (var i = 0; i < 4; i++) front.Marks.Add(Mark.Led(1.6f, 50.7f + i * 3.6f, "", true));
            return front;
        }

        /// <summary>
        /// Eaton EU5E-SWD-4D4D-R, 35 x 90 mm: five plugs with two terminals each. The inputs are bits 0 to 3 of the second input byte. The outputs have no address of their own here: retentive, each uses two bits, and for
        /// the others the manual says bits 0 to 3 in one place and 1, 3, 5, 7 in another. Their byte is pressed as a whole.
        /// </summary>
        static ModuleFront SmartWire4()
        {
            Box At(int row) => new Box(9.6f, (row / 2 * 10) + 32.2f + row % 2 * 4.3f, 7.6f, 4.1f);
            var front = new ModuleFront
            {
                Type = new Regex(@"^GSD:GSDML-[^/]*HILSCHER-EU5C-SWD[^/]*/M/mod_eu5e_swd_4d4d_r$", RegexOptions.IgnoreCase), Words = "EU5E-SWD-4D4D-R", Width = 35, Height = 90, Area = 'I', Bytes = 2, OutBytes = 1,
                Source = "Eaton, manual SmartWire-DT module IP20, MN05006001Z, 10/24, pages 36 (figure 14, front), 37 (figure 15, terminals), 40 and 41 (bits) and the technical data (size), https://docs.rs-online.com/d362/A700000014359148.pdf; places read from a drawing at an angle; 2026-12-30",
                About = "Its inputs can also be pressed one by one. Which bit belongs to which output depends on a setting of the module, and its manual is not clear about it.",
                Spots = Enumerable.Range(0, 4).Select(n => new SocketSpot { Printed = "I" + n, Terminal = true, Area = 'I', Pins = new[] { ("I" + n, 8 + n) }, Box = At(n), Socket = At(n) }).ToList(),
                SlotAt = new Box(7, 3, 21, 6), Whole = new Box(19, 46, 14, 14),
                Marks = new List<Mark> { Mark.Led(11.8f, 13.7f, "SWD", true), Mark.Label(5, 18, 5, 4.5f, "I"), Mark.Label(5, 25.3f, 5, 4.5f, "Q") },
            };
            for (var i = 0; i < 4; i++) { front.Marks.Add(Mark.Led(12.7f + i * 3, 20.3f, "", true)); front.Marks.Add(Mark.Led(12.7f + i * 3, 27.6f, "", true)); }
            var others = new[] { "Q0", "Q1", "Q2", "Q3", "24 V", "0 V" };
            for (var i = 0; i < others.Length; i++) front.Marks.Add(Mark.Label(9.6f, At(i + 4).Y, 9, 4.1f, others[i]));
            return front;
        }

        /// <summary>
        /// A module of the ET 200SP and below it the terminals of its BaseUnit, which has no sockets: odd terminals left, even ones right, from the top down. Those with an address can be pressed, the others in their order only
        /// have their name. The order is the manual's; size and distance of the terminals are not, the manuals show them only as a diagram.
        /// </summary>
        static ModuleFront Wired(string article, string words, float width, float row, string source, (int terminal, string printed, char area, int bit)[] wires, params string[] others)
        {
            Box At(int terminal) => new Box(terminal % 2 == 1 ? .6f : width / 2 + .2f, 73.6f + (terminal - 1) / 2 * row, width / 2 - .8f, row - .3f);
            var front = new ModuleFront
            {
                Type = new Regex("^OrderNumber:" + article + "(/|$)", RegexOptions.IgnoreCase), Words = words, Width = width, Height = 117, Source = source, Marks = new List<Mark> { Mark.Line(0, 72.6f, width, 72.6f) },
                Spots = wires.Select(w => new SocketSpot { Printed = w.printed, Terminal = true, Area = w.area, Pins = new[] { (w.terminal.ToString(), w.bit) }, Box = At(w.terminal), Socket = At(w.terminal) }).ToList(),
            };
            var free = Enumerable.Range(1, wires.Length + others.Length).Where(t => wires.All(w => w.terminal != t)).ToList();
            for (var i = 0; i < others.Length; i++)
            {
                var box = At(free[i]);
                front.Marks.Add(Mark.Label(box.X, box.Y, box.W, box.H, others[i]));
            }
            return front;
        }

        /// <summary>The smallest scale, in units per millimetre, at which everything on the front can be read: the name in a terminal needs more than a round socket.</summary>
        internal float Scale => Least ?? (Spots.Any(s => s.Terminal) ? 4.4f : 3.19f);
        /// <summary>For a module that is higher than the others of its terminal: drawn smaller, so that all have one height.</summary>
        public float? Least;
        /// <summary>For the card of the module as a whole, when some of its terminals can be pressed too: why the others cannot.</summary>
        public string About;
        /// <summary>Where the slot number stands when its usual place is taken on this front. The name of the module is then left to the card.</summary>
        public Box? SlotAt;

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

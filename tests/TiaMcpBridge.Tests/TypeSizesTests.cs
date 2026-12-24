using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The size of a tag of a PLC data type or an array, for the fail-safe I/O check (reviewer, 2026-12-07).</summary>
    public class TypeSizesTests
    {
        static string Member(string name, string type) => "<Member Name=\"" + name + "\" Datatype=\"" + type.Replace("\"", "&quot;") + "\" />";

        static string Type(string members) =>
            "<Document><SW.Types.PlcStruct ID=\"0\"><AttributeList><Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\">" +
            "<Section Name=\"None\">" + members + "</Section></Sections></Interface></AttributeList></SW.Types.PlcStruct></Document>";

        static TypeSizes Sizes(params (string name, string xml)[] types) =>
            new TypeSizes(n => Array.Find(types, t => t.name == n).xml);

        [Fact]
        public void A_real_V20_data_type_is_laid_out_as_in_standard_memory()
        {
            // speed Int (2) + running Bool (bit, padded to the word) = 4; limits 2 x Real = 8; cfg: ramp Time 4 + label String[20] 22 = 26
            var motor = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "V20_ZZ_Udt_Motor.xml"));
            Assert.Equal(38, Sizes(("ZZ_Udt_Motor", motor)).Bytes("\"ZZ_Udt_Motor\""));
        }

        [Theory]
        // nested types (reviewer, 2026-12-21), measured on V20 on 2026-12-22 in the same way as below
        [InlineData("\"ZZ_N1\"", 16)]                          // Bool, Struct { Array of Struct { Bool, Struct { Byte, Bool } } }, Bool
        [InlineData("Array[0..2] of \"ZZ_N_Rows\"", 12)]       // a type with Array[0..1, 0..4] of Bool and a Bool
        [InlineData("Array[0..2] of \"ZZ_N_Mid\"", 18)]        // a type inside a type inside an array
        [InlineData("Array[0..1, 0..2] of \"ZZ_N_In\"", 12)]
        [InlineData("\"ZZ_N5\"", 4)]                           // Array[0..8] of Bool, Bool, Byte
        [InlineData("\"ZZ_N6\"", 24)]                          // Array of Struct { Array of Struct { Bool } }
        [InlineData("\"ZZ_N7\"", 18)]                          // LReal, Bool, Struct { Char }, String[3], Bool
        [InlineData("Array[0..2] of \"ZZ_N_One\"", 6)]         // a type of one Byte: each on a word
        [InlineData("\"ZZ_N9\"", 12)]                          // Byte, Array of Byte, Byte, Bool, Array[0..0] of Bool, Byte
        [InlineData("\"ZZ_N10\"", 32)]                         // arrays of types with types, a Date_And_Time
        [InlineData("\"ZZ_N11\"", 26)]                         // Array of Struct { 2-D and 3-D Bool arrays, Bool }, Bool
        [InlineData("\"ZZ_N12\"", 236)]                        // arrays of the two before, DTL, WString[3], Bool
        public void Nested_types_are_as_long_as_TIA_Portal_V20_makes_them(string type, int bytes)
        {
            string In(string name, string kind, string members) => "<Member Name=\"" + name + "\" Datatype=\"" + kind + "\">" + members + "</Member>";
            var sizes = Sizes(
                ("ZZ_N_In", Type(Member("b", "Byte") + Member("x", "Bool"))),
                ("ZZ_N_Mid", Type(Member("x", "Bool") + Member("i", "\"ZZ_N_In\"") + Member("y", "Bool"))),
                ("ZZ_N_Rows", Type(Member("rows", "Array[0..1, 0..4] of Bool") + Member("e", "Bool"))),
                ("ZZ_N_One", Type(Member("b", "Byte"))),
                ("ZZ_N1", Type(Member("a", "Bool") + In("s", "Struct", In("arr", "Array[0..2] of Struct", Member("x", "Bool") + In("inner", "Struct", Member("y", "Byte") + Member("z", "Bool")))) + Member("b", "Bool"))),
                ("ZZ_N5", Type(Member("arr", "Array[0..8] of Bool") + Member("x", "Bool") + Member("y", "Byte"))),
                ("ZZ_N6", Type(In("o", "Array[0..3] of Struct", In("r", "Array[0..2] of Struct", Member("q", "Bool"))))),
                ("ZZ_N7", Type(Member("l", "LReal") + Member("x", "Bool") + In("s", "Struct", Member("c", "Char")) + Member("t", "String[3]") + Member("y", "Bool"))),
                ("ZZ_N9", Type(Member("a", "Byte") + Member("b", "Array[0..2] of Byte") + Member("c", "Byte") + Member("x", "Bool") + Member("d", "Array[0..0] of Bool") + Member("e", "Byte"))),
                ("ZZ_N10", Type(Member("a", "Array[0..1] of \"ZZ_N_Mid\"") + In("s", "Struct", Member("d", "Array[1..2] of \"ZZ_N_Rows\"") + Member("f", "Bool")) + Member("g", "Date_And_Time") + Member("h", "Bool"))),
                ("ZZ_N11", Type(In("o", "Array[0..1] of Struct", Member("g", "Array[0..2, 0..8] of Bool") + Member("x", "Bool") + Member("k", "Array[0..1, 0..1, 0..2] of Bool")) + Member("y", "Bool"))),
                ("ZZ_N12", Type(Member("w", "Array[0..2] of \"ZZ_N10\"") + Member("z", "Array[0..1, 0..1] of \"ZZ_N11\"") + Member("t", "Array[0..1] of DTL") + Member("q", "WString[3]") + Member("b", "Bool"))));
            Assert.Equal(bytes, sizes.Bytes(type));
        }

        [Theory]
        // TIA Portal V20's own lengths (reviewer, 2026-12-07: a size smaller than TIA Portal's lets a tag reach fail-safe I/O
        // unseen): a non-optimized DB holding one member of the type, read beyond its end by an SCL block; the compile says
        // "Access to DB '349' exceeds the length of the data block (2)". A DB's length is even (a Byte alone: 2)
        [InlineData("\"ZZ_Sz_ByteBools\"", 2)]                 // Byte, then two Bools
        [InlineData("Array[0..8] of Bool", 2)]
        [InlineData("Array[0..1, 0..9] of Bool", 4)]
        [InlineData("Array[0..2, 0..1] of Bool", 4)]           // measured the same way on 2026-12-14: each row starts on a byte
        [InlineData("Array[0..1, 0..1, 0..2] of Bool", 4)]
        [InlineData("Array[0..2, 0..8] of Bool", 6)]
        [InlineData("Array[0..2, 0..2] of Byte", 10)]
        [InlineData("Array[0..3, 0..2] of Char", 12)]
        [InlineData("Array[0..2, 0..1] of Int", 12)]
        [InlineData("\"ZZ_Sz_Drives\"", 192)]                   // Array[1..24] of Struct: DWord, Word, 16 Bools
        [InlineData("\"ZZ_Sz_Bytes\"", 6)]                      // Array[0..2] of Struct: Byte
        [InlineData("\"ZZ_Sz_BoolInt\"", 12)]                   // Array[0..2] of Struct: Bool, Int
        [InlineData("\"ZZ_Sz_Grid\"", 24)]                      // Array[0..1, 0..2] of Struct: 3 Bytes
        [InlineData("String[10]", 12)]
        [InlineData("Array[0..2] of String[5]", 24)]           // each element on a word: 3 x 8
        [InlineData("DTL", 12)]
        [InlineData("\"ZZ_Sz_Inner\"", 6)]                      // Byte, Int, Bool
        [InlineData("\"ZZ_Sz_Outer\"", 10)]                     // Bool, "ZZ_Sz_Inner", Byte
        public void Sizes_are_what_TIA_Portal_V20_counts(string type, int bytes)
        {
            string Structs(string dims, string members) => Type("<Member Name=\"M\" Datatype=\"Array[" + dims + "] of Struct\">" + members + "</Member>");
            var sizes = Sizes(
                ("ZZ_Sz_Drives", Structs("1..24", Member("p", "DWord") + Member("e", "Word") + string.Concat(Enumerable.Range(1, 16).Select(i => Member("b" + i, "Bool"))))),
                ("ZZ_Sz_Bytes", Structs("0..2", Member("b", "Byte"))),
                ("ZZ_Sz_BoolInt", Structs("0..2", Member("x", "Bool") + Member("i", "Int"))),
                ("ZZ_Sz_Grid", Structs("0..1, 0..2", Member("b1", "Byte") + Member("b2", "Byte") + Member("b3", "Byte"))),
                ("ZZ_Sz_ByteBools", Type(Member("B", "Byte") + Member("X1", "Bool") + Member("X2", "Bool"))),
                ("ZZ_Sz_Inner", Type(Member("B", "Byte") + Member("I", "Int") + Member("X", "Bool"))),
                ("ZZ_Sz_Outer", Type(Member("X", "Bool") + Member("In", "\"ZZ_Sz_Inner\"") + Member("B", "Byte"))));
            Assert.Equal(bytes, sizes.Bytes(type));
        }

        [Theory]
        [InlineData("Array[0..15] of Bool", 2)]
        [InlineData("Array[0..16] of Bool", 4)]           // 17 bits: rounded to a whole word
        [InlineData("Array[0..2] of Byte", 4)]
        [InlineData("Array[1..3, 0..1] of Int", 12)]
        [InlineData("Array[-1..1] of Real", 12)]
        [InlineData("Array[0..1] of \"Pair\"", 8)]
        [InlineData("\"Pair\"", 4)]
        [InlineData("\"Nested\"", 8)]                      // Bool (padded to the word: 2), Pair (4), a Byte (1): 7, rounded to 8
        [InlineData("Array[0..#MAX] of Int", -1)]          // a local constant: not known for a tag
        [InlineData("\"Missing\"", -1)]
        [InlineData("\"Broken\"", -1)]                     // a member of an unknown type
        [InlineData("\"Empty\"", -1)]                      // no members read: not an empty type
        [InlineData("\"Self\"", -1)]                       // contains itself
        [InlineData("Variant", -1)]
        public void Arrays_and_data_types_are_measured_and_unknown_ones_are_not_guessed(string type, int bytes)
        {
            var sizes = Sizes(
                ("Pair", Type(Member("a", "Int") + Member("b", "Bool"))),
                ("Nested", Type(Member("on", "Bool") + Member("pair", "\"Pair\"") + Member("code", "Byte"))),
                ("Broken", Type(Member("a", "Int") + Member("b", "Unknown_Thing"))),
                ("Empty", Type("")),
                ("Self", Type(Member("me", "\"Self\""))));
            Assert.Equal(bytes, sizes.Bytes(type));
        }

        [Theory]
        // reviewer, 2026-12-14: bounds from the PLC's user constants. Measured on V20 (2026-12-17) as above, with the user
        // constants ZZ_MAX_A = 7 and ZZ_MAX_B = 16#3 in a tag table: "exceeds the length of the data block (2)" and "(18)"
        [InlineData("Array[0..\"ZZ_MAX_A\"] of Bool", 2)]
        [InlineData("Array[1..\"ZZ_MAX_B\", 0..2] of Int", 18)]
        [InlineData("Array[\"ZZ_LOW\"..\"ZZ_MAX_A\"] of Byte", 10)]      // -2..7: 10 bytes
        [InlineData("Array[0..\"ZZ_TYPED\"] of Int", 6)]                 // Int#2
        [InlineData("Array[0..\"zz_max_a\"] of Byte", 8)]                // names are not case sensitive in TIA Portal
        [InlineData("Array[0..\"ZZ_MISSING\"] of Byte", -1)]             // not found: not known, so refused in front of fail-safe I/O
        [InlineData("Array[0..\"ZZ_REAL\"] of Byte", -1)]                // not a whole number
        [InlineData("\"WithConstant\"", 4)]                               // a member of a data type: Array[0.."ZZ_MAX_B"] of Byte
        public void Array_bounds_from_user_constants_are_looked_up(string type, int bytes)
        {
            var reads = 0;
            var sizes = new TypeSizes(n => n == "WithConstant" ? Type(Member("a", "Array[0..\"ZZ_MAX_B\"] of Byte")) : null, () =>
            {
                reads++;
                return new System.Collections.Generic.Dictionary<string, string>
                {
                    ["ZZ_MAX_A"] = "7", ["ZZ_MAX_B"] = "16#3", ["ZZ_LOW"] = "-2", ["ZZ_TYPED"] = "Int#2", ["ZZ_REAL"] = "2.5",
                };
            });
            Assert.Equal(bytes, sizes.Bytes(type));
            Assert.Equal(bytes, sizes.Bytes(type));
            Assert.True(reads <= 1);                                       // the constants are read once
        }

        [Fact]
        public void A_tag_that_starts_inside_or_behind_all_fail_safe_IO_is_not_measured_and_every_answer_stays_the_same()
        {
            var ranges = new List<Safety.FRange> { new Safety.FRange { Area = 'I', Start = 100, Length = 6 }, new Safety.FRange { Area = 'I', Start = 40, Length = 4 }, new Safety.FRange { Area = 'Q', Start = 300, Length = 2 } };
            foreach (var size in new[] { -1, 1, 8, 70 })
                foreach (var area in new[] { "I", "Q" })
                    for (var start = 0; start < 320; start++)
                    {
                        var asked = 0;
                        var hit = Safety.Overlap(ranges, "%" + area + start + ".0", "\"ZZ_Udt\"", _ => { asked++; return size; }, out var unknown);
                        // worked out by hand from the ranges, byte by byte
                        var reach = ranges.Where(r => r.Area == area[0] && r.Start + r.Length > start && (size < 0 || r.Start < start + size)).ToList();
                        Assert.Equal(reach.Count > 0, hit != null);
                        if (hit != null) Assert.Contains(hit, reach);
                        var inside = ranges.Any(r => r.Area == area[0] && start >= r.Start && start < r.Start + r.Length);
                        Assert.Equal(size < 0 && reach.Count > 0 && !inside, unknown);
                        Assert.Equal(!inside && start < (area == "I" ? 106 : 302) ? 1 : 0, asked);      // inside a range or behind the last one: no export
                    }
        }
    }
}


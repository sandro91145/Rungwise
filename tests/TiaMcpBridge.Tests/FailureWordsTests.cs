using System;
#if NETFRAMEWORK
using TiaMcpBridge.App;
#endif
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Every kind of failed change found on the test VM, as the app shows it: reason first (bug 127).</summary>
    public class FailureWordsTests
    {
        const string Import = "Error when calling method 'Import' of type 'Siemens.Engineering.SW.Blocks.PlcBlockComposition'.\r\n\r\n";
        const string Source = "TIA Portal could not generate blocks from the source. Fix the source and call tia_write_source again. (Set keep_source=true to inspect it under " +
                              "'External source files' in TIA Portal.) TIA Portal: Error when calling method 'GenerateBlocksFromSource' of type " +
                              "'Siemens.Engineering.SW.ExternalSources.PlcExternalSource'.\r\n\r\nAn error occurred during code generation. External source files mcp_1 ";

        [Theory]
        [InlineData(Import + "Cannot create the 'SW.Blocks.FC' object with Simatic ML ID '0' at line number 4 at line position 4.\r\n\r\nError when calling method 'Create' of type " +
                    "'Siemens.Engineering.SW.Blocks.PlcBlockComposition'.\r\n\r\nZZ_LadFc_Test.Setpoint: The Openness import failed: The value cannot be changed.",
                    "ZZ_LadFc_Test.Setpoint: The value cannot be changed. (TIA Portal's own text: Error when")]
        [InlineData(Import + "The engineering version 'V21' in line 3, position 16 is not supported. 'ZZ_R' was not changed (checked after the failure).",
                    "The change was made for TIA Portal V21, and the TIA Portal that is open does not take that version. 'ZZ_R' was not changed (checked after the failure). (TIA Portal's")]
        [InlineData("Error when calling method 'Create' of type 'X'.\r\n\r\nThe current user needs the function right 'Open the project with read and write rights' to execute this operation.",
                    "The user logged on to this project in TIA Portal may not do this: the right 'Open the project with read and write rights' is missing. (")]
        [InlineData("Error when calling method 'Create' of type 'X'.\r\n\r\nAn attempt was made to create an object and initialize it with values that are not allowed.",
                    "TIA Portal does not allow one of the values, for example the name, a number or an address (it does not say which). (")]
        [InlineData("Error when calling method 'Import' of type 'X'.\r\n\r\nThe 'NoSuchAttribute' attribute at the 'SW.Tags.PlcTag' object at line number 1 at line position 170 with Simatic ML ID 1 is not supported.",
                    "The change gives a PlcTag the property 'NoSuchAttribute', which this TIA Portal does not know. (")]
        [InlineData(Import + "Missing ''Namespace'' identifier attribute from the '0' object at line number 3 at line position 4.",
                    "The change lacks the entry 'Namespace', which this TIA Portal needs for a block. (")]
        [InlineData("Error when calling method 'Import' of type 'X'.\r\n\r\nCannot import multilingual text with culture 'de-DE' at line number 52 at line position 16: the specified culture does not exist within the current project.",
                    "The change has texts in the language de-DE, which this project does not have. (")]
        [InlineData("TIA Portal refused this: the user logged on does not have the right 'R'. Or open the project as another user. TIA Portal: Error when calling method 'Create' of type 'X'.\r\n\r\nThe current user needs the function right 'R'.",
                    "The user logged on does not have the right 'R'. Or open the project as another user. (")]
        [InlineData("Error when calling method 'Delete' of type 'X'.\r\n\r\nSomething nobody has seen yet.", "Something nobody has seen yet. (TIA Portal's own text: Error when")]
        [InlineData(Source + "Generating block \"ZZ_U\"... Interface: Data type Undef is unknown.   1 errors, 0 warnings: Import of mcp_1 failed.", "The source has an error. 'ZZ_U': Data type Undef is unknown. (")]
        [InlineData(Source + "Generating block \"ZZ_T\"...  2 errors, 1 warnings: Import of mcp_1 failed.     Row 000002: The block \"ZZ_T\" will be created with the \"Optimized block access\" attribute." +
                    "   Row 000009: The entered address does not match the data type Timer.   Row 000010: The entered address does not match the data type Bool.",
                    "The source has 2 errors. The first: Line 9: The entered address does not match the data type Timer. (")]
        [InlineData(Source + "1 Errors, 0 Warning: Import of 'mcp_1' completed with errors.    Unexpected file end. 'ZZ_A', 'ZZ_B' were not changed (checked after the failure).",
                    "The source has an error. It ends too early (an END_... is missing). 'ZZ_A', 'ZZ_B' were not changed (checked after the failure). (")]
        [InlineData("TIA Portal could not generate blocks from the source. The members 'dt' are named like keywords. Fix the source and call tia_write_source again. TIA Portal: Error when calling method 'GenerateBlocksFromSource' of type 'X'.\r\n\r\nRow 000005: x",
                    "The members 'dt' are named like keywords. (")]
        public void The_reason_comes_first_and_TIA_Portals_text_last(string stored, string shown)
        {
            var text = FailureWords.ForPeople(stored);
            Assert.StartsWith(shown, text);
            Assert.EndsWith(")", text);
            Assert.DoesNotContain("\n", text);                                      // one line in the list
            Assert.Contains("Error when calling method", text);                     // still there for whoever needs it
        }

        [Theory]
        [InlineData("Nothing was deleted: 'ZZ_E' could not be backed up first.")]
        [InlineData("")]
        [InlineData(null)]
        public void The_bridges_own_words_stay(string text) => Assert.Equal(text, FailureWords.ForPeople(text));

#if NETFRAMEWORK
        [Fact]
        public void The_status_column_says_the_reason_at_its_start()
        {
            var item = new Staging.Item { Status = Staging.States.Failed, Result = Import + "The engineering version 'V21' in line 3, position 16 is not supported." };
            Assert.StartsWith("failed: The change was made for TIA Portal V21", AppForm.StatusText(item));
        }

        [Fact]
        public void With_no_TIA_Portal_running_no_version_is_named() => Assert.DoesNotContain(" V", AppForm.NoneRunning);
#endif
    }
}

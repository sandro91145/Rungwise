using System;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>A Windows user outside the Openness group (reviewer, 2026-12-07: a standard user).</summary>
    public class OpennessGroupTests
    {
        sealed class EngineeringSecurityException : Exception
        {
            public EngineeringSecurityException(string message) : base(message) { }
        }

        [Fact]
        public void Refused_access_names_the_group_when_the_user_is_not_in_it()
        {
            // Openness throws its security exception both for an unanswered prompt and for a user outside the group
            var e = new EngineeringSecurityException("Security error.");
            Assert.True(OpennessPrompt.IsTimeout(e));

            var outside = OpennessPrompt.TimeoutError(4711, e, inOpennessGroup: false).Message;
            Assert.Contains("TIA Portal (process 4711) refused access", outside);
            Assert.Contains("not in the 'Siemens TIA Openness' group", outside);
            Assert.Contains("ask your administrator", outside);
            Assert.DoesNotContain("Openness access' window", outside);

            foreach (var inGroup in new bool?[] { true, null })                   // in the group, or not known: the window, as before
                Assert.Contains("its 'Openness access' window", OpennessPrompt.TimeoutError(4711, e, inGroup).Message);
        }
    }
}

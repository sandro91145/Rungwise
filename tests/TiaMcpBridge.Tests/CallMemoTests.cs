using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class CallMemoTests
    {
        sealed class Thing
        {
            public string Name { get; set; }
            public object Find(string name) => null;
            public void Delete() { }
        }

        static class Portal
        {
            public static object GetProcesses() => new object[0];
        }

        [Fact]
        public void Lookups_are_remembered_within_a_call_until_something_may_change()
        {
            var thing = new Thing();
            CallMemo.Start();
            try
            {
                Assert.Equal(1, CallMemo.Get("k", () => 1));
                Assert.Equal(1, CallMemo.Get("k", () => 2));               // remembered

                Late.Call(thing, "Find", "x");                              // a read: still remembered
                Late.TryGet(thing, "Name");
                Late.CallStatic(typeof(Portal), "GetProcesses");            // asked on every use of the project (about 1 s on V20)
                Assert.Equal(1, CallMemo.Get("k", () => 3));

                Late.Call(thing, "Delete");                                 // any other method may change the project
                Assert.Equal(4, CallMemo.Get("k", () => 4));

                Late.Set(thing, "Name", "y");                               // so may setting a property
                Assert.Equal(5, CallMemo.Get("k", () => 5));
            }
            finally { CallMemo.Finish(); }

            Assert.Equal(6, CallMemo.Get("k", () => 6));                    // outside a call: always read
            Assert.Equal(7, CallMemo.Get("k", () => 7));
        }
    }
}

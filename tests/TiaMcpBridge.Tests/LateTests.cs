using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class LateTests
    {
        public sealed class Target
        {
            public string Name { get; set; } = "first";
            public string Pick(string s) => "string " + s;
            public string Pick(int i) => "int " + i;
            public string Pick(object o) => "object " + (o ?? "null");
            public T Make<T>() where T : new() => new T();
        }

        public sealed class Other
        {
            public string Name { get; set; } = "other";
        }

        [Fact]
        public void Remembered_lookups_choose_the_same_member_as_a_fresh_search()
        {
            // methods and properties are now looked up once per type and name (finding the PLCs took 9 s in the bridge, 3.3 s
            // typed): the overload still follows the arguments, every time
            var target = new Target();
            for (var round = 0; round < 2; round++)
            {
                Assert.Equal("string a", Late.Call(target, "Pick", "a"));
                Assert.Equal("int 3", Late.Call(target, "Pick", 3));
                Assert.Equal("object True", Late.Call(target, "Pick", true));
                Assert.Equal("first", Late.Str(target, "Name"));
                Assert.Equal("other", Late.Str(new Other(), "Name"));        // the same name on another type
                Assert.IsType<Other>(Late.CallGeneric(target, "Make", new[] { typeof(Other) }));
                Assert.IsType<Target>(Late.CallGeneric(target, "Make", new[] { typeof(Target) }));
            }
            Late.Set(target, "Name", "changed");
            Assert.Equal("changed", Late.Str(target, "Name"));
            Assert.Throws<LateBindingException>(() => Late.Call(target, "Missing"));
            Assert.Throws<LateBindingException>(() => Late.Call(target, "Missing"));
        }
    }
}

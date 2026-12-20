using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace TiaMcpBridge.Tia
{
    /// <summary>Thrown when a member does not exist in the loaded Openness version.</summary>
    internal sealed class LateBindingException : MissingMemberException
    {
        public LateBindingException(string message) : base(message) { }
    }

    /// <summary>
    /// Late-bound (reflection) access to the TIA Portal Openness API.
    ///
    /// The bridge is compiled WITHOUT any Siemens assembly. Siemens.Engineering.dll of the installed
    /// TIA Portal version is loaded at runtime, and every call goes through this class. That is what
    /// lets one executable work with V17, V18, V19, V20, V21 and later: the member names we use have
    /// been stable across those versions, and when one is missing we get a clear error instead of a
    /// crash at start-up.
    /// </summary>
    internal static class Late
    {
        const BindingFlags Instance = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        const BindingFlags Static = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;

        // ---------------------------------------------------------------- properties

        public static object Get(object target, string name)
        {
            if (target == null) throw new InvalidOperationException("TIA Portal gave no object to read '" + name + "' from.");
            var p = FindProperty(target.GetType(), name) ?? throw Missing(target.GetType(), name, "property");
            return Unwrap(() => p.GetValue(target, null));
        }

        /// <summary>Reads a property; returns null when the object is null, the property does not exist, or reading it fails.</summary>
        public static object TryGet(object target, string name)
        {
            if (target == null) return null;
            var p = FindProperty(target.GetType(), name);
            if (p == null) return null;
            try { return p.GetValue(target, null); }
            catch { return null; }
        }

        public static string Str(object target, string name) => TryGet(target, name)?.ToString();

        public static bool Has(object target, string name) => target != null && FindProperty(target.GetType(), name) != null;

        public static void Set(object target, string name, object value)
        {
            CallMemo.Forget();
            WhatChanged.PropertySet();
            if (target == null) throw new InvalidOperationException("TIA Portal gave no object to set '" + name + "' on.");
            var p = FindProperty(target.GetType(), name) ?? throw Missing(target.GetType(), name, "property");
            if (!TryConvert(value, p.PropertyType, out var converted, out _))
                throw new ArgumentException("Value '" + value + "' cannot be assigned to " + p.PropertyType.Name + " " + name + ".");
            Unwrap(() => { p.SetValue(target, converted, null); return null; });
        }

        // ---------------------------------------------------------------- methods

        public static object Call(object target, string name, params object[] args)
        {
            CallMemo.Calling(name);
            WhatChanged.Asked(name);
            if (target == null) throw new InvalidOperationException("TIA Portal gave no object to call '" + name + "' on.");
            return Invoke(target, target.GetType(), name, Type.EmptyTypes, args);
        }

        public static object CallGeneric(object target, string name, Type[] typeArgs, params object[] args)
        {
            CallMemo.Calling(name);
            WhatChanged.Asked(name);
            if (target == null) throw new InvalidOperationException("TIA Portal gave no object to call '" + name + "' on.");
            return Invoke(target, target.GetType(), name, typeArgs, args);
        }

        public static object CallStatic(Type type, string name, params object[] args)
        {
            CallMemo.Calling(name);
            WhatChanged.Asked(name);
            return Invoke(null, type, name, Type.EmptyTypes, args);
        }

        public static object Create(Type type, params object[] args) =>
            Unwrap(() => Activator.CreateInstance(type, args));

        /// <summary>
        /// Openness exposes services through the generic IEngineeringServiceProvider.GetService&lt;T&gt;().
        /// Returns null when the object does not offer the service (or the type does not exist in this version).
        /// </summary>
        public static object GetService(object target, string serviceTypeFullName)
        {
            if (target == null) return null;
            var serviceType = OpennessRuntime.FindType(serviceTypeFullName);
            if (serviceType == null) return null;
            try { return CallGeneric(target, "GetService", new[] { serviceType }); }
            catch (LateBindingException) { return null; }
        }

        /// <summary>Enumerates an Openness composition (or any IEnumerable). Null yields an empty list.</summary>
        public static List<object> Items(object composition)
        {
            if (composition == null) return new List<object>();
            if (composition is IEnumerable e && !(composition is string)) return e.Cast<object>().ToList();
            throw new InvalidOperationException(composition.GetType().Name + " is not enumerable.");
        }

        /// <summary>Calls composition.Find(name); returns null if Find is missing or throws.</summary>
        public static object TryFind(object composition, string name)
        {
            if (composition == null) return null;
            try { return Call(composition, "Find", name); }
            catch (LateBindingException) { return Items(composition).FirstOrDefault(x => string.Equals(Str(x, "Name"), name, StringComparison.Ordinal)); }
        }

        // ---------------------------------------------------------------- internals

        static IEnumerable<Type> Hierarchy(Type t)
        {
            for (var x = t; x != null; x = x.BaseType) yield return x;
            foreach (var i in t.GetInterfaces()) yield return i;
        }

        // Searching the type's members on every call cost seconds over the ~1000 device items of a big project (V20, 2026-12-07:
        // finding the PLCs took 9 s in the bridge, 3.3 s typed): what was found for a type and name is kept.
        static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, string), PropertyInfo> Properties =
            new System.Collections.Concurrent.ConcurrentDictionary<(Type, string), PropertyInfo>();
        static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, string, string, bool, string), MethodInfo> Methods =
            new System.Collections.Concurrent.ConcurrentDictionary<(Type, string, string, bool, string), MethodInfo>();

        static PropertyInfo FindProperty(Type type, string name)
        {
            return Properties.GetOrAdd((type, name), key => SearchProperty(key.Item1, key.Item2));
        }

        static PropertyInfo SearchProperty(Type type, string name)
        {
            foreach (var t in Hierarchy(type))
            {
                var p = t.GetProperties(Instance).FirstOrDefault(x => x.Name == name && x.GetIndexParameters().Length == 0);
                if (p != null) return p;
            }
            return null;
        }

        static object Invoke(object target, Type type, string name, Type[] typeArgs, object[] args)
        {
            args = args ?? new object[0];
            var key = (type, name, string.Join(",", typeArgs.Select(t => t.FullName)), target == null, string.Join(",", args.Select(a => a?.GetType().FullName ?? "null")));
            if (Methods.TryGetValue(key, out var known))
            {
                var ps = known.GetParameters();
                var converted = new object[args.Length];
                var ok = ps.Length == args.Length;
                for (var i = 0; i < args.Length && ok; i++) ok = TryConvert(args[i], ps[i].ParameterType, out converted[i], out _);
                if (ok) return Unwrap(() => known.Invoke(target, converted));
            }

            var types = target == null ? BaseTypes(type) : Hierarchy(type);
            var flags = target == null ? Static : Instance;

            MethodInfo best = null;
            object[] bestArgs = null;
            var bestCost = int.MaxValue;

            foreach (var t in types)
            {
                foreach (var m in t.GetMethods(flags))
                {
                    if (m.Name != name) continue;
                    var method = m;
                    if (typeArgs.Length > 0)
                    {
                        if (!m.IsGenericMethodDefinition || m.GetGenericArguments().Length != typeArgs.Length) continue;
                        try { method = m.MakeGenericMethod(typeArgs); }
                        catch (ArgumentException) { continue; } // generic constraint not satisfied
                    }
                    else if (m.IsGenericMethodDefinition) continue;

                    var ps = method.GetParameters();
                    if (ps.Length != args.Length) continue;

                    var converted = new object[args.Length];
                    var cost = 0;
                    var ok = true;
                    for (var i = 0; i < args.Length && ok; i++)
                    {
                        ok = TryConvert(args[i], ps[i].ParameterType, out converted[i], out var c);
                        cost += c;
                    }
                    if (ok && cost < bestCost)
                    {
                        best = method;
                        bestArgs = converted;
                        bestCost = cost;
                    }
                }
            }

            if (best == null) throw Missing(type, name, "method with " + args.Length + " argument(s)");
            Methods[key] = best;
            return Unwrap(() => best.Invoke(target, bestArgs));
        }

        static IEnumerable<Type> BaseTypes(Type t)
        {
            for (var x = t; x != null; x = x.BaseType) yield return x;
        }

        /// <summary>Converts a .NET value to an Openness parameter type: enums from strings, arrays to IEnumerable&lt;T&gt;, numeric widening.</summary>
        internal static bool TryConvert(object arg, Type to, out object result, out int cost)
        {
            result = arg;
            cost = 0;
            if (arg == null) return !to.IsValueType || Nullable.GetUnderlyingType(to) != null;
            if (to.IsInstanceOfType(arg)) return true;

            cost = 1;
            var target = Nullable.GetUnderlyingType(to) ?? to;

            if (target.IsEnum)
            {
                if (arg is string s)
                {
                    try { result = Enum.Parse(target, s, ignoreCase: true); return true; }
                    catch (ArgumentException) { return false; }
                }
                if (arg is int || arg is long || arg is short || arg is byte)
                {
                    result = Enum.ToObject(target, arg);
                    return true;
                }
                return false;
            }

            if ((target.IsPrimitive || target == typeof(decimal)) && arg is IConvertible && !(arg is string))
            {
                try { result = Convert.ChangeType(arg, target); return true; }
                catch { return false; }
            }

            var elementType = EnumerableElementType(target);
            if (elementType != null && arg is IEnumerable items && !(arg is string))
            {
                var list = items.Cast<object>().ToList();
                if (!list.All(x => x == null || elementType.IsInstanceOfType(x))) return false;

                var array = Array.CreateInstance(elementType, list.Count);
                for (var i = 0; i < list.Count; i++) array.SetValue(list[i], i);
                if (to.IsInstanceOfType(array)) { result = array; return true; }

                var typedList = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elementType));
                foreach (var x in list) typedList.Add(x);
                if (to.IsInstanceOfType(typedList)) { result = typedList; return true; }
            }

            return false;
        }

        static Type EnumerableElementType(Type t)
        {
            if (t.IsArray) return t.GetElementType();
            if (!t.IsGenericType) return null;
            var def = t.GetGenericTypeDefinition();
            if (def == typeof(IEnumerable<>) || def == typeof(IList<>) || def == typeof(ICollection<>) ||
                def == typeof(IReadOnlyList<>) || def == typeof(IReadOnlyCollection<>) || def == typeof(List<>))
                return t.GetGenericArguments()[0];
            return null;
        }

        /// <summary>Re-throws the real Openness exception instead of TargetInvocationException.</summary>
        static object Unwrap(Func<object> action)
        {
            try { return action(); }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw; // unreachable
            }
        }

        static LateBindingException Missing(Type type, string name, string what)
        {
            var version = OpennessRuntime.Loaded?.Label ?? "The loaded Openness API";
            return new LateBindingException(version + " does not offer something the bridge needs for this. Do this step in TIA Portal, and please report it " +
                                            "with the bridge's log (missing: " + what + " '" + name + "' of " + type.FullName + ").");
        }
    }
}

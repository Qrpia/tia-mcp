using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace StubAudit
{
    /// <summary>
    /// Checks that every public type and member declared in the compile-only stub exists in the real
    /// Siemens.Engineering.dll with the same namespace, name and signature.
    ///
    ///   StubAudit.exe &lt;stub Siemens.Engineering.dll&gt; &lt;real Siemens.Engineering.dll&gt;
    ///
    /// Exit code 0 = no mismatch, 1 = mismatches, 2 = usage / load error.
    /// The stub is loaded reflection-only (it has the same simple name as the real assembly).
    /// </summary>
    internal static class Program
    {
        // Helper types that exist only in the stub.
        private static readonly HashSet<string> StubOnly = new HashSet<string>
        {
            "Siemens.Engineering.Stub", "Siemens.Engineering.StubObject", "Siemens.Engineering.StubList`1",
        };

        private static int Main(string[] args)
        {
            if (args.Length != 2)
            {
                Console.Error.WriteLine("usage: StubAudit <stub Siemens.Engineering.dll> <real Siemens.Engineering.dll>");
                return 2;
            }
            var stubPath = Path.GetFullPath(args[0]);
            var realPath = Path.GetFullPath(args[1]);
            var realDir = Path.GetDirectoryName(realPath)!;

            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var file = Path.Combine(realDir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            AppDomain.CurrentDomain.ReflectionOnlyAssemblyResolve += (s, e) => Assembly.ReflectionOnlyLoad(e.Name);

            Assembly stub, real;
            try
            {
                stub = Assembly.ReflectionOnlyLoadFrom(stubPath);
                real = Assembly.LoadFrom(realPath);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("cannot load assemblies: " + ex.Message);
                return 2;
            }

            Console.WriteLine($"stub: {stubPath}");
            Console.WriteLine($"real: {realPath} ({real.GetName().Version})");

            var realTypes = LoadableTypes(real, out var loadErrors);
            if (loadErrors > 0)
                Console.WriteLine($"note: {loadErrors} type(s) of the real assembly could not be loaded and are ignored");
            var byName = new Dictionary<string, Type>();
            foreach (var t in realTypes)
                byName[Name(t)] = t;

            var problems = new List<string>();
            var checkedMembers = 0;
            foreach (var stubType in stub.GetExportedTypes().OrderBy(Name))
            {
                var typeName = Name(stubType);
                if (StubOnly.Contains(typeName))
                    continue;
                if (!byName.TryGetValue(typeName, out var realType))
                {
                    problems.Add($"MISSING TYPE   {typeName}");
                    continue;
                }

                if (stubType.IsEnum)
                {
                    var realNames = new HashSet<string>(Enum.GetNames(realType));
                    foreach (var field in stubType.GetFields(BindingFlags.Public | BindingFlags.Static))
                    {
                        checkedMembers++;
                        if (!realNames.Contains(field.Name))
                            problems.Add($"MISSING ENUM   {typeName}.{field.Name}");
                    }
                    continue;
                }

                const BindingFlags declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                var realMembers = AllMembers(realType);

                foreach (var p in stubType.GetProperties(declared))
                {
                    checkedMembers++;
                    var sig = $"{Name(p.PropertyType)} {p.Name}";
                    if (!realMembers.Properties.Contains(sig))
                        problems.Add($"MISSING PROP   {typeName}: {sig}" + Hint(realMembers.Properties, p.Name));
                }
                foreach (var ev in stubType.GetEvents(declared))
                {
                    checkedMembers++;
                    if (!realMembers.Events.Contains(ev.Name))
                        problems.Add($"MISSING EVENT  {typeName}: {ev.Name}");
                }
                foreach (var m in stubType.GetMethods(declared).Where(m => !m.IsSpecialName))
                {
                    checkedMembers++;
                    var sig = Sig(m);
                    if (!realMembers.Methods.Contains(sig))
                        problems.Add($"MISSING METHOD {typeName}: {sig}" + Hint(realMembers.Methods, m.Name + "("));
                }
                foreach (var c in stubType.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
                {
                    checkedMembers++;
                    var sig = "ctor(" + string.Join(", ", c.GetParameters().Select(x => Name(x.ParameterType))) + ")";
                    if (!realType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                            .Any(rc => "ctor(" + string.Join(", ", rc.GetParameters().Select(x => Name(x.ParameterType))) + ")" == sig))
                        problems.Add($"MISSING CTOR   {typeName}: {sig}");
                }
            }

            Console.WriteLine($"checked {checkedMembers} member(s)");
            if (problems.Count == 0)
            {
                Console.WriteLine("OK: every stub type and member exists in the real assembly.");
                return 0;
            }
            Console.WriteLine($"{problems.Count} MISMATCH(ES):");
            foreach (var p in problems)
                Console.WriteLine("  " + p);
            return 1;
        }

        private sealed class Members
        {
            public readonly HashSet<string> Properties = new HashSet<string>();
            public readonly HashSet<string> Methods = new HashSet<string>();
            public readonly HashSet<string> Events = new HashSet<string>();
        }

        /// <summary>Public members of a real type including base types and, for interfaces and explicit implementations, the interfaces.</summary>
        private static Members AllMembers(Type type)
        {
            var result = new Members();
            var types = new List<Type>();
            for (var t = type; t != null; t = t.BaseType)
                types.Add(t);
            try { types.AddRange(type.GetInterfaces()); } catch { /* ignore */ }

            foreach (var t in types)
            {
                const BindingFlags all = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                try
                {
                    foreach (var p in t.GetProperties(all)) result.Properties.Add($"{Name(p.PropertyType)} {p.Name}");
                    foreach (var m in t.GetMethods(all).Where(m => !m.IsSpecialName)) result.Methods.Add(Sig(m));
                    foreach (var e in t.GetEvents(all)) result.Events.Add(e.Name);
                }
                catch
                {
                    // a member type that cannot load: skip it
                }
            }
            return result;
        }

        private static string Hint(IEnumerable<string> available, string name)
        {
            var near = available.Where(a => a.IndexOf(" " + name, StringComparison.Ordinal) >= 0 || a.StartsWith(name, StringComparison.Ordinal)
                                            || a.Contains(" " + name.TrimEnd('('))).Take(3).ToList();
            return near.Count == 0 ? "" : "   (real has: " + string.Join(" | ", near) + ")";
        }

        private static string Sig(MethodInfo m)
        {
            var generic = m.IsGenericMethodDefinition ? "<" + string.Join(",", m.GetGenericArguments().Select(a => a.Name)) + ">" : "";
            return $"{Name(m.ReturnType)} {m.Name}{generic}(" + string.Join(", ", m.GetParameters().Select(p => Name(p.ParameterType))) + ")";
        }

        /// <summary>Namespace-qualified name without assembly details, generic arguments included.</summary>
        private static string Name(Type t)
        {
            if (t.IsGenericParameter)
                return t.Name;
            if (t.IsArray)
                return Name(t.GetElementType()!) + "[]";
            if (t.IsByRef)
                return Name(t.GetElementType()!) + "&";
            var name = (t.Namespace != null ? t.Namespace + "." : "") + NestedName(t);
            if (t.IsGenericType && !t.IsGenericTypeDefinition)
                name = name.Substring(0, name.IndexOf('`')) + "<" + string.Join(",", t.GetGenericArguments().Select(Name)) + ">";
            return name;
        }

        private static string NestedName(Type t) => t.DeclaringType != null ? NestedName(t.DeclaringType) + "+" + t.Name : t.Name;

        private static List<Type> LoadableTypes(Assembly assembly, out int errors)
        {
            errors = 0;
            try
            {
                return assembly.GetTypes().Where(t => t.IsPublic || t.IsNestedPublic).ToList();
            }
            catch (ReflectionTypeLoadException ex)
            {
                errors = ex.LoaderExceptions.Length;
                return ex.Types.Where(t => t != null && (t.IsPublic || t.IsNestedPublic)).Select(t => t!).ToList();
            }
        }
    }
}

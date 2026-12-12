using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;

namespace Sonsuzdongu.AIAgent.Sandbox
{
    /// <summary>
    /// Keeps the agent inside the Unity project. Paths: tools may only write under Assets/ and embedded
    /// packages. Code: C# the agent runs (execute_csharp) or writes (scripts) is compiled first and its IL
    /// is checked; it may not use files, the network, processes, reflection, native calls or the plugin's
    /// own settings. This is a best-effort guard against mistakes and prompt injection, not a security
    /// boundary against code the user installs themselves.
    /// </summary>
    #if AIAGENT_UNITY_6_7
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // editor state must survive entering Play mode
    #endif
    public static class SandboxPolicy
    {
        public static string ProjectRoot => Path.GetFullPath(Directory.GetCurrentDirectory()).TrimEnd(Path.DirectorySeparatorChar);

        static string OwnPackage => AgentPackage.AssetPath;

        static readonly string[] CodeExtensions =
        {
            ".cs", ".rsp", ".dll", ".so", ".dylib", ".bundle", ".a", ".jslib", ".jspre", ".asmdef", ".asmref",
            ".mm", ".m", ".java", ".kt", ".aar", ".jar", ".c", ".cpp", ".h", ".swift", ".py", ".sh", ".command", ".bat", ".ps1", ".exe", ".app",
        };

        /// <summary>A project-relative path the agent may write: under Assets/ or an embedded package other than this plugin.</summary>
        public static bool CheckWritablePath(string path, out string fullPath, out string error, bool allowCode = false)
        {
            fullPath = null;
            error = null;
            if (string.IsNullOrWhiteSpace(path)) { error = "no path given"; return false; }
            path = path.Replace('\\', '/').Trim();
            if (Path.IsPathRooted(path) || path.Split('/').Any(part => part == ".."))
            {
                error = "use a project-relative path without '..' (the agent can only write inside the project)";
                return false;
            }
            bool underAssets = path.StartsWith("Assets/");
            bool underPackage = path.StartsWith("Packages/") && path.Split('/').Length >= 3;
            if (!underAssets && !underPackage)
            {
                error = "the agent can only write under 'Assets/' (or an embedded package in 'Packages/')";
                return false;
            }
            if (underPackage)
            {
                var package = "Packages/" + path.Split('/')[1];
                if (package == OwnPackage) { error = "the AI Agent plugin's own files cannot be changed by the agent"; return false; }
                if (!Directory.Exists(package)) { error = "only packages embedded in the Packages folder can be edited"; return false; }
            }
            if (!allowCode && CodeExtensions.Contains(Path.GetExtension(path).ToLowerInvariant()))
            {
                error = "code files are written with write_file/edit_file, which check them first";
                return false;
            }

            var root = ProjectRoot;
            fullPath = Path.GetFullPath(Path.Combine(root, path));
            if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                error = "the path leaves the project folder";
                return false;
            }
            // A symbolic link inside the project could point anywhere.
            var current = root;
            foreach (var part in path.Split('/').Where(p => p.Length > 0))
            {
                current = Path.Combine(current, part);
                if (!File.Exists(current) && !Directory.Exists(current)) break;
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    error = $"'{part}' is a link to somewhere else; the sandbox does not follow links";
                    return false;
                }
            }
            return true;
        }

        /// <summary>A project-relative path inside the project (any folder) for reading.</summary>
        public static bool CheckReadablePath(string path, out string fullPath, out string error)
        {
            error = null;
            var root = ProjectRoot;
            fullPath = Path.GetFullPath(Path.Combine(root, (path ?? "").Replace('\\', '/')));
            if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                error = "the path must be inside the Unity project";
                return false;
            }
            return true;
        }

        // ── Code checks ─────────────────────────────────────────────────────────────────

        // Namespaces from the base class library that are allowed (exact match), plus a few single types.
        static readonly HashSet<string> AllowedSystemNamespaces = new HashSet<string>
        {
            "System", "System.Collections", "System.Collections.Generic", "System.Collections.ObjectModel",
            "System.Collections.Concurrent", "System.Collections.Specialized", "System.Linq", "System.Text",
            "System.Text.RegularExpressions", "System.Globalization", "System.Threading", "System.Threading.Tasks",
            "System.Numerics", "System.Runtime.CompilerServices", "System.ComponentModel", "System.Buffers",
            "System.Diagnostics.CodeAnalysis",
        };

        static readonly HashSet<string> AllowedSystemTypes = new HashSet<string>
        {
            "System.IO.Path", "System.Diagnostics.Stopwatch", "System.Diagnostics.Debug", "System.Diagnostics.Debugger",
            "System.Diagnostics.StackTrace", "System.Diagnostics.StackFrame", "System.Diagnostics.ConditionalAttribute",
            "System.Diagnostics.DebuggerHiddenAttribute", "System.Diagnostics.DebuggerStepThroughAttribute",
            "System.Diagnostics.DebuggerBrowsableAttribute", "System.Diagnostics.DebuggerDisplayAttribute",
            "System.Diagnostics.DebuggerNonUserCodeAttribute",
        };

        static readonly HashSet<string> DeniedTypes = new HashSet<string>
        {
            "System.Environment", "System.AppDomain", "System.Activator", "System.Runtime.CompilerServices.Unsafe",
            "UnityEditor.FileUtil", "UnityEditor.BuildPipeline", "UnityEditor.EditorPrefs", "UnityEngine.PlayerPrefs",
            "UnityEngine.ScreenCapture", "UnityEditor.Unsupported", "UnityEditor.MenuCommand",
            "UnityEditor.ProjectWindowUtil", "UnityEditor.ScriptableSingleton`1", "UnityEditor.FilePathAttribute",
            "UnityEngine.Profiling.Profiler", "UnityEngine.Caching", "UnityEngine.Cache", "UnityEngine.AssetBundle",
        };

        static readonly string[] DeniedNamespacePrefixes =
        {
            "UnityEngine.Networking", "UnityEngine.Windows", "UnityEngine.WSA", "UnityEditorInternal",
            "UnityEditor.PackageManager", "UnityEditor.Build", "UnityEditor.Networking", "Unity.CodeEditor",
            "Unity.Pipeline", "GLTFast.Export", "Sonsuzdongu.AIAgent", "Unity.Profiling.Memory", "UnityEngine.Profiling.Memory",
            "UnityEditor.Profiling", "UnityEditor.VersionControl", "UnityEditor.Android", "UnityEditor.iOS", "UnityEditor.OSXStandalone",
        };

        static readonly HashSet<string> DeniedMethods = new HashSet<string>
        {
            "System.Type.GetType", "System.Type.InvokeMember", "System.Type.GetTypeFromProgID", "System.Type.GetTypeFromCLSID",
            "System.Delegate.DynamicInvoke", "System.Delegate.CreateDelegate",
            "UnityEngine.Application.OpenURL", "UnityEngine.Application.Quit",
            "UnityEditor.EditorApplication.ExecuteMenuItem", "UnityEditor.EditorApplication.Exit", "UnityEditor.EditorApplication.OpenProject",
            "UnityEditor.EditorUtility.OpenWithDefaultApp", "UnityEditor.EditorUtility.RevealInFinder",
            "UnityEditor.AssetDatabase.ExportPackage", "UnityEditor.AssetDatabase.ImportPackage",
            "UnityEditor.EditorGUIUtility.systemCopyBuffer",
        };

        static bool IsDeniedNamespace(string ns)
        {
            if (ns.StartsWith("Sonsuzdongu.AIAgent.Sandbox")) return false;
            return DeniedNamespacePrefixes.Any(p => ns == p || ns.StartsWith(p + "."));
        }

        static bool IsScriptAssembly(Assembly assembly)
        {
            try
            {
                var location = UnityCompat.PathOf(assembly);
                return string.IsNullOrEmpty(location)
                       || location.Replace('\\', '/').Contains("/Library/ScriptAssemblies/");
            }
            catch (NotSupportedException) { return true; }
        }

        /// <summary>Why a type may not be used, or null.</summary>
        public static string CheckType(Type type, Assembly checkedAssembly)
        {
            if (type == null) return null;
            if (type.IsArray || type.IsByRef || type.IsPointer) return CheckType(type.GetElementType(), checkedAssembly);
            if (type.IsGenericParameter) return null;
            if (type.IsGenericType && !type.IsGenericTypeDefinition)
            {
                foreach (var argument in type.GetGenericArguments())
                {
                    var why = CheckType(argument, checkedAssembly);
                    if (why != null) return why;
                }
                type = type.GetGenericTypeDefinition();
            }
            if (type.Assembly == checkedAssembly) return null;

            var outer = type;
            while (outer.DeclaringType != null) outer = outer.DeclaringType;
            var ns = outer.Namespace ?? "";
            var name = outer.FullName ?? outer.Name;

            if (DeniedTypes.Contains(name)) return name;
            if (ns.StartsWith("System") || ns.StartsWith("Microsoft") || ns.StartsWith("Mono"))
                return AllowedSystemNamespaces.Contains(ns) || AllowedSystemTypes.Contains(name) ? null : name;
            if (IsDeniedNamespace(ns)) return name;
            if (ns.StartsWith("UnityEngine") || ns.StartsWith("UnityEditor") || ns.StartsWith("Unity.") || ns.StartsWith("TMPro"))
                return null;
            if (ns.StartsWith("Newtonsoft.Json.Linq")) return null;
            // The project's own scripts and source packages are allowed; other precompiled libraries are not.
            return IsScriptAssembly(type.Assembly) ? null : $"{name} (from {type.Assembly.GetName().Name})";
        }

        static string CheckMember(MemberInfo member, Assembly checkedAssembly)
        {
            if (member is Type t) return CheckType(t, checkedAssembly);
            var declaring = member.DeclaringType;
            var why = CheckType(declaring, checkedAssembly);
            if (why != null) return why;
            if (declaring != null && declaring.Assembly != checkedAssembly)
            {
                var full = $"{declaring.FullName}.{member.Name.Replace("get_", "").Replace("set_", "")}";
                if (DeniedMethods.Contains(full)) return full;
                if (declaring.FullName == "UnityEditor.SceneManagement.EditorSceneManager" && member.Name.StartsWith("Save")
                    && member is MethodBase save && save.GetParameters().Any(p => p.ParameterType == typeof(string)))
                    return "EditorSceneManager save with a path (use manage_scene)";
            }
            if (member is MethodInfo method && method.IsGenericMethod)
                foreach (var argument in method.GetGenericArguments())
                {
                    why = CheckType(argument, checkedAssembly);
                    if (why != null) return why;
                }
            return null;
        }

        static Dictionary<short, OpCode> opcodes;

        static Dictionary<short, OpCode> OpCodeTable()
        {
            if (opcodes != null) return opcodes;
            opcodes = new Dictionary<short, OpCode>();
            foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
                if (field.GetValue(null) is OpCode code) opcodes[code.Value] = code;
            return opcodes;
        }

        /// <summary>Lists what a compiled snippet or script uses that the sandbox does not allow.</summary>
        public static List<string> CheckAssembly(Assembly assembly)
        {
            var problems = new HashSet<string>();
            var table = OpCodeTable();
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); problems.Add("types that do not load"); }

            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var type in types)
            {
                var why = CheckType(type.BaseType, assembly);
                if (why != null) problems.Add(why);
                foreach (var face in type.GetInterfaces())
                    if ((why = CheckType(face, assembly)) != null) problems.Add(why);

                var methods = type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all));
                foreach (var method in methods)
                {
                    if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0) problems.Add($"native call ({method.Name})");
                    if (method.CustomAttributes.Any(a => a.AttributeType.Name == "ModuleInitializerAttribute")) problems.Add("module initializer");
                    MethodBody body;
                    try { body = method.GetMethodBody(); }
                    catch (Exception) { continue; }
                    if (body == null) continue;
                    foreach (var local in body.LocalVariables)
                        if ((why = CheckType(local.LocalType, assembly)) != null) problems.Add(why);
                    ScanIL(method, body.GetILAsByteArray(), table, assembly, problems);
                }
            }
            return problems.OrderBy(p => p).ToList();
        }

        static void ScanIL(MethodBase method, byte[] il, Dictionary<short, OpCode> table, Assembly assembly, HashSet<string> problems)
        {
            var typeArgs = method.DeclaringType != null && method.DeclaringType.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
            var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
            int i = 0;
            while (i < il.Length)
            {
                short value = il[i++];
                if (value == 0xFE && i < il.Length) value = unchecked((short)(0xFE00 | il[i++]));
                if (!table.TryGetValue(value, out var op)) { problems.Add("unreadable code"); return; }
                switch (op.OperandType)
                {
                    case OperandType.InlineMethod:
                    case OperandType.InlineField:
                    case OperandType.InlineType:
                    case OperandType.InlineTok:
                    {
                        int token = BitConverter.ToInt32(il, i);
                        i += 4;
                        try
                        {
                            var member = method.Module.ResolveMember(token, typeArgs, methodArgs);
                            var why = CheckMember(member, assembly);
                            if (why != null) problems.Add(why);
                        }
                        catch (Exception)
                        {
                            problems.Add("a reference that cannot be resolved");
                        }
                        break;
                    }
                    case OperandType.InlineSwitch:
                        int count = BitConverter.ToInt32(il, i);
                        i += 4 + 4 * count;
                        break;
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar: i += 1; break;
                    case OperandType.InlineVar: i += 2; break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR: i += 8; break;
                    default: i += 4; break; // InlineI, InlineBrTarget, InlineString, InlineSig, ShortInlineR
                }
            }
        }

        static readonly Regex Directive = new Regex(@"^\s*#\s*(if|elif)\b(.*)$", RegexOptions.Multiline);
        static readonly Regex Symbol = new Regex(@"[A-Za-z_][A-Za-z0-9_]*");

        /// <summary>
        /// Code under a #if symbol that is not defined in the editor would escape the check, so scripts may only
        /// test symbols that are defined now or platform symbols (code that does not run in this editor).
        /// </summary>
        public static string CheckDirectives(string source, IEnumerable<string> defines)
        {
            var known = new HashSet<string>(defines) { "true", "false" };
            foreach (Match match in Directive.Matches(source))
                foreach (Match symbol in Symbol.Matches(match.Groups[2].Value))
                {
                    var name = symbol.Value;
                    if (known.Contains(name) || name.StartsWith("UNITY_") || name.StartsWith("PLATFORM_")
                        || name.StartsWith("ENABLE_") || name == "DEVELOPMENT_BUILD" || name == "DEBUG") continue;
                    return $"#if {name}: the sandbox only checks code for symbols defined in this editor";
                }
            return null;
        }
    }

    /// <summary>
    /// File access for C# the agent runs while the sandbox is on: only inside the project, and writes only
    /// under Assets/ (scripts and other code go through write_file). Call AssetDatabase.Refresh() after writing.
    /// </summary>
    public static class AgentFiles
    {
        static string Readable(string path)
        {
            if (!SandboxPolicy.CheckReadablePath(path, out var full, out var error)) throw new UnauthorizedAccessException(error);
            return full;
        }

        static string Writable(string path)
        {
            if (!SandboxPolicy.CheckWritablePath(path, out var full, out var error)) throw new UnauthorizedAccessException(error);
            return full;
        }

        public static bool Exists(string path) => SandboxPolicy.CheckReadablePath(path, out var full, out _) && (File.Exists(full) || Directory.Exists(full));
        public static string ReadAllText(string path) => File.ReadAllText(Readable(path));
        public static byte[] ReadAllBytes(string path) => File.ReadAllBytes(Readable(path));
        public static string[] ReadAllLines(string path) => File.ReadAllLines(Readable(path));

        public static void WriteAllText(string path, string text)
        {
            var full = Writable(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, text);
        }

        public static void WriteAllBytes(string path, byte[] bytes)
        {
            var full = Writable(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllBytes(full, bytes);
        }

        public static void CreateDirectory(string path) =>
            Directory.CreateDirectory(Path.GetDirectoryName(Writable(path.TrimEnd('/') + "/.keep")));

        public static void Delete(string path)
        {
            var full = Writable(path);
            if (File.Exists(full)) File.Delete(full);
        }

        /// <summary>Project-relative paths of files in a project folder.</summary>
        public static string[] GetFiles(string folder, string pattern = "*", bool recursive = false)
        {
            var full = Readable(folder);
            var root = SandboxPolicy.ProjectRoot + Path.DirectorySeparatorChar;
            return Directory.GetFiles(full, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .Select(f => f.Substring(root.Length).Replace('\\', '/')).ToArray();
        }
    }
}

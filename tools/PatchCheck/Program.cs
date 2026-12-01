// Offline Harmony patch check for RepoXR.
//
// Loads RepoXR.dll next to an installed game's assemblies and, for every [RepoXRPatch] class:
//   - resolves each patch target (type, method, overload, getter/setter, enumerator) in the game,
//   - checks prefix/postfix/finalizer injected parameters (__instance, __result, ___fields, argument names),
//   - runs every transpiler on the game's real IL, and flags ones that throw or change nothing.
// Nothing is detoured and no game code runs.
//
// Usage: PatchCheck <RepoXR.dll> <game dir> [report.md] [extra assembly dirs...]

using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using HarmonyLib;

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: PatchCheck <RepoXR.dll> <game dir> [report.md]");
    return 2;
}

var modPath = Path.GetFullPath(args[0]);
var gameDir = Path.GetFullPath(args[1]);
var managed = Path.Combine(gameDir, "REPO_Data", "Managed");
var gameVersion = ReadGameVersion(gameDir);

// Game assemblies first, so RepoXR binds to the installed game, never to NuGet reference copies
var searchDirs = new List<string> { managed, Path.GetDirectoryName(modPath)! };
searchDirs.AddRange(args.Skip(3).Select(Path.GetFullPath));
var nugetIndex = IndexNuGet();

AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    foreach (var dir in searchDirs)
    {
        var path = Path.Combine(dir, name.Name + ".dll");
        if (File.Exists(path))
            return ctx.LoadFromAssemblyPath(path);
    }

    return nugetIndex.TryGetValue(name.Name!, out var nuget) ? ctx.LoadFromAssemblyPath(nuget) : null;
};

var mod = AssemblyLoadContext.Default.LoadFromAssemblyPath(modPath);
var results = new List<Result>();

Type[] types;
try
{
    types = mod.GetTypes();
}
catch (ReflectionTypeLoadException e)
{
    types = e.Types.Where(t => t != null).ToArray()!;
    foreach (var msg in e.LoaderExceptions.Select(x => x?.Message).Distinct())
        results.Add(new Result(Status.Gone, "(type load)", "-", "-", msg ?? "unknown"));
}

foreach (var type in types.OrderBy(t => t.FullName))
{
    CustomAttributeData? marker;
    try
    {
        marker = type.GetCustomAttributesData().FirstOrDefault(a => a.AttributeType.Name == "RepoXRPatchAttribute");
    }
    catch (Exception e)
    {
        results.Add(new Result(Status.Gone, type.Name, "-", "-", Inner(e).Message));
        continue;
    }

    if (marker == null)
        continue;

    var dependency = marker.ConstructorArguments.Count > 1 ? marker.ConstructorArguments[1].Value as string : null;
    CheckClass(type, dependency);
}

var report = Render(results, gameVersion, modPath);
Console.WriteLine(report);
if (args.Length > 2)
    File.WriteAllText(args[2], report);

return results.Any(r => r.Status is Status.Gone or Status.Broken) ? 1 : 0;

void CheckClass(Type type, string? dependency)
{
    HarmonyMethod classInfo;
    try
    {
        classInfo = HarmonyMethod.Merge(HarmonyMethodExtensions.GetFromType(type));
    }
    catch (Exception e)
    {
        results.Add(new Result(Status.Gone, type.Name, "-", "-", Inner(e).Message));
        return;
    }

    var methods = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
    var targetMethod = methods.FirstOrDefault(m => m.Name == "TargetMethod");

    foreach (var method in methods)
    {
        var kind = PatchKind(method);
        if (kind == null)
            continue;

        var name = $"{type.Name}.{method.Name}";
        MethodBase? original;
        string target;
        try
        {
            if (targetMethod != null)
            {
                original = (MethodBase?)targetMethod.Invoke(null, null);
                target = original == null ? "TargetMethod()" : Describe(original);
            }
            else
            {
                var info = classInfo.Merge(HarmonyMethod.Merge(HarmonyMethodExtensions.GetFromMethod(method)));
                target = Describe(info);
                original = Resolve(info);
            }
        }
        catch (Exception e)
        {
            Add(Status.Gone, name, kind, "?", Inner(e).Message);
            continue;
        }

        if (original == null)
        {
            Add(Status.Gone, name, kind, target, "target method not found");
            continue;
        }

        try
        {
            if (kind == "Transpiler")
                CheckTranspiler(name, method, original, target);
            else
                CheckInjections(name, kind, method, original, target);
        }
        catch (Exception e)
        {
            // Transpiler touched a Unity native call (e.g. Debug.isDebugBuild) that only exists inside the player
            var status = Inner(e).Message.StartsWith("ECall methods") ? Status.Unverified : Status.Broken;
            Add(status, name, kind, target, status == Status.Unverified ? "needs game runtime: " + Inner(e).Message : Inner(e).Message);
        }
    }

    void Add(Status status, string name, string kind, string target, string detail)
    {
        // Compat patches for other mods are expected to miss when that mod isn't installed
        if (dependency != null && status is Status.Gone or Status.Broken)
            status = Status.Skipped;
        results.Add(new Result(status, name, kind, target, dependency != null ? $"[needs {dependency}] {detail}" : detail));
    }

    void CheckInjections(string name, string kind, MethodInfo patch, MethodBase original, string target)
    {
        var problems = new List<string>();
        var originalParams = original.GetParameters();
        var returnsVoid = original is not MethodInfo mi || mi.ReturnType == typeof(void);

        foreach (var p in patch.GetParameters())
        {
            var pName = p.Name ?? "";
            var argAttr = p.GetCustomAttribute<HarmonyArgument>();

            if (argAttr != null)
            {
                if (argAttr.OriginalName != null && originalParams.All(o => o.Name != argAttr.OriginalName))
                    problems.Add($"argument '{argAttr.OriginalName}' not in target");
                if (argAttr.Index >= originalParams.Length)
                    problems.Add($"argument index {argAttr.Index} out of range");
                continue;
            }

            switch (pName)
            {
                case "__instance":
                    if (original.IsStatic) problems.Add("__instance on static target");
                    break;
                case "__result":
                    if (returnsVoid) problems.Add("__result on void target");
                    break;
                case "__state" or "__args" or "__originalMethod" or "__runOriginal" or "__exception":
                    break;
                default:
                    if (pName.StartsWith("___"))
                    {
                        if (AccessTools.Field(original.DeclaringType, pName[3..]) == null)
                            problems.Add($"field '{pName[3..]}' not on {original.DeclaringType?.Name}");
                    }
                    else if (pName.StartsWith("__") && int.TryParse(pName[2..], out var index))
                    {
                        if (index >= originalParams.Length) problems.Add($"{pName} out of range");
                    }
                    else if (originalParams.All(o => o.Name != pName))
                    {
                        problems.Add($"parameter '{pName}' not in target");
                    }
                    break;
            }
        }

        Add(problems.Count == 0 ? Status.Ok : Status.Broken, name, kind, target, string.Join("; ", problems));
    }

    void CheckTranspiler(string name, MethodInfo patch, MethodBase original, string target)
    {
        var before = PatchProcessor.GetOriginalInstructions(original, out var generator);
        var input = before.Select(c => c.Clone()).ToList();

        var callArgs = patch.GetParameters().Select(p => p.ParameterType switch
        {
            var t when t.IsAssignableFrom(typeof(List<CodeInstruction>)) => (object)input,
            var t when t == typeof(System.Reflection.Emit.ILGenerator) => generator,
            var t when t == typeof(MethodBase) => original,
            var t => throw new NotSupportedException($"transpiler parameter type {t.Name}")
        }).ToArray();

        // Materialize: most transpilers are lazy iterators and only fail while being enumerated
        var after = ((IEnumerable<CodeInstruction>)patch.Invoke(null, callArgs)!).ToList();

        var same = after.Count == before.Count &&
                   after.Zip(before).All(x => x.First.opcode == x.Second.opcode && Equals(x.First.operand, x.Second.operand));

        Add(same ? Status.NoEffect : Status.Ok, name, "Transpiler", target, same ? "output identical to original IL" : $"{before.Count} -> {after.Count} instructions");
    }
}

static MethodBase? Resolve(HarmonyMethod info)
{
    var type = info.declaringType ?? throw new InvalidOperationException("no declaring type");
    var args = info.argumentTypes;

    return info.methodType switch
    {
        MethodType.Getter => AccessTools.DeclaredPropertyGetter(type, info.methodName) ?? AccessTools.PropertyGetter(type, info.methodName),
        MethodType.Setter => AccessTools.DeclaredPropertySetter(type, info.methodName) ?? AccessTools.PropertySetter(type, info.methodName),
        MethodType.Constructor => AccessTools.DeclaredConstructor(type, args),
        MethodType.StaticConstructor => type.TypeInitializer,
        MethodType.Enumerator => AccessTools.Method(type, info.methodName, args) is { } m ? AccessTools.EnumeratorMoveNext(m) : null,
        _ => AccessTools.DeclaredMethod(type, info.methodName, args) ?? AccessTools.Method(type, info.methodName, args)
    };
}

static string? PatchKind(MethodInfo m)
{
    foreach (var a in m.GetCustomAttributesData())
        switch (a.AttributeType.Name)
        {
            case nameof(HarmonyPrefix): return "Prefix";
            case nameof(HarmonyPostfix): return "Postfix";
            case nameof(HarmonyTranspiler): return "Transpiler";
            case nameof(HarmonyFinalizer): return "Finalizer";
        }

    return m.Name is "Prefix" or "Postfix" or "Transpiler" or "Finalizer" ? m.Name : null;
}

static string Describe(object target) => target switch
{
    HarmonyMethod h => $"{h.declaringType?.Name}.{h.methodName ?? ".ctor"}" +
                       (h.methodType is null or MethodType.Normal ? "" : $" [{h.methodType}]") +
                       (h.argumentTypes is { } a ? $"({string.Join(", ", a.Select(t => t.Name))})" : ""),
    MethodBase m => $"{m.DeclaringType?.Name}.{m.Name}",
    _ => target.ToString() ?? "?"
};

static Exception Inner(Exception e) => e is TargetInvocationException { InnerException: { } i } ? Inner(i) : e;

static string ReadGameVersion(string gameDir)
{
    // The game logs its version on start; good enough to label the report
    var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "semiwork", "Repo", "Player.log");
    try
    {
        return File.ReadLines(log).FirstOrDefault(l => l.StartsWith("VERSION: "))?[9..] ?? "unknown";
    }
    catch (IOException)
    {
        return "unknown";
    }
}

static Dictionary<string, string> IndexNuGet()
{
    // shortcut: picks the newest version of each package by folder name order, fine for reference-only deps
    var root = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ??
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
    var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (!Directory.Exists(root))
        return index;

    foreach (var dll in Directory.EnumerateFiles(root, "*.dll", SearchOption.AllDirectories)
                 .Where(p => p.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}"))
                 .Order())
        index[Path.GetFileNameWithoutExtension(dll)] = dll;

    return index;
}

static string Render(List<Result> results, string gameVersion, string modPath)
{
    var sb = new StringBuilder();
    sb.AppendLine("# RepoXR patch check");
    sb.AppendLine();
    sb.AppendLine($"- Mod: `{Path.GetFileName(modPath)}` {FileVersion(modPath)}");
    sb.AppendLine($"- Game: R.E.P.O. {gameVersion}");
    sb.AppendLine($"- Generated by `tools/PatchCheck` on {DateTime.Now:yyyy-MM-dd}");
    sb.AppendLine();
    sb.AppendLine("| Status | Count |");
    sb.AppendLine("|---|---|");
    foreach (var g in results.GroupBy(r => r.Status).OrderBy(g => g.Key))
        sb.AppendLine($"| {g.Key} | {g.Count()} |");
    sb.AppendLine();
    sb.AppendLine("| Status | Patch | Kind | Target | Detail |");
    sb.AppendLine("|---|---|---|---|---|");
    foreach (var r in results.OrderBy(r => r.Status).ThenBy(r => r.Patch))
        sb.AppendLine($"| {r.Status} | `{r.Patch}` | {r.Kind} | `{r.Target}` | {r.Detail.Replace("|", "\\|")} |");
    return sb.ToString();
}

static string FileVersion(string path) => System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion ?? "";

enum Status { Gone, Broken, NoEffect, Unverified, Skipped, Ok }

record Result(Status Status, string Patch, string Kind, string Target, string Detail);

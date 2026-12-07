using Mono.Cecil;

// Usage: WrapCheck <gameDir> <NalulunaUtils.dll>
// For each public wrapper type in NalulunaUtils.Compatibility, find the game type with the same name and list
// wrapper members (properties/methods, readable names only) that have no same-named member on the game type.
var gameDir = args[0];
var dirs = new[] { "Beat Saber_Data/Managed", "Libs", "Plugins" }.Select(d => Path.Combine(gameDir, d)).ToArray();
var resolver = new DefaultAssemblyResolver();
foreach (var d in dirs) resolver.AddSearchDirectory(d);
var game = dirs.Take(1).SelectMany(d => Directory.GetFiles(d, "*.dll"))
    .Select(f => { try { return ModuleDefinition.ReadModule(f, new ReaderParameters { AssemblyResolver = resolver }); } catch { return null; } })
    .Where(m => m != null).SelectMany(m => m.GetTypes()).Where(t => t.IsPublic || t.IsNestedPublic)
    .GroupBy(t => t.FullName.Replace('/', '+')).ToDictionary(g => g.Key, g => g.First());
var nu = ModuleDefinition.ReadModule(args[1], new ReaderParameters { AssemblyResolver = resolver });

static bool Readable(string n) => n.Length < 40 && !n.Contains('$') && !n.StartsWith("<") && n.Any(char.IsLower);
static IEnumerable<TypeDefinition> Chain(TypeDefinition t) { for (; t != null; ) { yield return t; try { t = t.BaseType?.Resolve(); } catch { t = null; } } }

foreach (var w in nu.GetTypes().Where(t => t.Namespace == "NalulunaUtils.Compatibility" || t.FullName.StartsWith("NalulunaUtils.Compatibility.")))
{
    var gameName = w.FullName.Replace("NalulunaUtils.Compatibility.", "").Replace('/', '+');
    if (!game.TryGetValue(gameName, out var g)) { Console.WriteLine($"### {w.FullName}: no game type '{gameName}'"); continue; }
    var gameMembers = new HashSet<string>(Chain(g).SelectMany(t =>
        t.Fields.Select(f => f.Name).Concat(t.Properties.Select(p => p.Name)).Concat(t.Methods.Select(m => m.Name)).Concat(t.Events.Select(e => e.Name))));
    var missing = w.Properties.Select(p => p.Name)
        .Concat(w.Methods.Where(m => m.IsPublic && !m.IsSpecialName && !m.IsConstructor).Select(m => m.Name))
        .Where(Readable).Distinct()
        .Where(n => !gameMembers.Contains(n) && !gameMembers.Contains("_" + n) && !gameMembers.Contains("get_" + n))
        .Except(new[] { "SetObject", "TryResolve", "Create", "IsValid", "SerializedName", "Equals", "GetHashCode", "ToString", "obj" })
        .ToList();
    if (missing.Count > 0) Console.WriteLine($"### {w.FullName} -> {g.FullName}: {string.Join(", ", missing)}");
}

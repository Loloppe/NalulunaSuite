using Mono.Cecil;

// Usage: Dump <gameDir> <typeFullName>...   (nested types use '/', e.g. Foo/Bar)
// Finds each type in Managed/Libs/Plugins of gameDir and prints its fields, properties, events and methods.
var gameDir = args[0];
var dirs = new[] { "Beat Saber_Data/Managed", "Libs", "Plugins" }.Select(d => Path.Combine(gameDir, d)).Where(Directory.Exists).ToArray();
var resolver = new DefaultAssemblyResolver();
foreach (var d in dirs) resolver.AddSearchDirectory(d);
var modules = dirs.SelectMany(d => Directory.GetFiles(d, "*.dll"))
    .Select(f => { try { return ModuleDefinition.ReadModule(f, new ReaderParameters { AssemblyResolver = resolver }); } catch { return null; } })
    .Where(m => m != null).ToList();

if (args[1] == "--fields-of-type") { FieldSearch.Run(modules.Where(m => m.FileName.Replace("\\", "/").Contains("/Managed/")), args.Skip(2).ToArray()); return; }
foreach (var name in args.Skip(1))
{
    var hits = modules.SelectMany(m => m.GetTypes().Where(t => t.FullName == name || t.Name == name).Select(t => (m, t))).ToList();
    if (hits.Count == 0) { Console.WriteLine($"### {name}: NOT FOUND"); continue; }
    foreach (var (m, t) in hits)
    {
        Console.WriteLine($"### {t.FullName} [{m.Assembly.Name.Name}] : {t.BaseType?.FullName}");
        foreach (var f in t.Fields) Console.WriteLine($"  F {(f.IsStatic ? "static " : "")}{f.FieldType.FullName} {f.Name}");
        foreach (var p in t.Properties) Console.WriteLine($"  P {p.PropertyType.FullName} {p.Name}");
        foreach (var e in t.Events) Console.WriteLine($"  E {e.EventType.FullName} {e.Name}");
        foreach (var me in t.Methods.Where(x => !x.IsGetter && !x.IsSetter && !x.IsAddOn && !x.IsRemoveOn))
            Console.WriteLine($"  M {(me.IsStatic ? "static " : "")}{me.ReturnType.FullName} {me.Name}({string.Join(", ", me.Parameters.Select(p => p.ParameterType.FullName))})");
    }
}

using Mono.Cecil;

// Usage: RefCheck <gameDir> <dll>...
// Resolves every type/member reference in each dll against the assemblies in gameDir and lists unresolved ones.
var gameDir = args[0];
var resolver = new DefaultAssemblyResolver();
foreach (var d in new[] { "Beat Saber_Data/Managed", "Libs", "Plugins", Environment.GetEnvironmentVariable("EXTRA_DIR") ?? "Libs" })
    resolver.AddSearchDirectory(Path.Combine(gameDir, d));

foreach (var dll in args.Skip(1))
{
    Console.WriteLine($"=== {Path.GetFileName(dll)}");
    var module = ModuleDefinition.ReadModule(dll, new ReaderParameters { AssemblyResolver = resolver });

    foreach (var asmRef in module.AssemblyReferences)
    {
        try { resolver.Resolve(asmRef); }
        catch { Console.WriteLine($"  MISSING ASSEMBLY {asmRef.FullName}"); }
    }

    var seen = new HashSet<string>();
    foreach (var t in module.GetTypeReferences())
    {
        string err = null;
        try { if (t.Resolve() == null) err = "unresolved"; } catch (Exception e) { err = e.GetType().Name; }
        if (err != null && seen.Add(t.FullName)) Console.WriteLine($"  TYPE   [{t.Scope.Name}] {t.FullName}");
    }
    foreach (var m in module.GetMemberReferences())
    {
        string err = null;
        try { if (m.Resolve() == null) err = "unresolved"; } catch (Exception e) { err = e.GetType().Name; }
        if (err != null && seen.Add(m.FullName)) Console.WriteLine($"  MEMBER [{m.DeclaringType.Scope.Name}] {m.FullName}");
    }
    // typeof(X) inside attributes is stored as a name string, not in the TypeRef table.
    foreach (var (t, where) in CecilWalk.AttributeTypeArguments(module))
    {
        var et = t.GetElementType();
        string err = null;
        try { if (et.Resolve() == null) err = "unresolved"; } catch (Exception e) { err = e.GetType().Name; }
        if (err != null && seen.Add("attr:" + et.FullName)) Console.WriteLine($"  ATTR   [{et.Scope.Name}] {et.FullName}  {where}");
    }

    // Harmony patch targets named in [HarmonyPatch(...)] attributes.
    foreach (var type in module.GetTypes())
    {
        var classAttrs = type.CustomAttributes.Where(a => a.AttributeType.Name == "HarmonyPatch").ToList();
        if (classAttrs.Count == 0) continue;
        if (type.Methods.Any(m => m.Name == "TargetMethod" || m.Name == "TargetMethods"
                                  || m.CustomAttributes.Any(a => a.AttributeType.Name is "HarmonyTargetMethod" or "HarmonyTargetMethods")))
        {
            Console.WriteLine($"  HARMONY (dynamic target, not checked) {type.FullName}");
            continue;
        }
        TypeReference target = null; string name = null; int methodType = 0; TypeReference[] argTypes = null;
        foreach (var a in classAttrs)
        foreach (var arg in a.ConstructorArguments)
        {
            switch (arg.Value)
            {
                case TypeReference tr: target = tr; break;
                case string s: name = s; break;
                case int i when arg.Type.Name == "MethodType": methodType = i; break;
                case CustomAttributeArgument[] arr when arr.All(x => x.Value is TypeReference):
                    argTypes = arr.Select(x => (TypeReference)x.Value).ToArray(); break;
            }
        }
        if (target == null) { Console.WriteLine($"  HARMONY (no target type in attribute) {type.FullName}"); continue; }
        TypeDefinition td = null;
        try { td = target.Resolve(); } catch { }
        if (td == null) { Console.WriteLine($"  HARMONY unresolved type {target.FullName} <- {type.FullName}"); continue; }

        // MethodType: 0 Normal, 1 Getter, 2 Setter, 3 Constructor, 4 StaticConstructor, 5 Enumerator
        IEnumerable<MethodDefinition> Search(TypeDefinition t) { for (; t != null; t = SafeBase(t)) foreach (var m in t.Methods) yield return m; }
        var candidates = methodType switch
        {
            1 => Search(td).Where(m => m.Name == "get_" + name),
            2 => Search(td).Where(m => m.Name == "set_" + name),
            3 => td.Methods.Where(m => m.IsConstructor && !m.IsStatic),
            4 => td.Methods.Where(m => m.IsConstructor && m.IsStatic),
            _ => Search(td).Where(m => m.Name == name),
        };
        if (argTypes != null)
            candidates = candidates.Where(m => m.Parameters.Count == argTypes.Length
                && m.Parameters.Select(p => p.ParameterType.GetElementType().FullName)
                    .SequenceEqual(argTypes.Select(x => x.GetElementType().FullName)));
        if (!candidates.Any())
            Console.WriteLine($"  HARMONY missing target {td.FullName}.{name ?? "(ctor)"} (MethodType {methodType}{(argTypes != null ? ", args " + string.Join(",", argTypes.Select(x => x.Name)) : "")}) <- {type.FullName}");
    }
}

static TypeDefinition SafeBase(TypeDefinition t)
{
    try { return t.BaseType?.Resolve(); } catch { return null; }
}

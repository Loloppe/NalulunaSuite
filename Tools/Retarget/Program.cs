using Mono.Cecil;
using Mono.Cecil.Cil;

// Usage: Retarget <gameDir> <outDir> <dll>...
// Rewrites references that changed between Beat Saber 1.40.8 and 1.46.0 so the original assemblies resolve on 1.46.0.
// Only metadata references / the affected field-load instructions are touched; nothing else in the assembly is changed.
var gameDir = args[0];
var outDir = args[1];
Directory.CreateDirectory(outDir);
var managed = Path.Combine(gameDir, "Beat Saber_Data", "Managed");

var resolver = new DefaultAssemblyResolver();
foreach (var d in new[] { managed, Path.Combine(gameDir, "Libs"), Path.Combine(gameDir, "Plugins"), Path.GetDirectoryName(Path.GetFullPath(args[2])) })
    resolver.AddSearchDirectory(d);

ModuleDefinition Load(string name) => ModuleDefinition.ReadModule(Path.Combine(managed, name + ".dll"), new ReaderParameters { AssemblyResolver = resolver });
var gameplayCore = Load("GameplayCore");
var main = Load("Main");
var haptics = Load("BeatSaber.Haptics");
var core = Load("UnityEngine.CoreModule");

var lcrBase = gameplayCore.GetType("LevelCompletionResultsBase");
var levelScore = gameplayCore.GetType("LevelScore");
var audioTimeSource = main.GetType("IAudioTimeSource");
var hapticPreset = haptics.GetType("BeatSaber.Haptics.HapticPresetSO");
var scene = core.GetType("UnityEngine.SceneManagement.Scene");
var sceneHandle = core.GetType("UnityEngine.SceneManagement.SceneHandle");
FieldDefinition BaseField(string n) => lcrBase.Fields.Single(f => f.Name == n);

foreach (var dll in args.Skip(2))
{
    var module = ModuleDefinition.ReadModule(dll, new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate });
    int changes = 0;
    void Log(string s) { changes++; Console.WriteLine($"  {s}"); }
    Console.WriteLine($"=== {Path.GetFileName(dll)}");

    // 1. Type references that moved. Applied both to the module's TypeRef table and to System.Type
    //    arguments inside custom attributes (e.g. [HarmonyPatch(typeof(X))]), which are stored as name strings.
    void FixType(TypeReference t, string where)
    {
        if (t == null) return;
        if (t is GenericInstanceType git) foreach (var a in git.GenericArguments) FixType(a, where);
        if (t is TypeSpecification spec) { FixType(spec.ElementType, where); return; }
        if (t.DeclaringType != null) FixType(t.DeclaringType, where);

        var full = t.FullName;
        if (full is "LevelCompletionResults/LevelEndStateType" or "LevelCompletionResults/LevelEndAction")
        {
            t.DeclaringType = module.ImportReference(lcrBase);
            t.Scope = t.DeclaringType.Scope;
            Log($"{where}type {full} -> {t.FullName}");
        }
        else if (full == "AudioTimeSyncController/State")
        {
            t.DeclaringType = module.ImportReference(audioTimeSource);
            t.Scope = t.DeclaringType.Scope;
            Log($"{where}type {full} -> {t.FullName}");
        }
        else if (full == "VRUIControls.VRInputModule" && t.Scope.Name == "VRUI")
        {
            // Same type name, moved from VRUI.dll into Main.dll.
            t.Scope = module.ImportReference(main.GetType("VRUIControls.VRInputModule")).Scope;
            Log($"{where}type {full} [VRUI] -> [{t.Scope.Name}]");
        }
        else if (full == "Libraries.HM.HMLib.VR.HapticPresetSO")
        {
            var imported = module.ImportReference(hapticPreset);
            t.Namespace = imported.Namespace;
            t.Scope = imported.Scope;
            Log($"{where}type {full} -> {t.FullName} [{t.Scope.Name}]");
        }
    }

    foreach (var t in module.GetTypeReferences().ToList())
        FixType(t, "");

    void FixAttrArg(CustomAttributeArgument arg, string where)
    {
        if (arg.Value is TypeReference tr) FixType(tr, where);
        else if (arg.Value is CustomAttributeArgument inner) FixAttrArg(inner, where);
        else if (arg.Value is CustomAttributeArgument[] arr) foreach (var a in arr) FixAttrArg(a, where);
    }
    foreach (var provider in CecilWalk.AttributeProviders(module))
    foreach (var ca in provider.CustomAttributes)
    {
        var where = $"[attr {ca.AttributeType.Name}] ";
        foreach (var a in ca.ConstructorArguments) FixAttrArg(a, where);
        foreach (var n in ca.Properties) FixAttrArg(n.Argument, where);
        foreach (var n in ca.Fields) FixAttrArg(n.Argument, where);
    }

    // 1b. Harmony patches whose target no longer exists in 1.46.0. Harmony's PatchAll aborts on the first
    //     missing target, so drop the [HarmonyPatch] attribute from these classes; PatchAll then skips them.
    var disabledPatchTargets = new HashSet<string>
    {
        // 1.46.0 moved mirror rendering to the URP MirrorRendererFeature; the old mirror camera is gone.
        "MirrorRendererSO.CreateOrUpdateMirrorCamera",
    };
    foreach (var type in module.GetTypes())
    {
        var attrs = type.CustomAttributes.Where(a => a.AttributeType.Name == "HarmonyPatch").ToList();
        var target = attrs.SelectMany(a => a.ConstructorArguments).Select(a => a.Value).OfType<TypeReference>().FirstOrDefault();
        var name = attrs.SelectMany(a => a.ConstructorArguments).Select(a => a.Value).OfType<string>().FirstOrDefault();
        if (target != null && disabledPatchTargets.Contains($"{target.FullName}.{name}"))
        {
            foreach (var a in attrs) type.CustomAttributes.Remove(a);
            Log($"disabled Harmony patch {type.FullName} (target {target.FullName}.{name} removed in 1.46.0)");
        }
    }

    // 2. Instructions using removed members.
    var scoreField = module.ImportReference(BaseField("score"));
    foreach (var type in module.GetTypes())
    foreach (var method in type.Methods.Where(m => m.HasBody))
    {
        var il = method.Body.GetILProcessor();
        foreach (var ins in method.Body.Instructions.ToList())
        {
            if (ins.Operand is FieldReference fr && fr.DeclaringType.FullName == "LevelCompletionResults")
            {
                switch (fr.Name)
                {
                    case "levelEndStateType":
                    case "levelEndAction":
                        ins.Operand = module.ImportReference(BaseField(fr.Name));
                        Log($"{method.FullName}: {ins.OpCode} {fr.Name} -> base.{fr.Name}");
                        break;
                    case "missedCount":
                        ins.Operand = module.ImportReference(BaseField("missedCutsCount"));
                        Log($"{method.FullName}: {ins.OpCode} missedCount -> base.missedCutsCount");
                        break;
                    case "multipliedScore":
                    case "modifiedScore":
                        if (ins.OpCode != OpCodes.Ldfld)
                        {
                            Console.WriteLine($"  !! UNHANDLED {ins.OpCode} {fr.Name} in {method.FullName}");
                            break;
                        }
                        var sub = fr.Name == "multipliedScore" ? "multiplied" : "modified";
                        ins.Operand = scoreField;
                        il.InsertAfter(ins, il.Create(OpCodes.Ldfld, module.ImportReference(levelScore.Fields.Single(f => f.Name == sub))));
                        Log($"{method.FullName}: ldfld {fr.Name} -> score.{sub}");
                        break;
                }
            }
            else if (ins.Operand is MethodReference mr && mr.DeclaringType.FullName == "UnityEngine.SceneManagement.Scene"
                     && mr.Name == "get_handle" && mr.ReturnType.FullName == "System.Int32")
            {
                ins.Operand = module.ImportReference(scene.Methods.Single(m => m.Name == "get_handle"));
                var conv = sceneHandle.Methods.Single(m => m.Name == "op_Implicit" && m.ReturnType.FullName == "System.Int32");
                il.InsertAfter(ins, il.Create(OpCodes.Call, module.ImportReference(conv)));
                Log($"{method.FullName}: Scene.handle -> (int)Scene.handle");
            }
        }
    }

    var outPath = Path.Combine(outDir, Path.GetFileName(dll));
    if (changes == 0) { File.Copy(dll, outPath, true); Console.WriteLine("  (no changes, copied as-is)"); continue; }
    module.Write(outPath);
    Console.WriteLine($"  {changes} change(s) -> {outPath}");
}

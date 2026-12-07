using Mono.Cecil;

static class FieldSearch
{
    /// <summary>Lists types (in Managed only) having an instance field whose type name is one of <paramref name="typeNames"/>.</summary>
    public static void Run(IEnumerable<ModuleDefinition> modules, string[] typeNames)
    {
        foreach (var m in modules)
        foreach (var t in m.GetTypes())
        foreach (var f in t.Fields.Where(f => !f.IsStatic && typeNames.Contains(f.FieldType.Name)))
        {
            string bt = null;
            try { for (var b = t.BaseType?.Resolve(); b != null; b = b.BaseType?.Resolve()) if (b.Name == "MonoBehaviour") { bt = "MonoBehaviour"; break; } } catch { }
            Console.WriteLine($"  {t.FullName} [{m.Assembly.Name.Name}]{(bt != null ? " (MonoBehaviour)" : "")} .{f.Name} : {f.FieldType.Name}");
        }
    }
}

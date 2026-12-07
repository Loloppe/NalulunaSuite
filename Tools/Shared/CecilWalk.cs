using Mono.Cecil;

static class CecilWalk
{
    /// <summary>Every metadata item in the module that can carry custom attributes.</summary>
    public static IEnumerable<ICustomAttributeProvider> AttributeProviders(ModuleDefinition module)
    {
        yield return module.Assembly;
        yield return module;
        foreach (var type in module.GetTypes())
        {
            yield return type;
            foreach (var gp in type.GenericParameters) yield return gp;
            foreach (var f in type.Fields) yield return f;
            foreach (var p in type.Properties) yield return p;
            foreach (var e in type.Events) yield return e;
            foreach (var m in type.Methods)
            {
                yield return m;
                yield return m.MethodReturnType;
                foreach (var gp in m.GenericParameters) yield return gp;
                foreach (var p in m.Parameters) yield return p;
            }
        }
    }

    /// <summary>All System.Type values used as custom attribute arguments, with a description of where.</summary>
    public static IEnumerable<(TypeReference type, string where)> AttributeTypeArguments(ModuleDefinition module)
    {
        foreach (var provider in AttributeProviders(module))
        foreach (var ca in provider.CustomAttributes)
        {
            var args = ca.ConstructorArguments
                .Concat(ca.Properties.Select(p => p.Argument))
                .Concat(ca.Fields.Select(f => f.Argument));
            foreach (var arg in args)
            foreach (var t in Flatten(arg))
                yield return (t, $"[attr {ca.AttributeType.Name} on {provider}]");
        }
    }

    static IEnumerable<TypeReference> Flatten(CustomAttributeArgument arg)
    {
        if (arg.Value is TypeReference tr) yield return tr;
        else if (arg.Value is CustomAttributeArgument inner) foreach (var t in Flatten(inner)) yield return t;
        else if (arg.Value is CustomAttributeArgument[] arr) foreach (var a in arr) foreach (var t in Flatten(a)) yield return t;
    }
}

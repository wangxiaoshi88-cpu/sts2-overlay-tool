using System.Reflection;
using System.Runtime.Loader;

var termStart = args.Length > 0 && Directory.Exists(args[0]) ? 1 : 0;
var gameRoot = termStart == 1 ? args[0] : Environment.GetEnvironmentVariable("STS2_GAME_DIR") ?? "";
if (string.IsNullOrWhiteSpace(gameRoot))
{
    Console.Error.WriteLine("Set STS2_GAME_DIR or pass the Slay the Spire 2 install directory as the first argument.");
    return 1;
}

var gameDir = Path.Combine(gameRoot, "data_sts2_windows_x86_64");
if (!File.Exists(Path.Combine(gameDir, "sts2.dll")))
{
    Console.Error.WriteLine($"Could not find {Path.Combine(gameDir, "sts2.dll")}.");
    return 1;
}

var resolver = new AssemblyDependencyResolver(Path.Combine(gameDir, "sts2.dll"));
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = resolver.ResolveAssemblyToPath(name);
    if (path is not null)
    {
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    }

    var fallback = Path.Combine(gameDir, name.Name + ".dll");
    return File.Exists(fallback) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(fallback) : null;
};

var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(gameDir, "sts2.dll"));
var terms = args.Skip(termStart).DefaultIfEmpty().First() is null
    ? ["CombatManager", "CombatState", "Player", "Creature", "Card", "UserDataPathProvider"]
    : args.Skip(termStart).ToArray();

foreach (var term in terms)
{
    Console.WriteLine($"==== {term} ====");
    foreach (var type in asm.GetTypes().Where(t => t.FullName?.Contains(term, StringComparison.OrdinalIgnoreCase) == true).Take(20))
    {
        Console.WriteLine(type.FullName);
        foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                     .Where(m => m.MemberType is MemberTypes.Field or MemberTypes.Property or MemberTypes.Method)
                     .Take(120))
        {
            Console.WriteLine("  " + Describe(member));
        }
    }
}

return 0;

static string Describe(MemberInfo member)
{
    return member switch
    {
        FieldInfo field => $"Field: {Name(field.FieldType)} {field.Name}",
        PropertyInfo prop => $"Property: {Name(prop.PropertyType)} {prop.Name}",
        MethodInfo method => $"Method: {Name(method.ReturnType)} {method.Name}({string.Join(", ", method.GetParameters().Select(p => Name(p.ParameterType) + " " + p.Name))})",
        _ => $"{member.MemberType}: {member.Name}"
    };
}

static string Name(Type type)
{
    if (!type.IsGenericType)
    {
        return type.FullName ?? type.Name;
    }

    var generic = type.Name.Split('`')[0];
    return $"{type.Namespace}.{generic}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>";
}

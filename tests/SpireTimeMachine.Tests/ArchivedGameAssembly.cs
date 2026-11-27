using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Security.Cryptography;
using HarmonyLib;

namespace SpireTimeMachine.Tests;

/// <summary>Reads the original managed IL from one Steam build without registering its models or patches.</summary>
internal sealed class ArchivedGameAssembly : IDisposable
{
    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
        BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private readonly AssemblyLoadContext? _context;
    private readonly Assembly _assembly;
    public string Version { get; }

    public ArchivedGameAssembly(string root, string version, string expectedHash)
    {
        Version = version;
        string path = Path.GetFullPath(Path.Combine(root, ".tools", "archive", "v" + version, "sts2.dll"));
        if (!File.Exists(path))
            throw new FileNotFoundException($"Missing v{version} archive. Run scripts/archive-depot.ps1 -DepotDir <Steam depot for v{version}> and rerun AddedHistoricalEntries_FullTruthVerification.", path);
        using var input = File.OpenRead(path);
        string actualHash = Convert.ToHexString(SHA256.HashData(input));
        if (actualHash != expectedHash)
            throw new InvalidDataException($"Unexpected v{version} sts2.dll at {path}: SHA-256 {actualHash}, expected {expectedHash}.");
        _context = new AssemblyLoadContext("STS2 archive " + version, isCollectible: true);
        _assembly = _context.LoadFromAssemblyPath(path);
    }

    public ArchivedGameAssembly(Assembly current)
    {
        Version = "current";
        _assembly = current;
    }

    public Type Model(string name) => _assembly.GetType("MegaCrit.Sts2.Core.Models." + name, throwOnError: true)!;

    public int EnumValue(string name, string member) =>
        Convert.ToInt32(Enum.Parse(_assembly.GetType("MegaCrit.Sts2.Core.Entities." + name, throwOnError: true)!, member));

    public bool Declares(string model, string method) => Model(model).GetMethods(Declared).Any(m => m.Name == method);

    public MethodBase Method(string model, string method)
    {
        Type type = Model(model);
        return method switch
        {
            ".ctor" => type.GetConstructors(Declared).Single(c => !c.IsStatic && c.GetParameters().Length == 0),
            ".cctor" => type.TypeInitializer ?? throw new MissingMethodException(type.FullName, method),
            _ => type.GetMethod(method, Declared) ?? throw new MissingMethodException(type.FullName, method)
        };
    }

    public ArchivedIl Body(string model, string method)
    {
        MethodBase original = Method(model, method);
        Type? machine = original.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>()?.StateMachineType;
        return new ArchivedIl(machine?.GetMethod("MoveNext", Declared) ?? original);
    }

    public IEnumerable<ArchivedIl> Predicates(string model, string method)
    {
        Type type = Model(model);
        return type.GetNestedTypes(Declared).Append(type).SelectMany(t => t.GetMethods(Declared))
            .Where(m => m.Name.Contains("<" + method + ">", StringComparison.Ordinal) && m.ReturnType == typeof(bool))
            .Select(m => new ArchivedIl(m));
    }

    public void Dispose() => _context?.Unload();
}

internal sealed class ArchivedIl(MethodBase method)
{
    public IReadOnlyList<CodeInstruction> Code { get; } = PatchProcessor.GetOriginalInstructions(method);
    public IEnumerable<int> Integers => Code.Select(Constant).OfType<int>();
    public int Count(string name) => Code.Count(i => i.operand is MemberInfo m && m.Name == name);
    public bool Has(string name) => Count(name) != 0;
    public bool CallsGeneric(string methodName, string argument) => Code.Any(i =>
        i.operand is MethodInfo m && m.Name == methodName && m.IsGenericMethod &&
        m.GetGenericArguments().Any(t => t.Name == argument));

    public bool HasConstantArguments(string methodName, params int[] arguments) =>
        Code.TakeWhile(i => i.operand is not MethodInfo m || m.Name != methodName)
            .TakeLast(arguments.Length).Select(Constant).SequenceEqual(arguments.Cast<int?>()) && Has(methodName);

    public static int? Constant(CodeInstruction instruction)
    {
        OpCode op = instruction.opcode;
        if (op == OpCodes.Ldc_I4 || op == OpCodes.Ldc_I4_S)
            return Convert.ToInt32(instruction.operand);
        if (op.Value >= OpCodes.Ldc_I4_M1.Value && op.Value <= OpCodes.Ldc_I4_8.Value)
            return op.Value - OpCodes.Ldc_I4_0.Value;
        return null;
    }
}

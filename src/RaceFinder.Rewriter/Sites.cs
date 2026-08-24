using Mono.Cecil;
using Mono.Cecil.Cil;

namespace RaceFinder.Rewriter;

/// <summary>
/// Site strings for one method, <c>Namespace.Type.Method:line</c>, taken from the PDB sequence point
/// at or before each instruction. Nested types use <c>+</c>, as reflection does, so sites match the
/// ones the runtime builds from stack traces. Read before the method is changed: it goes by offsets.
/// </summary>
public sealed class Sites
{
    private readonly Dictionary<Instruction, int> _lines = [];
    private readonly string _method;

    public Sites(MethodDefinition method)
    {
        _method = $"{TypeName(method.DeclaringType)}.{method.Name}";
        var line = 0;
        foreach (var instruction in method.Body.Instructions)
        {
            if (method.DebugInformation.GetSequencePoint(instruction) is { IsHidden: false } point)
            {
                line = point.StartLine;
            }

            _lines[instruction] = line;
        }

        First = Format(_lines.Values.FirstOrDefault(l => l > 0));
        Last = Format(_lines.Values.LastOrDefault(l => l > 0));
    }

    /// <summary>The first line of the method, or :0 without symbols.</summary>
    public string First { get; }

    /// <summary>The last line of the method with code on it.</summary>
    public string Last { get; }

    public string At(Instruction instruction) => Format(_lines.GetValueOrDefault(instruction));

    public static string TypeName(TypeReference type) => type.FullName.Replace('/', '+');

    private string Format(int line) => $"{_method}:{line}";
}

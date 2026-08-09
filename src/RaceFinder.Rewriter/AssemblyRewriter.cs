using Mono.Cecil;

namespace RaceFinder.Rewriter;

public static class AssemblyRewriter
{
    /// <summary>
    /// Rewrites the assembly at <paramref name="path"/> in place, together with its PDB.
    /// For now it only checks that the assembly and its symbols can be read, and changes nothing.
    /// </summary>
    public static string Rewrite(string path)
    {
        var parameters = new ReaderParameters
        {
            InMemory = true,
            ReadSymbols = File.Exists(Path.ChangeExtension(path, ".pdb")),
        };

        using var assembly = AssemblyDefinition.ReadAssembly(path, parameters);
        var methods = assembly.Modules
            .SelectMany(m => m.GetTypes())
            .SelectMany(t => t.Methods)
            .Count(m => m.HasBody);

        return $"{methods} method bodies, no changes";
    }
}

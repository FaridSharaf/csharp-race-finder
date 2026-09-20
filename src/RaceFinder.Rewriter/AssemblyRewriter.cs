using Mono.Cecil;
using Mono.Cecil.Cil;

namespace RaceFinder.Rewriter;

public static class AssemblyRewriter
{
    private static readonly string[] Skipped = ["RaceFinder", "racefinder-rewrite"];

    /// <summary>
    /// Rewrites the assembly at <paramref name="path"/> in place, together with its portable PDB.
    /// The hooks come from the RaceFinder.dll next to it. An assembly that is already rewritten is
    /// left alone, so running the rewriter twice changes nothing.
    /// </summary>
    /// <returns>A one-line summary of what was done.</returns>
    public static string Rewrite(string path)
    {
        path = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(path)!;
        var raceFinder = Path.Combine(directory, "RaceFinder.dll");
        var hasSymbols = File.Exists(Path.ChangeExtension(path, ".pdb"));

        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(directory);
        var parameters = new ReaderParameters
        {
            InMemory = true,
            AssemblyResolver = resolver,
            ReadSymbols = hasSymbols,
            SymbolReaderProvider = hasSymbols ? new PortablePdbReaderProvider() : null,
        };

        using var assembly = AssemblyDefinition.ReadAssembly(path, parameters);
        if (Skipped.Contains(assembly.Name.Name))
        {
            return "skipped, this is part of the race finder";
        }

        if (assembly.CustomAttributes.Any(a => a.AttributeType.FullName == HookSet.RewrittenAttribute))
        {
            return "already rewritten, no changes";
        }

        if (!File.Exists(raceFinder))
        {
            throw new FileNotFoundException("RaceFinder.dll must be next to the assembly to rewrite", raceFinder);
        }

        var hooks = HookSet.Load(raceFinder);
        var module = assembly.MainModule;
        var rewriter = new MethodRewriter(module, hooks);
        foreach (var method in module.GetTypes().SelectMany(t => t.Methods).ToList())
        {
            rewriter.Rewrite(method);
        }

        var marker = hooks.Rewritten.Methods.Single(m => m.IsConstructor && !m.IsStatic && !m.HasParameters);
        assembly.CustomAttributes.Add(new CustomAttribute(module.ImportReference(marker)));

        assembly.Write(path, new WriterParameters
        {
            WriteSymbols = hasSymbols,
            SymbolWriterProvider = hasSymbols ? new PortablePdbWriterProvider() : null,
            DeterministicMvid = true,
        });

        foreach (var warning in rewriter.Warnings)
        {
            Console.Error.WriteLine($"racefinder-rewrite: warning: {warning}");
        }

        var summary = $"{rewriter.Calls} calls, {rewriter.Fields} volatile field accesses, {rewriter.Synchronized} synchronized methods and {rewriter.StaticConstructors} static constructors rewritten";
        return rewriter.UnsupportedCalls == 0 ? summary : $"{summary}; {rewriter.UnsupportedCalls} unsupported calls marked";
    }
}

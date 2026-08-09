namespace RaceFinder.Rewriter;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("usage: racefinder-rewrite <assembly.dll>");
            return 2;
        }

        var path = Path.GetFullPath(args[0]);
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"racefinder-rewrite: file not found: {path}");
            return 2;
        }

        try
        {
            var result = AssemblyRewriter.Rewrite(path);
            Console.WriteLine($"racefinder-rewrite: {Path.GetFileName(path)}: {result}");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"racefinder-rewrite: error: {path}: {e.Message}");
            return 1;
        }
    }
}

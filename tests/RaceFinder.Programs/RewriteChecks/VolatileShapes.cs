namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Volatile fields in every place they can be: static, in a struct, and of a generic type.</summary>
public sealed class VolatileShapes : IConcurrentProgram
{
    private static volatile bool s_flag;

    public void Run()
    {
        s_flag = false;
        var worker = Threads.Start(() => s_flag = true);
        worker.Join();
        Check.That(s_flag, "the worker set the static flag");

        var holder = new Holder();
        holder.Value = 3;
        Check.That(holder.Value == 3, "struct field");

        var box = new Box<string>();
        box.Value = "x";
        var read = box.Value;
        Check.That(read == "x", "generic field");
        Check.That(Box<string>.Write(box, "y") == "y", "generic field inside the generic type");
    }

    private struct Holder
    {
        internal volatile int Value;
    }
}

internal sealed class Box<T>
    where T : class
{
    internal volatile T? Value;

    public static T? Write(Box<T> box, T value)
    {
        box.Value = value;
        return box.Value;
    }
}

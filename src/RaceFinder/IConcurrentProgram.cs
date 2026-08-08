namespace RaceFinder;

/// <summary>
/// A small program the finder runs many times under different thread orders.
/// </summary>
public interface IConcurrentProgram
{
    /// <summary>
    /// Runs on managed thread T0. Start threads, join them, check the result;
    /// throw to report a failure.
    /// </summary>
    void Run();
}

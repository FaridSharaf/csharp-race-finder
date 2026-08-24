namespace RaceFinder;

/// <summary>
/// Marks an assembly the race finder's rewriter has already rewritten, so running the rewriter
/// again changes nothing.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class RaceFinderRewrittenAttribute : Attribute;

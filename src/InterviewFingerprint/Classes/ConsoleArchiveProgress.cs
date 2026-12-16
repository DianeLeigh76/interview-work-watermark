using System.Diagnostics;

namespace InterviewFingerprint.Classes;

/// <summary>Reports archive progress synchronously without changing script output.</summary>
internal sealed class ConsoleArchiveProgress : IProgress<Int32>
{
    private readonly String description;
    private readonly Stopwatch updateInterval = Stopwatch.StartNew();
    private Int32 lastReported;

    private ConsoleArchiveProgress(String description)
    {
        this.description = description;
    }

    public static IProgress<Int32>? Start(String operation, String description)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.IsErrorRedirected)
        {
            return null;
        }

        Console.Error.WriteLine($"{operation}. Press Ctrl+C to cancel.");
        return new ConsoleArchiveProgress(description);
    }

    public void Report(Int32 completed)
    {
        if (completed <= lastReported ||
            (lastReported > 0 && updateInterval.Elapsed < TimeSpan.FromSeconds(1)))
        {
            return;
        }

        Console.Error.WriteLine($"Progress: {completed} {description}.");
        lastReported = completed;
        updateInterval.Restart();
    }
}

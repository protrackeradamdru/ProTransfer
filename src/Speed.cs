using System.Diagnostics;

namespace ProTransfer;

/// <summary>
/// The speed limit, as a share of the top speed ProTransfer has measured. All transfers together share one limit.
/// Every block of data passes through <see cref="Take"/>, which waits when the limit has been used up.
/// </summary>
static class Speed
{
    static readonly object gate = new();
    static readonly Stopwatch clock = Stopwatch.StartNew();

    /// <summary>10 to 100. 100 means no limit. Changed live while the slider moves.</summary>
    public static int Percent { get; set; } = 100;

    // Measuring: bytes moved in the current one-second window, and the best second seen with no limit on.
    static double windowStart;
    static long windowBytes;
    static bool windowLimited;
    static double top;          // bytes a second: the middle value of the free seconds, so one burst does not count
    static readonly List<double> free = []; // speeds of the last seconds measured with no limit on

    // Limiting: a small allowance that fills at the limit's rate.
    static double allowance, lastFill;

    /// <summary>A new queue run measures the top speed again, so a changed line or server is noticed.</summary>
    public static void Reset()
    {
        lock (gate) { top = 0; free.Clear(); windowBytes = 0; windowStart = clock.Elapsed.TotalSeconds; allowance = 0; }
    }

    public static async ValueTask Take(int bytes, CancellationToken token)
    {
        double wait;
        lock (gate)
        {
            var now = clock.Elapsed.TotalSeconds;
            if (now - windowStart >= 1)
            {
                var rate = windowBytes / (now - windowStart);
                if (!windowLimited && windowBytes > 0)
                {
                    free.Add(rate);
                    if (free.Count > 9) free.RemoveAt(0);
                    var sorted = free.Order().ToList();
                    top = sorted[sorted.Count / 2];
                }
                windowStart = now;
                windowBytes = 0;
                windowLimited = false;
            }
            windowBytes += bytes;

            // The top speed is trusted after 3 seconds with no limit; until then everything runs free.
            if (Percent >= 100 || free.Count < 3 || top <= 0) { lastFill = now; allowance = 0; return; }

            windowLimited = true;
            var limit = top * Percent / 100;
            allowance = Math.Min(allowance + (now - lastFill) * limit, limit / 4);
            lastFill = now;
            allowance -= bytes;
            wait = allowance < 0 ? -allowance / limit : 0;
        }
        if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait), token);
    }
}

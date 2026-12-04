// =============================================================================
//  distribution.cs — splitting an ordered list of media into parts of equal length.
//
//  Included with:
//      #:include lib/distribution.cs
//
//  by media-length-distribute, and compiled by the unit tests. Kept out of
//  utilities.cs because nothing else uses it, and utilities.cs is compiled into
//  every program: a mistake here should be able to break one program, not all
//  of them.
//
//  Pure: durations in, counts out.
// =============================================================================

internal static class Distribution
{
    /// How many files from an ordered list belong in each of `parts` groups, so that
    /// every group holds roughly the same amount of playing time.
    ///
    /// Returns one count per part, in order, summing to durations.Count. Empty when
    /// the request cannot be honoured: no files, no parts, or more parts than files --
    /// an empty folder is worse than no folder, so the caller refuses rather than
    /// producing one.
    ///
    /// The order of the list is kept. These are folders to listen through, and a
    /// bin-packing solution that balanced them perfectly would scatter a series out of
    /// sequence to do it. Playing order is worth more here than a few seconds of
    /// balance, so a part is always a contiguous run.
    ///
    /// Each boundary falls where it does by the midpoint rule: the file that straddles
    /// an ideal boundary joins whichever side it is mostly on. Filling each part until
    /// it passes the target instead would push every overshoot onto the parts after
    /// it, and the error would compound -- seven parts of a 100 minute folder came out
    /// 15, 15, 15, 15, 15, 15, 10 that way, with the shortfall all landing on the last
    /// one. Choosing the nearer boundary lets a part come in under the target as
    /// easily as over, so the errors cancel instead of accumulating.
    ///
    /// Two things are guaranteed whatever the durations are: every part gets at least
    /// one file, and every file is placed exactly once. The reservation below is what
    /// buys the first -- without it a single very long file at the front could swallow
    /// enough of the list to starve the parts behind it.
    ///
    /// Pure, and tested, because it decides where a folder's files end up.
    public static IReadOnlyList<int> Counts(IReadOnlyList<double> durations, int parts)
    {
        if (durations is null || durations.Count == 0) return [];
        if (parts <= 0 || parts > durations.Count) return [];

        double total = 0;
        foreach (double duration in durations) total += Math.Max(0, duration);

        // Nothing readable to weigh by -- every duration came back zero or negative,
        // which is what ffprobe gives for a file it cannot open. Splitting evenly by
        // count is the only honest answer, and it beats dropping everything into the
        // first part, which is what the arithmetic below would do with a zero target.
        if (total <= 0) return EvenByCount(durations.Count, parts);

        double target = total / parts;

        int[] counts = new int[parts];
        int index = 0;
        double running = 0;

        for (int part = 0; part < parts; part++)
        {
            // One file has to be held back for each part still to come, or a greedy
            // early part leaves a later one empty.
            int remainingParts = parts - part - 1;
            int mostTakeable = durations.Count - index - remainingParts;

            // Where this part would end if every part were exactly average. Measured
            // from the start rather than from the previous boundary so that an
            // overshoot is corrected by the next part instead of inherited by it.
            double boundary = target * (part + 1);

            int taken = 0;

            while (taken < mostTakeable)
            {
                double next = Math.Max(0, durations[index]);

                // The first file goes in unconditionally: a part must not be empty,
                // however long that file is.
                if (taken > 0 && running + (next / 2) > boundary) break;

                running += next;
                index++;
                taken++;
            }

            counts[part] = taken;
        }

        return counts;
    }

    /// Split a count of items into parts as evenly as whole numbers allow, with the
    /// larger parts first.
    private static int[] EvenByCount(int items, int parts)
    {
        int[] counts = new int[parts];
        int each = items / parts;
        int leftOver = items % parts;

        for (int part = 0; part < parts; part++)
            counts[part] = each + (part < leftOver ? 1 : 0);

        return counts;
    }
}

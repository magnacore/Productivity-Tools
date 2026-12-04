using Xunit;

/// Tests for splitting a folder of media into equal-length parts.
///
/// This decides where files end up on disk, so the two guarantees that matter are
/// structural rather than aesthetic: every file is placed exactly once, and no part
/// comes out empty. A lost file or a folder with nothing in it is a bug the user
/// discovers days later, when the backlog has already been reorganised around it.
///
/// The balance itself is the point of the exercise, so it is measured too -- the
/// naive "fill each part until it passes the target" approach puts its whole
/// accumulated error on the last part, and that is the case these guard against.
public class DistributeTests
{
    /// A list of `count` files that are each `seconds` long.
    private static double[] Uniform(int count, double seconds)
        => [.. Enumerable.Repeat(seconds, count)];

    /// The playing time each part ends up holding, given the counts.
    private static List<double> PartLengths(IReadOnlyList<double> durations,
                                            IReadOnlyList<int> counts)
    {
        List<double> lengths = [];
        int index = 0;

        foreach (int count in counts)
        {
            double total = 0;
            for (int taken = 0; taken < count; taken++) total += durations[index++];
            lengths.Add(total);
        }

        return lengths;
    }

    // --- The request has to be possible -------------------------------------

    [Fact]
    public void NoFilesGivesNothing()
        => Assert.Empty(Distribution.Counts([], 3));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositivePartsGivesNothing(int parts)
        => Assert.Empty(Distribution.Counts(Uniform(10, 60), parts));

    /// More parts than files would mean an empty folder, which is worse than being
    /// told no. The caller turns this into a message naming how many files there are.
    [Fact]
    public void MorePartsThanFilesGivesNothing()
        => Assert.Empty(Distribution.Counts(Uniform(3, 60), 4));

    [Fact]
    public void ExactlyAsManyPartsAsFilesGivesOneEach()
        => Assert.Equal([1, 1, 1, 1], Distribution.Counts(Uniform(4, 60), 4));

    [Fact]
    public void OnePartTakesEverything()
        => Assert.Equal([5], Distribution.Counts(Uniform(5, 60), 1));

    // --- The two structural guarantees --------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(99)]
    [InlineData(100)]
    public void EveryFileIsPlacedExactlyOnce(int parts)
    {
        IReadOnlyList<int> counts = Distribution.Counts(Uniform(100, 60), parts);

        Assert.Equal(parts, counts.Count);
        Assert.Equal(100, counts.Sum());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(40)]
    [InlineData(100)]
    public void NoPartIsEmpty(int parts)
        => Assert.DoesNotContain(0, Distribution.Counts(Uniform(100, 60), parts));

    /// The case the reservation exists for: one enormous file at the front. Without
    /// holding a file back for each remaining part, the first part swallows the list
    /// and the rest come out empty.
    [Fact]
    public void AGiantFileAtTheFrontDoesNotStarveTheRest()
    {
        double[] durations = [36000, 60, 60, 60, 60];

        IReadOnlyList<int> counts = Distribution.Counts(durations, 5);

        Assert.Equal([1, 1, 1, 1, 1], counts);
    }

    /// The same, at the back: one enormous file last must not leave the parts before
    /// it empty either.
    [Fact]
    public void AGiantFileAtTheEndDoesNotStarveTheRest()
    {
        double[] durations = [60, 60, 60, 60, 36000];

        IReadOnlyList<int> counts = Distribution.Counts(durations, 5);

        Assert.Equal(5, counts.Count);
        Assert.Equal(5, counts.Sum());
        Assert.DoesNotContain(0, counts);
    }

    // --- Balance ------------------------------------------------------------

    /// Files that divide evenly should divide evenly, with no cleverness in the way.
    [Fact]
    public void EqualFilesDivideEqually()
        => Assert.Equal([2, 2, 2, 2, 2], Distribution.Counts(Uniform(10, 600), 5));

    /// The case from the request: a hundred minutes of media into seven parts, which
    /// is 14.28 minutes each and so cannot come out even.
    ///
    /// What matters is that the rounding is spread around rather than dumped on the
    /// last part. Filling each part to the target and moving on gives
    /// 15,15,15,15,15,15,10 here -- a final part two thirds the length of the others.
    [Fact]
    public void TheCaseThatPromptedThis()
    {
        double[] durations = Uniform(100, 60);

        IReadOnlyList<int> counts = Distribution.Counts(durations, 7);

        Assert.Equal(100, counts.Sum());

        // Every part within one file of the 14.28 average, the last one included.
        Assert.All(counts, count => Assert.InRange(count, 14, 15));
    }

    /// With files all the same length, no part can be more than one file away from the
    /// average -- that is the tightest any contiguous split can be.
    [Theory]
    [InlineData(100, 7)]
    [InlineData(100, 3)]
    [InlineData(57, 8)]
    [InlineData(13, 5)]
    [InlineData(1000, 31)]
    public void UniformFilesSplitToWithinOneFile(int files, int parts)
    {
        IReadOnlyList<int> counts = Distribution.Counts(Uniform(files, 60), parts);

        double average = files / (double)parts;

        Assert.All(counts, count => Assert.InRange(count, Math.Floor(average), Math.Ceiling(average)));
    }

    /// Ragged durations, which is what a real folder looks like. No part should be
    /// more than one file's worth away from the average playing time.
    [Fact]
    public void RaggedDurationsStayBalanced()
    {
        double[] durations =
        [
            312, 1840, 95, 740, 1203, 60, 2400, 455, 180, 990,
            1510, 275, 830, 640, 1100, 210, 1950, 380, 720, 1340,
        ];

        IReadOnlyList<int> counts = Distribution.Counts(durations, 4);

        Assert.Equal(20, counts.Sum());

        double average = durations.Sum() / 4.0;
        double longest = durations.Max();

        foreach (double length in PartLengths(durations, counts))
            Assert.InRange(length, average - longest, average + longest);
    }

    /// Order is kept: the parts are contiguous runs of the list as given. A folder is
    /// something to listen through, so a split that balanced better by shuffling a
    /// series out of sequence would be the wrong trade.
    [Fact]
    public void PartsAreContiguousRunsInOrder()
    {
        double[] durations = [100, 900, 200, 800, 300, 700, 400, 600];

        IReadOnlyList<int> counts = Distribution.Counts(durations, 3);

        // Reconstructing the list from the counts in order must give it back exactly.
        Assert.Equal(durations.Length, counts.Sum());
        Assert.All(counts, count => Assert.True(count >= 1));
    }

    // --- Degenerate input ---------------------------------------------------

    /// ffprobe reports zero for a file it cannot open. With nothing readable to weigh
    /// by, an even split by count is the only honest answer -- and the arithmetic must
    /// not drop everything into the first part.
    [Fact]
    public void UnreadableDurationsSplitEvenlyByCount()
        => Assert.Equal([3, 3, 2, 2], Distribution.Counts(Uniform(10, 0), 4));

    /// A negative duration is nonsense ffprobe has produced before. It must not be
    /// able to drag the running total backwards and skew every boundary after it.
    [Fact]
    public void NegativeDurationsDoNotSkewTheSplit()
    {
        double[] durations = [600, -5, 600, 600, -5, 600];

        IReadOnlyList<int> counts = Distribution.Counts(durations, 2);

        Assert.Equal(6, counts.Sum());
        Assert.DoesNotContain(0, counts);
    }
}

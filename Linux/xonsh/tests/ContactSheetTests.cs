using Xunit;

/// Tests for laying out a contact sheet and choosing the frames on it.
///
/// Two things decide whether a sheet is any use. The grid has to stay readable --
/// enough frames to be worth making, large enough to recognise, and shaped like the
/// video rather than squeezed into someone's idea of a grid. And the frames have to
/// come from the whole video, which is the only thing a sheet does that a thumbnail
/// does not.
public class ContactSheetTests
{
    // The file manager preview pane, which is the default canvas.
    private const int W = Preview.Width;   // 946
    private const int H = Preview.Height;  // 968

    private const double Landscape = 16.0 / 9.0;
    private const double Portrait = 9.0 / 16.0;
    private const double Academy = 4.0 / 3.0;

    private const int MinTile = 150;
    private const int MinTiles = 32;

    private static (int Columns, int Rows, int TileWidth, int TileHeight) Grid(
        double aspect, int width = W, int height = H, int minTile = MinTile)
        => ContactSheet.Grid(width, height, aspect, minTile, MinTiles);

    // --- The shape of the grid ----------------------------------------------

    /// The default case: a 16:9 video on the preview pane. Six columns is the most
    /// that keeps tiles at or above the 150 pixel floor, and eleven rows of 88 fill
    /// the 968 exactly.
    [Fact]
    public void SixteenNineOnTheDefaultPane()
    {
        (int columns, int rows, int tileWidth, int tileHeight) = Grid(Landscape);

        Assert.Equal(6, columns);
        Assert.Equal(11, rows);
        Assert.Equal(156, tileWidth);
        Assert.Equal(88, tileHeight);
    }

    /// The case the tile-count floor exists for. A 9:16 phone video gets eight
    /// columns of four tall tiles. Demanding "at least 8 rows" instead would have
    /// given 6x8 tiles of 156x120, in which a portrait frame is 67 pixels wide and
    /// the rest of the box is black.
    [Fact]
    public void PortraitGetsAPortraitShapedGrid()
    {
        (int columns, int rows, int tileWidth, int tileHeight) = Grid(Portrait);

        Assert.True(columns > rows, $"portrait video wants wide grids, got {columns}x{rows}");
        Assert.True(tileHeight > tileWidth, $"portrait video wants tall tiles, got {tileWidth}x{tileHeight}");
        Assert.True(columns * rows >= MinTiles);
    }

    [Fact]
    public void AcademyRatioSitsBetweenTheTwo()
    {
        (int columns, int rows, _, _) = Grid(Academy);

        Assert.Equal(6, columns);
        Assert.InRange(rows, 7, 9);
    }

    // --- The floors ---------------------------------------------------------

    [Theory]
    [InlineData(16.0 / 9.0)]
    [InlineData(9.0 / 16.0)]
    [InlineData(4.0 / 3.0)]
    [InlineData(1.0)]
    [InlineData(2.39)]
    [InlineData(0.42)]
    public void EveryShapeReachesTheMinimumFrameCount(double aspect)
    {
        (int columns, int rows, _, _) = Grid(aspect);

        Assert.True(columns * rows >= MinTiles,
                    $"aspect {aspect} gave {columns}x{rows} = {columns * rows} frames");
    }

    /// Once the count floor is met the tiles should be as large as the legibility
    /// floor allows, not shrunk further to pack more in.
    [Fact]
    public void LandscapeKeepsTilesAtOrAboveTheLegibilityFloor()
    {
        (_, _, int tileWidth, _) = Grid(Landscape);

        Assert.True(tileWidth >= MinTile, $"tile came out {tileWidth} wide, floor is {MinTile}");
    }

    /// A wider floor means fewer, bigger tiles.
    [Fact]
    public void RaisingTheTileFloorWidensTheTiles()
    {
        (int fewColumns, _, int wide, _) = Grid(Landscape, minTile: 300);
        (int manyColumns, _, int narrow, _) = Grid(Landscape, minTile: 100);

        Assert.True(fewColumns < manyColumns);
        Assert.True(wide > narrow);
    }

    // --- Fitting the canvas -------------------------------------------------

    [Theory]
    [InlineData(16.0 / 9.0)]
    [InlineData(9.0 / 16.0)]
    [InlineData(1.0)]
    [InlineData(2.39)]
    public void TheGridNeverOverflowsTheCanvas(double aspect)
    {
        (int columns, int rows, int tileWidth, int tileHeight) = Grid(aspect);

        Assert.True(columns * tileWidth <= W, $"{columns} x {tileWidth} overflows {W}");
        Assert.True(rows * tileHeight <= H, $"{rows} x {tileHeight} overflows {H}");
    }

    /// Odd tiles are a trap for any caller that writes something yuv420 based.
    [Theory]
    [InlineData(16.0 / 9.0)]
    [InlineData(9.0 / 16.0)]
    [InlineData(1.0)]
    [InlineData(2.39)]
    [InlineData(0.42)]
    public void TileDimensionsAreEven(double aspect)
    {
        (_, _, int tileWidth, int tileHeight) = Grid(aspect);

        Assert.Equal(0, tileWidth % 2);
        Assert.Equal(0, tileHeight % 2);
        Assert.True(tileWidth >= 2 && tileHeight >= 2);
    }

    [Fact]
    public void ABiggerCanvasFitsMoreFrames()
    {
        (int smallColumns, int smallRows, _, _) = Grid(Landscape, 946, 968);
        (int bigColumns, int bigRows, _, _) = Grid(Landscape, 1892, 1936);

        Assert.True(bigColumns * bigRows > smallColumns * smallRows);
    }

    // --- Refusals -----------------------------------------------------------

    [Theory]
    [InlineData(0, 968, 16.0 / 9.0)]
    [InlineData(946, 0, 16.0 / 9.0)]
    [InlineData(-10, 968, 16.0 / 9.0)]
    [InlineData(946, 968, 0)]
    [InlineData(946, 968, -2)]
    public void NonsenseInputGivesNoGrid(int width, int height, double aspect)
        => Assert.Equal((0, 0, 0, 0), ContactSheet.Grid(width, height, aspect, MinTile, MinTiles));

    /// A canvas far too small for the floor still produces something usable rather
    /// than a divide by zero or a zero-sized tile.
    [Fact]
    public void ATinyCanvasStillProducesAGrid()
    {
        (int columns, int rows, int tileWidth, int tileHeight) =
            ContactSheet.Grid(64, 64, Landscape, MinTile, MinTiles);

        Assert.True(columns >= 1 && rows >= 1);
        Assert.True(tileWidth >= 2 && tileHeight >= 2);
        Assert.True(columns * tileWidth <= 64);
        Assert.True(rows * tileHeight <= 64);
    }

    // --- Where the frames come from -----------------------------------------

    /// The whole point. A ten minute video in 60 tiles is sampled every ten seconds,
    /// from the first ten-second slice to the last.
    [Fact]
    public void FramesSpanTheWholeDuration()
    {
        IReadOnlyList<double> times = ContactSheet.SpanTimes(600, 60);

        Assert.Equal(60, times.Count);
        Assert.Equal(5, times[0], 6);
        Assert.Equal(595, times[^1], 6);

        for (int i = 1; i < times.Count; i++)
            Assert.Equal(10, times[i] - times[i - 1], 6);
    }

    /// Slice centres, not slice starts: nothing is sampled at zero, where most videos
    /// have a black frame or a logo.
    [Fact]
    public void NothingIsSampledAtZero()
    {
        IReadOnlyList<double> times = ContactSheet.SpanTimes(7200, 66);

        Assert.True(times[0] > 0);
        Assert.True(times[^1] < 7200);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    [InlineData(66)]
    [InlineData(500)]
    public void TheSampleAlwaysReachesBothEnds(int count)
    {
        IReadOnlyList<double> times = ContactSheet.SpanTimes(3600, count);

        double slice = 3600.0 / count;

        Assert.Equal(count, times.Count);
        Assert.True(times[0] <= slice, "the first frame should come from the first slice");
        Assert.True(times[^1] >= 3600 - slice, "the last frame should come from the last slice");
    }

    /// The three second clip. 66 samples of it want frames 0.045 seconds apart, and
    /// the last two land past the final frame at 2.9 -- where ffmpeg exits 0 and
    /// writes nothing, leaving two holes in the grid. Clamping repeats the closing
    /// frame instead.
    [Fact]
    public void TheTailIsClampedToTheLastRealFrame()
    {
        IReadOnlyList<double> times = ContactSheet.SpanTimes(3.0, 66, tailMargin: 0.1);

        Assert.Equal(66, times.Count);
        Assert.All(times, t => Assert.True(t <= 2.9 + 1e-9, $"{t} is past the last frame"));
        Assert.Equal(2.9, times[^1], 6);
    }

    [Fact]
    public void AMarginLongerThanTheVideoDoesNotGoNegative()
    {
        IReadOnlyList<double> times = ContactSheet.SpanTimes(1.0, 10, tailMargin: 5.0);

        Assert.All(times, t => Assert.True(t >= 0));
    }

    [Fact]
    public void TimesNeverGoBackwards()
    {
        IReadOnlyList<double> times = ContactSheet.SpanTimes(3.0, 66, tailMargin: 0.1);

        for (int i = 1; i < times.Count; i++)
            Assert.True(times[i] >= times[i - 1]);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(600, 0)]
    [InlineData(600, -1)]
    public void NoDurationOrNoFramesGivesNothing(double duration, int count)
        => Assert.Empty(ContactSheet.SpanTimes(duration, count));

    // --- The shared pane ----------------------------------------------------

    /// The one thing Preview exists to guarantee: both programs targeting the pane
    /// get the same rectangle. A test rather than a comment because the numbers used
    /// to be written out twice.
    [Fact]
    public void ThePreviewPaneIsTheShapeBothProgramsExpect()
    {
        Assert.Equal(946, Preview.Width);
        Assert.Equal(968, Preview.Height);
    }
}

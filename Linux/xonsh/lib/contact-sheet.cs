// =============================================================================
//  contact-sheet.cs — the arithmetic of a contact sheet: the grid, and when to
//  take each frame.
//
//  Included with:
//      #:include lib/contact-sheet.cs
//
//  by video-convert-image, and compiled by the unit tests. Kept out of
//  utilities.cs because nothing else uses it, and utilities.cs is compiled into
//  every program: a mistake here should be able to break one program, not all
//  of them.
//
//  Pure: numbers in, numbers out. Reading the video itself, with ffprobe, stays in
//  video-convert-image.
// =============================================================================

internal static class ContactSheet
{
    /// How to lay a contact sheet out: how many columns and rows fit on the canvas,
    /// and how big one tile is.
    ///
    /// Columns come from `minTileWidth`, because that is the only thing that really
    /// limits a sheet -- past a point the thumbnails stop being recognisable and more
    /// of them is worse, not better. So the starting point is the most columns whose
    /// tiles still clear that floor. Rows then follow from the video's own shape: a
    /// tile is as tall as the aspect makes it, and as many fit as the canvas is tall.
    ///
    /// `minTiles` is a floor on the *count*, not on the grid's shape, and that
    /// distinction is the whole reason this is not two numbers. Requiring "at least 4
    /// columns and 8 rows" works for landscape and falls apart on anything else: a
    /// 9:16 phone video on a 946x968 pane would be forced into 8 rows of squat
    /// landscape tiles, and each portrait frame would shrink to 67 pixels wide inside
    /// a 156 pixel box that was mostly black. Asking instead for at least 32 frames
    /// lets the shape follow the video -- the same pane gives that phone video 8
    /// columns of 4 tall tiles, correctly shaped and nothing wasted.
    ///
    /// When the legible grid is already big enough the loop stops immediately, so the
    /// common case keeps the largest tiles that clear the floor. Only a video whose
    /// shape yields too few frames pays for more columns, and it pays in tile size,
    /// which is the right thing to give up to stay a contact sheet.
    ///
    /// The returned tile divides the canvas rather than matching the aspect ratio
    /// exactly -- it is at least as tall as the aspect needs, so a frame scaled into
    /// it is letterboxed by a few pixels rather than cropped. Nothing is cut off.
    ///
    /// Both tile dimensions come back even. Nothing here strictly requires it, but
    /// every yuv420 encoder downstream does, and an odd tile is a trap waiting for the
    /// first caller that writes something other than webp.
    ///
    /// Pure, and tested, because it decides whether the sheet is readable at all.
    public static (int Columns, int Rows, int TileWidth, int TileHeight) Grid(
        int canvasWidth, int canvasHeight, double aspect, int minTileWidth, int minTiles)
    {
        // A canvas or an aspect that makes no sense yields no grid; the caller skips
        // the file rather than dividing by zero further down.
        if (canvasWidth <= 0 || canvasHeight <= 0 || aspect <= 0) return (0, 0, 0, 0);

        minTileWidth = Math.Max(2, minTileWidth);
        minTiles = Math.Max(1, minTiles);

        // A tile cannot be narrower than the two pixels Even() floors at, which caps
        // how far the search below can go.
        int mostColumns = Math.Max(1, canvasWidth / 2);
        int mostRows = Math.Max(1, canvasHeight / 2);

        int columns = Math.Clamp(canvasWidth / minTileWidth, 1, mostColumns);
        int bestColumns = columns;
        int bestRows = 1;

        // Narrowing the tiles raises both the column and the row count, so the frame
        // count only ever grows from here and the first grid that clears minTiles is
        // also the one with the largest tiles that does.
        for (; columns <= mostColumns; columns++)
        {
            int tileWidth = Even(canvasWidth / columns);
            if (tileWidth < 2) break;

            double wantedHeight = tileWidth / aspect;

            int rows = wantedHeight >= 1 ? (int)(canvasHeight / wantedHeight) : mostRows;
            rows = Math.Clamp(rows, 1, mostRows);

            bestColumns = columns;
            bestRows = rows;

            if (columns * rows >= minTiles) break;
        }

        return (bestColumns, bestRows,
                Even(canvasWidth / bestColumns), Even(canvasHeight / bestRows));
    }

    /// Round down to an even number, with a floor of 2.
    private static int Even(int value) => value < 2 ? 2 : value - (value % 2);

    /// The timestamps to grab `count` frames at so they span the whole of `duration`.
    ///
    /// The centre of each of `count` equal slices, not the start. Starting at zero
    /// wastes a tile on the black frame or studio logo most videos open with, and
    /// leaves the final slice unrepresented -- the last frame would land at
    /// duration - slice rather than near the end. Centres are symmetric: a 600 second
    /// video in 60 tiles gives 5, 15, 25 ... 595.
    ///
    /// `tailMargin` is how far before the end the last usable frame sits, normally one
    /// frame's worth. Asking ffmpeg to seek past the final frame is not an error: it
    /// exits 0 and writes nothing at all. That only bites when the video is shorter
    /// than the sheet is large -- a three second clip sampled 66 times wants frames
    /// 0.045 seconds apart, and its last two timestamps fall beyond the final frame at
    /// 2.9 seconds. Clamping repeats the closing frame instead, which is honest: a
    /// three second clip does not contain 66 distinct moments.
    ///
    /// Pure, and tested, because "the frames come from the whole video and not just
    /// the beginning" is the only thing a contact sheet is really for.
    public static IReadOnlyList<double> SpanTimes(double duration, int count,
                                                  double tailMargin = 0)
    {
        if (duration <= 0 || count <= 0) return [];

        // Never clamp to a negative time, and never let a nonsense margin collapse
        // every sample onto zero.
        double last = Math.Max(0, duration - Math.Max(0, tailMargin));

        double[] times = new double[count];
        double slice = duration / count;

        for (int i = 0; i < count; i++) times[i] = Math.Min(slice * (i + 0.5), last);

        return times;
    }
}

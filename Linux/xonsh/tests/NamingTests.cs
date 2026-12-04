using Xunit;

/// Tests for the code around file-folder-rename's model: taking a name apart,
/// checking what the model said, putting the name back together, and deciding which
/// renames are safe.
///
/// The model is allowed to be wrong; this code is not. Its job is that whatever the
/// model says, no tag or extension is lost, no invented edition is written, and no
/// rename can overwrite or merge two items. Each of those is tested here directly.
public class NamingTests
{
    // --- Split: what the model sees, and what is kept from it ------------------

    [Fact]
    public void SplitsTagsAndExtensionFromTheName()
    {
        NameParts parts = Naming.Split("Max Maven - Penguin Magic Lecture #archive.mkv", isDirectory: false);

        Assert.Equal("Max Maven - Penguin Magic Lecture", parts.Stem);
        Assert.Equal(["#archive"], parts.Tags);
        Assert.Equal(".mkv", parts.Extension);
    }

    [Fact]
    public void KeepsTagsInOrderAndEachOnce()
        => Assert.Equal(["#seen", "#archive"],
                        Naming.Split("Inferno #seen #archive #seen.epub", isDirectory: false).Tags);

    [Fact]
    public void TakesATagFromTheMiddleOfAName()
        => Assert.Equal("Inferno by John Doe",
                        Naming.Split("Inferno #seen by John Doe.epub", isDirectory: false).Stem);

    [Fact]
    public void AHashInsideAWordIsNotATag()
    {
        NameParts parts = Naming.Split("C# Programming.pdf", isDirectory: false);

        Assert.Equal("C# Programming", parts.Stem);
        Assert.Empty(parts.Tags);
    }

    [Fact]
    public void AHashBeforeADigitIsNotATag()
        => Assert.Empty(Naming.Split("#1 Bestseller.epub", isDirectory: false).Tags);

    [Fact]
    public void AFolderHasNoExtensionWhateverItsDots()
    {
        NameParts parts = Naming.Split("Mr. Robot S01", isDirectory: true);

        Assert.Equal("Mr. Robot S01", parts.Stem);
        Assert.Equal("", parts.Extension);
    }

    [Theory]
    [InlineData("Lectures Vol. 1")]     // a space: not an extension
    [InlineData("Report 1.001")]        // digits only: not an extension
    [InlineData("README")]              // no dot at all
    public void SomethingThatIsNotAnExtensionStaysInTheName(string name)
    {
        NameParts parts = Naming.Split(name, isDirectory: false);

        Assert.Equal(name, parts.Stem);
        Assert.Equal("", parts.Extension);
    }

    [Fact]
    public void TarTravelsWithItsCompressionSuffix()
    {
        NameParts parts = Naming.Split("backup.tar.gz", isDirectory: false);

        Assert.Equal("backup", parts.Stem);
        Assert.Equal(".tar.gz", parts.Extension);
    }

    // --- ConfirmEdition: an edition is kept only if the name states it -----------

    [Theory]
    [InlineData("Inferno John Doe Second Edition", "2E", "2E")]
    [InlineData("Calculus 3rd ed. - Stewart", "3E", "3E")]
    [InlineData("Operating System Concepts, Ed. 10 - Silberschatz", "10E", "10E")]
    [InlineData("Linear Algebra Done Right 3e Axler", "3E", "3E")]
    [InlineData("Absolute Java 6/e Walter Savitch", "6E", "6E")]
    [InlineData("Harrison's Principles, Volume 2, 21st Edition", "21E", "21E")]
    [InlineData("Chemistry Edition 2 Zumdahl", "2E", "2E")]
    [InlineData("Inferno 2E - John Doe", "2E", "2E")]                  // a second run
    [InlineData("Inferno John Doe Second Edition", "Second Edition", "2E")]  // spelt out
    [InlineData("Inferno John Doe Second Edition", "2nd", "2E")]
    public void KeepsAnEditionTheNameStates(string original, string proposed, string expected)
        => Assert.Equal(expected, Naming.ConfirmEdition(original, proposed));

    [Theory]
    [InlineData("The Hard Thing About Hard Things -- Horowitz, Ben", "2E")]  // seen in testing
    [InlineData("Richard Feynman - Lectures on Physics Vol 1", "1E")]         // a volume
    [InlineData("The Oxford Handbook of Free Will, ed. Robert Kane", "2E")]   // an editor
    [InlineData("Calculus 3rd ed. - Stewart", "4E")]                          // wrong number
    [InlineData("Blade Runner 1982 1080p BluRay x264", "10E")]
    public void DropsAnEditionTheNameDoesNotState(string original, string proposed)
        => Assert.Equal("", Naming.ConfirmEdition(original, proposed));

    [Fact]
    public void AFirstEditionIsNotWorthATag()
        => Assert.Equal("", Naming.ConfirmEdition("Dune First Edition", "1E"));

    [Fact]
    public void NoClaimMeansNoEdition()
        => Assert.Equal("", Naming.ConfirmEdition("Calculus 3rd ed.", ""));

    // --- FirstAuthor --------------------------------------------------------------

    [Fact]
    public void TakesTheFirstOfAList()
        => Assert.Equal("Gamma", Naming.FirstAuthor("Gamma, Helm, Johnson, Vlissides"));

    [Fact]
    public void LeavesLastnameFirstnameAlone()
        => Assert.Equal("Horowitz, Ben", Naming.FirstAuthor("Horowitz, Ben"));

    [Fact]
    public void ClosesUpSpaces()
        => Assert.Equal("John Doe", Naming.FirstAuthor("  John   Doe "));

    // --- Compose --------------------------------------------------------------------

    [Fact]
    public void ComposesEveryPart()
        => Assert.Equal("Inferno 2E - John Doe #seen #archive.mkv",
                        Naming.Compose("Inferno", "2E", "John Doe", ["#seen", "#archive"], ".mkv"));

    [Fact]
    public void LeavesOutWhatIsEmpty()
        => Assert.Equal("Blade Runner.mkv", Naming.Compose("Blade Runner", "", "", [], ".mkv"));

    [Fact]
    public void AFolderGetsNoExtension()
        => Assert.Equal("Mr Robot - Sam Esmail", Naming.Compose("Mr Robot", "", "Sam Esmail", [], ""));

    [Fact]
    public void NoTitleMeansNoName()
        => Assert.Equal("", Naming.Compose("  ", "2E", "John Doe", ["#seen"], ".mkv"));

    [Fact]
    public void DropsAnAuthorThatRepeatsTheTitle()
        => Assert.Equal("A Brief History of Time.epub",
                        Naming.Compose("A Brief History of Time", "", "a brief history of time", [], ".epub"));

    [Fact]
    public void ASlashCannotReachTheName()
        => Assert.Equal("AC-DC Live", Naming.Compose("AC/DC Live", "", "", [], ""));

    [Fact]
    public void TidiesWhatTheModelWrote()
        => Assert.Equal("Inferno - John Doe.mkv",
                        Naming.Compose(" - Inferno\t - ", "", " John   Doe,", [], ".mkv"));

    [Fact]
    public void PutsTagsAndExtensionBackExactly()
        => Assert.Equal("Inferno #Seen.MKV", Naming.Compose("Inferno", "", "", ["#Seen"], ".MKV"));

    // --- Problem: names that cannot be used ------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\tb")]
    [InlineData(" Inferno.mkv")]
    [InlineData("Inferno.mkv ")]
    public void RefusesAnUnusableName(string name)
        => Assert.NotNull(Naming.Problem(name));

    [Fact]
    public void AcceptsAnOrdinaryName()
        => Assert.Null(Naming.Problem("Penguin Magic Lecture - Max Maven #archive.mkv"));

    [Fact]
    public void MeasuresLengthInBytes()
    {
        Assert.Null(Naming.Problem(new string('a', 255)));
        Assert.NotNull(Naming.Problem(new string('a', 256)));

        // 85 characters, but three bytes each: 255 fits, 258 does not.
        Assert.Null(Naming.Problem(new string('日', 85)));
        Assert.NotNull(Naming.Problem(new string('日', 86)));
    }

    // --- Check: which renames are safe ---------------------------------------------

    private static readonly Func<string, string, bool> NothingTaken = (_, _) => false;

    [Fact]
    public void RenamesWhatIsSafe()
    {
        RenameStep step = Assert.Single(Naming.Check([("/m/a.mkv", "A - B.mkv")], NothingTaken));

        Assert.Equal(RenameVerdict.Rename, step.Verdict);
        Assert.Equal("/m/A - B.mkv", step.Target);
    }

    [Fact]
    public void AnUnchangedNameIsNotARename()
        => Assert.Equal(RenameVerdict.Unchanged,
                        Assert.Single(Naming.Check([("/m/A - B.mkv", "A - B.mkv")], NothingTaken)).Verdict);

    [Fact]
    public void RefusesAnInvalidName()
        => Assert.Equal(RenameVerdict.Refused,
                        Assert.Single(Naming.Check([("/m/a.mkv", "a/b.mkv")], NothingTaken)).Verdict);

    [Fact]
    public void RefusesATakenName()
    {
        RenameStep step = Assert.Single(Naming.Check([("/m/a.mkv", "b.mkv")], (_, _) => true));

        Assert.Equal(RenameVerdict.Refused, step.Verdict);
        Assert.Contains("already exists", step.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesEveryItemGivenTheSameName()
    {
        IReadOnlyList<RenameStep> steps = Naming.Check(
            [("/m/vol1.epub", "Lectures.epub"), ("/m/vol2.epub", "Lectures.epub"), ("/m/c.epub", "C.epub")],
            NothingTaken);

        Assert.Equal([RenameVerdict.Refused, RenameVerdict.Refused, RenameVerdict.Rename],
                     steps.Select(step => step.Verdict));
    }

    [Fact]
    public void NamesThatDifferOnlyInCaseCollide()
    {
        IReadOnlyList<RenameStep> steps = Naming.Check(
            [("/m/a.mkv", "Inferno.mkv"), ("/m/b.mkv", "inferno.mkv")], NothingTaken);

        Assert.All(steps, step => Assert.Equal(RenameVerdict.Refused, step.Verdict));
    }

    [Fact]
    public void TheSameNameInDifferentFoldersIsFine()
    {
        IReadOnlyList<RenameStep> steps = Naming.Check(
            [("/m/one/a.mkv", "Inferno.mkv"), ("/m/two/a.mkv", "Inferno.mkv")], NothingTaken);

        Assert.All(steps, step => Assert.Equal(RenameVerdict.Rename, step.Verdict));
    }

    [Fact]
    public void AsksWhetherTakenWithTheSourceAndTarget()
    {
        List<(string, string)> asked = [];
        Naming.Check([("/m/a.mkv", "b.mkv")], (source, target) => { asked.Add((source, target)); return false; });

        Assert.Equal([("/m/a.mkv", "/m/b.mkv")], asked);
    }

    // --- ExecutionOrder -------------------------------------------------------------

    [Fact]
    public void RenamesWhatIsInsideAFolderBeforeTheFolder()
    {
        IReadOnlyList<RenameStep> order = Naming.ExecutionOrder(
        [
            new RenameStep("/m/Folder", "New Folder", RenameVerdict.Rename),
            new RenameStep("/m/Folder/file.mkv", "File.mkv", RenameVerdict.Rename),
        ]);

        Assert.Equal(["/m/Folder/file.mkv", "/m/Folder"], order.Select(step => step.Source));
    }
}

/// The plan file passed between file-folder-rename and its -tui.
public class PlanTests
{
    [Fact]
    public void ARoundTripKeepsEveryField()
    {
        PlanItem[] items =
        [
            new("/m/Max Maven - Penguin Magic Lecture #archive.mkv", "Penguin Magic Lecture - Max Maven #archive.mkv"),
            new("/m/日本語 \"quoted\".epub", "日本語 \"quoted\".epub", "the model found no name in it"),
        ];

        Assert.Equal(items, Naming.ReadPlanJson(Naming.PlanJson("ornith-1.5:9b", items)));
    }

    [Fact]
    public void ANoteIsOptional()
        => Assert.Equal("", Assert.Single(Naming.ReadPlanJson("""{"items":[{"path":"/a","name":"b"}]}""")).Note);

    [Fact]
    public void RefusesSomethingThatIsNotAPlan()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => Naming.ReadPlanJson("not json"));
        Assert.Throws<KeyNotFoundException>(() => Naming.ReadPlanJson("""{"things":[]}"""));
        Assert.Throws<KeyNotFoundException>(() => Naming.ReadPlanJson("""{"items":[{"path":"/a"}]}"""));
    }

}

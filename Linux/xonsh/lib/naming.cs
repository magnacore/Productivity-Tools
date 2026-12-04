// =============================================================================
//  naming.cs — the parts of renaming that code is responsible for, not a model.
//
//  Included with:
//      #:include lib/naming.cs
//
//  by file-folder-rename and file-folder-rename-tui, and compiled by the unit tests.
//  Kept out of utilities.cs because nothing else uses it, and utilities.cs is
//  compiled into every program.
//
//  file-folder-rename asks a language model to read a messy name and say which
//  words are the title and which are the author. Everything around that is here,
//  and none of it trusts the model: the #tags and extension are taken off before it
//  sees the name and put back afterwards untouched, an edition it claims is only
//  kept if the name really states one, and no rename happens whose target is
//  invalid, already taken, or shared with another item in the same run.
//
//  Also the plan file the two pass between them: the program writes the names it
//  proposes, the wrapper lets each be reviewed and writes back the ones accepted,
//  and the program renames from that.
//
//  Pure: strings in, strings out, no disk and no network. Whether a target is
//  already taken is asked through a function the caller passes in, which is what
//  lets the guards against overwriting be tested without a filesystem.
//
//  Depends on utilities.cs (Fs.SplitExt), which every program includes anyway.
// =============================================================================

using System.Text.Json;
using System.Text.RegularExpressions;

/// A name taken apart: what the model is shown, and what is kept away from it.
/// `Extension` includes its dot, and is empty for a folder or an extensionless file.
internal sealed record NameParts(string Stem, IReadOnlyList<string> Tags, string Extension);

/// What happens to one item.
internal enum RenameVerdict
{
    /// Rename it to the new name.
    Rename,

    /// The new name is the name it already has.
    Unchanged,

    /// Not renamed, for the reason given.
    Refused,
}

/// One item of a rename run, checked. `Name` is a bare name, not a path: an item is
/// only ever renamed where it already lives.
internal sealed record RenameStep(string Source, string Name, RenameVerdict Verdict, string Reason = "")
{
    /// Where the item ends up.
    public string Target => Path.Join(Path.GetDirectoryName(Source), Name);
}

/// One item of a plan: a full path, the name it should have, and why there is no
/// proposal when there is not (in which case `Name` is its current name).
internal sealed record PlanItem(string Path, string Name, string Note = "");

internal static partial class Naming
{
    /// The longest name ext4, btrfs and xfs accept, counted in bytes rather than
    /// characters -- a title in Devanagari or Japanese runs out of room three times
    /// faster than one in English.
    public const int MaxNameBytes = 255;

    // --- Taking a name apart ----------------------------------------------------

    /// Split a file or folder name into the part a model should read, its #tags, and
    /// its extension.
    ///
    /// Tags are the convention file-tag writes: "#word" standing on its own, kept in
    /// the order they appear and each once. A '#' inside a word is not one -- "C#
    /// Programming" keeps its title -- and neither is one followed by a digit, so "#1
    /// Bestseller" stays words rather than becoming a tag.
    ///
    /// A folder has no extension, however many dots it has: "Mr. Robot S01" is a name.
    /// A file's extension has to look like one -- letters and digits, no spaces, at
    /// least one letter -- so "Lectures Vol. 1" keeps its "Vol. 1". ".tar" travels
    /// with the compression suffix after it, so "backup.tar.gz" is not renamed to
    /// "Backup.gz" and left unopenable.
    public static NameParts Split(string name, bool isDirectory)
    {
        string stem = name;
        string extension = string.Empty;

        if (!isDirectory)
        {
            (string candidateStem, string candidateExt) = Fs.SplitExt(name);

            if (ExtensionPattern().IsMatch(candidateExt))
            {
                stem = candidateStem;
                extension = candidateExt;

                if (stem.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
                {
                    extension = stem[^4..] + extension;
                    stem = stem[..^4];
                }
            }
        }

        List<string> tags = [];

        foreach (Match match in TagPattern().Matches(stem))
        {
            if (!tags.Contains(match.Value, StringComparer.Ordinal)) tags.Add(match.Value);
        }

        stem = Collapse(TagPattern().Replace(stem, " "));

        return new NameParts(stem, tags, extension);
    }

    // --- Checking what the model said --------------------------------------------

    /// The edition to use: the model's, but only if the original name really states
    /// that edition.
    ///
    /// A model asked for an edition will sometimes supply one that is not there. Seen
    /// in testing: "2E" for a book with no edition at all, and "1E" for "Vol. 1" and
    /// for "ed. Robert Kane" (an editor). An invented edition written into a filename
    /// is worse than a missing one -- it looks authoritative and nothing flags it --
    /// so the claim is checked against the name, and dropped unless the same number
    /// appears there as an edition.
    ///
    /// The model's answer is read leniently ("2E", "2nd", "Second Edition" all mean
    /// two), since its job was to find the edition rather than spell it. A first
    /// edition is never worth a tag. Returns "2E", "10E" and so on, or "".
    public static string ConfirmEdition(string original, string proposed)
    {
        int claimed = EditionNumber(proposed);
        if (claimed < 2) return string.Empty;

        foreach (Match match in EditionPattern().Matches(original))
        {
            if (MatchedNumber(match) == claimed)
                return claimed.ToString(CultureInfo.InvariantCulture) + "E";
        }

        return string.Empty;
    }

    /// The number in an edition as a model might write it, or 0 when there is none.
    public static int EditionNumber(string text)
    {
        string value = text ?? string.Empty;

        Match digits = DigitsPattern().Match(value);
        if (digits.Success) return int.Parse(digits.Value, CultureInfo.InvariantCulture);

        for (int i = 0; i < OrdinalWords.Length; i++)
        {
            if (value.Contains(OrdinalWords[i], StringComparison.OrdinalIgnoreCase)) return i + 1;
        }

        return 0;
    }

    /// The first of a list of people. Two or more commas is a list; one comma is a
    /// single "Lastname, Firstname" and is left for the model to have turned around.
    public static string FirstAuthor(string author)
    {
        string clean = Collapse(author ?? string.Empty);
        return clean.Count(c => c == ',') >= 2 ? clean.Split(',')[0].Trim() : clean;
    }

    // --- Putting a name together -------------------------------------------------

    /// "<title> <edition> - <author> <tags><extension>", leaving out whatever is
    /// empty. Returns "" when there is no title, which the caller treats as "no
    /// proposal" rather than renaming something to nothing.
    ///
    /// The title and author are tidied, because they came from a model: control
    /// characters go, '/' becomes '-' because no name may contain one, runs of spaces
    /// close up, and stray separators at either end are trimmed. An author identical
    /// to the title is dropped -- a model that cannot find a person sometimes repeats
    /// the title instead. The tags and extension are put back exactly as they were.
    public static string Compose(string title, string edition, string author,
                                 IReadOnlyList<string> tags, string extension)
    {
        string cleanTitle = Tidy(title);
        if (cleanTitle.Length == 0) return string.Empty;

        string cleanAuthor = Tidy(author);
        if (string.Equals(cleanAuthor, cleanTitle, StringComparison.OrdinalIgnoreCase))
            cleanAuthor = string.Empty;

        StringBuilder name = new(cleanTitle);
        if (edition.Length > 0) name.Append(' ').Append(edition);
        if (cleanAuthor.Length > 0) name.Append(" - ").Append(cleanAuthor);
        foreach (string tag in tags) name.Append(' ').Append(tag);
        name.Append(extension);

        return name.ToString();
    }

    // --- Checking a name before it is used ----------------------------------------

    /// Why a name cannot be used as a file or folder name, or null if it can.
    ///
    /// Covers what the filesystem refuses outright ('/', NUL, too long) and what it
    /// would accept but nobody wants: an empty or whitespace name, "." and "..",
    /// control characters, and leading or trailing spaces, which make a file that
    /// looks like another and cannot be typed.
    public static string? Problem(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "the name is empty";
        if (name is "." or "..") return $"\"{name}\" is not a usable name";
        if (name.Contains('/', StringComparison.Ordinal)) return "a name cannot contain '/'";
        if (name.Any(char.IsControl)) return "the name contains a control character";
        if (name != name.Trim()) return "the name starts or ends with a space";
        if (Encoding.UTF8.GetByteCount(name) > MaxNameBytes)
            return $"the name is longer than {MaxNameBytes} bytes";

        return null;
    }

    /// Decide, for every item in a run, whether it can be renamed safely.
    ///
    /// `taken(source, target)` answers whether the target is already in use by
    /// something other than the source itself. It is passed in rather than asked of
    /// the disk here so that this, the part that guards against overwriting, can be
    /// tested without a filesystem.
    ///
    /// Refused, with the reason:
    ///   - a name that Problem() rejects;
    ///   - a target already taken on disk -- including by another item in this run,
    ///     even one about to move away, because a chain of renames that only works in
    ///     the right order is a chain that loses a file when one link fails;
    ///   - two or more items given the same target. All of them are refused, not all
    ///     but one: which one deserved the name is not something to guess.
    ///
    /// Targets are compared ignoring case. On a case-sensitive filesystem that is
    /// stricter than necessary, but on a case-insensitive one (a USB stick, a phone)
    /// "Inferno.mkv" and "inferno.mkv" are one file, and the cost of being strict
    /// is a refusal where the cost of not being is an overwrite.
    public static IReadOnlyList<RenameStep> Check(
        IReadOnlyList<(string Source, string Name)> items, Func<string, string, bool> taken)
    {
        RenameStep[] steps = new RenameStep[items.Count];
        Dictionary<string, List<int>> byTarget = new(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < items.Count; i++)
        {
            (string source, string name) = items[i];
            RenameStep step = new(source, name, RenameVerdict.Rename);

            string? problem = Problem(name);

            if (problem is not null)
                step = step with { Verdict = RenameVerdict.Refused, Reason = problem };
            else if (string.Equals(name, Path.GetFileName(source), StringComparison.Ordinal))
                step = step with { Verdict = RenameVerdict.Unchanged };
            else if (taken(source, step.Target))
                step = step with { Verdict = RenameVerdict.Refused, Reason = $"\"{name}\" already exists" };

            steps[i] = step;

            if (step.Verdict == RenameVerdict.Rename)
            {
                string key = Path.GetFullPath(step.Target);
                if (!byTarget.TryGetValue(key, out List<int>? group)) byTarget[key] = group = [];
                group.Add(i);
            }
        }

        foreach (List<int> group in byTarget.Values.Where(group => group.Count > 1))
        {
            foreach (int i in group)
            {
                steps[i] = steps[i] with
                {
                    Verdict = RenameVerdict.Refused,
                    Reason = $"{group.Count} items would all be named \"{steps[i].Name}\"",
                };
            }
        }

        return steps;
    }

    /// The order to carry out renames in: deepest paths first.
    ///
    /// When a folder and something inside it are both being renamed, the thing inside
    /// has to go first -- renaming the folder first would leave the inner item's path
    /// pointing at a folder that no longer has that name.
    public static IReadOnlyList<RenameStep> ExecutionOrder(IEnumerable<RenameStep> steps)
        => [.. steps.OrderByDescending(step => Path.GetFullPath(step.Source)
                                                   .Count(c => c == Path.DirectorySeparatorChar))
                    .ThenBy(step => step.Source, StringComparer.Ordinal)];

    // --- The plan file -------------------------------------------------------------

    /// A plan as JSON: which model proposed it, and each item's path, name and note.
    ///
    /// Indented, because a person may well open it -- it is the record of what a run
    /// intended. Written field by field: reflection based serialisation raises trimming
    /// warnings, and this is exactly what lands on disk.
    public static string PlanJson(string model, IReadOnlyList<PlanItem> items)
    {
        using MemoryStream buffer = new();

        using (Utf8JsonWriter json = new(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("model", model);
            json.WriteStartArray("items");

            foreach (PlanItem item in items)
            {
                json.WriteStartObject();
                json.WriteString("path", item.Path);
                json.WriteString("name", item.Name);
                if (item.Note.Length > 0) json.WriteString("note", item.Note);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// The items of a plan written by PlanJson, possibly edited since.
    ///
    /// Throws JsonException when it is not JSON, and KeyNotFoundException or
    /// InvalidOperationException when it is JSON but not shaped like a plan -- a plan
    /// that cannot be read exactly is not one to rename files from.
    public static IReadOnlyList<PlanItem> ReadPlanJson(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        List<PlanItem> items = [];

        foreach (JsonElement item in document.RootElement.GetProperty("items").EnumerateArray())
        {
            string note = item.TryGetProperty("note", out JsonElement value) ? value.GetString() ?? "" : "";

            items.Add(new PlanItem(item.GetProperty("path").GetString() ?? string.Empty,
                                   item.GetProperty("name").GetString() ?? string.Empty,
                                   note));
        }

        return items;
    }

    // --- Helpers --------------------------------------------------------------------

    private static readonly string[] OrdinalWords =
        ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth"];

    /// The number an EditionPattern match stands for.
    private static int MatchedNumber(Match match)
    {
        if (match.Groups["word"].Success)
            return Array.FindIndex(OrdinalWords, w => w.Equals(match.Groups["word"].Value,
                                                                StringComparison.OrdinalIgnoreCase)) + 1;

        foreach (string group in (string[])["n1", "n2", "n3"])
        {
            if (match.Groups[group].Success)
                return int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        }

        return 0;
    }

    /// Model output made safe to put in a name.
    private static string Tidy(string text)
    {
        string clean = new((text ?? string.Empty).Where(c => !char.IsControl(c)).ToArray());
        return Collapse(clean.Replace('/', '-')).Trim(' ', '-', ',', ';', ':', '_');
    }

    /// Runs of whitespace closed up to one space, and the ends trimmed.
    private static string Collapse(string text) => WhitespaceRun().Replace(text, " ").Trim();

    /// A "#tag" standing on its own: after the start or a space, and starting with a
    /// letter or underscore.
    [GeneratedRegex(@"(?<=^|\s)#[\p{L}_][\p{L}\p{N}_-]*")]
    private static partial Regex TagPattern();

    /// What an extension looks like: up to ten letters and digits, at least one a letter.
    [GeneratedRegex(@"^\.(?=[A-Za-z0-9]*[A-Za-z])[A-Za-z0-9]{1,10}$")]
    private static partial Regex ExtensionPattern();

    /// An edition stated in a name, in the spellings real names use:
    ///   "2nd ed." "2nd edn" "Second Edition"   an ordinal, then the word
    ///   "Ed. 10" "Edition 2"                    the word, then a number
    ///   "3e" "2E" "6/e"                         the compact forms
    /// A number has to be attached. "ed." on its own beside a person's name means
    /// editor, and is not matched.
    [GeneratedRegex(
        @"\b(?:(?<word>first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth)" +
        @"|(?<n1>\d{1,2})(?:st|nd|rd|th))\s*(?:ed|edn|edition)\b" +
        @"|\b(?:ed|edn|edition)\.?\s*(?<n2>\d{1,2})\b" +
        @"|\b(?<n3>\d{1,2})\s?(?:/e|e)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex EditionPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();

    [GeneratedRegex(@"\d{1,3}")]
    private static partial Regex DigitsPattern();
}

// =============================================================================
//  utilities.cs — shared library for the C# productivity suite.
//
//  Every script pulls this in with:
//      #:include utilities.cs
//
//  `#:include` adds this file as a Compile item in the SAME compilation as the
//  including script. That means every type mentioned anywhere in here must
//  resolve in every script that includes it. So this file may reference ONLY
//  the BCL and Spectre.Console — nothing else. Terminal.Gui helpers live in the
//  separate `tui.cs`, which only the dialog wrappers include.
//
//  This file declares types only (no top-level statements), so that including
//  scripts can keep using top-level statements themselves.
//
//  Ported from the xonsh originals in ../Xonsh, which remain the reference for
//  behaviour this suite is meant to reproduce.
//
//  Analyzer posture: this file is clean under `AnalysisMode=All` apart from two
//  rules it deliberately violates.
//
//    CA1308 (prefer ToUpperInvariant) — the rule guards against lossy casing in
//      security comparisons. Here lowercasing IS the requirement: Slug() produces
//      filenames, and a case-insensitive filesystem would let "Report.pdf" and
//      "report.pdf" overwrite each other.
//
//    CA1050 (declare types in namespaces) — these types are #include'd into 88
//      programs that use them from top-level statements. A namespace would mean a
//      `using` line in every one of them, for no benefit inside a single-file app.
// =============================================================================

global using Spectre.Console;
global using System.Diagnostics;
global using System.Globalization;
global using System.Text;

using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

// =============================================================================
//  Paths — every hardcoded location in the suite, in one place.
// =============================================================================
internal static class Paths
{
    public static string Home { get; } =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string LocalBin => Path.Combine(Home, ".local", "bin");

    /// Where the Oxygen notification sounds live. Read by Snd, not by the programs.
    internal static string SoundTheme => Path.Combine(LocalBin, "oxygen-sound-theme");

    public static string ProductivitySystem => Path.Combine(Home, "Productivity_System");

    /// The inbox that clipboard-*, video-process and friends drop files into.
    public static string TaskCaptureBin =>
        Path.Combine(ProductivitySystem, "01 TASK CAPTURE BIN", "00 COPY TO HDD");

    public static string SensitiveData => Path.Combine(Home, "Documents", "SENSITIVE DATA");
    public static string Backups       => Path.Combine(Home, "Backups");
    public static string Downloads     => Path.Combine(Home, "Downloads");

    /// State stamps written by the backup scripts (`date > ~/.local/state/shortcut/x.txt`).
    public static string ShortcutState => Path.Combine(Home, ".local", "state", "shortcut");

    /// The current user name, for the `/media/$USER/...` paths the backup scripts use.
    public static string User { get; } =
        Environment.GetEnvironmentVariable("USER")
        ?? Environment.GetEnvironmentVariable("LOGNAME")
        ?? Environment.UserName;

    public static string Media => Path.Combine("/media", User);

    // --- Identity of the running script (works under the shebang launcher) ---

    /// Only ScriptDir is derived from this; nothing outside this class needs it.
    private static string ScriptPath { get; } =
        AppContext.GetData("EntryPointFilePath") as string ?? Environment.ProcessPath ?? "script";

    public static string ScriptDir { get; } =
        AppContext.GetData("EntryPointFileDirectoryPath") as string
        ?? Path.GetDirectoryName(ScriptPath) ?? ".";
}

// =============================================================================
//  Preview — the shape of a page meant to be read in a file manager's preview
//  pane, rather than printed.
// =============================================================================

/// The canvas every program targets when its output exists to be glanced at in a
/// file manager rather than opened.
///
/// epub-convert-multiple was the first to need it: a Calibre PDF at the default
/// print page size is unreadable in a preview pane, so it asks for a small
/// e-reader-shaped page with large type instead. video-convert-image targets the
/// same rectangle in pixels, so a contact sheet and a converted book sit side by
/// side in the same pane at the same size.
///
/// The two programs had the numbers written out separately, which is how they
/// would have drifted apart the first time one of them was tuned. They are here so
/// that changing the pane changes both.
///
/// Unitless on purpose. epub-convert-multiple hands them to ebook-convert as
/// PostScript points and video-convert-image uses them as pixels; what they have
/// in common is the rectangle, not the unit.
internal static class Preview
{
    public const int Width = 946;
    public const int Height = 968;
}

// =============================================================================
//  Ui — replaces Python `rich` and `simple_term_menu`.
// =============================================================================
internal static class Ui
{
    /// console.rule(f"[bold cyan]{title}", style="cyan")
    ///
    /// The title is escaped, because titles are built from file names and tags
    /// and a stray '[' would otherwise be read as markup and throw.
    public static void Begin(string title, string style = "cyan") =>
        AnsiConsole.Write(new Rule($"[bold {style}]{Esc(title)}[/]").RuleStyle(style));

    /// console.rule(style="cyan") — the closing bookend every script prints.
    public static void End(string style = "cyan") =>
        AnsiConsole.Write(new Rule().RuleStyle(style));

    // --- Printing ------------------------------------------------------------

    /// Write a line of Spectre markup. Safe to call from inside a Track: Spectre
    /// scrolls it above the live progress bar, the way rich's print() does.
    ///
    /// Takes markup, so any interpolated file name needs Esc(). The colour
    /// helpers below escape for you and are the better choice for plain text.
    public static void Line(string markup) => AnsiConsole.MarkupLine(markup);

    public static void Ok(string text)   => AnsiConsole.MarkupLine($"[green]{Esc(text)}[/]");
    public static void Good(string text) => AnsiConsole.MarkupLine($"[bold green]{Esc(text)}[/]");
    public static void Warn(string text) => AnsiConsole.MarkupLine($"[yellow]{Esc(text)}[/]");
    public static void Err(string text)  => AnsiConsole.MarkupLine($"[bold red]{Esc(text)}[/]");
    public static void Info(string text) => AnsiConsole.MarkupLine($"[bold cyan]{Esc(text)}[/]");

    /// Escape text that must not be read as Spectre markup (filenames with [ ]).
    public static string Esc(string text) => Markup.Escape(text ?? string.Empty);

    /// Above this many options a menu offers type-to-search.
    private const int SearchThreshold = 7;

    /// True when we own a real terminal. Prompts are only usable when this holds.
    public static bool Interactive => AnsiConsole.Profile.Capabilities.Interactive;

    // --- Progress ------------------------------------------------------------

    /// rich.progress.track(items, description=...)
    public static void Track<T>(IEnumerable<T> items, string description, Action<T> body)
        => Track(items, description, (item, _) => body(item));

    /// Same, with the zero-based index of the item.
    public static void Track<T>(IEnumerable<T> items, string description, Action<T, int> body)
    {
        IList<T> list = items as IList<T> ?? items.ToList();
        if (list.Count == 0) return;

        AnsiConsole.Progress()
            .AutoClear(false)
            .Columns(ProgressColumns())
            .Start(ctx =>
            {
                ProgressTask task = ctx.AddTask(description, maxValue: list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    body(list[i], i);
                    task.Increment(1);
                }
            });
    }

    /// Like Track, but runs the items concurrently. For per-item work dominated by
    /// a subprocess — ffmpeg, cwebp, pdftotext — this turns a serial wait into a
    /// parallel one.
    ///
    /// Writing to the console from the body is safe: Spectre serialises its own
    /// output, so messages still arrive intact above the bar. Their *order*
    /// becomes arbitrary, which is the one visible difference from Track.
    public static void TrackParallel<T>(IReadOnlyList<T> items, string description,
                                        Action<T> body, int? maxParallel = null)
        => TrackParallel(items, description, item => { body(item); return 0; }, maxParallel);

    /// The same, collecting a result per item in the original order.
    public static IReadOnlyList<TResult> TrackParallel<T, TResult>(
        IReadOnlyList<T> items, string description, Func<T, TResult> body,
        int? maxParallel = null)
    {
        TResult[] results = new TResult[items.Count];
        if (items.Count == 0) return results;

        AnsiConsole.Progress()
            .AutoClear(false)
            .Columns(ProgressColumns())
            .Start(ctx =>
            {
                ProgressTask task = ctx.AddTask(description, maxValue: items.Count);
                Lock gate = new();

                Parallel.For(0, items.Count,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = maxParallel ?? Environment.ProcessorCount
                    },
                    i =>
                    {
                        results[i] = body(items[i]);
                        // ProgressTask is not thread safe.
                        lock (gate) task.Increment(1);
                    });
            });

        return results;
    }

    /// An overall bar plus a bar per item, with the items processed concurrently.
    ///
    /// The overall bar is created first but every per-item bar is inserted *before*
    /// it, so it stays the bottom-most row however many items are in flight. That is
    /// what makes a long run readable: once there are more items than the terminal
    /// has rows the finished bars scroll up out of view, and the overall bar stays
    /// at the bottom where it can still be seen.
    ///
    /// `body` is handed a factory. Call it with a description and a maximum to get
    /// back an `advance` callback for that item's own bar, then call that with how
    /// much to move it on by — 1 per unit of work when the item counts its own
    /// steps, or the difference since last time when the item reports a percentage.
    /// It is safe to call from the worker thread, because the locking is in here
    /// rather than in the caller.
    ///
    /// Finished bars are stopped, not removed, so they stay on screen as a record of
    /// what was done. Accumulating them only stays tidy because every description is
    /// padded to one width by FitDescription — Spectre sizes the description column
    /// to the widest one currently shown, so ragged descriptions would drag every bar
    /// rightwards to meet the longest name in the run.
    public static void Track2<T>(IReadOnlyList<T> items, string overallDescription,
                                 Action<T, Func<string, int, Action<double>>> body,
                                 int? maxParallel = null)
    {
        if (items.Count == 0) return;

        AnsiConsole.Progress()
            .AutoClear(false)
            .Columns(ProgressColumns())
            .Start(ctx =>
            {
                ProgressTask overall = ctx.AddTask(overallDescription, maxValue: items.Count);

                // One lock over every mutation of the progress state. AddTaskBefore
                // rewrites the shared task list while the render thread is reading
                // it, and ProgressTask is not thread safe. It is held for a few
                // microseconds at a time, so the contention is not worth avoiding.
                Lock gate = new();

                Parallel.For(0, items.Count,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = maxParallel ?? Environment.ProcessorCount
                    },
                    i =>
                    {
                        List<ProgressTask> mine = new();

                        body(items[i], (description, max) =>
                        {
                            ProgressTask task;
                            lock (gate)
                            {
                                task = ctx.AddTaskBefore(description, overall,
                                                         autoStart: true, maxValue: max);
                                mine.Add(task);
                            }
                            return amount => { lock (gate) task.Increment(amount); };
                        });

                        lock (gate)
                        {
                            foreach (ProgressTask task in mine) task.StopTask();
                            overall.Increment(1);
                        }
                    });
            });
    }

    /// A bar driven by an accumulating quantity rather than an item count —
    /// media-length-move fills it with seconds of media until the target is hit.
    /// The body receives an `advance` callback and returns when it is done.
    public static void Meter(string description, double total, Action<Action<double>> body)
    {
        AnsiConsole.Progress()
            .AutoClear(false)
            .Columns(ProgressColumns())
            .Start(ctx =>
            {
                ProgressTask task = ctx.AddTask(description, maxValue: total <= 0 ? 1 : total);
                body(amount => task.Increment(amount));
                task.Value = task.MaxValue;
            });
    }

    /// The column set every bar in the suite uses. Matches what rich's `track` showed
    /// in the xonsh originals: description, bar, percentage, estimated time remaining.
    ///
    /// The time reads `--:--:--` until there are enough samples to estimate from, and
    /// `00:00:00` once the task is finished — the bars are kept on screen
    /// (AutoClear(false)), so a completed one holds that zero rather than the total.
    private static ProgressColumn[] ProgressColumns() =>
    [
        // Left-aligned, as rich's TextColumn is. Spectre right-aligns by default,
        // which only shows up when a Progress holds bars whose descriptions differ
        // in length — the shorter ones get shoved right to meet the longest.
        new TaskDescriptionColumn { Alignment = Justify.Left },
        new ProgressBarColumn(),
        new PercentageColumn(),
        new RemainingTimeColumn(),
        new SpinnerColumn(),
    ];

    /// Trim or pad a progress description to a fixed width, ellipsising the overflow.
    ///
    /// For bars whose description changes from item to item. Spectre sizes the
    /// description column to the widest one *currently shown*, so a varying name
    /// slides the bar left and right as the run proceeds. Passing every description
    /// through this — including the ones that never change, so the column keeps its
    /// width as bars come and go — holds the bar still for the whole run.
    ///
    /// Give it the plain text only, never markup: it counts and pads characters, so
    /// it would happily cut a tag in half. Wrap the result in markup afterwards.
    /// The budget is two fifths of the terminal, bounded so the text is not reduced
    /// to nothing on a narrow terminal nor allowed to crowd out the bar on a wide one.
    public static string FitDescription(string text)
    {
        int width = Math.Clamp(TerminalWidth * 2 / 5, 20, 56);
        text ??= string.Empty;

        // Length, not display width: a name of CJK or emoji characters measures wider
        // than this on screen. Book and media file names in this collection are not,
        // and getting it exactly right needs Spectre's own cell-width measurement.
        if (text.Length <= width) return text.PadRight(width);

        // Cut from the middle, not the end. What distinguishes two long names is as
        // often at the end as the start — "…Animal Rights.pdf" and "…Animal Welfare.pdf"
        // are told apart by their tails, and cutting there would render both the same.
        // Keeping both ends also preserves the extension and the trailing colon.
        int keep = width - 1;               // one character goes to the ellipsis
        int head = (keep + 1) / 2;          // odd character to the head
        int tail = keep - head;

        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - tail));
    }

    /// The terminal's width, or a reasonable assumption when there is no terminal.
    private static int TerminalWidth
    {
        get
        {
            try
            {
                return Console.IsOutputRedirected ? 100 : Console.WindowWidth;
            }
            catch (Exception ex) when (ex is IOException or ArgumentOutOfRangeException)
            {
                return 100;
            }
        }
    }

    // --- Prompts (replace simple_term_menu.TerminalMenu) ---------------------

    /// Present a menu and return the chosen option.
    ///
    /// Escape backs out: these menus gate the work that follows, so cancelling one
    /// means cancelling the command. Abort() ends the program quietly rather than
    /// returning a value the caller would have to check at 20-odd call sites.
    public static string Select(IReadOnlyList<string> options, string title = "Make a choice: ")
        => Select(options, s => s, title);

    public static T Select<T>(IReadOnlyList<T> options, Func<T, string> label,
                              string title = "Make a choice: ") where T : notnull
    {
        if (options.Count == 0)
            throw new InvalidOperationException("Select called with no options.");
        if (options.Count == 1) return options[0];

        Term.Drain();
        Term.KeyboardTaken();

        // CancelResult has to hand back a T, so the flag records that Escape was
        // pressed and the value it returns is never used.
        bool cancelled = false;

        SelectionPrompt<T> prompt = new SelectionPrompt<T>()
            .Title($"[bold cyan]{Esc(title)}[/] [grey](Esc to cancel)[/]")
            .PageSize(Math.Min(Math.Max(options.Count + 2, 4), 20))
            .MoreChoicesText("[grey](move up and down to see more)[/]")
            .UseConverter(o => Esc(label(o)))
            .AddChoices(options);

        // Up from the first entry lands on the last, and down from the last on the
        // first. With short menus the wanted item is often the bottom one, and one
        // press up beats scrolling the whole list.
        prompt.WrapAround = true;

        // Type to filter, once a list is long enough that arrowing through it is a
        // chore. The password store runs to dozens of entries, which is what
        // simple_term_menu's search was for in the originals. Short menus are left
        // plain so the search hint does not clutter a two-line confirmation.
        if (options.Count > SearchThreshold)
        {
            prompt.SearchEnabled = true;
            prompt.SearchPlaceholderText = "[grey](type to search)[/]";
        }

        prompt.CancelResult = () => { cancelled = true; return options[0]; };

        T result = AnsiConsole.Prompt(prompt);

        if (cancelled) Abort();
        return result;
    }

    /// The user backed out. Say so and stop, without the error sound — cancelling
    /// deliberately is not a failure.
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    public static void Abort(string message = "Cancelled.")
    {
        Warn(message);
        End();
        Environment.Exit(0);
    }

    /// Choose one of many, by typing to narrow the list down.
    ///
    /// Backed by fzf, which filters as you type rather than merely marking a match.
    /// Spectre's SelectionPrompt has a SearchEnabled flag, but in 0.57.2 it neither
    /// filters the list nor moves the cursor to a hit — typing "goo" against a dozen
    /// entries left all twelve on screen with the selection still on the first — so
    /// there was no way to reach the second match. simple_term_menu, which the xonsh
    /// original used, filtered; this restores that.
    ///
    /// Returns null when nothing was chosen: Escape, an empty list, or no match.
    /// Falls back to Select when fzf is not installed, so the picker still works.
    public static string? Pick(IReadOnlyList<string> options, string title)
    {
        if (options.Count == 0) return null;
        if (options.Count == 1) return options[0];

        // Nothing to pick with. Better a declined choice than a stack trace: the
        // caller already treats null as "the user did not choose".
        if (!Interactive)
        {
            Err($"{title} needs a terminal to choose from.");
            return null;
        }

        if (!Proc.Exists("fzf")) return Select(options, title);

        Term.Drain();
        Term.KeyboardTaken();

        // fzf draws on the terminal and writes only the choice to stdout, so its
        // interface and its answer never mix.
        (int code, string? output) = Proc.PipeCapture(
            string.Join('\n', options) + '\n',
            "fzf",
            [
                $"--prompt={title} ",
                // No --height, so fzf takes the whole terminal. It was 60%, which
                // left the lower half of the screen blank while a 275-entry store
                // scrolled inside the top half. Measured in a 40-row terminal: 60%
                // gave 23 usable rows against 39 without it. Full height also puts
                // fzf on the alternate screen, so the terminal comes back as it was.
                "--reverse",          // list under the prompt, matching the Spectre menus
                "--no-multi",
                "--cycle",            // wrap around, as the Spectre menus do
                "--info=inline",      // match count on the prompt line, not its own
            ]);

        // 0 chose something. 1 is "no match", 130 is Escape or Ctrl-C; both mean the
        // user declined, which is not an error.
        return code == 0 && output.Trim().Length > 0 ? output.Trim() : null;
    }

    /// The suite's ubiquitous ["No", "Yes"] menu, with "No" listed first so it is
    /// the resting selection — same as every simple_term_menu call being replaced.
    public static bool Confirm(string question)
        => Select(["No", "Yes"], question) == "Yes";

    public static string Ask(string question, string? defaultValue = null)
    {
        Term.KeyboardTaken();
        TextPrompt<string> prompt = new TextPrompt<string>($"[bold cyan]{Esc(question)}[/]").AllowEmpty();
        if (defaultValue is not null) prompt.DefaultValue(defaultValue);
        return AnsiConsole.Prompt(prompt);
    }

    public static int AskInt(string question, int defaultValue)
    {
        Term.KeyboardTaken();
        return AnsiConsole.Prompt(new TextPrompt<int>($"[bold cyan]{Esc(question)}[/]")
            .DefaultValue(defaultValue));
    }

    public static double AskDouble(string question, double defaultValue)
    {
        Term.KeyboardTaken();
        return AnsiConsole.Prompt(new TextPrompt<double>($"[bold cyan]{Esc(question)}[/]")
            .DefaultValue(defaultValue));
    }

    // --- Tables --------------------------------------------------------------

    /// The recurring rich table: box.DOUBLE, a title, and named columns.
    /// rich's row_styles=["dim", ""] has no Spectre equivalent, so callers
    /// alternate row styling themselves via `Dim(index, text)`.
    public static Table NewTable(string title, params string[] columns)
    {
        Table table = new Table().Border(TableBorder.Double);
        if (!string.IsNullOrEmpty(title)) table.Title(title);
        foreach (string c in columns) table.AddColumn(c);
        return table;
    }

    /// Alternating row style, reproducing rich's row_styles=["dim", ""].
    public static string Dim(int rowIndex, string markup)
        => rowIndex % 2 == 0 ? $"[dim]{markup}[/]" : markup;

    /// The "────────  ───" separator row the media tables put before their totals.
    public static void AddSeparator(Table table)
        => table.AddRow(new Text(new string('─', 8)), new Rule().RuleStyle("white"));

    public static void Show(Table table) => AnsiConsole.Write(table);

    // --- Standard exits ------------------------------------------------------

    /// "No files selected!" + error sound + closing rule. Returns 1.
    public static int NoFiles(string message = "No files selected!")
    {
        Err(message);
        Snd.Error();
        End();
        return 1;
    }

    /// Success sound + closing rule. Returns 0.
    public static int Done()
    {
        Snd.Success();
        End();
        return 0;
    }

    /// Close out a run that counted its failures.
    ///
    /// One sound at the end, not one per failure: when files are processed
    /// concurrently a per-failure beep becomes a pile of overlapping ffplay
    /// processes, which tells you less than a single error tone and a count.
    public static int Done(int failures)
    {
        if (failures == 0) return Done();

        Err($"{failures} file(s) failed.");
        Snd.Error();
        End();
        return 1;
    }
}

// =============================================================================
//  Term — hand the terminal back the way we found it.
//
//  Spectre.Console and Terminal.Gui both switch the terminal into application
//  cursor-key mode when they take over the keyboard — terminfo's `smkx`, which is
//  ESC[?1h followed by ESC=. Neither emits the matching `rmkx` on the way out.
//
//  Left set, the arrow keys keep arriving as SS3 sequences (ESC O B rather than
//  ESC [ B) after the program has exited, so whatever runs next sees them as
//  stray text: a file manager's UI stops responding to the arrows and fills with
//  "^[OB", a shell prompt does the same.
//
//  So: note when something has taken the keyboard, and put it back at exit.
// =============================================================================
internal static class Term
{
    private static bool _needsRestore;

    /// Call before handing the keyboard to a prompt or a dialog.
    internal static void KeyboardTaken()
    {
        if (_needsRestore) return;
        _needsRestore = true;

        // At exit rather than after each prompt: a script may show several in a
        // row, and restoring between them would fight whatever shows the next one.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Restore();
    }

    /// Return the cursor keys and keypad to normal mode, and discard anything the
    /// terminal queued while the prompt owned it.
    /// Throw away anything already sitting in the input buffer.
    ///
    /// Called before a prompt opens, not just after. A launcher that hands over the
    /// terminal can leave bytes behind — its own keystroke handling, a curses
    /// suspend, a terminal query reply — and a prompt that starts reading without
    /// clearing them treats them as answers. Three dialogs in a row (as
    /// audio-add-music-tui has) can be answered entirely by that debris, so the
    /// program looks as though it skipped straight past them.
    internal static void Drain()
    {
        try
        {
            while (Console.KeyAvailable) Console.ReadKey(intercept: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // KeyAvailable throws when stdin is redirected; nothing to drain.
        }
    }

    internal static void Restore()
    {
        if (!_needsRestore) return;
        _needsRestore = false;

        // Never write escape codes into a redirected stdout: several of these
        // programs exist to be read by other programs.
        if (Console.IsOutputRedirected) return;

        try
        {
            Console.Out.Write("\u001b[?1l\u001b>");
            Console.Out.Flush();
        }
        catch (IOException)
        {
            // The terminal has gone; nothing to hand back.
        }

        try
        {
            while (Console.KeyAvailable) Console.ReadKey(intercept: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // No console input to drain.
        }
    }
}

// =============================================================================
//  Proc — replaces xonsh's !(), $(), and trailing '&'.
//
//  Everything goes through ProcessStartInfo.ArgumentList, never a concatenated
//  command string, so filenames containing spaces, quotes or $ are always safe.
// =============================================================================
internal static class Proc
{
    /// A bare `cmd ...` line in xonsh — runs to completion with the child's
    /// output going straight to the terminal, and returns the exit code.
    public static int Run(string exe, params string[] args)
        => Run(exe, (IEnumerable<string>)args);

    public static int Run(string exe, IEnumerable<string> args, bool quiet = false,
                          string? cwd = null, IDictionary<string, string>? env = null)
    {
        ProcessStartInfo psi = NewPsi(exe, args, cwd, env);
        if (quiet)
        {
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
        }

        using Process? p = Process.Start(psi);
        if (p is null) return 127;

        if (quiet)
        {
            // Drain both pipes concurrently, otherwise a chatty child fills one
            // buffer and blocks forever while we wait on the other.
            Task<string> outTask = p.StandardOutput.ReadToEndAsync();
            Task<string> errTask = p.StandardError.ReadToEndAsync();
            p.WaitForExit();
            Task.WaitAll(outTask, errTask);
        }
        else
        {
            p.WaitForExit();
        }

        return p.ExitCode;
    }

    /// Like Ok, but hands each line the child writes to stdout to `onLine` as it
    /// arrives instead of discarding it.
    ///
    /// For children that report their own progress — Calibre's ebook-convert prints
    /// "34% Running transforms on e-book..." and friends — so a caller can drive a
    /// real progress bar off it rather than guessing.
    public static bool OkStreaming(string exe, IEnumerable<string> args,
                                   Action<string> onLine)
    {
        ProcessStartInfo psi = NewPsi(exe, args, cwd: null, env: null);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;

        using Process? p = Process.Start(psi);
        if (p is null) return false;

        // stderr is drained on its own task for the usual reason: left unread, a
        // chatty child fills that pipe's buffer and blocks forever while we are
        // still reading stdout.
        Task<string> drainErr = p.StandardError.ReadToEndAsync();

        // Split on carriage returns as well as newlines. A tool that redraws a
        // progress meter in place ends each update with \r and only emits \n when it
        // moves on to the next file, so ReadLine would report a single line per file
        // and miss every update in between — which is precisely rsync's behaviour.
        StringBuilder pending = new();

        for (int c = p.StandardOutput.Read(); c >= 0; c = p.StandardOutput.Read())
        {
            if (c is '\n' or '\r')
            {
                if (pending.Length > 0) { onLine(pending.ToString()); pending.Clear(); }
                continue;
            }

            pending.Append((char)c);
        }

        if (pending.Length > 0) onLine(pending.ToString());

        p.WaitForExit();
        drainErr.Wait();

        return p.ExitCode == 0;
    }

    /// xonsh  if !(cmd ...)  — true on success.
    ///
    /// Like xonsh's !(), the child's output is captured rather than printed. That
    /// matters here: these calls sit inside conversion loops driven by a live
    /// progress bar, and a chatty ffmpeg would shred the display.
    public static bool Ok(string exe, params string[] args)
        => Run(exe, args, quiet: true) == 0;

    public static bool Ok(string exe, IEnumerable<string> args)
        => Run(exe, args, quiet: true) == 0;

    /// Run a command and return its trimmed output, or "" if it failed.
    ///
    /// Trimming is right for the usual case — reading a value a tool printed,
    /// where the trailing newline is noise.
    public static string Capture(string exe, params string[] args)
        => CaptureAll(exe, args).Out.Trim();

    /// Run a command and report whether it worked, along with whatever it said.
    ///
    /// For failures that need explaining rather than merely detecting: Ok() tells
    /// you something went wrong, this tells you what.
    public static (bool Ok, string Error) TryRun(string exe, IEnumerable<string> args)
    {
        (int code, string? stdout, string? stderr) = CaptureAll(exe, args);
        string text = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        return (code == 0, text.Trim());
    }

    /// The same, byte for byte, with nothing trimmed.
    ///
    /// For content rather than values: clipboard text is the case here, where a
    /// leading or trailing space is part of what the user copied and silently
    /// eating it would break the round trip through the cipher scripts.
    public static string CaptureRaw(string exe, params string[] args)
        => CaptureAll(exe, args).Out;

    private static (int Code, string Out, string Err) CaptureAll(
        string exe, IEnumerable<string> args, string? stdin = null, string? cwd = null)
    {
        ProcessStartInfo psi = NewPsi(exe, args, cwd, null);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.RedirectStandardInput = stdin is not null;

        try
        {
            using Process? p = Process.Start(psi);
            if (p is null) return (127, string.Empty, $"could not start {exe}");

            if (stdin is not null)
            {
                p.StandardInput.Write(stdin);
                p.StandardInput.Close();
            }

            // Read both streams concurrently — reading one to the end first can
            // deadlock if the child fills the other pipe. Waiting on the reads
            // rather than on the process also guarantees both pipes are drained
            // before the exit code is taken.
            Task<string> outTask = p.StandardOutput.ReadToEndAsync();
            Task<string> errTask = p.StandardError.ReadToEndAsync();
            Task.WaitAll(outTask, errTask);
            p.WaitForExit();

            return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
                                       or IOException
                                       or InvalidOperationException
                                       or ObjectDisposedException)
        {
            // The command could not be started at all — no such binary, not
            // executable. 127 is the shell's own code for that.
            return (127, string.Empty, ex.Message);
        }
    }

    /// Feed text into a command's stdin:  echo @(text) | fabric -sp @(pattern)
    public static int Pipe(string stdinText, string exe, params string[] args)
    {
        ProcessStartInfo psi = NewPsi(exe, args, null, null);
        psi.RedirectStandardInput = true;

        using Process? p = Process.Start(psi);
        if (p is null) return 127;
        p.StandardInput.Write(stdinText);
        p.StandardInput.Close();
        p.WaitForExit();
        return p.ExitCode;
    }

    /// Feed a program on stdin and read back what it writes to stdout.
    ///
    /// For a filter: the data goes in, the answer comes out. Anything the program
    /// draws for the user goes to the terminal directly and is not captured, which is
    /// how fzf keeps its interface and its answer on separate channels.
    public static (int Code, string Output) PipeCapture(string stdinText, string exe,
                                                        IEnumerable<string> args)
    {
        ProcessStartInfo psi = NewPsi(exe, args, cwd: null, env: null);
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;

        using Process? p = Process.Start(psi);
        if (p is null) return (127, string.Empty);

        // Read stdout on its own task: a filter that outgrows the pipe buffer would
        // otherwise block writing while we are still feeding it.
        Task<string> output = p.StandardOutput.ReadToEndAsync();

        p.StandardInput.Write(stdinText);
        p.StandardInput.Close();
        p.WaitForExit();

        return (p.ExitCode, output.Result);
    }

    /// xonsh  cmd ... &  — fire and forget, output discarded, parent never waits.
    ///
    /// Routed through `sh -c 'exec "$0" "$@" >/dev/null 2>&1'` so the redirection
    /// is real (the child keeps writing happily after we exit) while the arguments
    /// still travel as argv, so no shell quoting is involved.
    public static void Spawn(string exe, params string[] args)
    {
        try
        {
            ProcessStartInfo psi = new("/bin/sh") { UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("exec \"$0\" \"$@\" >/dev/null 2>&1");
            psi.ArgumentList.Add(exe);
            foreach (string a in args) psi.ArgumentList.Add(a);
            Process.Start(psi);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            // A missing helper — no ffplay, no notify-send — must never break the
            // real work. Anything other than "could not start it" still surfaces.
        }
    }

    /// Run a real shell command line. Reserved for the few places where globbing
    /// or redirection is the point (e.g. `gs ... even/*.pdf`, `ps aux | fzf`).
    public static int Shell(string commandLine)
    {
        ProcessStartInfo psi = new("/bin/sh") { UseShellExecute = false };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(commandLine);
        using Process? p = Process.Start(psi);
        if (p is null) return 127;
        p.WaitForExit();
        return p.ExitCode;
    }

    public static string ShellCapture(string commandLine)
    {
        ProcessStartInfo psi = new("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(commandLine);
        using Process? p = Process.Start(psi);
        if (p is null) return string.Empty;
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return text;
    }

    /// Resolve one of this suite's own programs.
    ///
    /// Prefers the copy sitting next to the running script, so the collection
    /// composes correctly straight out of the source directory, whether or not it
    /// has been installed onto PATH. Falls back to the bare name so an installed
    /// copy elsewhere on PATH still wins if there is no sibling.
    /// The path of a program beside this one. Public because a program may need to
    /// run *itself* under something else -- systemd-run, nice, a profiler -- and
    /// relying on PATH to find it would break the moment it is called from a
    /// directory that is not on one.
    public static string Sibling(string program)
    {
        string candidate = Path.Combine(Paths.ScriptDir, program);
        return File.Exists(candidate) ? candidate : program;
    }

    /// Run a sibling program in this suite. The composability primitive.
    public static int Call(string program, params string[] args)
        => Run(Sibling(program), args);

    public static int Call(string program, IEnumerable<string> args, bool quiet = false)
        => Run(Sibling(program), args, quiet: quiet);

    /// Is this executable on PATH? Lets scripts degrade gracefully.
    public static bool Exists(string exe)
    {
        if (exe.Contains('/', StringComparison.Ordinal)) return File.Exists(exe);
        string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string dir in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir, exe);
            if (File.Exists(candidate)) return true;
        }
        return false;
    }

    private static ProcessStartInfo NewPsi(string exe, IEnumerable<string> args,
                                           string? cwd, IDictionary<string, string>? env)
    {
        ProcessStartInfo psi = new(exe) { UseShellExecute = false };
        foreach (string a in args) psi.ArgumentList.Add(a);
        if (cwd is not null) psi.WorkingDirectory = cwd;
        if (env is not null)
            foreach (KeyValuePair<string, string> kv in env) psi.Environment[kv.Key] = kv.Value;
        return psi;
    }
}

// =============================================================================
//  Fs — filenames, mime types, timestamps, and the "what to do with the
//  original file" convention shared by every converter in the suite.
// =============================================================================
internal static partial class Fs
{
    /// The ways a filesystem operation can legitimately fail: the file moved, the
    /// disk is full, the path is not ours to touch, the name is not one this
    /// filesystem accepts.
    ///
    /// Used as an exception filter so those are reported and stepped over, while
    /// anything else — a null reference, an overflow, a bug — still propagates
    /// instead of being mislabelled "could not rename".
    internal static bool IsExpectedIoFailure(Exception ex)
        => ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException;

    // Regexes are source-generated rather than built at runtime. Besides being
    // the current guidance, it matters here: RegexOptions.Compiled pays a JIT
    // cost on first use to buy faster matching later, which is the wrong trade
    // for a process that exits in under a second. A generated regex has neither
    // cost — the matcher is emitted at build time.

    /// Everything Django's slugify strips, once the text is ASCII.
    [GeneratedRegex(@"[^a-zA-Z0-9_\s-]")]
    private static partial Regex NonWordAscii();

    /// The same, keeping Unicode word characters.
    [GeneratedRegex(@"[^\w\s-]")]
    private static partial Regex NonWordUnicode();

    /// A run of dashes or whitespace, collapsed to a single dash.
    [GeneratedRegex(@"[-\s]+")]
    private static partial Regex DashOrSpaceRun();

    /// A URL inside arbitrary text. Ends on whitespace or any of the bracketing
    /// and quoting characters, including the four curly quotes.
    [GeneratedRegex(
        @"\b((?:https?://|www\d{0,3}[.]|[a-z0-9.\-]+[.][a-z]{2,4}/)" +
        @"(?:[^\s()<>]+|\(([^\s()<>]+|(\([^\s()<>]+\)))*\))+" +
        @"(?:\(([^\s()<>]+|(\([^\s()<>]+\)))*\)" +
        "|[^\\s`!()\\[\\]{};:'\".,<>?«»“”‘’]))",
        RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    // --- Mime ----------------------------------------------------------------

    private static readonly Lazy<Dictionary<string, string>> MimeMap = new(LoadMimeMap);

    /// Python's mimetypes.guess_type(). part=0 -> "audio", part=1 -> "matroska".
    /// Returns null when the extension is unknown, exactly as guess_type does.
    public static string? Mime(string file, int part = 0)
    {
        string ext = SplitExt(file).Ext;
        if (ext.Length == 0) return null;

        if (!MimeMap.Value.TryGetValue(ext.ToLowerInvariant(), out string? mime)) return null;

        string[] pieces = mime.Split('/');
        if (part >= pieces.Length) return null;
        return pieces[part].Trim().ToLowerInvariant();
    }

    /// .mka is checked by extension as well as by mime type. The xonsh original hit
    /// machines whose mime database did not know it; /etc/mime.types maps it correctly
    /// here, but the explicit check keeps the suite behaving the same on one that does
    /// not.
    public static bool IsAudio(string f) => Mime(f) == "audio" || Ext(f) == ".mka";
    public static bool IsVideo(string f) => Mime(f) == "video";
    public static bool IsImage(string f) => Mime(f) == "image";
    public static bool IsText(string f)  => Mime(f) == "text";
    public static bool IsPdf(string f)   => Mime(f, 1) == "pdf";
    public static bool IsEpub(string f)  => Mime(f, 1) is "epub" or "epub+zip";
    public static bool IsMedia(string f) => IsAudio(f) || IsVideo(f);

    private static Dictionary<string, string> LoadMimeMap()
    {
        // The extensions the suite actually cares about. These are authoritative: the
        // system database fills in everything else, but where this table has an
        // opinion it wins. See the note below the loop for why.
        Dictionary<string, string> known = new(StringComparer.OrdinalIgnoreCase)
        {
            [".mka"] = "audio/matroska",  [".mp3"]  = "audio/mpeg",   [".opus"] = "audio/ogg",
            [".ogg"] = "audio/ogg",       [".oga"]  = "audio/ogg",    [".flac"] = "audio/flac",
            [".m4a"] = "audio/mp4",       [".aac"]  = "audio/aac",    [".wav"]  = "audio/x-wav",
            [".wma"] = "audio/x-ms-wma",
            [".mkv"] = "video/matroska",  [".mp4"]  = "video/mp4",    [".m4v"]  = "video/mp4",
            [".webm"] = "video/webm",     [".avi"]  = "video/x-msvideo",
            [".mov"] = "video/quicktime", [".wmv"]  = "video/x-ms-wmv",
            [".mpg"] = "video/mpeg",      [".mpeg"] = "video/mpeg",   [".flv"]  = "video/x-flv",
            // Neither /etc/mime.types nor Python's mimetypes knows these, and an
            // unrecognised extension reads as "not a video" -- which would quietly copy
            // a whole RealMedia library instead of converting it. The archive script
            // this replaces carried its own extension list for the same reason.
            //
            // ".rm" is left alone deliberately: it resolves to audio, and RealMedia
            // files of that extension are usually audio. So is ".ts", which is a
            // transport stream about as often as it is TypeScript.
            [".rmvb"] = "video/vnd.rn-realmedia-vbr",
            [".3gp"] = "video/3gpp",          [".3g2"]  = "video/3gpp2",

            // Camcorder and DVD formats. Absent from the system table, and absent here
            // too until a folder of them was fed to video-convert: the walk decided
            // they were not video and copied them through untouched. The same way
            // .rmvb was found. .mts and .m2ts are AVCHD, what a Sony or Panasonic
            // camera writes; .vob and .m2v come off a DVD; .tod is JVC's.
            //
            // .mod, the other JVC extension, is deliberately left out: it is also the
            // Amiga tracker format, and guessing wrong there would feed a music file
            // to ffmpeg as though it were video.
            [".mts"] = "video/mp2t",          [".m2ts"] = "video/mp2t",
            [".vob"] = "video/mpeg",          [".m2v"]  = "video/mpeg",
            [".tod"] = "video/mp2t",          [".ogv"]  = "video/ogg",
            [".divx"] = "video/x-msvideo",
            [".jpg"] = "image/jpeg",      [".jpeg"] = "image/jpeg",   [".jpe"]  = "image/jpeg",
            [".png"] = "image/png",       [".gif"]  = "image/gif",    [".webp"] = "image/webp",
            [".bmp"] = "image/bmp",       [".tif"]  = "image/tiff",   [".tiff"] = "image/tiff",
            [".svg"] = "image/svg+xml",   [".avif"] = "image/avif",   [".heic"] = "image/heic",
            [".txt"] = "text/plain",      [".text"] = "text/plain",   [".srt"]  = "text/plain",
            [".md"]  = "text/markdown",   [".markdown"] = "text/markdown",
            [".html"] = "text/html",      [".htm"]  = "text/html",    [".csv"]  = "text/csv",
            [".pdf"] = "application/pdf", [".epub"] = "application/epub+zip",
            [".tar"] = "application/x-tar", [".zip"] = "application/zip",
        };

        Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);

        // The system database goes in first and the table above lands on top of it.
        //
        // This is deliberately the opposite of Python's mimetypes.init(), which the
        // xonsh originals used and which lets /etc/mime.types override the built-in
        // table. Replicating that produced a wrong answer: Debian maps "mts" to
        // model/vnd.mts, a CAD format, so a folder of AVCHD camera footage was not
        // seen as video at all -- and declaring .mts here did not help, because the
        // system entry was applied afterwards and overwrote it.
        //
        // Every entry above is a format this suite handles, so its own opinion is the
        // one that should count; /etc/mime.types remains the source for everything
        // else, and for machines whose database is absent nothing is lost.
        foreach (string? file in new[] { "/etc/mime.types", Path.Combine(Paths.Home, ".mime.types") })
        {
            if (!File.Exists(file)) continue;
            try
            {
                foreach (string raw in File.ReadLines(file))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;

                    string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) continue;

                    foreach (string? extension in parts.Skip(1))
                        map["." + extension] = parts[0];
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // An unreadable mime database just leaves the built-in table in
                // place; every extension the suite cares about is already there.
            }
        }

        foreach (KeyValuePair<string, string> entry in known) map[entry.Key] = entry.Value;

        return map;
    }

    // --- Names ---------------------------------------------------------------

    /// Split a path into everything-but-the-extension and the extension, keeping
    /// any directory part on the name: "docs/notes.tar.gz" -> ("docs/notes.tar", ".gz").
    ///
    /// Not Path.GetExtension: that treats a dotfile as all extension, so
    /// ".bashrc" would come back as ("", ".bashrc") and a rename would destroy the
    /// name. Here a leading dot run is part of the name, so ".bashrc" splits to
    /// (".bashrc", "") — which is what every caller needs when building an output
    /// name from an input one.
    /// The path a file under one root would have under another, sub-directories kept.
    ///
    /// "in/A/B/clip.mp4" against roots "in" and "out" gives "out/A/B/clip.mp4". The
    /// caller is responsible for creating the directory; this only computes the name.
    ///
    /// Both roots are resolved to full paths first, so a trailing slash, a relative
    /// root, or a "." component cannot change the answer -- and so the containment
    /// check below is comparing like with like.
    public static string MirrorPath(string inputRoot, string outputRoot, string path)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(inputRoot), Path.GetFullPath(path));

        // GetRelativePath returns the input unchanged when it shares no root, and an
        // absolute path joined onto another silently discards the first.
        if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal))
            throw new ArgumentException($"{path} is not inside {inputRoot}", nameof(path));

        return Path.Combine(Path.GetFullPath(outputRoot), relative);
    }

    /// True when one directory sits inside another, or is the same directory.
    ///
    /// Used to refuse an output folder nested in the input folder: a recursive walk
    /// would then find its own output and convert it again, and again.
    public static bool IsInside(string inner, string outer)
    {
        string innerFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(inner));
        string outerFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outer));

        if (string.Equals(innerFull, outerFull, StringComparison.Ordinal)) return true;

        // The separator matters: "/a/bc" starts with "/a/b" but is not inside it.
        return innerFull.StartsWith(outerFull + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static (string Name, string Ext) SplitExt(string file)
    {
        string? directory = Path.GetDirectoryName(file);
        string baseName = Path.GetFileName(file);

        int leadingDots = 0;
        while (leadingDots < baseName.Length && baseName[leadingDots] == '.') leadingDots++;

        // A dot within the leading run separates nothing; so does no dot at all,
        // since LastIndexOf then returns -1.
        int dot = baseName.LastIndexOf('.');
        (string? name, string? ext) = dot < leadingDots
            ? (baseName, string.Empty)
            : (baseName[..dot], baseName[dot..]);

        return (string.IsNullOrEmpty(directory) ? name : Path.Join(directory, name), ext);
    }

    public static string Ext(string file) => SplitExt(file).Ext.ToLowerInvariant();

    /// datetime.now().strftime('%Y-%m-%d_%H-%M-%S')
    public static string Timestamp() =>
        DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);

    /// str(uuid.uuid4())
    public static string Uuid() => Guid.NewGuid().ToString();

    /// A scratch directory that cleans itself up, even if the program is interrupted.
    ///
    /// Directory.CreateTempSubdirectory on its own is not enough. A `finally` covers a
    /// normal exit and a crash, but not Ctrl-C: the runtime shuts the process down
    /// without unwinding the stack, so the `finally` never runs and the directory is
    /// left behind. That matters here because these directories are not small --
    /// x264's two-pass statistics for a six-minute video come to 38 MB, nearly all of
    /// it the mbtree file -- and on this system the temporary directory is tmpfs,
    /// which is to say RAM.
    ///
    /// Registering the removal with ProcessExit as well closes that gap. SIGKILL still
    /// cannot be caught by anything, but tmpfs is emptied at reboot, so the worst case
    /// is bounded.
    ///
    /// Callers should still delete the directory themselves when they are done with
    /// it: a long run would otherwise hold every job's scratch space until it exits.
    /// Deleting twice is harmless.
    public static DirectoryInfo TempDirectory(string prefix)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory(prefix);

        // One set of handlers over a shared list, not one per directory: a program that
        // makes a scratch directory per file would otherwise register thousands of
        // them, and they are never unregistered.
        lock (_tempDirectories)
        {
            if (_signals.Count == 0) RegisterCleanup();

            _tempDirectories.Add(directory);
        }

        return directory;
    }

    /// Arrange for the scratch directories to be removed however the program ends.
    ///
    /// ProcessExit alone is not enough, and the difference was measured rather than
    /// assumed: interrupting a conversion with Ctrl-C ends it within a second and
    /// still leaves the directory behind, because .NET does not raise ProcessExit when
    /// a signal terminates the process. PosixSignalRegistration does run, and leaving
    /// Cancel false lets the signal do its usual job afterwards, so the program still
    /// stops when asked. SIGKILL remains uncatchable by anyone.
    ///
    /// The registrations are held in a field because disposing one unregisters it, and
    /// a local would be collected.
    private static void RegisterCleanup()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => DeleteTempDirectories();

        foreach (PosixSignal signal in (PosixSignal[])
                 [PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT])
        {
            _signals.Add(PosixSignalRegistration.Create(signal, _ => DeleteTempDirectories()));
        }
    }

    /// Kept alive for the life of the program; see RegisterCleanup.
    private static readonly List<PosixSignalRegistration> _signals = [];

    /// The scratch directories still to be removed at exit. Guarded by its own lock
    /// because the programs that make these create them from several threads at once.
    private static readonly List<DirectoryInfo> _tempDirectories = [];

    /// Remove whatever scratch directories are still standing. Called once, at exit.
    private static void DeleteTempDirectories()
    {
        DirectoryInfo[] remaining;

        lock (_tempDirectories)
        {
            remaining = [.. _tempDirectories];
            _tempDirectories.Clear();
        }

        foreach (DirectoryInfo directory in remaining) DeleteTempDirectory(directory);
    }

    /// Remove a scratch directory, saying so rather than throwing if it cannot be.
    ///
    /// A directory that has already gone is a success, not a failure -- this runs both
    /// from the caller and again at exit, and the second call finding nothing is the
    /// normal case.
    public static void DeleteTempDirectory(DirectoryInfo directory)
    {
        lock (_tempDirectories) _tempDirectories.Remove(directory);

        try
        {
            if (directory.Exists) directory.Delete(recursive: true);
        }
        catch (Exception ex) when (IsExpectedIoFailure(ex))
        {
            Ui.Line($"[yellow]Left temporary files in {Ui.Esc(directory.FullName)}: {ex.Message}[/]");
        }
    }

    /// Django's slugify: decompose, drop anything non-ASCII, lowercase, strip
    /// punctuation, collapse runs of dashes and whitespace to one dash, then trim.
    ///
    /// Lowercasing is deliberate: it stops case-insensitive filesystems from
    /// silently overwriting one file with another.
    public static string Slug(string value, bool allowUnicode = false)
    {
        value ??= string.Empty;

        if (allowUnicode)
        {
            value = NonWordUnicode().Replace(
                value.Normalize(NormalizationForm.FormKC).ToLowerInvariant(), string.Empty);
        }
        else
        {
            // Decomposing first turns "é" into "e" plus a combining accent, so
            // dropping the non-ASCII characters keeps the base letter rather than
            // losing the whole thing.
            string ascii = string.Concat(value.Normalize(NormalizationForm.FormD).Where(char.IsAscii));
            value = NonWordAscii().Replace(ascii.ToLowerInvariant(), string.Empty);
        }

        return DashOrSpaceRun().Replace(value, "-").Trim('-', '_');
    }

    /// title_case(): "some-file_name" -> "Some File Name"
    public static string TitleCase(string input)
    {
        input = (input ?? string.Empty).Replace('-', ' ').Replace('_', ' ');
        // Python's str.title() uppercases after every non-alphabetic character.
        StringBuilder sb = new(input.Length);
        bool startOfWord = true;
        foreach (char ch in input)
        {
            if (char.IsLetter(ch))
            {
                sb.Append(startOfWord ? char.ToUpperInvariant(ch) : char.ToLowerInvariant(ch));
                startOfWord = false;
            }
            else
            {
                sb.Append(ch);
                startOfWord = true;
            }
        }
        return sb.ToString();
    }

    /// The body of the `file-rename-valid` script: slugify each name, renaming on
    /// disk, and return the new names in order.
    ///
    /// Done in process. The xonsh original shelled out to `file-rename-valid` and then
    /// parsed a Python list back off its stdout, which is a subprocess and a parser for
    /// work that is a loop over File.Move.
    public static IReadOnlyList<string> RenameToValid(IEnumerable<string> files)
    {
        List<string> result = new();

        foreach (string file in files)
        {
            // Slugify the file's own name only. Slug() strips '/' along with every
            // other non-word character, so handing it a path would flatten
            // "sub dir/Track 01.mp3" into "sub-dirtrack-01.mp3" and quietly move
            // the file into the working directory. Keep the directory aside.
            string directory = Path.GetDirectoryName(file) ?? string.Empty;
            (string? stem, string? ext) = SplitExt(Path.GetFileName(file));

            string validName = Slug(stem);
            string validExt = Slug(ext);

            string clean;
            if (ext.Length == 0)
            {
                // No extension means we are dealing with a directory.
                clean = validName.Length == 0 ? Uuid() : validName;
            }
            else
            {
                if (validName.Length == 0)      clean = $"{Uuid()}.{validExt}";
                else if (validName == "tar")    clean = $"{Uuid()}tar.{validExt}";
                else                            clean = $"{validName}.{validExt}";

                // Restore the ".tar" in names like "archive.tar.gz", which the
                // slug pass flattened to "archivetar.gz".
                clean = clean.Replace("tar.", ".tar.", StringComparison.Ordinal);
            }

            // Put the directory back, so the file is renamed where it lives and
            // callers get a path they can still open.
            string target = directory.Length == 0 ? clean : Path.Join(directory, clean);

            result.Add(target);
            try
            {
                if (file != target) Move(file, target);
            }
            catch (Exception ex) when (IsExpectedIoFailure(ex))
            {
                Ui.Err($"Could not rename {Ui.Esc(file)}: {ex.Message}");
            }
        }

        return result;
    }

    // --- Moving / deleting ---------------------------------------------------

    /// Move a file or directory, creating the destination's parent if needed.
    public static void Move(string source, string destination)
    {
        string? parent = Path.GetDirectoryName(Path.GetFullPath(destination));
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        if (Directory.Exists(source)) Directory.Move(source, destination);
        else File.Move(source, destination, overwrite: false);
    }

    // --- Bulk move / copy ----------------------------------------------------
    //
    // These replace pymv and pycp, which copied every byte even when the source and
    // destination shared a filesystem. Measured on 2 GB across 10 files: pymv 1.437 s
    // against 0.002 s for a rename, and pycp 2.129 s against 0.003 s for a reflink
    // copy. pycp also stamped its output with the current time instead of the
    // source's, which is the one thing these folders cannot afford.
    //
    // Nothing here is btrfs-specific. A same-filesystem move is rename(2), which is
    // POSIX. `cp --reflink=auto` clones instantly where the filesystem supports it
    // (btrfs, xfs) and silently falls back to a normal copy where it does not (ext4)
    // -- unlike --reflink=always, which hard-fails with "Operation not supported".

    /// Whether two paths sit on the same filesystem, so a move between them is a
    /// rename rather than a copy.
    ///
    /// Compared by device id. The destination may not exist yet, so the nearest
    /// existing ancestor is measured instead.
    public static bool SameFilesystem(string first, string second)
    {
        string a = DeviceId(first);
        string b = DeviceId(second);

        // Unknown on either side: assume they differ, which picks the slower but
        // always-correct path.
        return a.Length > 0 && a == b;
    }

    private static string DeviceId(string path)
    {
        string probe = Path.GetFullPath(path);

        while (probe.Length > 0 && !Directory.Exists(probe) && !File.Exists(probe))
        {
            string? parent = Path.GetDirectoryName(probe);
            if (parent is null || parent == probe) break;
            probe = parent;
        }

        return Proc.Capture("stat", "-c", "%d", probe);
    }

    /// Move files into a directory. Returns the number that failed.
    ///
    /// Same filesystem: a rename per file, which is instant, with a bar counting
    /// files. Across filesystems every byte has to travel, so rsync takes over and
    /// reports its own byte-level progress -- the one case where a file counter tells
    /// you nothing useful about a single large file.
    public static int MoveInto(IReadOnlyList<string> files, string destinationDir, bool force)
        => Transfer(files, destinationDir, force, move: true);

    /// Copy files into a directory. Returns the number that failed.
    public static int CopyInto(IReadOnlyList<string> files, string destinationDir, bool force)
        => Transfer(files, destinationDir, force, move: false);

    private static int Transfer(IReadOnlyList<string> files, string destinationDir,
                                bool force, bool move)
    {
        if (files.Count == 0) return 0;

        Directory.CreateDirectory(destinationDir);

        if (!SameFilesystem(files[0], destinationDir))
            return Rsync(files, destinationDir, force, move);

        return move ? RenameInto(files, destinationDir, force)
                    : ReflinkInto(files, destinationDir, force);
    }

    /// rename(2) per file, for when the destination shares the filesystem.
    private static int RenameInto(IReadOnlyList<string> files, string destinationDir, bool force)
    {
        int failures = 0;

        Ui.Track(files, "[bold cyan]Moving : [/]", file =>
        {
            string target = Path.Combine(destinationDir, Path.GetFileName(file));

            if (!force && (File.Exists(target) || Directory.Exists(target)))
            {
                Ui.Line($"[yellow]Already there, left alone: {Ui.Esc(Path.GetFileName(file))}[/]");
                return;
            }

            try
            {
                if (force && File.Exists(target)) File.Delete(target);
                Move(file, target);
            }
            catch (Exception ex) when (IsExpectedIoFailure(ex))
            {
                Ui.Line($"[bold red]Could not move {Ui.Esc(file)}: {ex.Message}[/]");
                Interlocked.Increment(ref failures);
            }
        });

        return failures;
    }

    /// One cp for the whole batch. --reflink=auto so a copy-on-write filesystem
    /// clones instead of copying, and --preserve=timestamps because these folders are
    /// read in modified-time order.
    private static int ReflinkInto(IReadOnlyList<string> files, string destinationDir, bool force)
    {
        List<string> callArgs = new() { "--reflink=auto", "--preserve=timestamps", "-r" };
        if (!force) callArgs.Add("-n");

        callArgs.AddRange(files);
        callArgs.Add(destinationDir + Path.DirectorySeparatorChar);

        Ui.Info($"Copying {files.Count} item(s)...");

        return Proc.Ok("cp", callArgs) ? 0 : files.Count;
    }

    /// Across filesystems, where the bytes really do have to move.
    ///
    /// One rsync per entry rather than one for the batch, so each gets its own bar
    /// with its own percentage and estimate, under a bar counting the batch. rsync's
    /// own --info=progress2 meter is aggregate-only: it reports the whole transfer
    /// and never names a file, which is why a long move looked like nothing was
    /// happening. Run per entry, that same meter becomes the entry's own progress.
    ///
    /// Serial on purpose. Several concurrent transfers onto one external drive make
    /// it seek between them and finish later than doing them in turn.
    ///
    /// Two levels of directory here, and they are treated differently — the xonsh
    /// original ran "pymv <CATEGORY>/* <dest>/", whose glob is what draws the line.
    ///
    ///   The category folder itself is never an entry, because the caller passes its
    ///   *contents*. It survives, emptied, which is the point: those lettered folders
    ///   are the categories things get sorted into again next time.
    ///
    ///   An entry that is a directory is content, and moves whole. rsync's
    ///   --remove-source-files takes only the files it transferred and leaves the
    ///   folders standing, so the emptied entry is removed here to match what a real
    ///   move does.
    private static int Rsync(IReadOnlyList<string> entries, string destinationDir,
                             bool force, bool move)
    {
        int failures = 0;
        string verb = move ? "Moving" : "Copying";

        Ui.Track2(entries,
            $"[bold cyan]{Ui.Esc(Ui.FitDescription($"{verb} {entries.Count} item(s):"))}[/]",
            (entry, addBar) =>
            {
                Action<double> advance = addBar(
                    $"[bold cyan]{Ui.Esc(Ui.FitDescription(Path.GetFileName(entry) + ":"))}[/]", 100);

                int reported = 0;

                // -a carries timestamps and permissions across, which matters here:
                // these folders are read in modified-time order.
                List<string> callArgs = new() { "-a", "--info=progress2" };

                if (!force) callArgs.Add("--ignore-existing");
                if (move) callArgs.Add("--remove-source-files");

                callArgs.Add(entry);
                callArgs.Add(destinationDir + Path.DirectorySeparatorChar);

                bool ok = Proc.OkStreaming("rsync", callArgs, line =>
                {
                    int percent = ProgressPercent(line);
                    if (percent > reported)
                    {
                        advance(percent - reported);
                        reported = percent;
                    }
                });

                if (!ok)
                {
                    Ui.Line($"[bold red]Could not {verb.ToLowerInvariant()} {Ui.Esc(entry)}[/]");
                    Interlocked.Increment(ref failures);
                    return;
                }

                if (reported < 100) advance(100 - reported);

                if (move) RemoveEmptiedEntry(entry);
            },
            maxParallel: 1);

        return failures;
    }

    /// The percentage out of an rsync progress line, or 0 for anything else.
    ///
    /// The line looks like "  62,914,560  33%  844.63MB/s  0:00:00 (xfr#1, …)"; the
    /// percentage is the only run of digits immediately followed by a per-cent sign.
    private static int ProgressPercent(string line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] != '%') continue;

            int end = i;
            int start = i;
            while (start > 0 && char.IsAsciiDigit(line[start - 1])) start--;

            if (start < end && int.TryParse(line.AsSpan(start, end - start), out int percent))
                return Math.Clamp(percent, 0, 100);
        }

        return 0;
    }

    /// Remove a moved directory entry once rsync has emptied it.
    ///
    /// Only ever an entry — one of the things being moved — never the folder they came
    /// out of, which the caller keeps. Bails out if any file survived, since then the
    /// transfer did not cover everything and the source is not ours to remove.
    private static void RemoveEmptiedEntry(string entry)
    {
        // A plain file has already been taken by rsync itself.
        if (!Directory.Exists(entry)) return;

        if (Directory.EnumerateFiles(entry, "*", SearchOption.AllDirectories).Any()) return;

        try
        {
            Directory.Delete(entry, recursive: true);
        }
        catch (Exception ex) when (IsExpectedIoFailure(ex))
        {
            Ui.Warn($"Could not remove the emptied {entry}: {ex.Message}");
        }
    }

    /// handle_original_file(): either trash the source, or tuck it away under
    /// ./Original_<folder>/ so the conversion is reversible.
    public static void HandleOriginal(string file, bool delete, string folder = "Files")
    {
        if (delete)
        {
            Trash(file);
            return;
        }

        string dir = $"./Original_{folder}";
        Directory.CreateDirectory(dir);
        try
        {
            Move(file, Path.Combine(dir, Path.GetFileName(file)));
        }
        catch (Exception ex) when (IsExpectedIoFailure(ex))
        {
            Ui.Err($"Could not move {Ui.Esc(file)} to {Ui.Esc(dir)}: {ex.Message}");
        }
    }


    /// trash-put — a recoverable delete, never an unlink.
    public static void Trash(string path) => Proc.Run("trash-put", path);

    // --- Timestamps ----------------------------------------------------------

    /// The `touch -d "$(stat -c %y src)" dst` idiom: give the output the same
    /// modification time as its source, so date-sorted listings stay meaningful.
    ///
    /// `sequenceIndex` matters when one source yields several parts. Giving them
    /// all the identical stamp leaves nothing to order them by, and a file manager
    /// then falls back to its own tie-break — which, sorted newest-first, lists
    /// part 3 before part 1. Offsetting each part by a millisecond keeps the whole
    /// group sitting where the source did while preserving the order within it.
    public static void CopyTimestamp(string source, string destination, int sequenceIndex = 0)
    {
        try
        {
            File.SetLastWriteTime(destination,
                                  File.GetLastWriteTime(source).AddMilliseconds(sequenceIndex));
        }
        catch (Exception ex) when (IsExpectedIoFailure(ex))
        {
            Ui.Warn($"Could not copy timestamp to {destination}: {ex.Message}");
        }
    }

    // --- Argv helpers --------------------------------------------------------

    /// The near-universal preamble: take the file arguments and sort them.
    public static IReadOnlyList<string> SortedFiles(IEnumerable<string> argv)
        => [.. argv.Order(StringComparer.Ordinal)];

    /// Every file in the current directory, by name.
    public static IReadOnlyList<string> CurrentDirFiles()
        => [.. Directory.EnumerateFiles(Directory.GetCurrentDirectory())
                        .Select(Path.GetFileName)
                        .OfType<string>()
                        .Order(StringComparer.Ordinal)];

    // --- URLs ----------------------------------------------------------------

    /// Every URL in a block of text.
    public static IReadOnlyList<string> FindUrls(string text)
        => [.. UrlPattern().Matches(text ?? string.Empty).Select(m => m.Groups[1].Value)];
}

// =============================================================================
//  Media — durations, via ffprobe.
//
//  Deliberately not TagLibSharp: utilities.cs may not reference extra packages,
//  and having two duration engines would make media-length and media-length-move
//  disagree on the same folder. ffprobe also reads the real stream, where tag
//  metadata lies on VBR and truncated files.
// =============================================================================
/// A cutting plan for one file: the argument mkvmerge is given, and the part lengths
/// in seconds that argument will produce.
internal sealed record SplitPlan(string SplitArgument, IReadOnlyList<int> PartLengths)
{
    public int PartCount => PartLengths.Count;
}

internal static class Media
{
    /// get_duration() — seconds, or 0 with a warning when ffprobe has no answer.
    /// Run an ffmpeg conversion, reporting progress against the source's duration.
    ///
    /// Asked for "-progress pipe:1", ffmpeg writes "out_time_us=" lines to stdout
    /// roughly twice a second. Measured against the source's own length that is a
    /// real percentage, which is what the per-file bars in the parallel converters
    /// show. A conversion that finishes inside one reporting interval simply gets a
    /// single report and the bar completes — measured on this machine, 30 minutes of
    /// flac to opus produced 15 reports, and 40 seconds of opus produced one.
    ///
    /// `advance` is called with how far to move the bar on, never with an absolute
    /// value, which is what Ui.Track2's callback expects.
    ///
    /// `destination` is named separately from the args it also appears in, so that a
    /// failed run can clean up after itself. ffmpeg opens the output before it
    /// discovers it cannot encode, which otherwise leaves a nought-byte file sitting
    /// where a converted one should be — indistinguishable from a success at a
    /// glance, and with no inherited timestamp to give it away.
    /// How much larger an image is than the screen it will be looked at on, and so how
    /// much to multiply a font size or a spacing by for it to look the same there.
    ///
    /// The larger of the two ratios, because fitting an image to a screen is limited
    /// by whichever dimension is proportionally bigger: height for an ordinary photo,
    /// width for a panorama. The screen's width is taken as 16:9 of its height, that
    /// being what "1080p" or "4K" describes.
    ///
    /// Never less than 1. An image smaller than the screen keeps whatever size it was
    /// given, since shrinking it would assume the viewer scales small images up to
    /// fill the window, which is the viewer's business and not knowable from here.
    /// Dimensions that could not be read come back as 1 for the same reason: the
    /// sensible answer to not knowing is to change nothing.
    ///
    /// Pure, and tested, because it decides what the output looks like.
    public static double ScaleForScreen(int imageWidth, int imageHeight, int screenHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || screenHeight <= 0) return 1.0;

        double screenWidth = screenHeight * 16.0 / 9.0;

        return Math.Max(1.0, Math.Max(imageWidth / screenWidth,
                                      imageHeight / (double)screenHeight));
    }

    /// Break text across roughly equal lines, only ever at a space.
    ///
    /// A watermark is rotated, and a long single line rotated 45 degrees needs a
    /// bounding box of (width + height) / root 2 -- so the sentence that set to
    /// 1760x88 needed 1307x1307, more than a 1080 high image has, and only one clipped
    /// copy could be tiled. Folded onto four lines the same words at the same point
    /// size measure about 394x528, which rotates into 652x652 and tiles three across.
    /// Shorter stamp, same size type, several copies instead of one.
    ///
    /// Never splits a word, which is the whole reason this exists rather than
    /// ImageMagick's caption: that wraps on width alone and turned DRAFT into "DR"
    /// above "AFT". Asking for more lines than there are words gives one word per
    /// line and no more.
    ///
    /// Pure, and tested.
    public static string BalanceLines(string text, int lines)
    {
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        if (words.Length == 0) return text;

        int count = Math.Clamp(lines, 1, words.Length);
        if (count == 1) return string.Join(' ', words);

        // The narrowest the lines can be and still fit in count of them. The longest
        // line is what sets the label's width, so minimising it is what shrinks the
        // rotated box -- filling each line to a target instead leaves the remainder
        // on the last one, which came out as "Only for" above "manuj chandra sharma".
        //
        // Characters, not pixels: this only has to group the words sensibly, and the
        // result is measured properly afterwards.
        int low = words.Max(word => word.Length);
        int high = words.Sum(word => word.Length) + words.Length - 1;

        while (low < high)
        {
            int middle = low + ((high - low) / 2);

            if (LinesNeeded(words, middle) <= count) high = middle;
            else low = middle + 1;
        }

        List<string> result = [];
        List<string> current = [];
        int length = 0;

        foreach (string word in words)
        {
            int withWord = current.Count == 0 ? word.Length : length + 1 + word.Length;

            if (current.Count > 0 && withWord > low)
            {
                result.Add(string.Join(' ', current));
                current.Clear();
                withWord = word.Length;
            }

            current.Add(word);
            length = withWord;
        }

        if (current.Count > 0) result.Add(string.Join(' ', current));

        return string.Join('\n', result);
    }

    /// How many lines of at most `width` characters these words need, packing greedily
    /// and never splitting one. Greedy is optimal for this: with the width fixed,
    /// taking every word that still fits can never need more lines than holding one
    /// back would.
    private static int LinesNeeded(string[] words, int width)
    {
        int lines = 1;
        int length = 0;

        foreach (string word in words)
        {
            int withWord = length == 0 ? word.Length : length + 1 + word.Length;

            if (length > 0 && withWord > width)
            {
                lines++;
                length = word.Length;
            }
            else
            {
                length = withWord;
            }
        }

        return lines;
    }

    /// The bounding box a rectangle occupies once rotated, which is bigger than the
    /// rectangle and much bigger at 45 degrees.
    ///
    /// A long sentence is the case that matters. At 45 degrees a 1760x88 label needs
    /// 1307x1307, so it no longer fits a 1920x1080 image however wide that image is:
    /// the diagonal is what runs out, not the width.
    ///
    /// Pure, and tested, because it decides whether the watermark is readable.
    public static (double Width, double Height) RotatedSize(double width, double height,
                                                            double degrees)
    {
        double radians = degrees * Math.PI / 180.0;
        double cos = Math.Abs(Math.Cos(radians));
        double sin = Math.Abs(Math.Sin(radians));

        return (width * cos + height * sin, width * sin + height * cos);
    }

    /// How much to shrink something of this size so it fits inside those bounds, or 1
    /// when it already does. Never enlarges: this caps, it does not fill.
    ///
    /// Pure, and tested.
    public static double ShrinkToFit(double width, double height,
                                     double boundsWidth, double boundsHeight)
    {
        if (width <= 0 || height <= 0 || boundsWidth <= 0 || boundsHeight <= 0) return 1.0;

        return Math.Min(1.0, Math.Min(boundsWidth / width, boundsHeight / height));
    }

    /// What a line of text renders to at this font and size, before any rotation.
    public static (int Width, int Height) LabelSize(string font, int pointSize, string text)
    {
        string output = Proc.Capture("magick", "-background", "none", "-font", font,
                                     "-pointsize", pointSize.ToString(CultureInfo.InvariantCulture),
                                     $"label:{text}", "-format", "%w %h", "info:");

        string[] parts = output.Split([' ', '\n', '\r', '\t'],
                                      StringSplitOptions.RemoveEmptyEntries
                                    | StringSplitOptions.TrimEntries);

        return parts.Length >= 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)
            ? (w, h)
            : (0, 0);
    }

    /// The frames at which to cut a video into equal pieces, none of them longer than
    /// maxSeconds. Empty when it is already short enough to leave alone.
    ///
    /// Equal rather than "fill each piece and leave a remainder", because the
    /// remainder is the problem: cutting a 120 second video every 59 seconds gives 59,
    /// 59 and a two second stub nobody wants to post. The same video in three equal
    /// pieces is 40 seconds each.
    ///
    /// ceil(duration / maxSeconds) pieces, which makes every piece at most maxSeconds
    /// long by construction -- there is no arithmetic left over to go wrong, and no
    /// floor to argue about as media-split-equal needed.
    ///
    /// Frames rather than seconds because the cut has to be exact. ffmpeg's segmenter
    /// aims at a time and takes the first keyframe at or after it, and a keyframe at
    /// exactly 59.000 rounds a hair under 59 in mp4's timebase -- it was passed over,
    /// and a piece came out at 67 seconds against a limit of 60. A frame number has no
    /// such edge.
    ///
    /// Pure, and tested, because it decides whether a video can be posted at all.
    public static IReadOnlyList<int> EqualCuts(double duration, int maxSeconds, int frameRate)
    {
        if (duration <= 0 || maxSeconds <= 0 || frameRate <= 0) return [];
        if (duration <= maxSeconds) return [];

        int pieces = (int)Math.Ceiling(duration / maxSeconds);
        double frames = duration * frameRate;

        List<int> cuts = [];

        for (int piece = 1; piece < pieces; piece++)
            cuts.Add((int)Math.Round(frames * piece / pieces));

        return cuts;
    }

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
    public static IReadOnlyList<int> Distribute(IReadOnlyList<double> durations, int parts)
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
    public static (int Columns, int Rows, int TileWidth, int TileHeight) ContactGrid(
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

    /// The video's nominal frame rate, or 0 if it cannot be read.
    ///
    /// Wanted for one thing only: knowing how far before the end the last frame sits,
    /// so a sampler does not seek past it. ffprobe gives this as a rational -- "10/1",
    /// "30000/1001" -- so it is divided rather than parsed as a number.
    ///
    /// Zero rather than a guess when it cannot be read. A caller that invents 25 fps
    /// for a file it knows nothing about would clamp real timestamps away on a slow
    /// camera's footage; one that gets 0 can decide for itself.
    public static double FrameRate(string file)
    {
        string output = Proc.Capture("ffprobe", "-v", "error", "-select_streams", "v:0",
                                     "-show_entries", "stream=r_frame_rate",
                                     "-of", "csv=p=0", file);

        // First token only: a file carrying the same programme twice prints the rate
        // once per programme, and some print a trailing comma.
        string first = output.Split([',', '\n', '\r'],
                                    StringSplitOptions.RemoveEmptyEntries
                                  | StringSplitOptions.TrimEntries)
                             .FirstOrDefault() ?? string.Empty;

        string[] parts = first.Split('/', StringSplitOptions.TrimEntries);

        if (parts.Length == 2
            && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double num)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double den)
            && num > 0 && den > 0)
            return num / den;

        return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture,
                               out double plain) && plain > 0 ? plain : 0;
    }

    /// The shape of a video's picture as it is meant to be shown, width over height.
    ///
    /// The container's display aspect ratio is preferred over the stored pixel
    /// dimensions, because they disagree on anamorphic footage: AVCHD stores 1440x1080
    /// and flags it 16:9, and laying a sheet out from 1440/1080 would make every tile
    /// the wrong shape on exactly the camcorder files this is most useful for.
    ///
    /// Falls back to width/height, and then to 16:9, so an unreadable file still
    /// produces a sensible sheet rather than no sheet.
    public static double DisplayAspect(string file)
    {
        string output = Proc.Capture("ffprobe", "-v", "error", "-select_streams", "v:0",
                                     "-show_entries", "stream=width,height,display_aspect_ratio",
                                     "-of", "csv=p=0", file);

        // One field per token, splitting on commas and newlines alike: a file carrying
        // the same programme twice prints the whole row again, and some print a
        // trailing comma. Taking the first of each kind is what survives both.
        string[] fields = output.Split([',', '\n', '\r'],
                                       StringSplitOptions.RemoveEmptyEntries
                                     | StringSplitOptions.TrimEntries);

        // "16:9" -- the only field with a colon in it, so it is found by shape rather
        // than by position, which a missing width would otherwise shift.
        foreach (string field in fields)
        {
            string[] sides = field.Split(':', StringSplitOptions.TrimEntries);

            if (sides.Length == 2
                && double.TryParse(sides[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)
                && double.TryParse(sides[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double h)
                && w > 0 && h > 0)
                return w / h;
        }

        if (fields.Length >= 2
            && int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pw)
            && int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ph)
            && pw > 0 && ph > 0)
            return pw / (double)ph;

        return 16.0 / 9.0;
    }

    /// The pixel dimensions of an image, or (0, 0) if they cannot be read.
    ///
    /// Only the first frame is asked for. Without the [0] a multi-frame file -- an
    /// animated GIF, a layered TIFF -- prints one line per frame, and a caller reading
    /// the whole reply gets nonsense.
    ///
    /// (0, 0) rather than an exception for an unreadable file: the callers here use
    /// the size to scale something, and the sensible response to not knowing is to
    /// leave that something alone.
    public static (int Width, int Height) ImageSize(string file)
    {
        string output = Proc.Capture("magick", "identify", "-format", "%w %h", $"{file}[0]");

        string[] parts = output.Split([' ', '\n', '\r', '\t'],
                                      StringSplitOptions.RemoveEmptyEntries
                                    | StringSplitOptions.TrimEntries);

        return parts.Length >= 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h)
            ? (w, h)
            : (0, 0);
    }

    /// Whether the file's video is flagged interlaced, and so needs deinterlacing
    /// before it can be encoded to a progressive codec.
    ///
    /// Asked per file rather than handled with a filter that decides for itself.
    /// bwdif's deint=interlaced option governs whether a frame is *filtered*, but in
    /// send_field mode it still emits one frame per field whatever it is given, so a
    /// progressive 30 fps source came out at 60 -- twice the frames, twice the
    /// encoding, and not one extra thing to see.
    ///
    /// Only the container's own flag is trusted. A file marked progressive that is
    /// really interlaced will keep its combing; detecting that properly means decoding
    /// the video twice, and guessing wrong in the other direction would mangle footage
    /// that was never interlaced at all.
    public static bool IsInterlaced(string file)
    {
        string output = Proc.Capture("ffprobe", "-v", "error", "-select_streams", "v:0",
                                     "-show_entries", "stream=field_order",
                                     "-of", "csv=p=0", file);

        // The first value, not the whole reply, and separators are not just newlines.
        // Two real files broke two different assumptions here: an AVCHD file off a
        // camcorder carries the same programme twice, so ffprobe prints the field
        // order once per copy ("tt\n\ntt"), and a VOB off a DVD comes back with a
        // trailing comma ("tt,"). Either one compared against "tt" came out false,
        // and a plainly interlaced file was quietly called progressive.
        string order = output
            .Split(['\n', '\r', ','], StringSplitOptions.RemoveEmptyEntries
                                      | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? string.Empty;

        return order is "tt" or "bb" or "tb" or "bt";
    }

    /// The largest number of channels any of the file's audio streams carries, or 0
    /// if it has none.
    ///
    /// The largest rather than the first, because ffmpeg's own default stream
    /// selection picks the audio track with the most channels, and this has to agree
    /// with whatever it is going to choose.
    public static int AudioChannels(string file)
    {
        string output = Proc.Capture("ffprobe", "-v", "error", "-select_streams", "a",
                                     "-show_entries", "stream=channels",
                                     "-of", "csv=p=0", file);

        int most = 0;

        // Split on commas as well as newlines, for the same reason IsInterlaced does:
        // ffprobe's csv output is not reliably one clean value per line.
        foreach (string piece in output.Split(['\n', '\r', ','],
                                              StringSplitOptions.RemoveEmptyEntries
                                            | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(piece, NumberStyles.Integer, CultureInfo.InvariantCulture,
                             out int channels) && channels > most)
            {
                most = channels;
            }
        }

        return most;
    }

    public static bool ConvertWithProgress(string source, string destination,
                                           IReadOnlyList<string> args,
                                           Action<double> advance)
    {
        // Only ever remove a file this call created. ffmpeg is asked to refuse an
        // existing output in places (video-convert-audio passes -n), and that
        // refusal is a failure in which the existing file is untouched and must
        // stay that way.
        //
        // The before-state is also how the refusal is *detected*: this ffmpeg build
        // prints "File 'x' already exists. Exiting." and then exits 0, so the exit
        // code alone would call it a success — and the caller would go on to stamp
        // the untouched file and file the source away as converted.
        FileInfo existing = new(destination);
        bool destinationExisted = existing.Exists;
        long existingLength = destinationExisted ? existing.Length : 0;
        DateTime existingWritten = destinationExisted ? existing.LastWriteTimeUtc : default;

        (bool ok, double reported) = RunWithProgress(source, args, advance);

        // A zero exit is necessary but not sufficient: require that the output was
        // actually written. Otherwise a refusal or a silent failure passes for a
        // conversion and the source gets treated as done.
        if (ok)
        {
            FileInfo written = new(destination);

            ok = destinationExisted
                ? written.Exists && (written.Length != existingLength ||
                                     written.LastWriteTimeUtc != existingWritten)
                : written.Exists && written.Length > 0;
        }

        // ffmpeg's last report usually stops a little short of the true end. Topping
        // up only once the run counts as a success is deliberate: a failure is then
        // left visibly short of the end rather than showing a full bar.
        if (ok && reported < 100) advance(100 - reported);

        if (!ok && !destinationExisted)
        {
            try
            {
                if (File.Exists(destination)) File.Delete(destination);
            }
            catch (Exception ex) when (Fs.IsExpectedIoFailure(ex))
            {
                Ui.Warn($"Could not remove the failed output {destination}: {ex.Message}");
            }
        }

        return ok;
    }

    /// The progress-reporting core of ConvertWithProgress, for a run that leaves
    /// nothing on disk to check.
    ///
    /// video-convert's first pass is the case that needs this: it only
    /// measures the video, sending its output to /dev/null and leaving a statistics
    /// log behind, so ConvertWithProgress's written-output test has nothing to look at
    /// and would call every such run a failure. The percentage means the same thing
    /// either way — how far through the source's running time ffmpeg has reached — so
    /// an analysis pass gets a real bar rather than a spinner.
    ///
    /// Returns whether ffmpeg exited cleanly and the highest percentage it reported.
    /// The bar is deliberately not topped up to 100 here: only the caller knows whether
    /// the run counts as a success, and a bar left short is how a failure shows itself.
    public static (bool Ok, double Reported) RunWithProgress(string source,
                                                            IReadOnlyList<string> args,
                                                            Action<double> advance)
    {
        const string Marker = "out_time_us=";

        double duration = Duration(source);
        double reported = 0;

        // A global option, so it is safe at the front, before the caller's -i.
        List<string> full = new() { "-progress", "pipe:1" };
        full.AddRange(args);

        bool ok = Proc.OkStreaming("ffmpeg", full, line =>
        {
            // Early lines carry "N/A" rather than a number; TryParse rejects those.
            if (duration <= 0 || !line.StartsWith(Marker, StringComparison.Ordinal)) return;
            if (!long.TryParse(line.AsSpan(Marker.Length), out long micros)) return;

            double percent = Math.Clamp(micros / 1_000_000.0 / duration * 100.0, 0, 100);
            if (percent > reported)
            {
                advance(percent - reported);
                reported = percent;
            }
        });

        return (ok, reported);
    }

    /// How one file should be cut, and what that will produce.
    ///
    /// Kept here rather than in media-split-equal so it can be unit tested: this is
    /// arithmetic that decides where a recording gets cut, and the program it serves is
    /// top-level statements that no test project can reference.
    public static SplitPlan? PlanSplit(double duration, int splitDuration, int maxPart,
                                       int minPart, bool equal)
    {
        if (duration <= 0 || splitDuration <= 0) return null;

        int whole = (int)(duration / splitDuration);
        double tail = duration - ((double)whole * splitDuration);

        // Shorter than a single part. mkvmerge is still asked to split, with an interval
        // longer than the file, so the one part it writes carries the "-001" the rest of
        // the program matches on.
        if (whole == 0) return Single(duration);

        return equal
            ? EqualParts(duration, splitDuration, maxPart, whole, tail)
            : FixedParts(duration, splitDuration, minPart, whole, tail);
    }

    /// Parts of one length, with nothing left over.
    ///
    /// The remainder is spread across the parts, making each a little longer than asked
    /// for. How much longer is bounded by maxPart: beyond that, one more part is cut
    /// instead, which makes every part slightly shorter than asked for rather than much
    /// longer. The smallest count that keeps every part under the bound is
    /// whole(duration / maxPart) + 1, so the answer is whichever is larger.
    ///
    /// The floor of two parts matters whenever the bound is generous. Asking for hour
    /// long parts with a two hour bound leaves a 1h24m file with one whole part and a
    /// remainder that fits comfortably under the bound, so the arithmetic alone would
    /// hand it back unsplit -- which is not a split at all. Anything reaching here is
    /// longer than one part, so two is always the right minimum.
    private static SplitPlan EqualParts(double duration, int splitDuration, int maxPart,
                                        int whole, double tail)
    {
        // Divides exactly -- or near enough. A measured duration carries fractions a
        // nominal one does not, and a remainder of eight milliseconds is not a remainder;
        // treating it as one would halve a file that is already exactly one part long.
        //
        // Cut explicitly rather than handing over an interval. mkvmerge given
        // "duration:30s" for a 90.008 second file cuts at 30, 60 and 90 and writes the
        // leftover as a fourth part six milliseconds long -- which then gets numbered
        // and percentage tagged like any other. Leaving the final cut out lets the last
        // part carry the fraction instead.
        if (tail < 1) return ExactCuts(duration, splitDuration, whole);

        int bound = maxPart > 0 ? (int)(duration / maxPart) + 1 : 1;
        int count = Math.Max(Math.Max(whole, bound), 2);

        // Cut points rather than a repeating interval, because a real duration is not a
        // whole number and an interval has to be. ffprobe reports a nominal 310 second
        // file as 310.008, and ceil(310.008 / 10) is 32 where ceil(310 / 10) is 31 --
        // nine parts a second too long, and the tenth left as a 22 second stub. Placing
        // the cuts puts the rounding error where it belongs, under a second on the last
        // part, and guarantees the count.
        List<int> cuts = [];
        for (int i = 1; i < count; i++) cuts.Add((int)Math.Round(i * duration / count));

        return new SplitPlan($"timecodes:{string.Join(',', cuts.Select(c => $"{c}s"))}",
                             LengthsForCuts(duration, cuts));
    }

    /// What a set of cut points divides a file of this length into.
    private static List<int> LengthsForCuts(double duration, IReadOnlyList<int> cuts)
    {
        List<int> lengths = [];
        int previous = 0;

        foreach (int cut in cuts)
        {
            lengths.Add(cut - previous);
            previous = cut;
        }

        lengths.Add((int)Math.Round(duration) - previous);
        return lengths;
    }

    /// Parts of exactly the requested length, with whatever is left over kept as the
    /// last part -- unless it is too short to be worth having, in which case the part
    /// before it swallows it.
    private static SplitPlan FixedParts(double duration, int splitDuration, int minPart,
                                        int whole, double tail)
    {
        // The remainder stands on its own only if it is both a real remainder and long
        // enough to be worth having. A plain interval produces that: mkvmerge writes the
        // leftover as the final part.
        if (tail >= 1 && tail >= minPart)
            return new SplitPlan($"duration:{splitDuration}s", LengthsFor(duration, splitDuration));

        // Otherwise the last part absorbs it.
        return ExactCuts(duration, splitDuration, whole);
    }

    /// Parts of exactly this length, with the last one carrying whatever is left over.
    ///
    /// Cuts are placed rather than a repeating interval handed over, because an interval
    /// makes mkvmerge write the leftover as a part of its own however small it is. One
    /// fewer cut than parts, so the final part runs to the end of the file.
    private static SplitPlan ExactCuts(double duration, int splitDuration, int count)
    {
        if (count <= 1) return Single(duration);

        List<int> cuts = [];
        for (int i = 1; i < count; i++) cuts.Add(i * splitDuration);

        return new SplitPlan($"timecodes:{string.Join(',', cuts.Select(c => $"{c}s"))}",
                             LengthsForCuts(duration, cuts));
    }

    /// The whole file as a single numbered part.
    private static SplitPlan Single(double duration)
        => new($"duration:{(int)Math.Ceiling(duration) + 1}s",
               [(int)Math.Round(duration)]);

    /// What a repeating interval cuts a file of this length into.
    private static List<int> LengthsFor(double duration, int interval)
    {
        List<int> lengths = [];
        double left = duration;

        while (left > interval)
        {
            lengths.Add(interval);
            left -= interval;
        }

        lengths.Add((int)Math.Round(left));
        return lengths;
    }

    /// Seconds from a typed duration: "90s", "39m", "1h", "1.5h", "1h25m", "2h30m15s".
    /// Null if it is not one.
    ///
    /// The unit is required on every part, and that is the whole reason this exists
    /// rather than an int.TryParse. Every caller works in a different unit --
    /// media-split-equal takes seconds, media-length-move takes minutes -- so a bare
    /// number means whatever that program happens to use, which the person typing it
    /// has no reason to know. "1" meaning one second where one minute was intended
    /// turns an hour of audio into three and a half thousand files. Demanding the unit
    /// makes the magnitude something the user stated rather than something the program
    /// assumed, and that holds for a compound just as much: "1h25" is refused, because
    /// the 25 could be anything.
    ///
    /// Parts must descend -- hours, then minutes, then seconds -- and no unit may
    /// appear twice. "25m1h" and "1h1h" are refused rather than interpreted. Both are
    /// far likelier to be a slip than an intention, and both callers simply ask again,
    /// so a refusal costs one retype where a guess costs a wrong split.
    ///
    /// Case insensitive, and spaces are allowed around the parts, because "90 m" and
    /// "1h 25m" are what people type.
    public static int? ParseDuration(string text)
    {
        Match m = Regex.Match(text.Trim(), @"^(?:(\d+(?:\.\d+)?)\s*([smh])\s*)+$",
                              RegexOptions.IgnoreCase);
        if (!m.Success) return null;

        CaptureCollection numbers = m.Groups[1].Captures;
        CaptureCollection units = m.Groups[2].Captures;

        double total = 0;
        int previous = int.MaxValue;

        for (int part = 0; part < numbers.Count; part++)
        {
            if (!double.TryParse(numbers[part].Value, NumberStyles.Float,
                                 CultureInfo.InvariantCulture, out double value))
            {
                return null;
            }

            int multiplier = char.ToLowerInvariant(units[part].Value[0]) switch
            {
                's' => 1,
                'm' => 60,
                _ => 3600,
            };

            // Strictly smaller each time, which rejects a repeat and a wrong order in
            // the one comparison.
            if (multiplier >= previous) return null;

            previous = multiplier;
            total += value * multiplier;
        }

        int seconds = (int)Math.Round(total);
        return seconds > 0 ? seconds : null;
    }

    /// The name a converted file takes: the stem, a tagged marker, the new extension.
    ///
    /// "lecture.rmvb" with tag "archive" and ".mkv" gives "lecture #archive.mkv". The
    /// "#tag" shape is the convention the rest of this collection already sorts and
    /// searches by, and the tag says which settings produced the file -- which matters
    /// once archive and fast output share a folder.
    ///
    /// Any directory part of the name is dropped: the caller decides where it goes.
    public static string ConvertedName(string fileName, string tag, string extension)
        => $"{Fs.SplitExt(Path.GetFileName(fileName)).Name} #{tag}{extension}";

    public static double Duration(string file)
    {
        string text = Proc.Capture("ffprobe", "-v", "quiet", "-of", "csv=p=0",
                                "-show_entries", "format=duration", file);

        if (string.IsNullOrWhiteSpace(text) ||
            !double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            Ui.Err($"{file} is not returning a valid duration.");
            return 0.0;
        }

        return seconds;
    }

    /// str(datetime.timedelta(seconds=round(x))) — "H:MM:SS", hours not zero-padded
    /// and allowed to exceed 24.
    public static string Hms(double seconds)
    {
        long total = (long)Math.Round(seconds, MidpointRounding.ToEven);
        bool negative = total < 0;
        if (negative) total = -total;

        long h = total / 3600, m = total % 3600 / 60, s = total % 60;
        return $"{(negative ? "-" : string.Empty)}{h}:{m:D2}:{s:D2}";
    }
}

// =============================================================================
//  Crypto — the Vigenère and ROT helpers behind the clipboard scripts.
//  These are toys for casual obfuscation, not security primitives.
// =============================================================================
//  Power — whether the machine is on mains, and holding work while it is not.
//
//  A long encode on battery flattens a laptop. HandBrake pauses for this, and
//  the same thing is worth having here: a folder of video can take hours.
//
//  Suspending is genuinely free rather than a throttle. Measured on a real VP9
//  encode stopped and resumed twice: zero CPU ticks while stopped, and output
//  byte-identical to the uninterrupted run, same size and same md5.
// =============================================================================
internal static class Power
{
    /// Send a signal to a process. .NET cannot: Process.Kill is SIGKILL and nothing
    /// else, and stopping an encoder needs SIGSTOP.
    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    private const int Sigstop = 19;
    private const int Sigcont = 18;

    /// Whether the machine is running on mains.
    ///
    /// Read straight from sysfs rather than through upower or a bus call: it is one
    /// small file, it needs nothing installed, and it is readable in every context
    /// this runs in, including from a file manager with no session bus.
    ///
    /// True when there is no mains supply at all, which is a desktop. Nothing should
    /// pause on a machine that has no battery to flatten.
    ///
    /// `root` exists so this can be tested against a directory of fixtures.
    public static bool OnMains(string root = "/sys/class/power_supply")
    {
        // Only a supply that positively says it is unplugged counts against mains.
        // Everything else -- no mains entry, an entry that will not say, a tree that
        // cannot be read -- comes out as mains, because the two mistakes are not the
        // same size. Pausing when the machine is really plugged in stalls a job the
        // user asked for and never resumes it; carrying on when it is really unplugged
        // costs some battery and is what the program did before any of this existed.
        bool sawUnplugged = false;

        try
        {
            foreach (string supply in Directory.EnumerateDirectories(root))
            {
                string type = ReadLine(Path.Combine(supply, "type"));
                if (!string.Equals(type, "Mains", StringComparison.Ordinal)) continue;

                string online = ReadLine(Path.Combine(supply, "online"));

                if (online == "1") return true;
                if (online == "0") sawUnplugged = true;
            }
        }
        catch (Exception ex) when (Fs.IsExpectedIoFailure(ex))
        {
            return true;
        }

        return !sawUnplugged;
    }

    private static string ReadLine(string file)
    {
        try
        {
            return File.Exists(file) ? File.ReadAllText(file).Trim() : string.Empty;
        }
        catch (Exception ex) when (Fs.IsExpectedIoFailure(ex))
        {
            return string.Empty;
        }
    }

    /// Every descendant of this process whose name matches, found by walking the
    /// children lists the kernel already keeps.
    ///
    /// Descendants and not the process group: signalling the group would stop this
    /// program too, and then nothing would be left running to start it again.
    public static List<int> Descendants(string name)
    {
        List<int> found = [];
        Queue<int> pending = new();

        pending.Enqueue(Environment.ProcessId);

        while (pending.Count > 0)
        {
            int pid = pending.Dequeue();

            foreach (int child in ChildrenOf(pid))
            {
                pending.Enqueue(child);

                if (string.Equals(ReadLine($"/proc/{child}/comm"), name, StringComparison.Ordinal))
                    found.Add(child);
            }
        }

        return found;
    }

    private static IEnumerable<int> ChildrenOf(int pid)
    {
        string tasks = $"/proc/{pid}/task";

        if (!Directory.Exists(tasks)) yield break;

        foreach (string task in Directory.EnumerateDirectories(tasks))
        {
            string listing = ReadLine(Path.Combine(task, "children"));

            foreach (string piece in listing.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(piece, NumberStyles.Integer, CultureInfo.InvariantCulture,
                                 out int child))
                {
                    yield return child;
                }
            }
        }
    }

    /// Stop or resume every matching descendant. Returns how many were signalled.
    public static int Signal(string name, bool stop)
    {
        int signalled = 0;

        foreach (int pid in Descendants(name))
        {
            if (kill(pid, stop ? Sigstop : Sigcont) == 0) signalled++;
        }

        return signalled;
    }
}

/// Holds a long job while the machine is on battery, and lets it go again on mains.
///
/// The encoders are suspended rather than killed, so nothing is lost and nothing is
/// repeated: a stopped encode resumes exactly where it was, which was measured to
/// produce a byte-identical file.
///
/// Resuming on the way out is the part that matters, and it covers signals as well as
/// a normal exit, because .NET does not raise ProcessExit when one terminates the
/// process. The kernel does rescue a suspended orphan on its own -- an orphaned
/// process group with a stopped member is sent SIGHUP then SIGCONT, which was
/// confirmed -- but that only applies while the group stays in its session, and
/// leaving a 400 MB encoder suspended on a rule nobody reads is not a plan.
internal sealed class BatteryGuard : IDisposable
{
    private readonly string _name;
    private readonly Timer _timer;
    private readonly List<PosixSignalRegistration> _signals = [];
    private bool _held;

    private BatteryGuard(string name, TimeSpan every)
    {
        _name = name;

        // Checked on a timer rather than watched for an event: sysfs gives no usable
        // notification without a bus connection, and a file read every few seconds
        // costs nothing beside a video encode.
        _timer = new Timer(_ => Check(), null, every, every);

        foreach (PosixSignal signal in (PosixSignal[])
                 [PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT])
        {
            _signals.Add(PosixSignalRegistration.Create(signal, _ => Release()));
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => Release();
    }

    /// Start watching. Returns null when there is nothing to watch for, so the caller
    /// can say so once rather than checking forever on a desktop.
    public static BatteryGuard? Start(string processName, TimeSpan every)
        => Power.OnMains() && !HasBattery() ? null : new BatteryGuard(processName, every);

    private static bool HasBattery()
    {
        try
        {
            return Directory.EnumerateDirectories("/sys/class/power_supply")
                            .Any(supply => File.Exists(Path.Combine(supply, "capacity")));
        }
        catch (Exception ex) when (Fs.IsExpectedIoFailure(ex))
        {
            return false;
        }
    }

    private void Check()
    {
        bool shouldHold = !Power.OnMains();

        if (shouldHold == _held) return;

        // Set before signalling, so a release racing in from a signal handler cannot
        // decide there is nothing to release.
        _held = shouldHold;

        int count = Power.Signal(_name, stop: shouldHold);

        Ui.Line(shouldHold
            ? $"[yellow]On battery: paused {count} encode(s). They resume on mains.[/]"
            : $"[green]Back on mains: resumed {count} encode(s).[/]");
    }

    /// Let everything go, whatever state it was in. Safe to call more than once, and
    /// safe to call when nothing was ever held.
    private void Release()
    {
        if (!_held) return;

        _held = false;
        Power.Signal(_name, stop: false);
    }

    public void Dispose()
    {
        _timer.Dispose();

        foreach (PosixSignalRegistration registration in _signals) registration.Dispose();

        Release();
    }
}

// =============================================================================
//  Speech — preparing text to be read aloud.
//
//  Shared by text-to-speech, which sends it to Google, and text-to-speech-local,
//  which sends it to a model running on this machine. Both want the same text:
//  markup and decoration read badly however they are voiced, and where a chunk
//  boundary falls is audible whoever is speaking.
//
//  Pure, and tested. It decides what a listener actually hears.
// =============================================================================
internal static class Speech
{
    /// Split cleaned text into pieces small enough for one request.
    ///
    /// Where the cut falls is audible, so the boundaries are chosen rather than counted
    /// to: a sentence end first, a word break if one sentence is somehow too long for a
    /// whole request, and only as a last resort a cut mid-word. Cutting mid-sentence
    /// would put a hard stop and a fresh breath in the middle of a clause.
    ///
    /// Measured in UTF-8 bytes because that is what the request carries.
    public static List<string> Chunk(string text, int maxBytes)
    {
        // Trim first. Text ending in whitespace otherwise produces a final chunk holding
        // nothing but that whitespace, whenever the chunk before it happened to fill up
        // exactly: a billable request that synthesises silence, an extra near-empty
        // segment in the joined audio, and input Google may reject as empty. Leading and
        // trailing whitespace is inaudible, so nothing is lost by dropping it.
        text = text.Trim();

        List<string> chunks = [];
        StringBuilder current = new();
        int currentBytes = 0;

        foreach (string piece in SentencePieces(text))
        {
            foreach (string unit in FitToLimit(piece, maxBytes))
            {
                int unitBytes = Encoding.UTF8.GetByteCount(unit);

                if (currentBytes > 0 && currentBytes + unitBytes > maxBytes)
                {
                    chunks.Add(current.ToString());
                    current.Clear();
                    currentBytes = 0;
                }

                current.Append(unit);
                currentBytes += unitBytes;
            }
        }

        if (current.Length > 0) chunks.Add(current.ToString());

        // The trim above handles the common case, but an interior run of whitespace long
        // enough to be split on its own would produce the same useless request. Both are
        // silent either way, so neither is worth paying for.
        chunks.RemoveAll(c => c.Trim().Length == 0);

        // A file that cleaned down to whitespace is filtered out before this is called,
        // so an empty result would mean the splitting itself dropped the text.
        return chunks.Count > 0 ? chunks : [text];
    }

    /// Break text at sentence ends and line breaks.
    ///
    /// The pattern matches positions, not characters -- a lookbehind and a lookahead with
    /// nothing in between -- so concatenating everything back together reproduces the
    /// input exactly. Nothing is dropped and no spacing is invented.
    private static string[] SentencePieces(string text)
        => Regex.Split(text, @"(?<=[.!?])(?=\s)|(?<=\n)");

    /// Cut one piece down until every part fits a single request.
    ///
    /// Only reached when a piece is already too big on its own: a sentence running to
    /// thousands of characters, or a run with no spaces at all, such as a long URL.
    private static IEnumerable<string> FitToLimit(string piece, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(piece) <= maxBytes)
        {
            yield return piece;
            yield break;
        }

        // Split after each run of whitespace, again as a zero-width match so the words
        // keep the spacing that separated them.
        foreach (string word in Regex.Split(piece, @"(?<=\s)(?=\S)"))
        {
            if (Encoding.UTF8.GetByteCount(word) <= maxBytes)
            {
                yield return word;
                continue;
            }

            // Nothing left to break on. Cut by character count, stepping back off a
            // surrogate pair so a cut never lands inside one astral character and
            // produces a lone surrogate that encodes as replacement bytes.
            int start = 0;
            while (start < word.Length)
            {
                int take = Math.Min(word.Length - start, maxBytes);

                while (take > 1 && Encoding.UTF8.GetByteCount(word.AsSpan(start, take)) > maxBytes)
                    take--;

                if (take > 1 && char.IsHighSurrogate(word[start + take - 1])) take--;

                yield return word.Substring(start, take);
                start += take;
            }
        }
    }

    /// Rewrite the things that read badly when spoken aloud.
    public static string Clean(string text)
    {
        // "C#" is otherwise read as "C hash".
        text = Regex.Replace(text, "C#", "CSharp");
        // Markdown and bullet decoration carries no meaning in audio.
        text = Regex.Replace(text, "[#*`^<>▪►]", string.Empty);
        // Underscores in identifiers should become word breaks, not "underscore".
        text = Regex.Replace(text, "[_]", " ");
        text = Regex.Replace(text, "[Gg]en [Aa][Ii]", "Generative AI");
        // Copyright footers repeat on every page and are pure noise.
        text = Regex.Replace(text, @"©.*?reserved\.", string.Empty);
        // Rules drawn out of = or - characters.
        text = Regex.Replace(text, "(={2,}|-{2,})", string.Empty);
        return text;
    }

}

// =============================================================================
internal static class Crypto
{
    /// generateKey(): repeat the keyword until it is as long as the text.
    public static string VigenereKey(string text, string keyword)
    {
        if (string.IsNullOrEmpty(keyword)) return string.Empty;
        if (text.Length == keyword.Length) return keyword;

        StringBuilder sb = new(keyword);
        for (int i = 0; i < text.Length - keyword.Length; i++)
            sb.Append(keyword[i % keyword.Length]);
        return sb.ToString();
    }

    /// cipherText(): shift each character by the key, wrapping within printable ASCII.
    public static string Encrypt(string plain, string key, int asciiMin = 32, int asciiMax = 126)
    {
        int span = asciiMax + 1 - asciiMin;
        StringBuilder sb = new(plain.Length);
        for (int i = 0; i < plain.Length; i++)
        {
            int x = ((plain[i] - asciiMin) + (key[i] - asciiMin)) % span;
            sb.Append((char)(x + asciiMin));
        }
        return sb.ToString();
    }

    /// originalText(): the inverse of Encrypt.
    public static string Decrypt(string cipher, string key, int asciiMin = 32, int asciiMax = 126)
    {
        int span = asciiMax + 1 - asciiMin;
        StringBuilder sb = new(cipher.Length);
        for (int i = 0; i < cipher.Length; i++)
        {
            int x = ((cipher[i] - asciiMin) - (key[i] - asciiMin) + span) % span;
            sb.Append((char)(x + asciiMin));
        }
        return sb.ToString();
    }

    /// Letters only.
    public static string Rot13(string input)
    {
        StringBuilder sb = new(input.Length);
        foreach (char c in input)
        {
            if (c is >= 'a' and <= 'z')      sb.Append((char)((c - 'a' + 13) % 26 + 'a'));
            else if (c is >= 'A' and <= 'Z') sb.Append((char)((c - 'A' + 13) % 26 + 'A'));
            else                             sb.Append(c);
        }
        return sb.ToString();
    }

    /// Letters by 13 and digits by 5, so the transform is its own inverse.
    public static string Rot13And5(string input)
    {
        StringBuilder sb = new(input.Length);
        foreach (char c in input)
        {
            if (c is >= 'a' and <= 'z')      sb.Append((char)((c - 'a' + 13) % 26 + 'a'));
            else if (c is >= 'A' and <= 'Z') sb.Append((char)((c - 'A' + 13) % 26 + 'A'));
            else if (c is >= '0' and <= '9') sb.Append((char)((c - '0' + 5) % 10 + '0'));
            else                             sb.Append(c);
        }
        return sb.ToString();
    }

    /// get_password_entropy(): bits of entropy, and the average number of guesses
    /// to break it. Computed as length * log2(pool) rather than log2(pool**length)
    /// so nothing overflows; the attempt count needs BigInteger regardless.
    public static (double Entropy, BigInteger Attempts) PasswordEntropy(
        int passwordLength, int poolSize = 92)
    {
        double entropy = passwordLength * Math.Log2(poolSize);
        BigInteger attempts = Pow2(entropy - 1);
        return (entropy, attempts);
    }

    /// 2**x, for an x far too large for double to represent the result.
    ///
    /// The integer part becomes an exact BigInteger.Pow; the fractional part is a
    /// factor in [1, 2) applied afterwards. Scaling that factor by a power of two
    /// keeps the correction exact in binary — no decimal rounding sneaks in.
    public static BigInteger Pow2(double exponent)
    {
        if (exponent <= 0) return BigInteger.Zero;

        int whole = (int)Math.Floor(exponent);
        double fraction = exponent - whole;

        BigInteger value = BigInteger.Pow(2, whole);
        if (fraction == 0) return value;

        const int Precision = 20;   // bits kept from the fractional factor
        BigInteger scaled = new(Math.ScaleB(Math.Pow(2, fraction), Precision));
        return value * scaled >> Precision;
    }
}

// =============================================================================
//  Snd — the Oxygen notification sounds every script signs off with.
//
//  Calls ffplay directly rather than going through the `audio-play` script:
//  a nested file-based app costs ~1 s of startup, which would be paid by every
//  script in the suite and repeatedly inside error loops. `audio-play` still
//  ships as a command for ranger and other external callers.
// =============================================================================
internal static class Snd
{
    public static void Play(string oggPath)
        => Proc.Spawn("ffplay", "-loglevel", "quiet", "-autoexit", "-nodisp", oggPath);

    /// Play something meant to be listened to, rather than a notification beep.
    ///
    /// mpv rather than ffplay, because mpv reads the listener's own configuration --
    /// speed, volume -- and ffplay has none to read. Measured on six seconds of
    /// speech: ffplay 6.18s, mpv told to ignore the config 6.35s, mpv with it 4.12s,
    /// which is the speed=1.5 set there. Nothing about the rate is decided here; the
    /// point is to stop overriding a preference that already exists.
    ///
    /// --no-video keeps it windowless even where that configuration says
    /// fullscreen=yes, checked rather than assumed. --no-terminal because what
    /// started this was a keystroke, not a shell.
    ///
    /// Falls back to the beep player when mpv is absent: played at the wrong speed
    /// beats not played at all.
    public static void Speak(string path)
    {
        if (Proc.Exists("mpv")) Proc.Spawn("mpv", "--no-video", "--no-terminal", path);
        else Play(path);
    }

    public static void Success() => Play(Path.Combine(Paths.SoundTheme, "Oxygen-K3B-Finish-Success.ogg"));
    public static void Error()   => Play(Path.Combine(Paths.SoundTheme, "Oxygen-K3B-Finish-Error.ogg"));

    /// A desktop toast, for the clipboard scripts that report in the background.
    public static void Notify(string summary, string body = "", int timeoutMs = 10000)
        => Proc.Spawn("notify-send", "-t", timeoutMs.ToString(CultureInfo.InvariantCulture), summary, body);
}

// =============================================================================
//  Clip — replaces pyperclip. Wayland and X11, no package required.
// =============================================================================
internal static class Clip
{
    private static bool Wayland =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    /// Raw, not trimmed: the cipher scripts warn about leading and trailing
    /// spaces precisely because they are part of the payload.
    public static string Paste()
        => Wayland && Proc.Exists("wl-paste")
            ? Proc.CaptureRaw("wl-paste", "-n")
            : Proc.CaptureRaw("xclip", "-selection", "clipboard", "-o");

    public static void Copy(string text)
    {
        if (Wayland && Proc.Exists("wl-copy")) Proc.Pipe(text, "wl-copy");
        else Proc.Pipe(text, "xclip", "-selection", "clipboard");
    }

    public static void Clear() => Copy(string.Empty);
}

// =============================================================================
//  Jobs — how many files to work on at once.
//
//  The programs that convert media are bound by an encoder that mostly runs on
//  one core, so processing several files at once is close to a linear win. But
//  they are not free-running: each one also spawns threads of its own, and on a
//  spinning disk several concurrent read/write streams can be slower than one.
//  Hence a dial rather than a hardcoded degree of parallelism.
// =============================================================================
internal static class Jobs
{
    /// Roughly what one concurrent encoder or typesetter wants. xelatex is the
    /// hungriest of them; ffmpeg on audio and cwebp want far less.
    private const int MemoryPerJobMb = 512;

    /// Where the number below came from, for --help and for diagnosing a surprise.
    ///
    /// Declared BEFORE Default: field initialisers run in declaration order, so
    /// putting this after would blank whatever Compute() had just written into it.
    internal static string Derivation { get; private set; } = string.Empty;

    /// How many files to work on at once on THIS machine.
    ///
    /// Nothing here is a fixed number: it is derived at startup from the cores and
    /// memory actually available to this process, so the same script does the
    /// right thing on a laptop, a 64-core workstation, or inside a container with
    /// a CPU quota.
    internal static int Default { get; } = Compute();

    private static int Compute()
    {
        // An explicit policy wins over anything inferred.
        string? configured = Environment.GetEnvironmentVariable("JOBS");
        if (int.TryParse(configured, NumberStyles.Integer, CultureInfo.InvariantCulture,
                         out int requested) && requested >= 1)
        {
            Derivation = $"JOBS={requested}";
            return requested;
        }

        // ProcessorCount already follows CPU affinity and cgroup quotas, so this
        // is how many cores this process may actually use, not how many are
        // installed. Halved because the tools being driven thread internally —
        // one process per core oversubscribes for very little extra throughput.
        int cores = Environment.ProcessorCount;
        int byCpu = Math.Max(1, cores / 2);

        // Each job is a whole separate process, so memory is the other ceiling.
        int? availableMb = AvailableMemoryMb();
        int byMemory = availableMb is int mb && mb > 0
            ? Math.Max(1, mb / MemoryPerJobMb)
            : int.MaxValue;

        int chosen = Math.Min(byCpu, byMemory);

        Derivation = availableMb is int m
            ? $"{cores} cores/2 = {byCpu}, {m} MB free/{MemoryPerJobMb} MB = {byMemory} -> {chosen}"
            : $"{cores} cores/2 = {byCpu} (memory unknown)";

        return chosen;
    }

    /// Memory the kernel says is actually available right now, or null if it will
    /// not say — which is the case anywhere without a Linux-style /proc.
    private static int? AvailableMemoryMb()
    {
        const string MemInfo = "/proc/meminfo";

        try
        {
            foreach (string line in File.ReadLines(MemInfo))
            {
                if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal)) continue;

                string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length >= 2 &&
                    long.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture,
                                  out long kilobytes))
                    return (int)(kilobytes / 1024);
            }
        }
        catch (Exception ex) when (Fs.IsExpectedIoFailure(ex))
        {
            // No /proc, or it is not readable. The CPU count alone will do.
        }

        return null;
    }

    /// Add -j/--jobs to a program whose inputs can be handled independently.
    /// Args.Usage appends the computed default itself, so the text does not repeat it.
    internal static Args Add(Args args)
        => args.Opt("-j", "--jobs",
                    @default: Default.ToString(CultureInfo.InvariantCulture),
                    help: $"Files to process at once, 1 for one at a time " +
                          $"[{Derivation}; set JOBS to override]");

    /// Read the flag back, never below one and never wildly above what the machine
    /// can run.
    internal static int From(ArgVals values)
        => Math.Clamp(values.Int("jobs", Default), 1, Environment.ProcessorCount * 2);
}

// =============================================================================
//  Sys — the destructive operations behind the backup and maintenance scripts.
//
//  Everything here can delete or overwrite data, so it all routes through one
//  place that honours DryRun. Set Sys.DryRun and a script prints exactly what it
//  would run, in a form you can read back against the original, without touching
//  the disk.
// =============================================================================
internal static class Sys
{
    /// When true, commands are printed rather than executed.
    public static bool DryRun { get; set; }

    /// Run a command, or show it under DryRun. Returns 0 when skipped, so a
    /// dry run walks the whole script rather than stopping at the first step.
    public static int Run(string exe, params string[] args)
    {
        if (DryRun)
        {
            Ui.Line($"[dim]{Ui.Esc(Format(exe, args))}[/]");
            return 0;
        }
        return Proc.Run(exe, args);
    }

    /// Run a command as root. Called out separately because these are the ones
    /// worth reading twice.
    public static int Sudo(string exe, params string[] args)
        => Run("sudo", [exe, .. args]);

    /// rsync, with the destructive flags supplied by the caller.
    public static int Rsync(params string[] args) => Run("rsync", args);

    public static int SudoRsync(params string[] args) => Sudo("rsync", args);

    /// Record when a backup last succeeded — the equivalent of `date > file`.
    /// These stamps are what tell you a drive is stale.
    public static void Stamp(string stateName)
    {
        string path = Path.Combine(Paths.ShortcutState, $"{stateName}.txt");
        StampFile(path);
    }

    public static void StampFile(string path)
    {
        if (DryRun)
        {
            Ui.Line($"[dim]date > {Ui.Esc(path)}[/]");
            return;
        }

        try
        {
            string? parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            // `date` with no format, matching what the shell scripts wrote.
            File.WriteAllText(path, Proc.Capture("date") + Environment.NewLine);
        }
        catch (Exception ex) when (Fs.IsExpectedIoFailure(ex))
        {
            Ui.Warn($"Could not write the date stamp {path}: {ex.Message}");
        }
    }

    // --- btrfs ---------------------------------------------------------------

    /// Delete a subvolume. Missing subvolumes are not an error: on a first run
    /// there is nothing to rotate out yet.
    public static void DeleteSubvolume(string path) => Sudo("btrfs", "subvolume", "delete", path);

    /// Take a read-only snapshot. Read-only because a backup that can be edited
    /// in place is not a backup.
    public static void Snapshot(string source, string destination)
        => Sudo("btrfs", "subvolume", "snapshot", "-r", source, destination);

    /// The common one-deep rotation: throw away @previous, make the current state
    /// the new @previous, ready for a fresh sync into @current.
    public static void RotatePreviousSnapshot(string current, string previous)
    {
        Ui.Info("Deleting previous snapshot...");
        DeleteSubvolume(previous);

        Ui.Info("Creating a new read only snapshot...");
        Snapshot(current, previous);
    }

    /// Remove a file if it is there, quietly.
    public static void Remove(string path)
    {
        if (DryRun) { Ui.Line($"[dim]rm -f {Ui.Esc(path)}[/]"); return; }

        try
        {
            File.Delete(path);   // already a no-op when the file is absent
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ui.Warn($"Could not remove {path}: {ex.Message}");
        }
    }

    /// Move everything inside a directory (not the directory itself) elsewhere.
    ///
    /// The contents are listed explicitly rather than passing a glob, so a source
    /// directory that is empty is a no-op instead of an error about "dir/*".
    public static void MoveContents(string sourceDir, string destinationDir)
    {
        if (!Directory.Exists(sourceDir))
        {
            Ui.Warn($"Skipping {sourceDir} (not present)");
            return;
        }

        List<string> entries = Directory.GetFileSystemEntries(sourceDir)
            .OrderBy(e => e, StringComparer.Ordinal)
            .ToList();

        if (entries.Count == 0)
        {
            Ui.Line($"[dim]Nothing to move from {Ui.Esc(sourceDir)}[/]");
            return;
        }

        Ui.Info($"Moving {entries.Count} item(s) to {destinationDir}");

        if (DryRun)
        {
            Ui.Line($"[dim]move {Ui.Esc(sourceDir)}/* -> {Ui.Esc(destinationDir)}[/]");
            return;
        }

        // force: these are backup stages moving a queue onward, where the destination
        // holding an older copy of the same name is expected.
        Fs.MoveInto(entries, destinationDir, force: true);
    }

    /// The rsync log every laptop backup writes, restarted each run.
    public static string CopyLog => Path.Combine(Paths.ShortcutState, "copy_log.txt");

    /// The exclude list shared by the home-directory backups.
    public static string HomeExcludes =>
        Path.Combine(Paths.Backups, "RSYNC_EXCLUDE", "rsync-homedir-local.txt");

    /// Add --dry-run to a script, wired into Sys.DryRun.
    public static Args WithDryRun(Args args)
        => args.Flag("-n", "--dry-run", "Print the commands instead of running them");

    /// Call right after parsing to apply the flag.
    public static void Apply(ArgVals values)
    {
        DryRun = values.Flag("dry-run");
        if (DryRun) Ui.Line("[bold yellow]Dry run — no changes will be made.[/]");
    }

    /// Render a command the way you would have to type it, so a dry run can be
    /// read straight across against the original shell script. Anything a shell
    /// would interpret gets quoted — note that the real call passes these through
    /// ArgumentList, so nothing is ever actually glob-expanded.
    private static string Format(string exe, IEnumerable<string> args)
        => exe + " " + string.Join(' ', args.Select(Quote));

    private static string Quote(string arg)
    {
        if (arg.Length == 0) return "''";
        bool needsQuoting = arg.Any(c => char.IsWhiteSpace(c) || c is '*' or '?' or '[' or ']'
                                          or '{' or '}' or '$' or '`' or '"' or '\\' or ';' or '&');
        return needsQuoting ? "'" + arg.Replace("'", @"'\''", StringComparison.Ordinal) + "'" : arg;
    }
}

// =============================================================================
//  Pass — the `pass` password store, shared by otp-copy, password-copy and
//  password-show.
// =============================================================================
internal static class PassStore
{
    public static string Root => Path.Combine(Paths.Home, ".password-store");

    /// Entry names under a subtree of the store ("password", "otp"), relative and
    /// without the .gpg suffix — i.e. exactly the names `pass` itself expects.
    public static IReadOnlyList<string> Entries(string subdirectory)
    {
        string root = Path.Combine(Root, subdirectory);
        if (!Directory.Exists(root)) return [];

        List<string> entries = Directory.EnumerateFiles(root, "*.gpg", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path))
            .Select(name => name[..^".gpg".Length])
            .ToList();

        entries.Sort(StringComparer.Ordinal);
        return entries;
    }
}

// =============================================================================
//  Num — replaces num2words.
//
//  Must work on BigInteger: password-generate reports the brute-force attempt
//  count for a 130-bit password, which is a 40-digit number.
// =============================================================================
internal static class Num
{
    private static readonly string[] Ones =
    [
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
        "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen",
        "seventeen", "eighteen", "nineteen"
    ];

    private static readonly string[] Tens =
    [
        "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"
    ];

    /// Short scale, matching num2words' English output.
    private static readonly string[] Scales =
    [
        "", "thousand", "million", "billion", "trillion", "quadrillion", "quintillion",
        "sextillion", "septillion", "octillion", "nonillion", "decillion", "undecillion",
        "duodecillion", "tredecillion", "quattuordecillion", "quindecillion",
        "sexdecillion", "septendecillion", "octodecillion", "novemdecillion", "vigintillion"
    ];

    public static string ToWords(long n) => ToWords(new BigInteger(n));

    /// num2words(n) for English, including the British "and" in "one hundred and one"
    /// and the ", " between scale groups.
    public static string ToWords(BigInteger n)
    {
        if (n.IsZero) return "zero";

        string prefix = string.Empty;
        if (n.Sign < 0) { prefix = "minus "; n = -n; }

        // Break into groups of three digits, least significant first.
        List<int> groups = new();
        BigInteger thousand = new(1000);
        while (!n.IsZero)
        {
            groups.Add((int)(n % thousand));
            n /= thousand;
        }

        if (groups.Count > Scales.Length)
            return prefix + "a number too large to name";

        List<string> parts = new();
        for (int i = groups.Count - 1; i >= 0; i--)
        {
            if (groups[i] == 0) continue;   // num2words omits empty groups entirely
            string words = ThreeDigits(groups[i]);
            parts.Add(i == 0 ? words : $"{words} {Scales[i]}");
        }

        if (parts.Count == 1) return prefix + parts[0];

        // num2words joins groups with ", ", except that a final units group below
        // one hundred is attached with " and ":
        //     1,002,069 -> "one million, two thousand and sixty-nine"
        //     1,000,100 -> "one million, one hundred"
        bool trailingAnd = groups[0] is > 0 and < 100;
        string head = string.Join(", ", parts.Take(parts.Count - 1));
        return prefix + head + (trailingAnd ? " and " : ", ") + parts[^1];
    }

    private static string ThreeDigits(int n)
    {
        int hundreds = n / 100, rest = n % 100;

        if (hundreds == 0) return TwoDigits(rest);
        if (rest == 0) return $"{Ones[hundreds]} hundred";
        return $"{Ones[hundreds]} hundred and {TwoDigits(rest)}";
    }

    private static string TwoDigits(int n)
    {
        if (n < 20) return Ones[n];
        int tens = n / 10, unit = n % 10;
        return unit == 0 ? Tens[tens] : $"{Tens[tens]}-{Ones[unit]}";
    }

    /// get-passphrase-strength's seconds_to_printable(): report only the largest
    /// unit that is non-zero.
    public static string HumanizeSeconds(double seconds) => HumanizeSeconds(BigFloor(seconds));

    /// The exact-arithmetic form. Brute-force times run to tens of digits, where
    /// a double has already thrown away everything below the sixteenth.
    public static string HumanizeSeconds(BigInteger secs)
    {
        BigInteger minutes = secs / 60;
        BigInteger hours = minutes / 60;
        BigInteger days = hours / 24;
        BigInteger years = days / 365;

        if (years.IsZero && days.IsZero && hours.IsZero && minutes.IsZero)
            return $"{ToWords(secs)} seconds";
        if (years.IsZero && days.IsZero && hours.IsZero) return $"{ToWords(minutes)} minutes";
        if (years.IsZero && days.IsZero) return $"{ToWords(hours)} hours";
        if (years.IsZero) return $"{ToWords(days)} days";
        return $"{ToWords(years)} years";
    }

    /// math.floor() for values far beyond long.MaxValue.
    public static BigInteger BigFloor(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return BigInteger.Zero;
        return new BigInteger(Math.Floor(value));
    }
}

// =============================================================================
//  Args — a small argparse-compatible parser.
//
//  Not Spectre.Console.Cli: that is a separate package whose stable line lags
//  Spectre.Console, its CommandApp + settings-class model fights top-level
//  statements, and it has no equivalent for the str2bool / nargs='?' option
//  that media-length-move relies on.
//
//  Supports: -s V, -sV, --speed V, --speed=V, clustered short flags (-de),
//  the "--" terminator, and positionals interleaved with options.
// =============================================================================
internal sealed class Args
{
    private sealed class Spec
    {
        public string Short = string.Empty;      // "-s" (may be empty)
        public string Long = string.Empty;       // "--speed"
        public string Key = string.Empty;        // "speed"
        public string Help = string.Empty;
        public bool IsFlag;
        public bool Required;
        public string? Default;
        public string[]? Choices;
        public bool ValueOptional;               // nargs='?'
        public string? ConstValue;               // the value used when nargs='?' is bare
    }

    private readonly string _prog;
    private readonly string _description;
    private readonly List<Spec> _specs = [];
    private readonly List<(string Name, string Help)> _positionals = [];
    private (string Name, int Min, string Help)? _rest;

    public Args(string prog, string description = "")
    {
        _prog = prog;
        _description = description;
    }

    /// argparse action='store_true'.
    public Args Flag(string shortName, string longName, string help = "")
    {
        _specs.Add(new Spec
        {
            Short = shortName, Long = longName, Key = Key(longName),
            Help = help, IsFlag = true, Default = "false"
        });
        return this;
    }

    /// A valued option. `valueOptional` + `constValue` implement nargs='?'.
    public Args Opt(string shortName, string longName, string? @default = null,
                    bool required = false, string help = "", string[]? choices = null,
                    bool valueOptional = false, string? constValue = null)
    {
        _specs.Add(new Spec
        {
            Short = shortName, Long = longName, Key = Key(longName),
            Help = help, Required = required, Default = @default,
            Choices = choices, ValueOptional = valueOptional, ConstValue = constValue
        });
        return this;
    }

    /// A single required positional.
    public Args Pos(string name, string help = "")
    {
        _positionals.Add((name, help));
        return this;
    }

    /// argparse nargs='+' — everything left over.
    public Args Rest(string name, int min = 1, string help = "")
    {
        _rest = (name, min, help);
        return this;
    }

    public ArgVals Parse(string[] argv)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        HashSet<string> present = new(StringComparer.Ordinal);
        List<string> loose = new();

        Dictionary<string, string> declared = new(StringComparer.Ordinal);
        foreach (Spec spec in _specs)
            if (spec.Default is not null) values[spec.Key] = declared[spec.Key] = spec.Default;

        bool optionsDone = false;

        for (int i = 0; i < argv.Length; i++)
        {
            string token = argv[i];

            if (optionsDone || !LooksLikeOption(token))
            {
                loose.Add(token);
                continue;
            }

            if (token == "--") { optionsDone = true; continue; }

            if (token is "-h" or "--help") { Console.WriteLine(Usage); Environment.Exit(0); }

            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                string name = token, inline = string.Empty;
                bool hasInline = false;

                int eq = token.IndexOf('=', StringComparison.Ordinal);
                if (eq > 0)
                {
                    name = token[..eq];
                    inline = token[(eq + 1)..];
                    hasInline = true;
                }

                Spec spec = _specs.FirstOrDefault(s => s.Long == name)
                           ?? Fail($"unrecognized arguments: {token}");

                Consume(spec, hasInline ? inline : null, argv, ref i, values, present);
                continue;
            }

            // A short token: either a cluster of flags, or an option with its
            // value attached (-s1.5), or an option whose value is the next token.
            for (int c = 1; c < token.Length; c++)
            {
                string shortName = "-" + token[c];
                Spec spec = _specs.FirstOrDefault(s => s.Short == shortName)
                           ?? Fail($"unrecognized arguments: {shortName}");

                if (spec.IsFlag)
                {
                    Consume(spec, null, argv, ref i, values, present);
                    continue;
                }

                // Everything after this character is the value, if anything is.
                string? attached = c + 1 < token.Length ? token[(c + 1)..] : null;
                Consume(spec, attached, argv, ref i, values, present);
                break;
            }
        }

        foreach (Spec spec in _specs)
            if (spec.Required && !present.Contains(spec.Key))
                Fail($"the following arguments are required: {spec.Short}/{spec.Long}");

        // Positionals first, then whatever remains is the rest-list.
        Dictionary<string, string> positional = new(StringComparer.Ordinal);
        int taken = 0;
        foreach ((string? name, string _) in _positionals)
        {
            if (taken >= loose.Count) Fail($"the following arguments are required: {name}");
            positional[name] = loose[taken++];
        }

        List<string> rest = loose.Skip(taken).ToList();
        if (_rest is { } r && rest.Count < r.Min)
            Fail($"the following arguments are required: {r.Name}");
        if (_rest is null && rest.Count > 0)
            Fail($"unrecognized arguments: {string.Join(' ', rest)}");

        return new ArgVals(values, present, positional, rest, declared);
    }

    private static void Consume(Spec spec, string? attached, string[] argv, ref int i,
                         Dictionary<string, string> values, HashSet<string> present)
    {
        present.Add(spec.Key);

        if (spec.IsFlag)
        {
            values[spec.Key] = "true";
            return;
        }

        string? value = attached;

        if (value is null)
        {
            bool nextIsValue = i + 1 < argv.Length && !LooksLikeOption(argv[i + 1]);
            if (nextIsValue) value = argv[++i];
            else if (spec.ValueOptional) value = spec.ConstValue ?? "true";
            else Fail($"argument {spec.Short}/{spec.Long}: expected one argument");
        }

        if (spec.Choices is not null && !spec.Choices.Contains(value))
            Fail($"argument {spec.Short}/{spec.Long}: invalid choice: '{value}' " +
                 $"(choose from {string.Join(", ", spec.Choices.Select(c => $"'{c}'"))})");

        values[spec.Key] = value!;
    }

    /// A leading '-' only starts an option when what follows is not a digit or a
    /// decimal point, so negative numbers stay usable as values.
    private static bool LooksLikeOption(string token)
    {
        if (token.Length < 2 || token[0] != '-') return false;
        if (token == "--") return true;
        return !char.IsDigit(token[1]) && token[1] != '.';
    }

    private static Spec Fail(string message)
    {
        Console.Error.WriteLine($"error: {message}");
        Snd.Error();
        Environment.Exit(2);
        return null!;
    }

    private static string Key(string longName) => longName.TrimStart('-');

    /// argparse-shaped help text.
    public string Usage
    {
        get
        {
            StringBuilder sb = new();

            StringBuilder head = new($"usage: {_prog} [-h]");
            foreach (Spec s in _specs)
            {
                string body = s.IsFlag ? s.Short : $"{s.Short} {s.Key.ToUpperInvariant()}";
                head.Append(s.Required ? $" {body}" : $" [{body}]");
            }
            foreach ((string? name, string _) in _positionals) head.Append(CultureInfo.InvariantCulture, $" {name}");
            if (_rest is { } r) head.Append(CultureInfo.InvariantCulture, $" {r.Name} [{r.Name} ...]");
            sb.AppendLine(head.ToString());

            if (!string.IsNullOrEmpty(_description))
            {
                sb.AppendLine();
                sb.AppendLine(_description);
            }

            if (_positionals.Count > 0 || _rest is not null)
            {
                sb.AppendLine();
                sb.AppendLine("positional arguments:");
                foreach ((string? name, string? help) in _positionals)
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  {name,-22}{help}");
                if (_rest is { } rr) sb.AppendLine(CultureInfo.InvariantCulture, $"  {rr.Name,-22}{rr.Help}");
            }

            sb.AppendLine();
            sb.AppendLine("options:");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  {"-h, --help",-22}show this help message and exit");
            foreach (Spec s in _specs)
            {
                string left = s.IsFlag
                    ? $"{s.Short}, {s.Long}"
                    : $"{s.Short} {s.Key.ToUpperInvariant()}, {s.Long} {s.Key.ToUpperInvariant()}";
                string help = s.Help;
                if (s.Choices is not null) help += $" (choices: {string.Join(", ", s.Choices)})";
                if (s.Default is not null && !s.IsFlag) help += $" (default: {s.Default})";

                if (left.Length <= 20) sb.AppendLine(CultureInfo.InvariantCulture, $"  {left,-22}{help}");
                else { sb.AppendLine(CultureInfo.InvariantCulture, $"  {left}"); sb.AppendLine(CultureInfo.InvariantCulture, $"  {"",-22}{help}"); }
            }

            return sb.ToString().TrimEnd();
        }
    }
}

/// The result of Args.Parse.
internal sealed class ArgVals
{
    private readonly Dictionary<string, string> _values;
    private readonly HashSet<string> _present;
    private readonly Dictionary<string, string> _positional;

    /// The defaults as declared, kept apart from _values because a supplied value
    /// overwrites the default there. Int and Dbl need the original back when what the
    /// user supplied is not a number at all.
    private readonly Dictionary<string, string> _defaults;

    internal ArgVals(Dictionary<string, string> values, HashSet<string> present,
                     Dictionary<string, string> positional, List<string> rest,
                     Dictionary<string, string>? defaults = null)
    {
        _values = values;
        _present = present;
        _positional = positional;
        _defaults = defaults ?? new Dictionary<string, string>(StringComparer.Ordinal);
        Rest = rest;
    }

    /// Everything matched by Args.Rest(), in the order given on the command line.
    public IReadOnlyList<string> Rest { get; }

    /// Was this option actually given (as opposed to falling back to its default)?
    public bool Has(string name) => _present.Contains(name.TrimStart('-'));

    public bool Flag(string name) => Str(name, "false") == "true";

    public string Str(string name, string fallback = "")
    {
        name = name.TrimStart('-');
        if (_positional.TryGetValue(name, out string? p)) return p;
        return _values.TryGetValue(name, out string? v) ? v : fallback;
    }

    public string? StrOrNull(string name)
    {
        name = name.TrimStart('-');
        if (_positional.TryGetValue(name, out string? p)) return p;
        return _values.TryGetValue(name, out string? v) ? v : null;
    }

    /// The option as a whole number.
    ///
    /// A value that will not parse falls back to the option's own declared default
    /// before it falls back to `fallback`, so mistyping "-w abc" behaves exactly like
    /// omitting -w. Nothing type-checks an option -- Args stores every value as a
    /// string -- so this is the only thing standing between a typo and a nonsense
    /// number reaching the tool being driven. epub-convert-multiple passing
    /// "--custom-size 0x968" to ebook-convert does not fail; it hangs.
    ///
    /// This is also why callers need not repeat the default as `fallback`. Writing it
    /// twice used to be the only way to get this behaviour, which meant editing the
    /// declared default silently left a stale second copy behind.
    public int Int(string name, int fallback = 0)
    {
        if (int.TryParse(Str(name), NumberStyles.Integer, CultureInfo.InvariantCulture,
                         out int v)) return v;

        return int.TryParse(DeclaredDefault(name), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out int d) ? d : fallback;
    }

    /// The option as a decimal, falling back the same way Int does.
    public double Dbl(string name, double fallback = 0)
    {
        if (double.TryParse(Str(name), NumberStyles.Float, CultureInfo.InvariantCulture,
                            out double v)) return v;

        return double.TryParse(DeclaredDefault(name), NumberStyles.Float,
                               CultureInfo.InvariantCulture, out double d) ? d : fallback;
    }

    /// What the option was declared with, or null if it was declared without one.
    private string? DeclaredDefault(string name)
        => _defaults.TryGetValue(name.TrimStart('-'), out string? d) ? d : null;

    /// argparse's str2bool: "yes/true/t/y/1/on" are true, everything else false.
    public bool Bool(string name, bool fallback = false)
    {
        string? value = StrOrNull(name);
        if (value is null) return fallback;
        return value.ToLowerInvariant() is "yes" or "true" or "t" or "y" or "1" or "on";
    }
}

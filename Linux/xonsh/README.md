# C# productivity suite

87 C# programs, ported from the xonsh/Python originals in [../Xonsh](../Xonsh).

Each one is a **C# file-based app**: a single executable file that declares its own
NuGet packages inline. There is no `.csproj` and no build step to remember — the
first run compiles, later runs use the cache.

## Running one

```sh
./media-length                     # in a folder of media
./audio-speed-change -s 1.5 *.opus
./file-tag physics lecture-*.mkv
./<anything> --help
```

Nothing is installed anywhere. These run in place, and find each other in place.

## The header every program starts with

```sh
#!/bin/sh
//bin/true; /usr/bin/dotnet "$0" -- "$@"; __rc=$?; [ -t 1 ] && printf '\033[?1l\033>'; exit $__rc
#:package Spectre.Console@0.57.2
#:property Configuration=Release
#:include lib/utilities.cs
```

Line 2 is doing two jobs at once. To `sh` it runs `/bin/true`, runs the file under
`dotnet`, then restores the terminal and passes the exit code on. To the C#
compiler it is an ordinary `//` comment, so the `#:` directives below it still parse.

Three reasons it is shaped that way rather than a plain `#!/…/dotnet` shebang:

- **`--` stops `dotnet run` from eating the program's own flags.** Without it,
  `dotnet run` claims `--help`, `-c`, `-f`, `-e`, `--file` and others before the
  program ever sees them. This suite uses `-f` (`epub-convert-multiple` font size),
  `-e` (`media-split-equal` equal parts) and `--help` everywhere, so they would
  silently go missing.
- **It is about twice as fast.** Measured on this machine: 0.36 s per run with the
  `--`, 0.68 s without.
- **It can restore the terminal after `dotnet` has exited** — see below.

The absolute path to `dotnet` is deliberate — ranger, `.desktop` actions and cron
do not have the conda environment activated.

## Shared code

The code programs include lives in `lib/`. This folder is `~/.local/bin`, so anything
at its top level is on `PATH`; keeping the libraries in their own folder leaves the
top level to the programs, the way `tests/` holds the tests.

| File | Contents | Included by |
| --- | --- | --- |
| `lib/utilities.cs` | `Ui`, `Proc`, `Fs`, `Media`, `Crypto`, `Snd`, `Clip`, `Num`, `Sys`, `Term`, `Speech`, `Ollama`, `Jobs`, `PassStore`, `Paths`, `Preview`, `Args` and `ArgVals` | every program |
| `lib/tui.cs` | `Dlg` — modal dialogs | the `-tui` wrappers that need a dialog box |
| `lib/naming.cs` | `Naming`, `PlanItem` — the code around the renaming model | `file-folder-rename`, `file-folder-rename-tui` |
| `lib/distribution.cs` | `Distribution` — splitting media into parts of equal length | `media-length-distribute` |
| `lib/contact-sheet.cs` | `ContactSheet` — a contact sheet's grid and frame times | `video-convert-image` |
| `lib/power.cs` | `Power`, `BatteryGuard` — mains or battery, and pausing encodes on battery | `video-convert` |

`#:include` compiles the file into the including program, so **every type
`utilities.cs` mentions must resolve in every program that includes it**. That is
why `utilities.cs` references only the BCL and Spectre.Console, and why the
Terminal.Gui helpers live in a separate `tui.cs` — otherwise every program would
have to carry Terminal.Gui.

For the same reason `utilities.cs` holds only code that more than one program uses.
Logic that belongs to one program stays in it; if it needs unit tests, or is shared
only by a program and its own `-tui`, it gets its own include file, compiled by those
programs and by the tests, so a mistake in it can break one program rather than every
one.

Notable pieces:

- **`Args`** — an argparse-compatible parser. Same flag syntax, same `--help`
  layout, same exit codes as the Python originals.
- **`Proc`** — `Run` / `Ok` / `Capture` / `Spawn` / `Call`, mapping onto xonsh's
  bare commands, `!( )`, `$( )` and trailing `&`. Everything goes through
  `ArgumentList`, never a concatenated string, so filenames with spaces or quotes
  are safe.
- **`Sys`** — every destructive operation, behind one `DryRun` switch.
- **`Ui.TrackParallel`** — progress bar over work that runs concurrently, used
  where the loop is a subprocess per file (ffprobe, cwebp, pdftotext).

## Composition

Programs call each other by name, resolved via `Proc.Call`, which prefers the copy
sitting next to the running script and falls back to `PATH`. So composition works
straight out of this folder, installed or not.

```
audio-process ──────────────► audio-speed-change / audio-volume-change
media-length-move-tui ──────► media-length-move
media-length-distribute-tui ► media-length-distribute
epub-convert-multiple-tui ──► epub-convert-multiple / epub-split
file-folder-rename-tui ─────► file-folder-rename --propose, then --apply
image-watermark-tui ────────► image-watermark
directory-file-permission-set-tui ─► directory-file-permission-set
media-split-equal ──────────► file-tag-percentage
pdf-convert-audio ──────────► pdf-convert-text ──► text-to-speech
password-generate ──────────► get-passphrase-strength
shortcut-update ────────────► snapper-rollback-snapshot-delete, hdd-size
update-shutdown ────────────► shortcut-update
```

The notification sound is the one exception: `Snd.Success()` calls `ffplay`
directly rather than going through `audio-play`, because a nested .NET process
would add roughly a second to every program in the suite. `audio-play` still
exists for ranger bindings and shell aliases.

## CLI first, dialogs in wrappers

Every program is a first-class CLI tool: all of its input arrives as arguments, and it
never prompts. Anything that needs to ask the user is a separate `*-tui` wrapper that
collects the answers and passes them to the base program.

This is not just tidiness. A program that prompts cannot be driven from cron, a pipe,
or another program — `media-split-equal` used to die outright with *"Cannot show
selection prompt since the current terminal isn't interactive"* the moment stdin was
not a terminal. Every program listed under **Parallel conversion** is now runnable
with stdin, stdout and stderr all redirected.

It also removes a real bug. `pdf-split` and `text-split` each took a size as an
argument *and* then showed a menu that overwrote it, so the value configured in the
caller was silently discarded unless you happened to pick "Custom". The argument is
now authoritative and the menus are gone.

Where a prompt asked whether to keep the originals, that is now a `-d/--delete` flag,
defaulting to off — the same shape `audio-speed-change` and `audio-volume-change`
always had. Without it the originals are moved into `Original_<kind>/`; with it they
go to the trash.

**No CLI program prompts.** Every one of them runs with stdin, stdout and stderr
redirected. The wrappers are:

| Wrapper | Collects | Base program |
| --- | --- | --- |
| `audio-add-music-tui` | which file is the music, its level, playback speed | `audio-add-music` |
| `audio-convert-foss-tui` | a use case → bitrate + codec | `audio-convert-foss` |
| `audio-process-tui` | speed or volume, and the value | `audio-speed-change` / `audio-volume-change` |
| `directory-file-permission-set-tui` | a permission preset | `directory-file-permission-set` |
| `epub-convert-multiple-tui` | output format and page size | `epub-convert-multiple` / `epub-split` |
| `file-folder-rename-tui` | automatic or interactive, then each name for review | `file-folder-rename` |
| `file-rename-extension-tui` | the new extension | `file-rename-extension` |
| `image-convert-tui` | whether to delete the originals | `image-convert` |
| `image-watermark-tui` | the watermark text | `image-watermark` |
| `media-combine-tui` | whether to delete the pieces once joined | `media-combine` |
| `media-length-distribute-tui` | how many parts, sort order | `media-length-distribute` |
| `media-length-move-tui` | listening hours, sort order | `media-length-move` |
| `media-length-tag-tui` | the tag to search for | `media-length-tag` |
| `media-split-equal-tui` | part length, then what to do with the remainder | `media-split-equal` |
| `mkv-extract-track-tui` | a track number **per file**, after showing `mkvinfo` | `mkv-extract-track` |
| `ocr-tui` | which of three OCR engines | `image-convert-text` / `ocr-ollama` / `ocr-genai` |
| `otp-copy-tui` · `password-copy-tui` · `password-show-tui` | which store entry | the matching CLI |
| `password-generate-tui` | password or seed phrase, and its length | `password-generate` |
| `pdf-split-tui` | pages per part | `pdf-split` |
| `text-split-tui` | how large each part should be | `text-split` |
| `text-to-speech-tui` | cloud or local, and the voice | `text-to-speech` / `text-to-speech-local` |
| `video-convert-audio-tui` | whether to delete the source videos | `video-convert-audio` |
| `video-convert-tui` | one of four conversion profiles | `video-convert` |
| `video-download-tui` | the download profile | `video-download` |

`audio-process-tui` was `audio-process`: it already held no logic of its own, only a
menu in front of two other programs, so it was renamed rather than split.

The three store pickers keep `Ui.Select` rather than a Terminal.Gui dialog, on
purpose: a password store has too many entries to arrow through and `Dlg.Choose` has
no search. The separation that matters is CLI versus wrapper, not which widget the
wrapper uses.

`mkv-extract-track` is the one place the split costs something. It used to print
`mkvinfo` and ask for a track per file, inside its loop. The CLI now takes one
`--track` for the whole batch; the wrapper preserves the per-file choice by running
`mkvinfo` itself and calling the CLI once per file.

## Dialog wrappers

The `*-tui` programs put up a dialog and then hand the answers to their base program.
They hold no logic of their own.

Choices render as a **vertical list**, navigated with the up and down arrows and
confirmed with Enter — the same shape as the `prompt_toolkit` `radiolist_dialog`
they replace. (Not a `MessageBox`: that lays its choices out as a row of buttons,
which navigate with Tab and Left/Right, so the arrow keys do nothing.)

Built on the scoped `Application.Create()` API; the static `Application.Init/Run/
Shutdown/Instance` members are obsolete in Terminal.Gui 2.4 and warn on every build.

Terminal.Gui needs a terminal it can measure, and draws nothing rather than
complaining when it cannot get one. Two things make that safe here:

- **The size is measured before Terminal.Gui starts**, via `Console.WindowWidth` —
  an ioctl that writes nothing and reads nothing. Terminal.Gui's own method is to
  write escape queries (`CSI 18 t`, `CSI 6 n`) and read the replies off stdin;
  under some launchers those replies never arrive, and it is left believing the
  screen is 0x0. Worse, if we then fell back, those unread replies sat in the input
  buffer and the Spectre prompt read them as keystrokes — desynchronising its key
  parser so arrow keys arrived as literal `^[OB` text and the list would not move.
  Measuring first avoids both, and the real size is handed to `app.Screen` when
  Terminal.Gui's own answer is unusable.
- **Any remaining failure is reported, not swallowed.** A silent fallback once made
  a real bug look like a design choice. `TUI_QUIET=1` suppresses the notice,
  `TUI_TRACE=1` adds a stack trace.

With no terminal at all it says so and exits cleanly, so these still behave
sensibly from a pipe or a cron job.

## Building

```sh
./build-all.sh          # compile everything, report failures
./build-all.sh audio    # only programs matching "audio"
```

This builds in place. It installs nothing. Run it once after cloning so the first
real use of each program does not pay the compile, and again after editing
`lib/utilities.cs` — a change there invalidates every program's cache. A change to
one of the other files in `lib/` invalidates only the programs that include it.

Build output goes to `~/.local/share/dotnet/runfile` (~2 MB per program).

## Installing

There is nothing to install, and on this machine nothing was:

```sh
ln -sfn "$PWD" ~/.local/bin        # the whole directory, one symlink
```

`~/.local/bin` *is* this folder. Editing a program here changes the command that
runs, immediately — no copy, no build step, no way to be out of date. Checking out a
feature branch is therefore how you try it: everything picks it up at once. The other
side of that is that a broken file here is a broken command on the system, so run
`./check.sh` after any bulk edit.

Linking the directory rather than each file also settles `#:include` for free.
Include paths resolve relative to the **entry file's own directory**, so a
per-program symlink would need `lib/` and `global.json` copied or linked next to it
-- a symlink to a single program fails to build, because dotnet looks for `lib/` beside
the link -- whereas with the directory linked they are already there.

Note that these share names with the xonsh originals. Whichever comes first on
`PATH` wins, so install deliberately.

## Packages

Seven, total. Only Spectre.Console and Terminal.Gui are on more than two programs.

| Package | Used by |
| --- | --- |
| `Spectre.Console` 0.57.2 | every program (replaces `rich` and `simple_term_menu`) |
| `Terminal.Gui` 2.4.17 | the `-tui` dialog wrappers (replaces `prompt_toolkit`) |
| `PdfPig` 0.1.15 | `pdf-combine`, `pdf-split` |
| `VersOne.Epub` 3.3.6 | `epub-split` |
| `Google.Cloud.TextToSpeech.V1` 3.18.0 | `text-to-speech` |
| `Google.Apis.Auth` 1.71.0 | `ocr-genai` |
| `ScottPlot` 5.1.59 | `audiobook-distribution` |

Versions are pinned rather than `@*` so a future release cannot silently change every
program at once.

Everything else shells out to the tools the originals used — `ffmpeg`, `mkvmerge`,
`cwebp`, `tesseract`, `pandoc`, `ebook-convert`, `gs`, `pdftotext`, `magick`,
`pass`, `pwgen`, `rsync`, `btrfs`. Replacing those with libraries would change
behaviour for no gain.

Deliberately **not** used, and why:

- **TagLibSharp** — `utilities.cs` cannot reference extra packages, so durations
  must come from `ffprobe` anyway. Two engines would make `media-length` and
  `media-length-move` disagree about the same folder. Parallel `ffprobe` removes
  the speed argument.
- **ImageSharp** — v3+ carries the Six Labors Split Licence, which is not free for
  every organisation, and v2.x is end-of-life. `magick` is installed and does the
  job.
- **TextCopy** — shells out to `xclip`/`wl-copy` itself, and clipboard access has
  to live in `utilities.cs`, where no package is allowed.
- **Humanizer** — its `ToWords()` is `long`-only, and `password-generate` reports a
  40-digit number.
- **Spectre.Console.Cli** — separate package, stable line lags Spectre.Console, and
  its `CommandApp` model fights top-level statements.

## The terminal is handed back the way it was found

The .NET host applies terminfo's `smkx` on startup — `ESC[?1h ESC=`, application
cursor-key mode — and never emits the matching `rmkx`. Verified: `dotnet --version`
alone leaves it set, while `/bin/echo` does not. Spectre and Terminal.Gui do the
same when they take the keyboard.

Left set, arrow keys keep arriving as SS3 (`ESC O B` rather than `ESC [ B`) after
the program has exited, so whatever runs next sees them as stray text — a file
manager stops responding to the arrows and fills with `^[OB`.

So the shell trampoline restores it, after `dotnet` has fully exited:

```sh
//bin/true; …/dotnet "$0" -- "$@"; __rc=$?; [ -t 1 ] && printf '\033[?1l\033>'; exit $__rc
```

The reset has to come from the shell rather than from C#: a `ProcessExit` handler
runs *before* the host's own console teardown, which re-applies `smkx` afterwards.
`[ -t 1 ]` keeps the escape out of redirected output — several of these programs
exist to be read by other programs. `Term` in `utilities.cs` additionally drains
buffered input after a prompt.


## Notification sounds and backgrounded processes

`audio-play`'s header is the one exception in the suite — stdout goes to
`/dev/null` and there is no terminal reset:

```sh
//bin/true; exec …/dotnet "$0" -- "$@" >/dev/null
```

Callers background it (`audio-play … &`). A backgrounded .NET process takes a
moment to start, so by the time its runtime emits `smkx` the foreground command
has finished and a file manager has already redrawn the screen — those escapes
land in the middle of its UI, and the trailing reset un-sets the keypad mode the
file manager just set for itself. Measured: 21 bytes of escape sequences arriving
after the foreground command exited; with stdout on `/dev/null`, zero.

That is enough when the caller is `/bin/sh`. It was **not** enough under xonsh,
whose job control let the escapes through — measured at 14 bytes even with the
redirect in place. That was why `epub-split` played no sound of its own and
`epub-convert-multiple-tui` played one for it. Now that nothing here runs under
xonsh, the question is moot: every program ends in `Ui.Done`, which reaches
`ffplay` directly from the foreground and writes nothing to the terminal.


## Rules after external output

A rule drawn straight after a child process can come out as a short broken stub.
`nms`, which animates a password into view for `password-show`, finishes without a
trailing newline, so the rule started at column 8 and wrapped.

`Console.CursorLeft` cannot help — it reports 0 regardless of what a child wrote,
and even after our own writes. So `Proc` notes whenever a child inherits the
terminal, and `Ui.Begin`/`End`/`Show` start on a fresh line when one has. The cost
is at most one blank line where the child already ended cleanly, which reads as
deliberate spacing.

## Menu navigation

Menus wrap: up from the first entry lands on the last, down from the last on the
first. With a five-item list the wanted entry is often the bottom one, and a
single press up beats scrolling past everything.

Menus longer than seven entries also accept **type-to-search**, which is what
`simple_term_menu`'s search gave the originals. That covers the password store
(45 entries) and the OTP store (26); shorter menus stay plain so a two-line
confirmation does not carry a search hint.

## Backing out of a menu

Every menu takes **Escape** to cancel. Because these menus gate the work that
follows, cancelling one cancels the command: it prints `Cancelled.`, exits 0, and
touches nothing. Every program with a menu behaves this way.

Note that a lone Escape can take a moment to register — the terminal has to rule
out an escape *sequence* (an arrow key sends `ESC [ A`) before it can treat the
byte as a bare Escape. Pressing it twice is instant.

`q` is not a cancel key. Spectre's prompt reads its own keys and exposes no hook
for arbitrary ones, so `q` would need a hand-rolled prompt to replace it.

### Watermarks sized against the screen, not the file

`image-watermark` passed `-pointsize` a fixed number, which is absolute pixels, so the
watermark shrank as the image grew. With the defaults a 72pt stamp was 14.7% of an
800x600 image's height and 1.5% of an 8000x6000 one -- on a 1080p screen, **158px of
text against 16px**, from the same command. Spacing was absolute too, so the tiling got
denser exactly as the text got smaller: a large photo came out with a rash of
illegible marks rather than a watermark.

Font size and spacing are now read as how they should look on a screen of
`--screen-height` (1080 by default) and multiplied by `Media.ScaleForScreen`. Measured
after, with the same `72 50 150` the wrapper passes:

| source | scale | pointsize | apparent at 1080p |
|---|---|---|---|
| 800x600 | 1.00 | 72 | 158 px |
| 1920x1080 | 1.00 | 72 | 88 px |
| 3000x2000 | 1.85 | 133 | 87 px |
| 6000x4000 | 3.70 | 267 | 87 px |
| 8000x6000 | 5.56 | 400 | 87 px |
| 6000x1000 | 3.12 | 225 | 87 px |

The scale is the larger of the two ratios, because fitting an image to a screen is
limited by whichever dimension is proportionally bigger -- height for a photo, width
for the panorama on the last row, which a height-only rule would have left too small.

Then the stamp is capped so it actually fits. Rotation is what makes this bite: "Not
For Sale. Only for review by manuj chandra sharma" sets to 1760x88 at 72pt, comfortable
on a 1920x1080 image -- until it is turned 45 degrees and needs **1307x1307**, running
off the bottom. The diagonal runs out, not the width, so a wider image does not help.

Scaling for the screen made that worse rather than causing it: the sentence was already
clipped at 1920x1080, where the scale is 1, but on a 4608x3456 photo the old fixed 72pt
fitted inside 3456 and enlarging it to 230pt pushed it to 4156 and over the edge.
Growing text in proportion to the image keeps a too-long sentence too long at every
size, so `Media.RotatedSize` and `Media.ShrinkToFit` measure the real rendered label --
fonts being proportional, a character count would not do.

Shrinking it to fit is the last resort, not the first, because a stamp that only just
fits tiles once and the point of a watermark is that it repeats. A rotated box costs
the sum of its sides, so the cure is a squarer label: folded onto four lines, the same
sentence at the same point size measures 514x349, rotates into 610x610, and tiles
three across instead of once clipped. `Media.BalanceLines` picks the breaks, choosing
the fewest characters the longest line can have -- filling each line to a target
instead leaves the remainder stranded, giving "Only for" above "manuj chandra sharma".

It breaks only at spaces, which is why ImageMagick's `caption:` is not used: that wraps
on width alone and renders `DRAFT` as "DR" above "AFT". And it only folds text that
does not fit on one line, so a short line stays a short line -- by the squareness rule
alone `(c) 2026 Manuj Sharma` would become three lines of six characters and read worse
for it.

It never goes below 1. An image smaller than the screen keeps the size it was given;
shrinking it would assume the viewer scales small images up to fill the window, which
is the viewer's business. That is why the 800x600 row is unchanged.

### Two ways to be read aloud

`text-to-speech` sends text to Google's Wavenet voices. `text-to-speech-local` sends
it to a model running here through ollama's OpenAI-shaped endpoint: nothing leaves the
machine and nothing is billed. `text-to-speech-tui` asks which, and which voice.

They share `Speech.Clean` and `Speech.Chunk`, because markup reads badly out loud
whoever voices it and a chunk boundary is audible whoever speaks it. That code was
private to the cloud program and so untestable; it is now covered.

Both talk to ollama through `Ollama` in `utilities.cs`, as does `ocr-ollama`: where
the server is, how a request is sent, and how its two error shapes are read -- its
own routes say `{"error": "..."}`, the OpenAI-shaped ones `{"error": {"message":
"..."}}` -- live there once. Each program keeps what is only its own: the prompt, how
long it will wait, and for speech the check that the reply really is audio.

What they do not share is why they split. Google refuses a request over 5,000
characters, so the cloud program has no choice. The local model takes 32,000 tokens and
would swallow most files whole -- splitting there buys a bar that moves and a failure
costing one chunk rather than an hour.

The local one is slow, and says so before it starts. Measured at 200, 600 and 1500
characters: 62 ms of audio per character, produced at about **1.7x realtime**, so ten
thousand characters is ten minutes of audio and twenty minutes of waiting.

| | cloud | local |
|---|---|---|
| voices | Wavenet, better | `female`/`male-american-english` |
| cost | per character | none |
| privacy | leaves the machine | stays |
| speed | faster than realtime | 1.7x slower |
| output | Opus in `.mka` | Opus in `.mka` |

The local audio is slowed and brought up to the cloud's loudness in that same pass.
The cloud program asks Google for `SpeakingRate 0.8`, deliberately slow because this
gets listened to at 1.5x; the local model refuses any such request outright -- *"only
speed 1 is supported"* -- so `atempo=0.82` does it afterwards. That figure is the same
file measured through both: **118.7 seconds locally against 145.4 from the cloud.**

Loudness needed more care than it looks. The gap measured 5.3 LU, -23.9 LUFS against
-18.6, which is why local sounded quiet. Plain gain is the obvious fix and the wrong
one: local already peaks at **+0.2 dBFS**, above full scale, so adding 5.3 dB distorts
-- measured at +0.5 dBFS. `loudnorm` reaches the same loudness holding the true peak
under the line. Its target is set a decibel high because single-pass loudnorm lands
consistently below what it is asked for, by 0.7 LU on one file and 1.3 on another.

| | duration | loudness | true peak |
|---|---|---|---|
| cloud | 145.4 s | -18.6 LUFS | -0.4 dBFS |
| local, before | 118.7 s | -23.9 LUFS | **+0.2 dBFS** |
| local, now | matched | **-18.8 LUFS** | -1.1 dBFS |

The service only returns wav, so the parts are concatenated, filtered and encoded to
Opus in one ffmpeg pass -- the single lossy step. A reply that is a refusal arrives as perfectly
valid JSON with a 400, so the status and the leading `RIFF` are both checked: writing
that to a `.wav` would leave a file that is not audio and says so only when something
tries to play it.

`--clipboard` speaks the clipboard instead of files, on either program -- `-C` on the
cloud one, where `-c` is already `--max-characters`. It **plays the audio and does not
report a filename**, because the keystroke that starts it has no terminal to print one
to: copy some text, press the key, hear it.

The file goes to `Path.GetTempPath()`, which honours `TMPDIR` as the rest of the suite
does and is tmpfs here -- so it costs no disk and is gone at the next reboot. Playback
is detached, so the program finishes while the audio carries on.

Speech plays through **mpv**, not ffplay, because mpv reads the listener's own
configuration and ffplay has none to read. Measured on six seconds of speech: ffplay
6.18 s, mpv told to ignore the config 6.35 s, mpv with it **4.12 s** -- the `speed=1.5`
set there. Nothing about the rate is decided in the program; the point is to stop
overriding a preference that already exists.

`Snd.Speak` is only for audio meant to be listened to. The notification beeps stay on
`Snd.Play` and ffplay at 1x, as they were -- all but those two use them, and none
wants a rate meant for speech. `--no-video` keeps mpv windowless even against a config
saying `fullscreen=yes`, checked rather than assumed, and it falls back to ffplay where
mpv is absent: played at the wrong speed beats not played. Naming files *and*
passing `--clipboard` is refused rather than one quietly winning, which on the cloud
program would be a billable guess.

For a window-manager binding:

```python
Key([mod], "r", lazy.spawn("text-to-speech --clipboard"), desc="Speak the clipboard"),
```

`--voice` already defaults to `Female`, so there is nothing else to pass.

### Durations people actually type

`Media.ParseDuration` takes `90s`, `39m`, `1.5h`, and now compounds: `1h25m`,
`1h 25m`, `2h30m15s`. The listening-time prompt is where that matters -- a commute is
an hour and twenty-five minutes, not 85 minutes.

The unit stays mandatory **on every part**, which is the whole reason the function
exists rather than an `int.TryParse`. Callers work in different units, so a bare number
means whatever the program downstream happens to use: `1` meaning one second where one
minute was intended turns an hour of audio into three and a half thousand files. So
`1h25` is refused -- the 25 could be anything.

Parts must descend and no unit may repeat, so `25m1h` and `1h1h` are refused rather
than interpreted. Both are likelier slips than intentions, and both dialogs simply ask
again -- a refusal costs one retype where a guess costs a wrong split.

## Parallel conversion

Twelve programs process their inputs concurrently and take `-j/--jobs`:

`audio-speed-change` · `audio-volume-change` · `audio-convert-foss` ·
`video-convert-audio` · `video-convert` · `image-convert` · `image-convert-text` ·
`pdf-convert-text` · `document-convert` · `epub-convert-multiple` ·
`image-watermark-tui` · `pdf-split`

Measured on this machine:

| Program | Serial | Parallel | |
| --- | --- | --- | --- |
| `audio-speed-change`, eight 3-minute Opus files | 5.6 s | 1.6 s at `-j 8` | 3.5× |
| `epub-convert-multiple`, four epubs to PDF | 7.6 s | 2.5 s at `-j 4` | 3.1× |
| `image-watermark-tui`, eight 1200×900 images | 7.6 s | 1.7 s at `-j 8` | 4.4× |
| `pdf-split`, seven 60-page PDFs | 1.9 s | 0.9 s at `-j 8` | 2.2× |
| `epub-split`, six epubs → 412 parts | 4.8 s | 1.6 s at `-j 6` | 3.0× |
| `epub-convert-multiple`, six epubs → PDF | 17.1 s | 4.5 s at `-j 6` | 3.8× |

The binaries these drive (Opus, cwebp, tesseract, pdftotext, Calibre, magick) each
run one job on one core, so the win comes from running several at once rather than
from threading any one of them.

`pdf-split` is the exception to the rule below: its work is in-process (PdfPig page
copies and one file write per part) rather than a child process, but a long book is
enough of both to be worth overlapping.

### One display for every parallel program

Anything with `-j` uses the same **nested** display, via `Ui.Track2`: a bar per item
on top, and the overall bar pinned underneath. A single shared bar tells you how many items are done but
not which are running, which reads as though nothing is happening in parallel at all
— so every one of these programs shows what is in flight.

The per-item bars are inserted *before* the overall bar rather than after it
(`ProgressContext.AddTaskBefore`), so the overall bar is always the bottom-most row.
On a run with more items than the terminal has rows, the finished bars scroll up out
of view and the overall bar stays on screen where it can still be read. Every
description goes through `Ui.FitDescription`, so all the bars start in the same
column whatever the file is called.

What fills a per-item bar depends on what the tool will tell us:

| Programs | Unit | Source |
| --- | --- | --- |
| the four ffmpeg converters | % of the source's duration | `-progress pipe:1` → `out_time_us=`, against `Media.Duration`, via `Media.ConvertWithProgress` |
| `epub-convert-multiple` | % reported by Calibre | `ebook-convert` prints `34% Running transforms on e-book...` on stdout |
| `pdf-split` | pages | counted directly |
| the rest | one step | cwebp, tesseract, pdftotext, pandoc and magick report nothing, so the bar is a single step and the spinner shows the file is in flight |

Both progress-parsing paths go through `Proc.OkStreaming`, which hands each stdout
line to a callback as it arrives while draining stderr on a separate task.

`Media.ConvertWithProgress` does not take ffmpeg's exit code as the last word on
whether a conversion happened. Two ways it lies:

- **It opens the output before it discovers it cannot encode**, leaving a nought-byte
  file where a converted one should be — indistinguishable from a success at a glance.
  Ask `audio-convert-foss` for 450 kbps on mono audio and libopus refuses (it caps at
  256 kbps *per channel*), and that is what you used to be left with.
- **`-n` refusals exit 0.** With `-n` (which `video-convert-audio` passes) and an
  output that already exists, this ffmpeg build prints *"File 'x' already exists.
  Exiting."* to stderr and then exits **zero**. Taken at face value that counted as a
  conversion: the untouched file got stamped with the source's date and the source was
  filed away into `Original_<kind>/` as though it were done.

So success means *the output was actually written* — the destination's existence, size
and mtime are compared across the run — and a failed run removes an output it created
itself. It never removes one that was already there, which is exactly the file the
`-n` refusal is protecting.

A single-step bar carries a small bonus: it is only advanced on success, so a file
that failed keeps a visibly empty bar rather than a full one. ffmpeg's last report
usually stops just short of the end, and a `txt` conversion reports far fewer stages
than a `pdf` one, so those bars are topped up to 100% when the tool exits cleanly.

For everything else the selection criterion is a **per-file child process**. Programs
that only rename files — `file-tag`, `file-number-remove`, `file-rename-extension` and
the rest — get
no `-j`, and should not: `rename(2)` is tens of microseconds, so the program's own
~0.36 s launch dwarfs the work, and there is no child process to overlap.

Several serial loops are serial because parallelism would be *wrong*, not slow.
`file-number`, `file-number-deep`, `file-tag-percentage`, `file-timestamp-sync` and
`directory-number` each mutate a counter that determines the output filename.
`media-split-equal` finds its output by globbing the current directory, and
`mkv-extract-track` prompts inside its loop. `video-convert` used to belong on this
list for the same reason as the first group — its predecessor shared one
`-passlogfile` across iterations — until each encode was given its own, which is what
lets all three of its modes run under `-j`.

### Keeping every track

The Matroska modes carry across every audio and subtitle track. Left to itself ffmpeg
selects one video, one audio and one subtitle and discards the rest, silently: measured
on a file with three subtitle tracks, archive mode kept one and said nothing. For the
copy you keep instead of the original that is a real loss, and quality mode's own
description promises the opposite.

The default has a sharper edge too. ffmpeg picks audio by **channel count**, so a 5.1
director's commentary beats 2.0 main audio and nothing reports it.

| | before | now |
|---|---|---|
| 3 subtitle tracks | 1, converted to `ass` | **3**, copied as `subrip`, languages kept |
| 2 audio tracks | 1 | **2**, languages kept |
| single-track source | — | **byte-identical** to before |

The video stream is named (`0:v:0`) rather than taken wholesale, because `-map 0` would
also take a second video stream -- an AVCHD file off a camcorder carries its programme
twice, which in a two-pass encode means two videos sharing one statistics file.
Verified on a two-video source: one video out, as intended. Audio and subtitles use `?`
so a file without either is not an error.

`-c:s copy`, because subtitles must not be re-encoded. Text to text would work, but a
bitmap track -- PGS off a disc, VOB off a DVD -- can only be copied, and ffmpeg refuses
the conversion outright. Copying is right for both, though the bitmap case is still
untested for want of a sample.

WhatsApp mode is unchanged: it writes mp4, which cannot hold ASS or PGS at all, and it
sends one clip to a phone rather than keeping anything.

### Four conversion profiles

`video-convert --mode` picks between them. All but WhatsApp write Matroska; the tag in
each filename keeps them apart, so one output folder can hold several.

| mode | codec | for |
|---|---|---|
| `whatsapp` | H.264 / AAC, mp4 | sharing, plus 80-second segments |
| `archive` | VP9 / Opus, 720p, crf 45 | keeping tutorials small enough to hoard |
| `quality` | VP9 / Opus, 1080p, crf 31 | bringing old originals forward |
| `fast` | VP9 / Opus, realtime | when size does not matter |

Surround audio needs two things before Opus will take it, and neither is obvious
from the failure. libopus rejects anything above stereo under mapping family 0, its
default, and ffmpeg labels most broadcast surround as `5.1(side)`, which Opus does not
recognise even under family 1 -- so asking for the family alone still fails. The fix
is the family plus a layout list that lets ffmpeg convert to the spelling Opus knows.
Nothing is downmixed: 5.1 stays 5.1 and 7.1 stays 7.1. It applies only above two
channels, so mono and stereo sources encode to the same bytes as before, and `archive`
and `whatsapp` never needed it because both fold to mono first.

`quality` exists for camcorder and DVD material -- AVCHD `.mts`, `.vob` off a disc --
and is modelled on what YouTube serves. Two of its decisions were measured rather than
chosen. CRF 31 is Google's published figure for 1080p VP9 and it reproduces the
reference files: they carry 2347 and 2909 kb/s of video at 24 and 25 fps, and this
setting on 1080i50 camcorder footage came to 4041 kb/s, the same picture once the
doubled frame rate is allowed for. Either side of it, on eight seconds of that footage:

| crf | kb/s | SSIM (Y) |
|---|---|---|
| 24 | 8784 | 0.9808 |
| 28 | 5564 | 0.9766 |
| **31** | **4041** | **0.9737** |
| 34 | 2937 | 0.9703 |

**All four modes deinterlace**, decided per file from the container's flag rather than
left to a filter. `bwdif`'s `deint=interlaced` governs whether a frame is *filtered*,
not whether one is emitted per field, so leaving the filter always on turned a
progressive 30 fps source into 60 fps -- twice the frames for nothing.

Which deinterlacer depends on the mode. `quality` uses `send_field`, making 1080i50
into 1080p50 and keeping the motion the camera recorded. The other three use
`send_frame`, one frame out per frame in: combing gone, frame count untouched, because
doubling the frame rate works against modes that exist to be small or quick.

Leaving the combing in was never the cheaper option, which is what settled it for
archive mode. On an interlaced 576-line source: **500 KB with the combing encoded into
it, 416 KB once deinterlaced.** Combing is high-frequency detail and the encoder pays
for it like anything else.

A progressive source is handed byte-for-byte the arguments it was handed before any of
this existed. Verified rather than assumed: the video stream of an archive conversion
of a progressive file has the same MD5 either way.

Inverse telecine is deliberately *not* attempted. NTSC film DVDs carry 23.976 fps as
29.97 interlaced, and the right answer there is `fieldmatch` + `decimate` rather than
deinterlacing. But guessing wrong in that direction throws away one frame in five of
genuinely interlaced video, permanently, whereas guessing wrong the other way costs
only some softness -- so it waits for a disc that actually needs it. `ffmpeg -i X -vf
idet -f null -` names one: a large repeated-field count is the signature.

Nothing is ever upscaled, and anamorphic sources keep their pixel aspect: a 1440x1080
AVCHD file stays 1440x1080 with 16:9 recorded in the container, rather than being
stretched to square pixels for a third more pixels and no more detail.

### WhatsApp output, sorted into two folders

A status post takes 60 seconds on WhatsApp, Instagram and Facebook alike, so pieces are
cut at 59. The output is sorted rather than piled into one folder:

```
in_converted/
    Parts/     long_A #whatsapp/                  a folder per video that was cut up
                   long_A #whatsapp-000.mp4
                   long_A #whatsapp-001.mp4
               Holiday/beach_C #whatsapp/         keeping the input's own structure
                   beach_C #whatsapp-000.mp4
    Unsplit/   long_A #whatsapp.mp4               the whole copy of those same videos
               Holiday/beach_C #whatsapp.mp4
    Whole/     short_B #whatsapp.mp4              short enough to post as it is
    readme.txt                                    everything that is not a video
```

Three folders rather than two. **Whole** is what never needed cutting; **Parts** holds
the pieces of everything that did, a folder per video; **Unsplit** keeps the whole copy
of those same videos, for when the pieces turn out not to be what was wanted. Keeping
that copy loose among the pieces was what made the output confusing before, not keeping
it at all.

The pieces of one video go in a folder of their own rather than loose among every other
video's, and **`files-group-move` is what puts them there** -- the same program you would
run in the folder by hand, called quietly so it does not scribble over the progress
display. Writing a second copy of that grouping inside `video-convert` was the first
attempt and the wrong one: these programs are meant to compose, not to each carry their
own version of the same idea.

It works the folder's name out from what the piece names have in common, which comes to
`long_A #whatsapp` whether there are four pieces or twelve -- `CleanPrefix` strips the
numbering tail either way. `SegmentsExist` therefore searches for the pieces rather than
looking in a folder whose name it would have to predict.

A cut-up video now produces two things, so a run is only finished when **both** exist.
Killed between them it redoes that video; verified from each half in turn, with the
other removed.

Each folder keeps the input's own structure inside it, which costs nothing on a flat
folder and stops two videos of the same name in different subfolders landing on each
other. A video is cut up **only if it is actually longer than 59 seconds**. Cutting a
short one produced a single piece that was the whole video again under another name, so
every short video appeared in the folder twice -- which was what made the output
confusing, more than where the files went.

**Pieces are equal, not filled to the brim.** Cutting every 59 seconds leaves a
remainder, and the remainder is the problem: a 120 second video came out as 59, 59 and
a two second stub. `Media.EqualCuts` asks for `ceil(duration / 59)` pieces instead, so
every piece is at most 59 seconds by construction and there is nothing left over.

| source | filled to 59 | equal |
|---|---|---|
| 95 s | 59 + 36 | 2 x 47.5 |
| 120 s | 59 + 59 + **2** | 3 x 40 |
| 200 s | 59 + 59 + 59 + 23 | 4 x 50 |

**Cuts are specified as frame numbers, not times.** `-segment_time` aims at "start plus
59 seconds" and takes the first keyframe at or after it; the keyframe forced at exactly
59.000 rounds a hair under 59 in mp4's timebase, so it was passed over and the next one
taken -- **a first piece of 67.36 seconds against a limit of 60.** The encode is pinned
to 30 fps constant, so second 59 is frame 1770 and `-segment_frames` has no edge to fall
off. Absolute frame numbers also stop the cuts drifting: `-segment_time` measures from
wherever the last cut landed, so one early cut drags every later one along.

Keyframes are forced onto the cut points in both passes, since the segmenter can only
cut where one exists. Left to x264's own spacing of 250 frames, a piece runs on to the
next keyframe after the mark -- asking for 80 produced 83.35, measured.

Measured pieces land within 20 milliseconds of their nominal length -- 40.02 against
40.00 -- which is AAC's last frame padding the container rather than a cut going astray.

### Sampling a whole video

`video-convert-image` writes one webp per video -- a grid of frames taken from end to
end of it, sized to the file manager's preview pane, so selecting a video shows you the
whole video.

**The frames come from the centre of each slice, not its start.** Sampling at zero
spends a tile on the black frame or studio logo most videos open with, and leaves the
final slice unrepresented, since the last frame would land at `duration - slice`.
Centres are symmetric. Checked against a source with a burned-in clock rather than
reasoned about: 600 seconds in 66 tiles read 00:00:04.6 to 00:09:55.5 at even steps.

**The grid is computed, and its floor is a frame count rather than a shape.** Columns
come from a minimum tile width, since past a point thumbnails stop being recognisable
and more of them is worse; rows follow from the video's own aspect. Requiring "at least
4 columns and 8 rows" suits landscape and falls apart on anything else -- 9:16 phone
footage forced into 8 rows gets squat landscape tiles, with **each frame shrunk to 67
pixels inside a 156 pixel box** that is otherwise black. Asking instead for at least 32
frames lets the shape follow the video: the same pane gives that footage 8x4 of
correctly shaped tall tiles, and landscape output is unchanged at 6x11.

**Seeking past the last frame is not an error.** A three second clip sampled 66 times
wants frames 0.045 seconds apart, and its final timestamps fall beyond the last real
frame at 2.9 -- where ffmpeg exits 0 and writes nothing at all. Only checking the file
on disk caught it, and without that check a missing tile would have shifted every later
frame into the wrong cell and still looked plausible. `ContactSheet.SpanTimes` now takes a tail
margin of one frame and repeats the closing frame instead.

**The pane's shape is shared.** `Preview.Width` and `Preview.Height` were written out
separately in `epub-convert-multiple`, which is how the two would have drifted the first
time either was tuned. They are unitless on purpose: Calibre is handed PostScript
points and this is handed pixels, and the rectangle is what they have in common.

### Names read by a model

`file-folder-rename` renames files and folders to one shape --
`<name> <edition> - <author> <#tags>.<extension>`, leaving out what is not there --
by asking a local model (ollama, `ornith-1.5:9b` unless `--model` says otherwise)
which words are the work and which the person:

```
Inferno John Doe Second Edition.epub          ->  Inferno 2E - John Doe.epub
Max Maven - Penguin Magic Lecture #archive.mkv ->  Penguin Magic Lecture - Max Maven #archive.mkv
The Hard Thing About Hard Things _ Building a Business When -- Horowitz, Ben -- HarperCollins, ... .epub
                                              ->  The Hard Thing About Hard Things - Ben Horowitz.epub
```

That is the part no pattern can do: `Max Maven - Penguin Magic Lecture` and `Never
Gonna Give You Up - Rick Astley` have the same shape and opposite meanings. The rest is
code in `naming.cs`, and none of it trusts the model:

- the `#tags` and extension are taken off before the model sees the name and put back
  untouched afterwards;
- an edition the model reports is kept only if the name really states it -- in testing
  a model put `2E` on a book with no edition and `1E` on `Vol. 1`;
- nothing is renamed onto an invalid name, a name already taken, or a name given to
  another item in the same run. Those are refused with the reason, and names are
  compared ignoring case so a USB stick cannot merge two files.

Thinking is off: with it, one name took five and a half minutes and reached the same
answer. The prompt and the reply's schema are not tied to a model, and
`tests/file-folder-rename-suite.tsv` scores any model in one command:

```sh
file-folder-rename --model gemma4 --evaluate tests/file-folder-rename-suite.tsv
```

`file-folder-rename-tui` asks automatic or interactive. Interactive runs `--propose` to a
plan file, shows each name for review, and runs `--apply` on the ones accepted -- so a
typed name gets exactly the checks a proposed one does.

### Waiting for mains

A folder of video takes hours, which is long enough to flatten a laptop, so
`video-convert` suspends its encoders while the machine is on battery and lets them go
again when the cable goes back in. `--ignore-battery` turns it off, for converting on a
train on purpose.

Suspending is free rather than throttled, which is what makes this worth doing instead
of just stopping. A VP9 encode stopped and resumed twice used **zero CPU ticks** while
stopped and produced a file **byte-identical** to the uninterrupted run, same size and
same md5.

`SIGSTOP` goes to the ffmpeg descendants, never the process group: signalling the group
would stop `video-convert` itself, and nothing would be left running to start it again.
.NET cannot send that signal -- `Process.Kill` is `SIGKILL` and nothing else -- so
`Power.Signal` reaches `kill(2)` directly.

A suspended encoder cannot damage anything. It only ever writes to a `.partial` file;
the final name appears from a `File.Move` after ffmpeg exits cleanly, so nothing
half-finished can look finished, and the next run deletes the stale partial and redoes
that one file.

Left to itself the kernel already rescues a suspended orphan -- an orphaned process
group with a stopped member is sent `SIGHUP` then `SIGCONT`, which holds for every way
this is launched, `--background` included, since a systemd scope keeps the session and
changes only the process group. Verified both ways: in-session the encoder died with
its parent, and only under an explicit `setsid` did it survive as `state=T, ppid=1`
holding 397 MB. Resuming on the way out is done deliberately anyway, signals included,
rather than relying on a rule nobody reads.

The check runs every 30 seconds. Its cost is not the issue -- 113 microseconds a
time, 41 ms spread over a three hour conversion -- but waking a machine that is sitting
paused on battery twice a minute is kinder than twelve times, and nobody plugs a cable
in and expects an answer inside a second. The price is up to half a minute of encoding
after the cable comes out, which is not what flattens a battery.

Unknown reads as mains. No mains entry is a desktop, an entry that will not say is a
machine that cannot be asked, and an unreadable tree is neither -- pausing on any of
them would stall a job that never resumes, which is a worse mistake than running on
battery.

### Giving the machine back

Every conversion runs in a low-priority systemd scope by default, and `video-convert-tui`
no longer asks. The dialog went because its answer never changed: a scope's weight only
decides who wins when two of them want the processor at once, so with nothing competing
it takes the whole machine. Measured alone: **15.28 of 16 cores at `CPUWeight=10`
against 15.26 at the usual 100.**

That leaves nothing for a foreground mode to buy. It could only let the conversion
*win* contests against your own work, and the measurement runs the other way -- a small
task took 0.32 s on an idle machine and 0.94 s beside a full-speed conversion.
`--full-speed` survives as a way out of the machinery, not a way to be quicker: it skips
the re-execution, the environment marker and the sibling lookup, which is worth having
if any of those misbehave.

The `-j` clamp moved with it. It belongs to the fallback, where no scope can be had and
the job count is the only lever left. Against sixteen competing threads, holding the
scope to two workers rather than eight left the competitor 13.45 cores instead of 12.65
-- five per cent of the machine -- while costing roughly half the throughput on an idle
one, where two VP9 encodes reached 9 of 16 cores. Worth paying only when it is all there
is.

| | scope | jobs |
|---|---|---|
| default | `CPUWeight=10` | full |
| `--full-speed` | none | full |
| no `systemd-run` | none possible | 2 |



`video-convert --background` is the one place where `-j` is not the whole answer. A
single ffmpeg was measured taking **8.7 of this machine's 16 cores** -- VP9 is given
`-row-mt`, whose purpose is to spread one encode wider -- so the job count has a floor
of roughly half the machine, and on a folder holding one video it does nothing at all.

The flag therefore re-executes the program inside a transient systemd scope at
`CPUWeight=10`, and ffmpeg inherits the cgroup. Not `nice`: the cpu cgroup controller
is delegated down to the per-application scopes, so the kernel divides the processor
between *scopes* first and only then ranks processes inside one by nice value. A niced
ffmpeg started from a file manager yields to that file manager and to nothing else.

One scope for the whole run, not one per encode. Wrapping each ffmpeg was measured and
rejected: `-j 2` then meant two scopes of weight 10 against a competitor's 100, so
asking for more jobs quietly bought more of the processor.

Measured against sixteen competing spinners, over a five second window:

| | competing work | conversion |
|---|---|---|
| without `--background` | 12.12 cores | 3.18 cores |
| with `--background` | 14.28 cores | 0.95 cores |

A weight, not a quota: with nothing else running the same conversion still took 9.01
cores. `IOWeight=10` is asked for too and currently does nothing here -- the io
controller is never delegated, and the NVMe queue is scheduled with `none`, so `ionice`
would be equally inert.

`-j` has no hardcoded default. It is computed at startup from the machine:

```
min( usable cores / 2,  MemAvailable / 512 MB )
```

`Environment.ProcessorCount` already follows CPU affinity and cgroup quotas, so
"usable cores" is what this process may actually run on, not what is installed —
verified: `taskset -c 0-3` yields 2, `taskset -c 0` yields 1. Halved because the
tools being driven thread internally, and one process per core oversubscribes for
very little extra throughput: the same run costs 9.3 s of CPU serially and 14.1 s
in parallel. The memory term stops a 64-core box with 2 GB free from starting 32
copies of xelatex.

`--help` shows the working:

```
-j JOBS  Files to process at once, 1 for one at a time
         [16 cores/2 = 8, 29128 MB free/512 MB = 56 -> 8; set JOBS to override]
```

Set `JOBS` in the environment to override it everywhere at once.

Use **`-j 1`** on a spinning disk, where several concurrent read/write streams
lose more to seeking than they gain, or when you want the output in a
deterministic order.

Two consequences worth knowing:

- **Message order is arbitrary.** Spectre serialises the writes so lines arrive
  intact, but which file reports first is down to timing. Sorting is unaffected —
  see the section below.
- **One error sound, at the end.** A per-failure beep would become a pile of
  overlapping `ffplay` processes; instead the run reports `N file(s) failed` and
  exits non-zero.

## Derived files keep their source's date

Every program that produces a file from another file copies the source's
modification time onto the output, via `Fs.CopyTimestamp`.

This matters because these folders get sorted by modified time. Without it, the
output order is whatever order the files happened to finish in — and for the
programs that convert concurrently (`pdf-convert-text`, `image-convert`,
`image-convert-text`, `epub-convert-multiple`) that order is arbitrary, so a folder
of extracted text comes out jumbled relative to the PDFs it came from. Carrying the
date across means a modified-time sort of the output reads in exactly the same order
as the input.

Splitters (`pdf-split`, `text-split`, `media-split-equal`,
`video-convert`) give every part the source's date, so the group as a whole
stays where the original was — and each part is offset **one millisecond** further
than the last, via `CopyTimestamp`'s third argument.

That offset is not cosmetic. Parts written inside the same millisecond end up with
byte-identical timestamps, which leaves a modified-time sort nothing to order them
by, and a file manager's tie-break can then show part 003 above part 001.

Where two files are merged into one, the output is named after whichever input it is
really a version of, and inherits *that* file's date: `embed-subtitle` takes the
video's (not the subtitle's), `audio-add-music` takes the speech track's (not the
music's), and `mkv-extract-track` takes the container's.

True combiners (`pdf-combine`, `media-combine`, `image-combine-pdf`) are left alone
— there is no single source date to inherit, so the output is genuinely new and gets
the current time.

**Renaming does not disturb any of this.** `rename(2)` updates a file's ctime, never
its mtime, so the tagging and numbering programs can reorder names freely without
touching a modified-time sort. This is why `media-split-equal` can stamp its parts
and *then* hand them to `file-tag-percentage` — the stamps survive the rename.

### The one way to lose this: copying without `--preserve`

All of the above only works if the *sources* carry meaningful dates. `cp` does not
preserve them unless you ask:

```sh
cp -rv --reflink=auto            src dst   # every copy gets the CURRENT time
cp -rv --reflink=auto --preserve=timestamps src dst   # dates carried across
```

`--reflink` and `--preserve` are orthogonal — the first controls data blocks (CoW
sharing), the second controls metadata. ranger's own `yy pp` is safe: it goes through
`copystat` → `os.utime(dst, ns=(...))` and preserves mtime to the nanosecond. A
`shell cp` binding does not, unless the flag is there.

On btrfs this is much worse than it looks, because a reflink copy is metadata-only and
so takes the same ~2 ms whether the files are 2 MB or 2 GB. Measured on three 200 MB
files:

| copy | mtime spread across the three files |
| --- | --- |
| `--reflink=always`, no preserve | **0.000000 s — byte-identical** |
| `--reflink=never`, no preserve | 0.188 s |
| `--reflink=always --preserve=timestamps` | the real gap, untouched |

Identical source dates mean the parts collide too — every group's part 1 lands on the
same stamp, every group's part 2 on the same stamp — and a modified-time listing
degenerates into whatever the file manager's tie-break decides:

```
1787111491.995283  vid-01-part-001-002r-050p.mkv
1787111491.995283  vid-02-part-001-002r-050p.mkv     <- tie
1787111491.996283  vid-01-part-002-001r-100p.mkv
1787111491.996283  vid-02-part-002-001r-100p.mkv     <- tie
```

A plain non-reflink `cp` gets away with it by accident: it is slow enough (~96 ms per
file above) that the copies land far enough apart not to collide, so the groups stay
separate even though the original dates are gone.

The fix belongs on the copy side, not here — no amount of offsetting can recover an
ordering that was destroyed before these programs ran.

## Destructive programs

Everything that deletes, overwrites or powers something off takes `--dry-run`,
which prints the exact commands instead of running them:

```sh
./laptop-backup-c --dry-run
./shortcut-update --dry-run --clean
./queue-move --dry-run
```

These were verified against the xonsh originals by comparing dry-run output
line-by-line, and were never executed during the port.

## Differences from the originals

Deliberate, all of them:

- **Bugs fixed.** `queue-move` hardcoded `/media/manuj/` on one line where every
  other used `$USER`. `snapper-rollback-snapshot-delete` printed "Would delete…"
  but deleted regardless. `directory-file-permission-set` prefixed paths with `./`,
  so it only ever worked on folders directly below the working directory.
  `file-number-deep` called `listdir()` inside `os.walk()`, visiting files once per
  directory level. Several `except argparse.ArgumentError` handlers referenced an
  out-of-scope `parser`.
- **`file-timestamp-sync` no longer sleeps.** It ran `touch` then `sleep` per file,
  so 100 files at a 60-second gap took 100 minutes of wall clock. It now sets the
  timestamps directly, with identical spacing, instantly.
- **`shortcut-update` no longer wipes `~/.local/share/dotnet/runfile`.** That is
  where this suite's compiled output lives; the original `rm -rf` would have forced
  every program to rebuild every other Saturday. It now prunes artifacts older
  than 30 days.
- **`get-passphrase-strength` is exact.** The original divided a 47-digit keyspace
  through a double, losing everything past the sixteenth digit. It now uses exact
  integer arithmetic.
- **Parallelism** where the work is independent: `media-length`, `media-length-tag`,
  `image-convert`, `image-convert-text`, `pdf-convert-text`.
- **`--help` and `--dry-run`** on programs that previously had neither.
- **`epub-split` is C# too**, which retired the last xonsh script and `utilities.xsh`
  with it. Reading is VersOne.Epub's job; the EPUB writer is hand-rolled on
  `ZipArchive` and `XDocument`, because the OCF container has rules a general library
  need not respect -- `mimetype` first and stored uncompressed -- and because each
  part needs a manifest listing only what it actually contains.

  Porting it was worth doing for reasons that only showed up once epubcheck was
  pointed at the old output: not one part it produced was valid. It omitted `dc:title`,
  `dc:language` and the required `nav` item; it treated `nav.xhtml` as a chapter and
  split that too; and, worst, ebooklib rebuilt each chapter through an HTML parser,
  lowercasing attribute names. SVG's `viewBox` became `viewbox` and
  `preserveAspectRatio` became `preserveaspectratio`, both case-sensitive, so cover
  scaling broke silently. Readers never complained; the validator did.

  The C# version never re-serialises the markup. Chunks are cut from the original text
  and pasted back between its own prelude and postlude, so what lands on disk is the
  source's own bytes. Resources keep their original paths and their original bytes, so
  every relative reference still resolves -- including the ones inside stylesheets,
  which are scanned for `url(...)` so a CSS background image is not left dangling.
  Obfuscated fonts survive too: `META-INF/encryption.xml` is carried over and the
  identifier it keys off is preserved.

  Measured against the three books in a twelve-book sample that were already valid --
  the other nine fail epubcheck as they ship -- structural errors went from 70 to zero,
  and clean parts from 0/25 to 12/25. What remains are cross-references whose targets
  now live in another part, which is inherent to splitting and cannot be fixed without
  rewriting links inside the markup, at the cost of the byte-exactness above.

- **`fontpreview-ueberzug`** is copied unchanged. It was already a POSIX shell
  script driving fzf and ImageMagick, not Python.

# readmd — terminal Markdown viewer

A **terminal-first, feature-rich Markdown viewer** with an optional browser mode. It renders Markdown right in your terminal — including **mermaid** and **D2** diagrams (as real images via Sixel), syntax-highlighted code, tables, GitHub-style alerts, math, and an Azure DevOps `[[_TOC_]]` table of contents — and live-reloads as you edit. When you want full fidelity, the same document opens in your browser with one keypress.

```bash
dnx readmd report.md                 # view in the terminal (TUI)
dnx readmd report.md --browser       # view in the browser (full fidelity)
```

> Requires the **.NET 10 SDK** (for `dnx`). `d2` on your `PATH` is needed for D2 diagrams, and a local `mmdc` (mermaid-cli) for mermaid. **High-quality PDF export** additionally needs **Node.js** and a one-time headless-browser download (`readmd install-pdf`, or accept the prompt in the browser); everything else works with no extra setup. Run `readmd doctor` to see what your terminal and machine support.

## Install

| How | Command |
| --- | --- |
| Run once, no install (.NET 10 SDK) | `dnx readmd README.md` |
| Masrah preview | `dnx readmd@0.10.0-preview.2 -- --masrah --offline README.md` |
| .NET global tool | `dotnet tool install -g readmd` |
| Standalone binary (no .NET needed) | Download `readmd-<version>-<os>-<arch>.zip`/`.tar.gz` from the [releases](https://github.com/MoaidHathot/readmd/releases) and put `readmd` on your `PATH` |
| Scoop (Windows) | `scoop install https://github.com/MoaidHathot/readmd/releases/latest/download/readmd.json` |
| Homebrew (macOS / Linux) | `brew install --formula https://github.com/MoaidHathot/readmd/releases/latest/download/readmd.rb` |
| winget (Windows) | manifests are attached to each release (`winget.zip`) for `winget install --manifest` |

Standalone builds are self-contained single-file executables for Windows, Linux and macOS (x64 and arm64), built by the release workflow from a `v*` tag; `SHA256SUMS.txt` lists their checksums. Keep the `.playwright` folder next to the executable if you want PDF export.

## Features

- **Runs in the terminal** as a full TUI (alternate screen, scrolling, overlays).
- **One-shot launch** via `dnx readmd <file>` (or `npx`-style global install).
- **GitHub-Flavored Markdown**: headings, **bold/italic/strikethrough**, inline code, links, tables, lists, blockquotes, hard breaks, emoji shortcodes, HTML entities, color chips after `#rrggbb` inline code.
- **HTML subset**, interpreted rather than stripped — the markup READMEs actually use: `<p align="center">` headers with `<img>`/`<br>`, `<picture>` (the source matching the current theme is chosen), `<details>`/`<summary>`, `<table>`, `<kbd>`, `<sup>`/`<sub>`, `<mark>`, `<a href>`, `<span style="color:…">`, `<ul>`/`<ol>`, `<blockquote>`, `<pre><code>`, `<h1>`–`<h6>`, `<hr>`. Comments and scripts are invisible; unknown tags fall back to their text.
- **GitHub alerts** (`[!NOTE]`, `[!TIP]`, `[!IMPORTANT]`, `[!WARNING]`, `[!CAUTION]`) with colored icons and titles.
- **Task lists** (`- [x]` / `- [ ]`) rendered as ☑ / ☐, **footnotes** with linked markers, **definition lists**, abbreviations (expansion shown once), alpha/roman list numbering.
- **Tables** honor column alignment (left/center/right) and **wrap** wide cells instead of truncating; grid-table cells keep lists/code; tables too wide for the terminal are **stacked** into per-row cards rather than clipped. Long URLs wrap rather than clipping.
- **Code blocks** with a `bat`-style frame: syntax highlighting (TextMate), line numbers (`nonums`/`showLineNumbers` per fence, `lineNumbers` in config), a `title="file.cs"` header, highlighted line ranges (`{1,3-5}` / `hl_lines`), and tab expansion.
- **Images render wherever they appear** — top level, list items, quotes, alerts, footnotes, HTML — inline via Sixel/half-block; badge rows become one side-by-side strip. Audio/video "images" (YouTube, `.mp4`, …) become playable links.
- **YAML or TOML front matter** is recognized and used for document metadata: the `title` sets the document/window title, and `title`/`author`/`date`/`tags` render as a compact header (the raw block never leaks into the body).
- **Live reload** on file change. The browser preserves scroll position (DOM-morphing instead of full reload); the terminal repaints in place and caches diagrams so they don't flicker.
- **Search & navigation**: `/` to search, `n`/`N` to jump, `t` for a table-of-contents overlay, `?` for keybindings.
- **Azure DevOps `[[_TOC_]]`** marker support, plus a sticky TOC sidebar in the browser.
- **Diagrams** from fenced code blocks: **mermaid**, **D2**, **Graphviz** (`graphviz`/`dot`), **PlantUML** (`plantuml`/`puml`/`c4`) with local tools, plus **ditaa, svgbob, nomnoml, pikchr, WaveDrom, Vega/Vega-Lite, BPMN, Excalidraw, TikZ, ERD, DBML, Structurizr, blockdiag family, bytefield, UMLet, WireViz, Symbolator, diagrams.net** through a [Kroki](https://kroki.io) server (also the fallback when a local tool is missing; self-host via `krokiUrl`, or `--offline` to never send diagram text anywhere). Azure DevOps `::: mermaid` containers work too. Rendered to images inline in the terminal and shown natively in the browser; on failure the error, the **text rendering** (D2 ≥ 0.7.1 and PlantUML can draw box art) or the source appears inline — never a blank gap. `s` toggles any diagram between image and source; `--graphics none` and `--print` show box art or source.
- **Math** via KaTeX (browser) / a Unicode approximation (terminal) for `$…$`, `$$…$$` and ```` ```math ```` fences, including fractions, roots, accents, `\mathbb`/`\mathcal`, matrices and cases.
- **Multi-file wiki navigation**: follow local `.md` links with back/forward history (sandboxed to the document's directory). Opening an external link asks for confirmation first. `Ctrl+P` fuzzy quick-opens any Markdown file under the root (recent files first), `Ctrl+G` searches across all of them, and `]f` / `[f` step through the files you launched with (or the folder's siblings).
- **Open anything**: a file, several files or globs (`docs/**/*.md`), a **directory** (`readmd .` lists its Markdown files, newest first), standard input, or a **remote document** — `https://…/file.md`, a GitHub `blob` URL, or `gh:owner/repo[@ref][/path]` (relative links and images are rewritten against the source). With no argument, the current folder's `README.md` opens.
- **Browser mode** (`--browser`) for pixel-perfect rendering, served locally (loopback only) from an embedded web server. The browser view adds: **export** the current document to a self-contained `.html`, a **high-quality WYSIWYG `.pdf`** (matches the on-screen theme — dark stays dark — on a single page auto-sized to the content, nothing cropped), or **Print to PDF** (the browser's own print dialog); **copy buttons** on code blocks and **permalink anchors** on headings; a **diagram lightbox** (click any mermaid/D2 diagram to zoom/pan, copy or open its SVG); **project-wide search** across the wiki and a **`Ctrl+P` quick-open** file palette; and **persisted** theme/zen/sidebar preferences.
- **Export & piping**: `--export` writes a self-contained `.html` or `.pdf`; with a redirected stdout (or stdin via `-`) it renders to text, so `readmd file.md | less -R` and `cat file.md | readmd -` just work.
- **Presentation mode** (`--slides`, or `Ctrl+S` in any document): one slide per `---` / `<!-- slide -->`, centred on screen with a slide counter and a clock; `<!-- pause -->` reveals a slide step by step, `<!-- notes … -->` (or a `???` line) holds speaker notes shown with `N`; `n`/`p`, `Space`, arrows and `5gg` navigate. `--slides --print` prints a handout.

## Experimental Masrah reader

The prerelease includes both readers. Add `--masrah` to use [Masrah](https://github.com/MoaidHathot/Masrah) for native graphics, responsive galleries and local editing. Try `V` for source, `i` to edit, and `v` to inspect an image.

```sh
dotnet tool install -g readmd --version 0.10.0-preview.2
readmd --masrah --offline --background solid README.md
```

When developing both projects side by side:

```powershell
$masrah = (Resolve-Path ../Masrah).Path
dotnet build Readmd.slnx -c Release "-p:MasrahRoot=$masrah"
dotnet src/Readmd.Cli/bin/Release/net10.0/readmd.dll --masrah --offline --root "$masrah" "$masrah/docs/Reader.md"
```

For a package-only build, use `-p:WithMasrah=true` for the pinned release dependencies, or `-p:MasrahVersion=<exact-version>` instead of `MasrahRoot`. The ordinary source build is classic only. Set `--background solid` for exact theme colors. Try 120×40 or larger.

![readmd with native heading typography, TextMate code, an alert, and two real images inside a table](https://raw.githubusercontent.com/MoaidHathot/readmd/v0.10.0-preview.2/samples/masrah.png)

| Control | Effect in the Masrah reader |
| --- | --- |
| `w` | Toggle a compact page and your original width. From a custom narrower width, temporarily expand to full. You can also click the width in the footer. |
| `V` | Syntax-colored Markdown source pane (74 available columns). Click a source line to jump, or drag the divider to resize it. |
| `i` or `:edit` | Edit the current local Markdown file. The rendered preview updates as you type. |
| `Ctrl`+wheel or `+` / `-` | Resize inline images, diagrams and galleries. `:zoom reset` restores the base size. |
| `v` or click an unlinked image | Inspect at full size. Wheel to zoom around the pointer, drag to pan, `0` to fit, Esc to return. |
| `E` | Expand the top code block or table. Use arrows to pan, `w` to wrap, `y` to copy, Esc to return. Code headers also have **Copy** and **Expand** actions. |
| `P` | Pause or resume visible GIF and WebP animations. `NO_MOTION` or `REDUCE_MOTION` starts paused. |
| Pointer | Hover for link destinations; click a footnote for a preview, Enter to jump. Click or drag the scrollbar to move through a long document. |

### Live editing

![Syntax-colored Markdown and its live preview](https://raw.githubusercontent.com/MoaidHathot/readmd/v0.10.0-preview.2/samples/masrah-editor.png)

Open a local Markdown document with `--masrah`. Press `i` directly, or `V` and then `i`. The block cursor shows the insertion point. In edit mode `q`, `:`, `V` and the reading shortcuts insert ordinary text. `EDIT*` marks unsaved work.

* Use the arrows, Home/End, Page Up/Down and mouse to move. Shift selects, Ctrl+A selects all, Ctrl+Z undoes and Ctrl+Y redoes. Tab inserts a literal tab. Click the preview to jump to the corresponding source line.
* **Ctrl+S** or **F2** saves. **Ctrl+P** or **F4** switches to a full preview and back. Narrow windows use the whole view for the editor. Outside edit mode, Ctrl+S toggles slides as before.
* **Ctrl+V** pastes a clipboard image, or text if no image is available, when the terminal forwards the keystroke. [Windows Terminal](https://learn.microsoft.com/windows/terminal/customize-settings/actions#paste) normally handles Ctrl+V itself and sends only text. Use **F6** to paste a screenshot directly. The clipboard belongs to the machine running readmd. It uses Windows or macOS system facilities, `wl-paste` on Wayland or `xclip` on X11. Terminal-supplied text is always inserted as text.
* **F7** imports a local PNG, JPEG, WebP or BMP on any platform. Type or paste a path and press Enter. Relative paths start beside the document.
* **Esc** leaves editing. With unsaved changes, choose `S` to save and close, `D` to discard, or Esc to continue. A changed disk file blocks saving and the draft stays open. Use Ctrl+A, Ctrl+C to copy it before discarding if needed.

For a standalone picture, insert it on a blank line. A short selection supplies the description. You can edit the generated `![Pasted image](assets/image-….png)` link and preview the picture before saving. Ctrl+Z undoes the insertion as one edit. Only referenced images are written as new PNGs in `assets/` beside the Markdown file on save. Discarding or undoing before saving leaves no files. Inputs are limited to 32 megapixels and 32 MiB per encoded image; the draft holds up to 64 images or 64 MiB of PNGs.

The editor checks that the original file still matches the opened bytes, writes a sibling temporary file and replaces the original. Supported inputs are local `.md`, `.markdown`, `.mdown` and `.mkd` files under the reader root, up to two million normalized UTF-16 units. UTF-8 (with or without BOM) and BOM-marked UTF-16/32 are supported. Existing line ending conventions and final newline choice are retained. Remote cache entries, links through symlinks and unsupported files stay read-only. During editing, existing cached illustrations can appear; new external diagram and image requests wait until you return to the reader.

### Reading width

Masrah fills the available document pane with up to four columns of padding per side. On a 270-column terminal the default page is **261 columns**; `--width full` uses 269, reserving the last column for the scrollbar and terminal autowrap. Opening the outline or source pane recalculates the usable area. Classic mode starts at full width.

```sh
readmd --masrah --width 90% report.md          # percentage of the document pane
readmd --masrah -w 180 --image-rows 32 report.md
readmd --masrah --width 0 report.md            # full width, even with a config cap
```

While reading, `:width` reports the current setting and usable columns. `:width 85%`, `:width 160`, `:width full`, `:width auto` and `:width reset` take effect immediately. Reset restores the command-line or configured setting. `:image-rows 32` caps inline pictures and gallery plates; `:image-rows auto` restores adaptive sizing. Use `maxWidth` and `maxImageRows` in `.readmd.json` for persistent defaults. With redirected `--print`, a numeric width can also extend the normal 100-column fallback.

Masrah's automatic thumbnail limit is one third of the visible page, clamped to **6–18 rows**. On wide screens, repeating two-column caption/image galleries can fit four across. Ctrl+wheel resizes inline media within the available width. To see finer detail, press `v`: wheel and Ctrl+wheel zoom around the pointer from **25% to 800%** of fit, `+`/`-` zoom at the center, and `0` resets.

The terminal controls the font size. In Windows Terminal use **Ctrl+plus**, **Ctrl+minus** and **Ctrl+0**. While readmd captures the mouse, wheel events go to the reader. Run `:mouse off` to use the terminal's own Ctrl+wheel zoom where supported, and `:mouse on` to resume reader scrolling and clicks.

On supported terminals, headings use negotiated OSC 66 sizing or a native Skia raster. Searching and marking restore ordinary text at those locations. Display equations use the embedded KaTeX assets if the local PDF runtime is already available. Alternatively set `READMD_MATH_BROWSER=msedge` or `chrome` to use an installed browser with Node.js. Math rendering uses an offline page, has no download step, and falls back to Unicode. Set `READMD_BIDI=logical` for terminals that already reorder bidirectional text. With `--graphics none`, text is used for images and diagrams.

For development, run `dotnet test tests/Readmd.Tests -c Release "-p:MasrahRoot=$masrah"`. The Masrah checkout includes a [PTY comparison and visual checks](https://github.com/MoaidHathot/Masrah/blob/main/docs/Markdown.md).

The preview uses Masrah 0.6 for its persistent editor buffer, fractional image geometry, shaped headings, WebP animation and platform clipboard providers. Document editing is in `Masrah.Markdown`, clipboard integration in `Masrah.Hosting` and native typography in `Masrah.Media`. `READMD_SCROLL_REGIONS=1` opts into verified full-width text scrolling on compatible terminals.

## Usage

```
readmd [<file>...] [options]
readmd -                    # read Markdown from standard input
readmd .                    # a directory: pick from its Markdown files (]f / [f step through them)
readmd "docs/**/*.md"       # several files / globs (--print concatenates them)
readmd gh:owner/repo        # a GitHub README (or gh:owner/repo@ref/docs/file.md, any https:// URL)

Options:
  -b, --browser        Open in the browser instead of the terminal.
  -p, --port <port>    Port for browser mode (0 = pick a free port; 0–65535).
      --no-open        In browser mode, start the server but don't launch a browser.
      --best-effort    Terminal mode: skip the headless-browser download; mermaid
                       diagrams open in the browser instead of rendering inline.
  -e, --export <path>  Export to a self-contained file and exit; format from the
        (-o)           extension: .html (single file, assets inlined) or .pdf.
      --print          Render to stdout and exit (plain text, or ANSI on a TTY).
                       Implied when stdout is a pipe/file, or when reading stdin.
      --color <mode>   auto (default; detects depth, honors NO_COLOR / FORCE_COLOR), always,
                       256, 16, or never. For --print, 'always' colors piped output
                       (e.g. `readmd f.md --color always | less -R`).
  -g, --graphics <m>   Inline image protocol: auto (detect), sixel, kitty, iterm2,
                       half-block, or none.
      --masrah         Use the experimental document renderer in Masrah-enabled builds.
      --ascii          Plain ASCII glyphs instead of box drawing and symbols.
      --offline        Never touch the network (no remote images, no online diagram service).
      --no-watch       Don't live-reload on change (W toggles at runtime).
      --slides         Presentation mode (one slide per --- / <!-- slide -->; Ctrl+S toggles).
  +N, +/pattern        Open at source line N / at the first match for pattern.
      --root <dir>     Directory local links/images may reach (default: the
                       document's folder), so ../sibling.md links work in a wiki.
  -w, --width <width>  auto, full, 0, a percentage, or a cap of at least 20 columns.
      --image-rows <n> Inline image height limit, 1–128 rows or 0 for automatic.
      --theme <theme>  Color theme: dark, light, or auto (auto honors COLORFGBG,
                       else defaults to dark).
      --background <b>  'solid' paints a solid themed background (overrides terminal
       (--bg)          transparency, like OpenCode); 'terminal' shows the terminal
                       background through. Toggle live with ].
      --d2-path <p>    Explicit path to the d2 executable.
  -v, --version        Print the version and exit.
  -h, --help           Show help.

Subcommands:
  readmd doctor              Check this machine: terminal capabilities (live probe), colour
                             depth, config files, diagram tools, PDF export, clipboard.
  readmd themes              List the built-in and configured colour themes with swatches.
  readmd config path         Show where configuration is read from.
  readmd config init         Write a commented starter config (--project for .readmd.json).
  readmd config validate     Report unknown keys, bad values, invalid colours and key chords.
  readmd config schema       Print the config file's JSON Schema.
  readmd install-pdf         Provision the headless browser for high-quality PDF export.
  readmd completions <shell> Print a completion script (bash, zsh, fish, pwsh).
  readmd man                 Print a man page (troff).
```

Something not rendering as expected? `readmd doctor` reports what the terminal
answered (Sixel/kitty graphics, background colour, synchronized output), which
diagram backend each kind will use and where every config and state file lives.

### Samples

The `samples/` folder is a guided tour; each file exercises a feature set and the test suite keeps them rendering:

| File | Shows |
| --- | --- |
| `samples/demo.md` | Everything in one document: formatting, alerts, code with fence options (`title=`, `{2,5-6}`, `nonums`), tables, task lists, mermaid/D2/Graphviz/PlantUML, `::: mermaid`, math (inline, `$$`, ```` ```math ````), images, HTML, footnotes, colour chips |
| `samples/diagrams.md` | The diagram zoo: 16 Kroki-rendered kinds (ditaa, svgbob, pikchr, nomnoml, erd, dbml, WaveDrom, bytefield, Vega-Lite, blockdiag family, C4…), TOML front matter, and a deliberately broken diagram to show inline errors |
| `samples/slides.md` | Presentation mode: `readmd samples/slides.md --slides` — separators, `<!-- pause -->`, speaker notes |
| `samples/wiki/` | A linked mini-wiki: `readmd samples/wiki` for directory mode, then `Ctrl+P`, `Ctrl+G`, `]f`, anchors and the link sandbox |
| `samples/config.example.json` | Every config key, two custom themes (one inheriting from `tokyo-night`), key remaps — `readmd config validate samples/config.example.json` |

### Export & piping

readmd is pipeline-friendly. When stdout is redirected (or you read from stdin),
it renders to text instead of starting the interactive UI:

```bash
readmd report.md --color always | less -R   # paged, ANSI-colored
readmd report.md > report.txt           # plain text (styles stripped)
cat report.md | readmd -                # render from stdin
readmd report.md --export report.html   # one self-contained HTML file (assets inlined)
readmd report.md --export report.pdf    # WYSIWYG PDF (see below)
readmd install-pdf                      # one-time: provision the browser used for PDF export
```

Plain (non-TTY) output skips syntax highlighting entirely, so piping a large document is fast.
Set `READMD_TIMING=1` to print per-phase timings (config, parse, layout, highlighting) to stderr.

Exported HTML is fully standalone: CSS, JavaScript and KaTeX fonts are inlined,
local images become data URIs, D2 diagrams are pre-rendered to inline SVG, and
mermaid/KaTeX run client-side from the embedded libraries — so the file opens
anywhere with no server.

**PDF export** renders that same HTML through a headless Chromium to produce a
**WYSIWYG** PDF: it keeps the document's on-screen theme (a dark document stays
dark with its colorful text and dark-themed diagrams) and emits a single
continuous page sized to fit the content, so wide tables and long code aren't
cropped or reflowed to A4. It needs a **Node.js** runtime on your machine plus a
one-time Chromium download — run `readmd install-pdf` once (or, in the browser,
click **Export → PDF (high quality)** and accept the prompt). If Node.js isn't
available, use **Print to PDF** in the browser instead (the OS print dialog).

### Terminal keybindings

Vim-style motions are supported throughout (with count prefixes: `5j`, `12gg`), plus the mouse wheel scrolls. Block-level actions act on the block at the **top of the screen** — scroll it there, then `y`/`za`/`s`.

| Key | Action | Key | Action |
| --- | --- | --- | --- |
| `j` / `k` (or arrows) | Scroll one line | mouse wheel | Scroll |
| `Ctrl+d` / `Ctrl+u` | Half page | `Ctrl+f` / `Ctrl+b`, `Space` / `b` | Full page |
| `gg` / `G`, `Home` / `End` | Top / bottom | `]]` / `[[` | Next / previous heading |
| `}` / `{` | Next / previous block | `]c` `[c` · `]i` `[i` | Next / prev code block · image |
| `/` | Search (live; `Ctrl+r` regex, `Ctrl+i` case, `↑`/`↓` history) | `n` / `N` | Next / previous match |
| `t` | Table of contents (type to filter) | `Esc` | Clear search / selection |
| `f` | **Link hints**: label every visible link, type a label to open | `F` | Link hints: copy the URL |
| `Tab` / `Shift+Tab`, `Enter` | Cycle visible links / open the active (or first) one | `←` / `→` (or `Backspace`) | Back / forward (history, scroll restored) |
| `Ctrl+P` | Quick-open a file under the root (fuzzy, recent first) | `Ctrl+G` | Search across all files (opens at the matching line) |
| `]f` / `[f` | Next / previous file (launch set, or the folder's `.md` siblings) | | |
| click / `Ctrl`+click | Follow a link (Ctrl skips the confirm) | `Ctrl` + mouse wheel, `+` / `-` | Zoom inline pictures and diagrams |
| `y` | Copy the top block (code without gutter, diagram source, table as text) | `Y` | Copy the whole document source |
| `za` / `zc` / `zo` | Fold toggle / close / open the top section or `<details>` | `zM` / `zR` | Fold / unfold everything |
| `s` | Diagram: toggle image ↔ source | `v` | Focus an image. `n`/`p` or PageDown/PageUp step through ready pictures; ←/→ step at fit and pan when zoomed. `0` resets zoom; Esc returns. |
| `[` | Cycle themes (`themeCycle` in config, else all) | `]` | Toggle solid / transparent background |
| `o` | Open in browser | `m` | Mark mode: drag to select; `y`, `Enter` or right-click copies |
| `r` | Re-render | `:` | Command line — `Tab` completes, `:help commands` lists everything (see below) |
| `T` | TOC sidebar (click an entry to jump) | `e` | Export to HTML/PDF next to the file |
| `M` + letter / `'` + letter | Set / jump to a bookmark (`''` = back to where you jumped from) | `W` / `Alt+f` | Pause live reload / follow mode (jump to the end on every change) |
| `Ctrl+S` | Slides on/off (in slides: `n`/`p`/`Space`/arrows move, `N` notes, `5gg` slide 5, `:3` slide 3) | | |
| `?` | Keybindings overlay (scrolls with `j`/`k`; `Tab` flips to the command list) | `q` (or `Ctrl+C`) | Quit |

#### `:` commands

Press `:` for live suggestions. Type part of a command, theme, setting, graphics mode, width, `:edit` path or heading anchor. Use ↑/↓ to choose and Tab to insert; click a suggestion or press Enter on a highlighted row to fill it. Enter on the completed line runs it. Ctrl+P/N recalls history and restores your draft; ↑ on an empty prompt also recalls the last command.

Left/Right moves one grapheme, Ctrl+Left/Right by word, Home/End to either end. Shift extends the selection. Backspace/Delete remove text on either side. Ctrl+Backspace or Ctrl+W deletes the previous word; Ctrl+Delete or Alt+D deletes the next. Ctrl+U/K cuts back to the start or forward to the end. Ctrl+A selects all. Esc cancels. `:help commands` (or Tab inside `?`) shows the catalog.

| Command | Does |
| --- | --- |
| `:123`, `:goto <line \| mark>` (`:g`) | Go to a source line (slide 123 when presenting) or a bookmark |
| `:toc`, `:bookmark a` (`:mark`, `:m`), `:marks`, `:nohlsearch` (`:noh`) | Contents overlay · set / list bookmarks · clear search highlights |
| `:e <file[#section] \| url>` (`:edit`, `:open`, `:o`), `:reload` (`:r`) | Open a file relative to this one (optionally at a section) or a URL · re-read from disk |
| `:watch`, `:nowatch`, `:follow` (`:tail`) | Live reload on / off · follow mode (jump to the end on every change) |
| `:export [out.html \| out.pdf]` (`:write`, `:w`), `:browser` | Export next to the document · open it in the browser |
| `:fold` (`:zc`), `:unfold` (`:zo`), `:foldall` (`:zm`), `:unfoldall` (`:zr`) | Fold the top section / `<details>`, or everything |
| `:copy [all]` (`:yank`, `:y`), `:source` (`:s`), `:zoom [level\|reset]` | Copy the top block or the document · diagram image ↔ source · inline image zoom (`6` doubles, `-6` halves) |
| `:mouse off`, `:mouse on` | Give the terminal control of the mouse or return it to the reader. |
| `:theme [name]`, `:graphics <mode>`, `:ascii [on \| off]` | Switch theme (none: cycle) · `sixel` `kitty` `iterm2` `half-block` `none` · ASCII glyphs |
| `:width [width]`, `:image-rows [rows]` | Show or change reading width and maximum image height. See [Reading width](#reading-width). |
| `:set <option>[=value]` | `theme`, `graphics`, `width`, `ascii`, `wheel`, `bg` (`solid` / `terminal`) |
| `:slides [on \| off]` (`:present`), `:slide <N>`, `:notes` | Presentation mode · go to slide N · toggle speaker notes |
| `:help [commands]` (`:h`), `:commands`, `:q` (`:quit`, `:exit`) | Keybindings / command list · quit |

`<details>` blocks start collapsed (like GitHub); fold state survives live reloads. readmd remembers where you were in each file (and your search history) across sessions — `readmd file.md +120` or `+/pattern` overrides that, and `"rememberPosition": false` turns it off.

On Windows, mouse-wheel scrolling captures the mouse, which disables the terminal's native
click-drag text selection. Press `m` to enter **mark mode** (the status bar shows `[SELECT]`):
**drag** with the left button to select text, then **right-click** to copy the selection to the
clipboard. `Esc` clears the selection; press `m` again to leave mark mode and restore wheel
scrolling. On macOS/Linux the mouse is always reported (SGR), so drag-select and right-click-copy
work directly. Copy uses the Win32 clipboard on Windows and OSC 52 elsewhere (Windows Terminal,
WezTerm, kitty, iTerm2, …).

Theme and background can also be set at launch with `--theme` and `--background`.

### Browser keybindings

The browser view uses the same vim-style motions, plus toggles to hide chrome:

| Key | Action | Key | Action |
| --- | --- | --- | --- |
| `j` / `k` (or arrows) | Scroll | `/` or `Ctrl+F` | Search (this page + other files) |
| `Ctrl+d` / `Ctrl+u` | Half page | `n` / `N` | Next / previous match |
| `Ctrl+f` / `Ctrl+b` | Full page | `Ctrl+P` | Quick-open a file |
| `Space` / `PageUp` | Page down / up | `t` / `s` | Toggle sidebar / toolbar |
| `gg` / `G` | Top / bottom | `z` | Zen mode (hide all chrome) |
| `Alt+←` / `Alt+→` | Back / forward | `[` / `e` | Toggle theme / export |

## Themes

Eleven themes ship built in — `dark`, `light`, `nord`, `dracula`, `gruvbox-dark`,
`solarized-dark`, `solarized-light`, `catppuccin-mocha`, `one-dark`, `tokyo-night`,
`monokai` — each paired with a matching TextMate theme for code blocks. `readmd themes`
previews them with swatches; pick one with `--theme nord`, `"theme": "nord"` in the
config, `:theme nord` in the viewer, or cycle with `[` (`themeCycle` chooses the order).
`--theme auto` (the default) follows the terminal's reported background colour.

Your own themes go under `"themes"` in the config: inherit from any built-in with
`"base"` and override just the colours you want (and optionally `"codeTheme"`).

## Configuration

readmd reads an optional JSON config so you don't have to repeat flags, and can
define custom color themes and remap keys. It looks for a user-level file —
`~/.config/readmd/config.json` (honoring `XDG_CONFIG_HOME`) on macOS/Linux, or
`%APPDATA%\readmd\config.json` on Windows — and a project-level `.readmd.json`
found by walking up from the document's directory. Project settings override
user settings; command-line flags override both. A missing or malformed file is
ignored (with a warning). `readmd config init` writes a commented starter file,
`readmd config validate` checks for typos and bad values, and the file's
[JSON Schema](schema/readmd.schema.json) (`readmd config schema`) gives editors
completion and validation via `"$schema"`.

```jsonc
{
  "$schema": "https://raw.githubusercontent.com/MoaidHathot/readmd/main/schema/readmd.schema.json",
  // Defaults used when the matching flag isn't passed:
  "theme": "nord",            // "dark" | "light" | "auto" | a built-in or custom theme name
  "themeCycle": ["dark", "light", "nord"],   // what [ cycles through (default: every theme)
  "background": "solid",      // "solid" | "terminal"
  "d2Path": "/usr/local/bin/d2",
  "krokiUrl": "https://kroki.io", // diagram server for kinds without a local tool (self-host for privacy)
  "krokiFallback": true,      // false = local tools only
  "graphics": "auto",         // "sixel" | "kitty" | "iterm2" | "half-block" | "none" | "auto"
  "color": "auto",            // "always" | "256" | "16" | "never" | "auto"
  "hyperlinks": true,         // OSC 8 clickable links
  "wheelLines": 3,            // lines per mouse-wheel notch
  "confirmExternalLinks": true,
  "ascii": false,             // 7-bit glyph set
  "ambiguousWide": false,     // East Asian Ambiguous chars are 2 cells (CJK terminals)
  "network": true,            // false = --offline
  "watch": true,              // live reload
  "rememberPosition": true,   // resume where you left off (state in XDG_STATE_HOME / %LOCALAPPDATA%)
  "scrollbar": true,
  "maxWidth": "auto",         // "90%", fixed cap such as 180, or 0 for full
  "maxImageRows": 0,          // automatic, or a fixed maximum such as 32
  "lineNumbers": true,        // line-number gutter in code blocks
  "tabSize": 4,               // tab stop for tabs inside code blocks
  "smartPunctuation": false,  // “smart” quotes, – dashes and … ellipses

  // Custom terminal color themes. Inherit from a built-in with "base" (else "dark" picks the
  // dark/light default palette); any omitted color comes from the base. "codeTheme" selects the
  // TextMate theme for code blocks (dark-plus, light-plus, dracula, monokai, one-dark, solarized-*, …).
  "themes": {
    "mine": {
      "base": "nord",
      "link": "#5e81ac", "accent": "#b48ead", "rule": "#434c5e",
      "codeTheme": "one-dark"
    },
    "paper": {
      "dark": false,
      "text": "#222222", "background": "#fbf7ef", "backgroundElevated": "#f1ebdf",
      "h1": "#7a3e9d", "h2": "#2a5db0", "h3": "#2e7d32", "codeBackground": "#f1ebdf"
    }
  },

  // Remap actions to chords: a key, "ctrl+x" / "alt+x" / "shift+tab", a sequence ("gg", "]]"),
  // or a list of several; the defaults for that action are replaced.
  "keys": {
    "quit": ["x", "ctrl+q"],
    "search": "s",
    "pagedown": "space"
  }
}
```

Remappable actions: `quit`, `scrollDown`, `scrollUp`, `halfPageDown`, `halfPageUp`, `pageDown`,
`pageUp`, `goTop`, `goBottom`, `search`, `searchNext`, `searchPrev`, `clearSearch`, `toc`,
`tocSidebar`, `back`, `forward`, `followLink`, `linkHints`, `nextLink`, `prevLink`, `copyLinkUrl`,
`openInBrowser`, `viewImage`, `selectionMode`, `rerender`, `toggleTheme`, `toggleBackground`, `toggleWidth`,
`help`, `nextHeading`, `prevHeading`, `nextBlock`, `prevBlock`, `nextCode`, `prevCode`,
`nextImage`, `prevImage`, `yank`, `yankAll`, `foldToggle`, `foldClose`, `foldOpen`, `foldAll`,
`unfoldAll`, `toggleDiagramSource`, `command`, `export`, `quickOpen`, `projectSearch`, `zoomIn`,
`zoomOut`, `zoomReset`, `nextFile`, `prevFile`, `bookmark`, `goBookmark`, `toggleWatch`,
`followTail`, `slides`. (Mouse buttons and digit count prefixes are fixed.)

### Shell completions & man page

`readmd` can print completion scripts for bash, zsh, fish, and PowerShell, plus a
man page:

```bash
# bash / zsh (load now, or add the line to your rc file)
source <(readmd completions bash)
source <(readmd completions zsh)

# fish
readmd completions fish > ~/.config/fish/completions/readmd.fish

# PowerShell (add to $PROFILE)
readmd completions pwsh | Out-String | Invoke-Expression

# man page
readmd man > ~/.local/share/man/man1/readmd.1
```

## How it works

`readmd` is a single .NET 10 tool composed of five projects:

| Project | Responsibility |
| --- | --- |
| **Readmd.Core** | Markdig pipeline, `[[_TOC_]]` extension, TOC/diagram extraction, file watching, link resolution, config + state stores, wiki index (quick-open / project search), remote sources, slide deck splitting, diagram cache contracts. |
| **Readmd.Diagrams** | Renders mermaid (local `mmdc`, else headless Chromium via Playwright with mermaid bundled), D2, Graphviz (`dot`), and PlantUML — each external tool → SVG → PNG via SkiaSharp — cached by content hash. Also drives **PDF export** (Playwright + a system Node.js, Chromium provisioned on demand). |
| **Readmd.Web** | Kestrel server: HTML rendering, server-rendered D2 SVG, SSE live-reload with `idiomorph`, multi-file SPA navigation, embedded assets. |
| **Readmd.Terminal** | Hand-rolled TUI: diff-repainting ANSI renderer (truecolor/256/16), Markdown→styled-line layout incl. an HTML subset, TextMate highlighting, Sixel/kitty/iTerm2/half-block images, terminal capability probing, search/TOC/links/folds/history, palettes, slides, 11 built-in themes, config validation. |
| **Readmd.Cli** | `System.CommandLine` entry point (`doctor`, `themes`, `config`, `completions`, `man`, `install-pdf`); packaged as the `readmd` .NET tool and as standalone single-file binaries. |

The Markdig pipeline and diagram cache are shared by both front-ends, so the terminal and browser views stay consistent and diagrams are only rendered once per content hash.

**PDF export** takes the self-contained export HTML, loads it in a headless Chromium with *screen* styles (so the theme is preserved), measures the fully-rendered content, and prints it as one page sized to fit — no A4 pagination and nothing cropped. To keep the packaged tool small, only Playwright's ~12 MB JavaScript driver ships with it; Chromium and a Node.js runtime are located/downloaded on demand (`readmd install-pdf`).

## Terminal image support

Inline diagrams and images pick the best protocol the terminal supports — detected by **querying the terminal** (Device Attributes, the kitty graphics handshake) rather than guessing from `$TERM`:

- **kitty graphics protocol** (kitty, Ghostty, WezTerm, Konsole): lossless PNG with alpha, so diagrams sit on a transparent background.
- **iTerm2 inline images** (iTerm2, WezTerm, mintty, Hyper).
- **Sixel** (Windows Terminal ≥ 1.22, xterm, foot, contour, mintty, …) with an adaptive palette: exact colours for diagrams, median-cut + dithering for photos.
- **Unicode half-block (▀)** on any colour terminal (also used inside tmux unless passthrough is configured).

Force a mode with `--graphics sixel|kitty|iterm2|half-block|none` (or `READMD_GRAPHICS`, or `"graphics"` in config); `none` shows diagram source instead. Under tmux, graphics are wrapped for passthrough (`set -g allow-passthrough on`).

Colour depth is detected too (`COLORTERM`, `TERM`, `NO_COLOR`) and truecolor is downgraded to the 256- or 16-colour palette when needed; `--color always|256|16|never` overrides. Links are emitted as **OSC 8 hyperlinks** (Ctrl/Cmd+click in supporting terminals; `"hyperlinks": false` to disable). Frames use synchronized output (DEC 2026) and only changed rows are rewritten, so scrolling never tears. `--ascii` swaps every box-drawing/symbol glyph for 7-bit ASCII; `"ambiguousWide": true` treats East Asian Ambiguous characters as two cells for CJK terminals. With `--theme auto`, the terminal's reported background colour (OSC 11) picks dark or light.

## Platform support

`readmd` targets .NET 10 and is cross-platform (Windows, macOS, Linux). Mouse support — **wheel scrolling, click-to-follow-link, and drag-select in `m` mark mode** — works on all three: Windows uses the console API, while macOS/Linux use SGR mouse reporting (with the terminal put in raw mode via `termios`). Every keybinding works on all platforms, and the browser front-end is identical everywhere.

> **Mermaid rendering:** if a local `mmdc` (mermaid-cli, `npm i -g @mermaid-js/mermaid-cli`) is on your `PATH` — or set via `mermaidCliPath` in config — readmd uses it and skips its own browser download entirely. Otherwise the first mermaid diagram triggers a one-time headless-browser (Chromium) download via Playwright, which can be large; use `--best-effort` to skip it (mermaid then renders via Kroki, or opens in your browser on demand). D2 requires the `d2` binary on your `PATH` (or `--d2-path`); **Graphviz** blocks require `dot`, and **PlantUML** blocks require `plantuml` (and Java); all can be pointed at via `d2Path`/`graphvizPath`/`plantUmlPath` in config. When a local tool is missing, the diagram is rendered by **Kroki** (`https://kroki.io` by default — the diagram text is sent to that server; a status message says so the first time). Set `"krokiUrl"` to a self-hosted instance, `"krokiFallback": false` to use local tools only, or `--offline` / `"network": false` to disable all network access.

## Building from source

```bash
git clone https://github.com/MoaidHathot/readmd
cd readmd
dotnet build Readmd.slnx
dotnet test tests/Readmd.Tests/Readmd.Tests.csproj                   # run the test suite
dotnet run --project src/Readmd.Cli -- samples/demo.md            # terminal
dotnet run --project src/Readmd.Cli -- samples/demo.md --browser  # browser

# Pack & install the tool locally
dotnet pack src/Readmd.Cli -c Release -p:WithMasrah=true -o artifacts/nupkg
dotnet tool install --tool-path artifacts/bin --source artifacts/nupkg readmd --version 0.10.0-preview.2
```

`samples/demo.md` exercises every feature (TOC, tables, task lists, alerts, code, mermaid, D2, math, multi-file links). CI builds and tests both configurations on Windows, macOS and Linux, then installs and exercises the packed tool. See [publishing a release](packaging/RELEASING.md).

`tools/SixelView` is a dev-only diagnostic that decodes the terminal's Sixel/ANSI output back to PNG for visual verification; it is not part of the shipped tool.

## License

MIT

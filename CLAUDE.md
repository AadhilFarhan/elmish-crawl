# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Commands

```bash
npm start                              # Fable watch + Vite dev server → http://localhost:5173
dotnet fable src/App.fsproj -o build   # one-off compile (fastest way to check F# errors)
npm run build                          # production bundle to dist/
```

- `npm install` also runs `dotnet tool restore` (Fable is a local dotnet tool pinned in `dotnet-tools.json`). Requires .NET SDK 8+ and Node 18+; on macOS with Homebrew, `dotnet` may need `export PATH="/opt/homebrew/bin:$PATH"` in non-login shells.
- There is no test suite. The smoke test is the demo crawl: start the app, click "Crawl the demo site", expect **11 scraped / 1 failed** (the broken link is intentional — `public/demo/index.html` links to a nonexistent `void.html`) and no console errors.
- `styles/global.css` hot-reloads without an F# rebuild. All styling is there — F# views only assign class names.

## Architecture

F# compiled to JS by **Fable 5** (Elmish 5 + Feliz 3 + React 18, bundled by Vite). Six files in `src/`, and F#'s compile order (declared in `App.fsproj`) is a one-way dependency arrow:

```
Domain.fs → Scraper.fs → Graph.fs → State.fs → View.fs → Main.fs
```

- **Domain.fs** — the type vocabulary. `Url` has a private constructor (`Url.tryCreate` is the only door; any `Url` value is valid by construction). `PageState = Unvisited | Fetching | Scraped of ScrapedData | Failed of CrawlError` is the core state machine; failures are `CrawlError` values, never exceptions. **Domain.fs and Graph.fs must stay pure** — no Elmish, React, or DOM knowledge (browser `URL`/`performance` via `[<Emit>]` are the sanctioned exceptions).
- **Scraper.fs** — `task {}` fetch pipeline. Fable 5 compiles `Task<'T>` to a native JS Promise; `TaskCmd.either` in State.fs bridges tasks into Elmish commands via a one-line `unbox`.
- **Graph.fs** — pure force-directed layout. `Layout.step : edges -> Layout -> Layout`; `Alpha` (heat) decays per tick, `Layout.reheat` on topology change. O(n²) repulsion is fine because `CrawlSettings.NodeCap = 240`.
- **State.fs** — single immutable `Model`, all events (fetch completions, clicks, animation frames) are `Msg`s. Two invariants to preserve:
  - `schedule` is the **only** place fetches are born, and it flips pages to `Fetching` in the same update that emits their `Cmd` — this is what makes double-fetches impossible. Route any new fetch-triggering feature through it.
  - The rAF subscription runs only while `Phase.IsRunning || Layout.isActive` — Elmish starts/disposes it automatically as the model crosses that boundary. Don't add always-on timers.
- **View.fs** — everything is `Model -> ReactElement`; no hooks, no component-local state. New interactivity = new `Msg`, not `useState`.

The scheduler and view code lean on F# 9 auto-generated union testers (`p.State.IsUnvisited`, `model.Phase.IsRunning`).

## Load-bearing details that look incidental

- `vite.config.js` has `appType: "mpa"` — Vite's SPA fallback would otherwise return the app shell with a 200 for missing demo pages, silently breaking the `Failed`-state demo.
- The `/proxy` endpoint (middleware in `vite.config.js`) exists because browsers block cross-origin reads. It always replies 200 with a JSON envelope (`{ok, status, finalUrl, contentType, body, error}`) so the F# side gets failures as data. Dev-only; it fetches any URL it's given — never expose it beyond localhost.
- Feliz quirks already hit: there is no `prop.spellcheck` (use `prop.custom("spellCheck", ...)`); React keys inside SVG lists use the `svgKey` helper in View.fs (`unbox` of `prop.key` — legal because `ISvgAttribute` and `IReactProperty` erase identically).
- `Main.fs` uses React 18 `ReactDOM.createRoot` + `Program.withSetState` instead of the legacy `Elmish.React` render path.

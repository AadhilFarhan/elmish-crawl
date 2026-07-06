# Elmish Crawl

**A reactive web crawler whose state machine is statically typed — written in F#, compiled to JavaScript by [Fable 5](https://fable.io), rendered as a live force-directed graph.**

![F#](https://img.shields.io/badge/F%23-9.0-378BBA?logo=fsharp)
![Fable](https://img.shields.io/badge/Fable-5.x-2FBADC)
![Elmish](https://img.shields.io/badge/Elmish-MVU-8B5CF6)
![License](https://img.shields.io/badge/license-MIT-green)

![Elmish Crawl exploring the bundled demo site](docs/screenshot.png)

Point it at a URL and watch the crawl unfold in real time: gray nodes are the frontier, pulsing amber nodes are in flight, cyan nodes are scraped, red nodes failed. Click any node to inspect its title, status, timing and outbound links.

## The idea

Most crawlers track page state with flags and nullable fields — `isLoading`, `data?`, `error?` — and pray the combinations stay coherent. This one makes incoherence **unrepresentable**:

```fsharp
type PageState =
    | Unvisited
    | Fetching of startedAt: float
    | Scraped of ScrapedData
    | Failed of CrawlError
```

A page that is "loaded but has no data" or "failed and fetching at once" is not a bug to hunt — it's a program that does not compile. Combine that with the Elmish (Model-View-Update) architecture, where every fetch completion, mouse click and animation frame is folded into one immutable model by one pure function, and runtime state corruption is off the table by construction: there is no shared mutable state for concurrent fetches to race on.

## What would I use this for?

**As a tool** — quick, visual reconnaissance of any site you have a reason to crawl:

- **Broken-link hunting** — red nodes show every dead link, with status code and the page that linked to it (`discovered via`). A visual `linkchecker`.
- **Mapping a site's structure** — tightly cross-linked sections cluster together, orphaned corners dangle on threads, hub pages grow physically larger. Invaluable when you inherit a legacy site nobody fully understands, or before a migration/replatform.
- **SEO sanity checks** — crawl depth ≈ clicks from home; pages stuck at depth 4+ are pages nobody finds. Missing titles and meta descriptions surface in the inspector.
- **Checking your own dev server** — crawl `localhost` after a big refactor and know in seconds whether routing and internal links survived.

**As a codebase** — a small, complete, visually rewarding example of things that are usually only shown as counters and todo lists:

- MVU managing **real concurrency** (parallel fetches racing into one immutable model), a `task {}` → Promise pipeline, a self-disposing `requestAnimationFrame` subscription, and a DDD domain model — in six readable files.
- A **fork template**: the crawler is incidental. Swap `Scraper.fs` for another data source and the typed-state-machine + live-graph skeleton transfers to dependency trees, API call graphs, social networks, filesystems.

**What it is not**: a production scraping tool. No robots.txt, no politeness delays, no persistence, a 240-node cap, and the proxy is dev-only. It's an instrument for looking at web structure, not harvesting it.

## Quick start

Prerequisites: [.NET SDK 8+](https://dotnet.microsoft.com/download) and [Node.js 18+](https://nodejs.org).

```bash
git clone https://github.com/AadhilFarhan/elmish-crawl
cd elmish-crawl
npm install          # also restores the Fable compiler (dotnet tool restore)
npm start            # Fable watch + Vite dev server
```

Open **http://localhost:5173** and hit **“Crawl the demo site”** — a small interlinked mini-site ships in `public/demo/`, so the whole experience works offline (it even includes one intentionally broken link so you can watch the `Failed` state light up).

To crawl the real web, paste any URL into the sidebar. Requests are relayed through a tiny dev-server proxy (see below).

Step-by-step setup for all platforms, what each command actually does, and a troubleshooting list live in **[docs/RUNNING.md](docs/RUNNING.md)**.

## What it showcases

**1. Domain-driven design in F#.** `Url` is a private single-case union — the only way to construct one is `Url.tryCreate`, which parses and normalizes through the browser's own URL machinery. Any `Url` in the program is well-formed by construction, so nothing downstream ever re-validates. Errors are domain values (`HttpError of int | NotHtml of string | NetworkError of string`), not exceptions.

**2. Fable 5's seamless `task { }` → Promise mapping.** The scraper is idiomatic .NET-style task code that compiles to zero-overhead native JS promises. Bridging it into Elmish is a one-line cast, because at runtime a `Task<'T>` *is* a `Promise<'T>`:

```fsharp
let scrape (url: Url) : Task<Result<ScrapedData, CrawlError>> = task { ... }

// Task<'T> compiles to a JS Promise, so the Elmish bridge is a zero-cost cast:
Cmd.OfPromise.either (fun a -> f a |> unbox<JS.Promise<'r>>) arg ofOk ofError
```

**3. F# 9 union case testers (`.Is*`).** The crawl scheduler reads like prose thanks to the auto-generated testers Fable 5 supports on discriminated unions:

```fsharp
|> List.filter (fun p -> p.State.IsUnvisited && p.Depth <= settings.MaxDepth)
```

**4. A force-directed graph engine in pure F#.** No d3. `Layout.step` is a pure `Layout -> Layout` physics tick (inverse-square repulsion, Hooke springs, center gravity, velocity damping), driven by a `requestAnimationFrame` Elmish subscription that starts and disposes itself as the simulation heats and cools. The camera auto-fits the graph's bounding box until you take manual control.

## How the pieces fit

```
┌────────────┐  Msg (PageFetched, Frame, Select…)   ┌────────────┐
│    View    │ ───────────────────────────────────▶ │   update   │  pure
│ (Feliz/SVG)│ ◀─────────────────────────────────── │ Model→Model│
└────────────┘        new immutable Model           └─────┬──────┘
      ▲                                                   │ Cmd
      │                                             ┌─────▼──────┐
      │            task { } → JS Promise            │  Scraper   │
      └── rAF subscription (physics ticks)          │ /proxy → 🌐 │
                                                    └────────────┘
```

| Module | Responsibility |
|---|---|
| `src/Domain.fs` | The types: `Url`, `PageState`, `Page`, `CrawlError`, `CrawlSettings` |
| `src/Scraper.fs` | `task {}`-based fetch + DOMParser link extraction → `Result` |
| `src/Graph.fs` | Pure force-directed layout engine |
| `src/State.fs` | Elmish `Model`/`Msg`/`update`, the crawl scheduler, rAF subscription |
| `src/View.fs` | Feliz views — SVG graph, sidebar, inspector |
| `src/Main.fs` | React 18 root + Elmish program wiring |

A deeper walkthrough lives in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## The CORS proxy

Browsers refuse cross-origin reads, so the Vite dev server exposes `GET /proxy?url=…` (≈60 lines in `vite.config.js`) that fetches on the crawler's behalf and always answers with a JSON envelope — HTTP errors, timeouts and non-HTML responses come back as data the domain model can represent, never as thrown surprises.

It is a **development convenience, not a production service**: it will fetch any URL it is asked to, including internal ones. Don't expose it beyond localhost. Crawl politely — low concurrency, sites you have a reason to crawl.

## Scripts

| Command | What it does |
|---|---|
| `npm start` | Fable in watch mode + Vite dev server with HMR |
| `npm run build` | Production bundle to `dist/` (~69 KB gzipped, React included) |
| `npm run preview` | Serve the production bundle (note: no `/proxy` — dev only) |

## Contributing

Issues and PRs welcome — see [CONTRIBUTING.md](CONTRIBUTING.md) for the dev loop and a list of good first features.

## License

[MIT](LICENSE)

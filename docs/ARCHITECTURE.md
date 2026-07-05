# Architecture

Elmish Crawl is a single-page app with no backend of its own — the "server" is
Vite plus one 60-line proxy middleware. Everything interesting happens in six
F# files that compile to ~70 KB of gzipped JS (React included).

```
src/
  Domain.fs    types — the whole vocabulary of the program
  Scraper.fs   task {} fetch pipeline → Result<ScrapedData, CrawlError>
  Graph.fs     pure force-directed layout engine
  State.fs     Elmish Model / Msg / update + crawl scheduler + subscriptions
  View.fs      Feliz views (SVG graph, sidebar, inspector)
  Main.fs      React 18 root + program wiring
```

Compile order matters in F#: each file can only see the ones above it. That
constraint is a feature — dependencies flow one way, and the domain sits at
the top with zero knowledge of Elmish, React or the DOM renderer.

## Domain.fs — making illegal states unrepresentable

Two decisions carry most of the weight:

**`Url` is a private single-case union.**

```fsharp
type Url = private Url of string
```

Outside the `Url` module you cannot pattern-match it open or wrap a raw
string; the only door is `Url.tryCreate`, which runs the browser's `new URL()`
parser, filters to `http(s)`, strips fragments and returns `Url option`.
Consequence: every function signature that takes `Url` is a *proof* the value
is well-formed. There is no defensive re-validation anywhere downstream.

**Page lifecycle is a sum type, not a record of flags.**

```fsharp
type PageState =
    | Unvisited
    | Fetching of startedAt: float
    | Scraped of ScrapedData      // title, links, timing… only exists here
    | Failed of CrawlError        // HttpError | NotHtml | NetworkError
```

Each case carries exactly the data that exists in that state. `ScrapedData`
cannot be observed on an unfetched page because it literally isn't there.
Every `match` over `PageState` is checked for exhaustiveness by the compiler,
so adding a fifth state produces compile errors at every site that must care.

## Scraper.fs — tasks that are promises

Fable 5 compiles `System.Threading.Tasks.Task<'T>` to a **native JS Promise**
and `task { }` into promise chains. The fetch pipeline is therefore ordinary
.NET-flavored code:

```fsharp
let scrape (url: Url) : Task<Result<ScrapedData, CrawlError>> =
    task {
        let! response = jsFetch ("/proxy?url=" + encodeUri (Url.value url))
        let! reply = response.json ()
        ...
    }
```

All failure paths — proxy-reported network errors, HTTP ≥ 400, non-HTML
content types, thrown exceptions — converge into `Error of CrawlError`.
The update loop never sees an exception.

Link extraction uses the browser's own `DOMParser`, then resolves every
`<a href>` against the *final* URL (post-redirect) so relative links work.
`Url.tryCreate` doubles as the filter: `mailto:`, `javascript:`, fragments
and garbage all come back `None` and vanish.

## Graph.fs — physics without d3

`Layout.step : edges -> Layout -> Layout` is one pure tick of a classic force
simulation:

- inverse-square **repulsion** between every node pair — O(n²), which is fine
  because the UI caps the graph at 240 nodes (`CrawlSettings.NodeCap`);
- **Hooke springs** along edges toward a resting length;
- gentle **gravity** toward the canvas center so disconnected clusters don't
  drift away;
- semi-implicit Euler integration with damping and a speed cap.

The simulation carries an `Alpha` (heat) that decays every tick and jumps back
up when the topology changes (`Layout.reheat` on every scraped page). When
`Alpha` falls below threshold the layout reports itself inactive — and the
Elmish subscription (below) uses that to switch the animation loop off.

New nodes spawn next to their parent with jitter, not at random — so growth
reads visually as expansion outward from the seed.

## State.fs — the Elmish core

One immutable `Model` holds everything: the page map, the edge set, layout,
settings, camera (zoom/pan/auto-fit), selection, log. One `Msg` union names
everything that can happen. `update` is the only place state transitions
occur.

**The scheduler** is the heart:

```fsharp
let private schedule model =
    if not model.Phase.IsRunning then model, Cmd.none
    else
        let next =
            model.Pages |> Map.toList |> List.map snd
            |> List.filter (fun p -> p.State.IsUnvisited && p.Depth <= max)
            |> List.sortBy (fun p -> p.Depth)          // breadth-first
            |> List.truncate (min freeSlots budget)
        // flip each to Fetching *and* emit its fetch Cmd atomically
```

Pages flip to `Fetching` in the same model update that emits their fetch
command. Because that's the only place a fetch is ever born, a page can never
be dispatched twice — the invariant lives in one choke point instead of being
smeared across callbacks. Concurrency, depth limit and page budget are all
enforced here, so "pause" is nothing more than `schedule` declining to fill
slots while in-flight requests drain.

`PageFetched` folds results back in: `Ok data` absorbs discovered links (new
eligible pages become `Unvisited` nodes, links to known pages become extra
edges — that's why the graph has cycles, not just a tree), `Error e` marks
the node `Failed`. Both paths then call `schedule` again. The crawl is
finished exactly when no candidates remain **and** `InFlight = 0` — a
condition the scheduler checks for free on every pass.

**The subscription** runs `requestAnimationFrame` only while something moves:

```fsharp
let subscribe model =
    [ if model.Phase.IsRunning || Layout.isActive model.Layout then
          [ "animation-frame" ], startRafLoop ]
```

Elmish diffs the subscription id list on every update, starting the loop when
the crawl begins or the layout reheats, and disposing it when everything
settles. Idle app = zero CPU.

**The camera** auto-fits the graph's bounding box each frame (lerped for
smoothness, snapped on the final settling frame). Any manual wheel/drag/zoom
sets `AutoFit = false`; the ⌖ button re-engages it. Camera state is model
state like everything else — no refs, no imperative escape hatches.

## View.fs — a function of the model

The entire UI, including the SVG graph, is `Model -> ReactElement` via Feliz.
There is no component-local state: hover, selection, pan — all messages, all
in the model, all replayable. React 18 reconciles the ~500 SVG elements at
60 fps without breaking a sweat at these node counts.

One trick worth noting: Feliz's `ISvgAttribute` and `IReactProperty` erase to
the same runtime representation, so React `key`s inside SVG lists are added
with a zero-cost `unbox` helper.

## The proxy (vite.config.js)

`GET /proxy?url=…` fetches server-side with a 15 s timeout and a 2 MB body
cap, and **always** answers 200 with a JSON envelope:

```json
{ "ok": true, "status": 404, "finalUrl": "…", "contentType": "…", "body": "…" }
```

Upstream failures are data, not transport errors — which is exactly the shape
the domain model wants. `appType: "mpa"` disables Vite's SPA fallback so
missing demo pages return honest 404s (the `Failed` state demo depends on it).

Security note: the proxy is a dev-only convenience. It performs no allow-list
filtering beyond requiring `http(s)`, so it must not be exposed beyond
localhost.

## Trade-offs, honestly

- **O(n²) repulsion** — right answer under 240 nodes; a Barnes-Hut quadtree
  is the natural upgrade if the cap ever rises.
- **Re-rendering SVG through React at 60 fps** — fine at this scale; canvas
  or direct DOM writes would be the next gear.
- **`Map`/`Set` rebuilt per physics tick** — immutability costs a little
  allocation churn here and buys the "no state corruption" guarantee
  everywhere else. Profiling says it's nowhere near the bottleneck.
- **The proxy trusts its caller** — acceptable for localhost tooling,
  unacceptable for deployment; a hosted version would need an allow-list,
  robots.txt respect and rate limiting.

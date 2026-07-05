# Contributing

Thanks for taking a look! This project is small on purpose — six F# files —
so it's a friendly codebase for a first F#/Fable contribution.

## Dev setup

```bash
# prerequisites: .NET SDK 8+, Node 18+
npm install     # installs JS deps and runs `dotnet tool restore` (Fable)
npm start       # Fable watch + Vite dev server on http://localhost:5173
```

Fable recompiles on every `.fs` save and Vite hot-reloads the page. CSS lives
in `styles/global.css` and hot-reloads instantly without an F# rebuild.

A one-off compile (useful for checking errors quickly):

```bash
dotnet fable src/App.fsproj -o build
```

## Ground rules

- **Keep the domain pure.** `Domain.fs` and `Graph.fs` must not know about
  Elmish, React or the DOM. If you need browser APIs there, you probably
  want the code somewhere else.
- **No component-local state.** Everything observable lives in the Elmish
  `Model`; everything that happens is a `Msg`. If you're reaching for a React
  hook, model it as messages instead.
- **Errors are values.** New failure modes become `CrawlError` cases, not
  exceptions. The compiler will then walk you to every site that must
  handle them — that's the feature.
- **Read `docs/ARCHITECTURE.md` first.** It's ten minutes and explains why
  the scheduler is a single choke point.

## Good first features

- **robots.txt respect** — fetch and honor `Disallow` rules per host.
- **Export** — download the crawl graph as JSON / GraphML / DOT.
- **Search & filter** — highlight nodes matching a title/URL query.
- **Retry** — a button on a `Failed` node dispatching it back to `Unvisited`.
- **Barnes-Hut quadtree** — lift the O(n²) repulsion and raise the node cap.
- **URL depth coloring** — alternative node palettes (by depth, by host).
- **Keyboard navigation** — arrow keys walking the graph from the selection.

## PR checklist

1. `dotnet fable src/App.fsproj -o build` compiles with no warnings.
2. `npm run build` succeeds.
3. The demo crawl (button in the empty state) still completes with
   11 scraped / 1 failed.
4. If you changed visuals, include a screenshot.

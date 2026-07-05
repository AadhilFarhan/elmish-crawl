module ElmishCrawl.View

open Feliz
open Browser.Types
open ElmishCrawl.Domain
open ElmishCrawl.Graph
open ElmishCrawl.State

// ---------------------------------------------------------------------------
// Pure view: Model -> ReactElement. Rendered as SVG + HTML by React via
// Feliz. No component-local state anywhere — hover, selection, pan and zoom
// all live in the Elmish model, so the whole UI is a replayable function of
// one value.
// ---------------------------------------------------------------------------

/// Feliz's Svg attributes and Html props erase to the same runtime shape,
/// so React keys can be reused inside SVG lists with a zero-cost cast.
let private svgKey (key: string) : ISvgAttribute = unbox (prop.key key)

// --- Formatting helpers ----------------------------------------------------

let private truncate (max: int) (s: string) =
    if s.Length <= max then s else s.Substring(0, max - 1) + "…"

let private fmtMs (ms: float) =
    if ms < 1000.0 then $"{int ms} ms" else sprintf "%.1f s" (ms / 1000.0)

let private fmtBytes (bytes: int) =
    if bytes < 1024 then $"{bytes} B"
    elif bytes < 1024 * 1024 then sprintf "%.1f KB" (float bytes / 1024.0)
    else sprintf "%.1f MB" (float bytes / 1024.0 / 1024.0)

let private fmtElapsed (ms: float) =
    let totalSeconds = int (ms / 1000.0)
    sprintf "%d:%02d" (totalSeconds / 60) (totalSeconds % 60)

let private stateName (page: Page) =
    match page.State with
    | Unvisited -> "queued"
    | Fetching _ -> "fetching"
    | Scraped _ -> "scraped"
    | Failed _ -> "failed"

let private nodeLabel (page: Page) =
    match page.State with
    | Scraped data -> truncate 26 data.Title
    | _ -> truncate 26 (Url.display page.Url)

// --- Sidebar ---------------------------------------------------------------

let private phaseChip (phase: Phase) =
    let cls, label =
        match phase with
        | Idle -> "idle", "idle"
        | Running -> "running", "crawling"
        | Paused -> "paused", "paused"
        | Finished -> "done", "done"

    Html.span [ prop.className ("chip chip-" + cls); prop.text label ]

let private slider
    (label: string)
    (value: int)
    (minV: int)
    (maxV: int)
    (stepV: int)
    (onChange: int -> unit)
    =
    Html.label [
        prop.className "setting"
        prop.children [
            Html.div [
                prop.className "setting-head"
                prop.children [
                    Html.span [ prop.className "setting-label"; prop.text label ]
                    Html.span [ prop.className "setting-value"; prop.text (string value) ]
                ]
            ]
            Html.input [
                prop.type' "range"
                prop.min minV
                prop.max maxV
                prop.step stepV
                prop.value value
                prop.onChange (fun (v: string) -> onChange (int v))
            ]
        ]
    ]

let private statCard (cls: string) (label: string) (value: int) =
    Html.div [
        prop.className ("stat stat-" + cls)
        prop.children [
            Html.span [ prop.className "stat-value"; prop.text (string value) ]
            Html.span [
                prop.className "stat-label"
                prop.children [
                    Html.span [ prop.className "stat-dot" ]
                    Html.text label
                ]
            ]
        ]
    ]

let private logView (entries: LogEntry list) =
    Html.div [
        prop.className "log"
        prop.children [
            for i, entry in List.indexed (List.truncate 30 entries) do
                let glyph, cls =
                    match entry.Kind with
                    | Success -> "✓", "ok"
                    | Failure -> "✕", "err"
                    | Note -> "→", "note"

                Html.div [
                    prop.key $"{entry.Time}-{i}"
                    prop.className ("log-entry " + cls)
                    prop.children [
                        Html.span [ prop.className "log-glyph"; prop.text glyph ]
                        Html.span [ prop.className "log-label"; prop.text (truncate 30 entry.Label) ]
                        Html.span [ prop.className "log-detail"; prop.text entry.Detail ]
                    ]
                ]
        ]
    ]

let private sidebar (model: Model) (dispatch: Msg -> unit) =
    let primaryLabel, primaryMsg =
        match model.Phase with
        | Idle
        | Finished -> "Crawl", StartCrawl
        | Running -> "Pause", TogglePause
        | Paused -> "Resume", TogglePause

    Html.aside [
        prop.className "sidebar"
        prop.children [
            // Brand
            Html.div [
                prop.className "brand"
                prop.children [
                    Html.div [
                        prop.className "brand-mark"
                        prop.children [
                            Svg.svg [
                                svg.viewBox (0, 0, 32, 32)
                                svg.children [
                                    Svg.line [ svg.x1 16; svg.y1 16; svg.x2 27; svg.y2 8; svg.className "mark-edge" ]
                                    Svg.line [ svg.x1 16; svg.y1 16; svg.x2 5; svg.y2 24; svg.className "mark-edge" ]
                                    Svg.line [ svg.x1 16; svg.y1 16; svg.x2 24; svg.y2 27; svg.className "mark-edge" ]
                                    Svg.circle [ svg.cx 16; svg.cy 16; svg.r 5; svg.className "mark-core" ]
                                    Svg.circle [ svg.cx 27; svg.cy 8; svg.r 3; svg.className "mark-sat" ]
                                    Svg.circle [ svg.cx 5; svg.cy 24; svg.r 3; svg.className "mark-sat" ]
                                    Svg.circle [ svg.cx 24; svg.cy 27; svg.r 2; svg.className "mark-sat" ]
                                ]
                            ]
                        ]
                    ]
                    Html.div [
                        prop.children [
                            Html.h1 [ prop.className "brand-title"; prop.text "Elmish Crawl" ]
                            Html.p [ prop.className "brand-sub"; prop.text "typed crawler · live graph" ]
                        ]
                    ]
                    phaseChip model.Phase
                ]
            ]

            // Seed URL + actions
            Html.div [
                prop.className "section"
                prop.children [
                    Html.h2 [ prop.className "section-title"; prop.text "Seed" ]
                    Html.input [
                        prop.className "url-input"
                        prop.custom ("spellCheck", false)
                        prop.placeholder "https://fable.io"
                        prop.value model.UrlInput
                        prop.onChange (UrlInputChanged >> dispatch)
                        prop.onKeyDown (fun e -> if e.key = "Enter" then dispatch StartCrawl)
                    ]
                    Html.div [
                        prop.className "actions"
                        prop.children [
                            Html.button [
                                prop.className "btn primary"
                                prop.disabled (model.Phase.IsIdle && model.UrlInput.Trim() = "")
                                prop.onClick (fun _ -> dispatch primaryMsg)
                                prop.text primaryLabel
                            ]
                            Html.button [
                                prop.className "btn ghost"
                                prop.disabled model.Phase.IsIdle
                                prop.onClick (fun _ -> dispatch ResetCrawl)
                                prop.text "Reset"
                            ]
                        ]
                    ]
                    Html.button [
                        prop.className "demo-link"
                        prop.onClick (fun _ -> dispatch LoadDemo)
                        prop.text "↳ crawl the bundled demo site"
                    ]
                ]
            ]

            // Policy
            Html.div [
                prop.className "section"
                prop.children [
                    Html.h2 [ prop.className "section-title"; prop.text "Policy" ]
                    slider "Max depth" model.Settings.MaxDepth 1 5 1 (SetMaxDepth >> dispatch)
                    slider "Max pages" model.Settings.MaxPages 5 150 5 (SetMaxPages >> dispatch)
                    slider "Concurrency" model.Settings.Concurrency 1 8 1 (SetConcurrency >> dispatch)
                    Html.label [
                        prop.className "toggle"
                        prop.children [
                            Html.input [
                                prop.type' "checkbox"
                                prop.isChecked model.Settings.SameHostOnly
                                prop.onChange (fun (_: bool) -> dispatch ToggleSameHost)
                            ]
                            Html.span [ prop.className "toggle-track"; prop.children [ Html.span [ prop.className "toggle-thumb" ] ] ]
                            Html.span [ prop.className "toggle-label"; prop.text "Stay on seed host" ]
                        ]
                    ]
                ]
            ]

            // Stats
            Html.div [
                prop.className "section"
                prop.children [
                    Html.h2 [ prop.className "section-title"; prop.text "Crawl" ]
                    Html.div [
                        prop.className "stats"
                        prop.children [
                            statCard "scraped" "scraped" (scrapedCount model)
                            statCard "fetching" "fetching" (fetchingCount model)
                            statCard "queued" "queued" (queuedCount model)
                            statCard "failed" "failed" (failedCount model)
                        ]
                    ]
                    Html.div [
                        prop.className "meter"
                        prop.children [
                            Html.span [ prop.text ("elapsed " + fmtElapsed model.ElapsedMs) ]
                            Html.span [
                                let seconds = model.ElapsedMs / 1000.0
                                let rate =
                                    if seconds > 0.5 then float (scrapedCount model) / seconds else 0.0
                                prop.text (sprintf "%.1f pages/s" rate)
                            ]
                        ]
                    ]
                ]
            ]

            // Activity
            Html.div [
                prop.className "section section-grow"
                prop.children [
                    Html.h2 [ prop.className "section-title"; prop.text "Activity" ]
                    logView model.Log
                ]
            ]

            Html.div [
                prop.className "sidebar-footer"
                prop.text "F# · Fable 5 · Elmish · zero runtime state corruption"
            ]
        ]
    ]

// --- Graph canvas ----------------------------------------------------------

let private nodeRadius (page: Page) =
    match page.State with
    | Scraped data -> 8.0 + min 7.0 (float (List.length data.Links) * 0.35)
    | Fetching _ -> 7.0
    | Failed _ -> 6.5
    | Unvisited -> 4.5

let private edgeLines (model: Model) (activeKey: string option) =
    [ for source, target in Set.toList model.Edges do
          match Map.tryFind source model.Layout.Nodes, Map.tryFind target model.Layout.Nodes with
          | Some a, Some b ->
              let targetState =
                  model.Pages
                  |> Map.tryFind target
                  |> Option.map stateName
                  |> Option.defaultValue "queued"

              let hot =
                  match activeKey with
                  | Some key -> source = key || target = key
                  | None -> false

              Svg.line [
                  svgKey (source + "→" + target)
                  svg.x1 a.Pos.X
                  svg.y1 a.Pos.Y
                  svg.x2 b.Pos.X
                  svg.y2 b.Pos.Y
                  svg.className (sprintf "edge edge-%s%s" targetState (if hot then " hot" else ""))
              ]
          | _ -> () ]

let private nodeView (model: Model) (dispatch: Msg -> unit) (page: Page) (pos: Vec) =
    let key = Url.value page.Url
    let selected = model.Selected = Some key
    let hovered = model.Hovered = Some key
    let radius = nodeRadius page

    let showLabel =
        selected
        || hovered
        || page.Depth = 0
        || (model.Pages.Count <= 40 && page.State.IsScraped)

    Svg.g [
        svgKey key
        svg.className (
            sprintf "node node-%s%s" (stateName page) (if selected then " selected" else "")
        )
        svg.children [
            Svg.circle [
                svg.cx pos.X
                svg.cy pos.Y
                svg.r (radius * 2.4)
                svg.className "node-glow"
            ]
            if page.State.IsFetching then
                Svg.circle [
                    svg.cx pos.X
                    svg.cy pos.Y
                    svg.r (radius + 5.0)
                    svg.className "node-ping"
                ]
            if selected then
                Svg.circle [
                    svg.cx pos.X
                    svg.cy pos.Y
                    svg.r (radius + 7.0)
                    svg.className "node-ring"
                ]
            Svg.circle [
                svg.cx pos.X
                svg.cy pos.Y
                svg.r radius
                svg.className "node-dot"
                svg.onClick (fun e ->
                    e.stopPropagation ()
                    dispatch (Select(Some key)))
                svg.onMouseDown (fun e -> e.stopPropagation ())
                svg.onMouseEnter (fun _ -> dispatch (Hover(Some key)))
                svg.onMouseLeave (fun _ -> dispatch (Hover None))
            ]
            if showLabel then
                Svg.text [
                    svg.x pos.X
                    svg.y (pos.Y + radius + 15.0)
                    svg.className "node-label"
                    svg.text (nodeLabel page)
                ]
        ]
    ]

let private emptyState (dispatch: Msg -> unit) =
    Html.div [
        prop.className "empty"
        prop.children [
            Html.div [ prop.className "empty-badge"; prop.text "F# → Fable 5 → JS" ]
            Html.h1 [
                prop.className "empty-title"
                prop.children [
                    Html.text "Crawl the web, "
                    Html.span [ prop.className "grad"; prop.text "typed." ]
                ]
            ]
            Html.p [
                prop.className "empty-copy"
                prop.text
                    "Every page lives in a statically-typed state machine — Unvisited, Fetching, Scraped or Failed. The compiler makes ambiguous crawl states unrepresentable; this canvas just draws the proof."
            ]
            Html.div [
                prop.className "empty-actions"
                prop.children [
                    Html.button [
                        prop.className "btn primary big"
                        prop.onClick (fun _ -> dispatch LoadDemo)
                        prop.text "▶  Crawl the demo site"
                    ]
                    Html.span [
                        prop.className "empty-hint"
                        prop.text "or paste any URL in the sidebar"
                    ]
                ]
            ]
        ]
    ]

let private graphView (model: Model) (dispatch: Msg -> unit) =
    let viewW = Layout.worldW / model.Zoom
    let viewH = Layout.worldH / model.Zoom
    let viewX = Layout.center.X + model.Pan.X - viewW / 2.0
    let viewY = Layout.center.Y + model.Pan.Y - viewH / 2.0

    let activeKey =
        match model.Hovered with
        | Some _ -> model.Hovered
        | None -> model.Selected

    Html.main [
        prop.className (if model.IsPanning then "canvas panning" else "canvas")
        prop.onWheel (fun e -> dispatch (WheelZoom e.deltaY))
        prop.onMouseDown (fun _ -> dispatch PanStart)
        prop.onMouseMove (fun e ->
            if model.IsPanning then
                let host = e.currentTarget :?> HTMLElement
                let unitsPerPx = (Layout.worldW / model.Zoom) / host.clientWidth
                dispatch (PanBy(e.movementX * unitsPerPx, e.movementY * unitsPerPx)))
        prop.onMouseUp (fun _ -> dispatch PanEnd)
        prop.onMouseLeave (fun _ -> dispatch PanEnd)
        prop.children [
            Svg.svg [
                svg.className "graph"
                svg.viewBox (int viewX, int viewY, int viewW, int viewH)
                svg.onClick (fun _ -> dispatch (Select None))
                svg.children [
                    yield! edgeLines model activeKey
                    for KeyValue(key, page) in model.Pages do
                        match Map.tryFind key model.Layout.Nodes with
                        | Some layoutNode -> nodeView model dispatch page layoutNode.Pos
                        | None -> ()
                ]
            ]

            if not model.Pages.IsEmpty then
                Html.div [
                    prop.className "canvas-topbar"
                    prop.children [
                        phaseChip model.Phase
                        Html.span [
                            prop.className "topbar-root"
                            prop.text (
                                model.Root
                                |> Option.map Url.display
                                |> Option.defaultValue ""
                            )
                        ]
                        Html.span [
                            prop.className "topbar-progress"
                            prop.text $"{startedCount model} / {model.Settings.MaxPages} pages"
                        ]
                        Html.span [
                            prop.className "topbar-hint"
                            prop.text "scroll to zoom · drag to pan · click a node"
                        ]
                    ]
                ]

            Html.div [
                prop.className "zoom-controls"
                prop.children [
                    Html.button [ prop.onClick (fun _ -> dispatch ZoomIn); prop.text "+" ]
                    Html.button [ prop.onClick (fun _ -> dispatch ZoomOut); prop.text "−" ]
                    Html.button [ prop.onClick (fun _ -> dispatch ZoomReset); prop.text "⌖" ]
                ]
            ]

            if model.Pages.IsEmpty then
                emptyState dispatch
        ]
    ]

// --- Inspector -------------------------------------------------------------

let private metaCell (label: string) (value: string) =
    Html.div [
        prop.className "meta-cell"
        prop.children [
            Html.span [ prop.className "meta-label"; prop.text label ]
            Html.span [ prop.className "meta-value"; prop.text value ]
        ]
    ]

let private inspector (model: Model) (dispatch: Msg -> unit) =
    match model.Selected |> Option.bind (fun key -> Map.tryFind key model.Pages) with
    | None -> Html.none
    | Some page ->
        Html.aside [
            prop.className "inspector"
            prop.children [
                Html.div [
                    prop.className "inspector-head"
                    prop.children [
                        Html.span [
                            prop.className ("chip chip-" + stateName page)
                            prop.text (stateName page)
                        ]
                        Html.button [
                            prop.className "inspector-close"
                            prop.onClick (fun _ -> dispatch (Select None))
                            prop.text "✕"
                        ]
                    ]
                ]

                Html.h2 [ prop.className "inspector-title"; prop.text (nodeLabel page) ]

                Html.a [
                    prop.className "inspector-url"
                    prop.href (Url.value page.Url)
                    prop.target "_blank"
                    prop.rel "noreferrer noopener"
                    prop.text (Url.value page.Url)
                ]

                match page.State with
                | Scraped data ->
                    Html.div [
                        prop.className "meta-grid"
                        prop.children [
                            metaCell "depth" (string page.Depth)
                            metaCell "status" (string data.Status)
                            metaCell "fetch" (fmtMs data.FetchMs)
                            metaCell "size" (fmtBytes data.Bytes)
                        ]
                    ]

                    match data.Description with
                    | Some description ->
                        Html.p [ prop.className "inspector-desc"; prop.text (truncate 220 description) ]
                    | None -> Html.none

                    let inGraph, external =
                        data.Links
                        |> List.partition (fun link -> model.Pages.ContainsKey(Url.value link))

                    Html.div [
                        prop.className "inspector-links"
                        prop.children [
                            Html.h3 [
                                prop.className "section-title"
                                prop.text $"Links · {List.length data.Links}"
                            ]
                            for link in List.truncate 30 inGraph do
                                let key = Url.value link

                                Html.button [
                                    prop.key key
                                    prop.className "link-row in-graph"
                                    prop.onClick (fun _ -> dispatch (Select(Some key)))
                                    prop.text (truncate 44 (Url.display link))
                                ]
                            for link in List.truncate 12 external do
                                Html.span [
                                    prop.key (Url.value link)
                                    prop.className "link-row external"
                                    prop.text (truncate 44 (Url.display link) + " ↗")
                                ]
                        ]
                    ]
                | Failed error ->
                    Html.div [
                        prop.className "error-card"
                        prop.children [
                            Html.span [ prop.className "error-title"; prop.text "Fetch failed" ]
                            Html.span [ prop.className "error-detail"; prop.text (CrawlError.describe error) ]
                        ]
                    ]
                    Html.div [
                        prop.className "meta-grid"
                        prop.children [ metaCell "depth" (string page.Depth) ]
                    ]
                | Fetching startedAt ->
                    Html.p [
                        prop.className "inspector-desc"
                        prop.text $"In flight… {fmtMs (Time.now () - startedAt)} elapsed"
                    ]
                | Unvisited ->
                    Html.p [
                        prop.className "inspector-desc"
                        prop.text $"Queued at depth {page.Depth} — waiting for a concurrency slot."
                    ]

                match page.DiscoveredFrom with
                | Some parent ->
                    Html.div [
                        prop.className "inspector-parent"
                        prop.children [
                            Html.span [ prop.className "meta-label"; prop.text "discovered via" ]
                            Html.button [
                                prop.className "link-row in-graph"
                                prop.onClick (fun _ -> dispatch (Select(Some(Url.value parent))))
                                prop.text (truncate 44 (Url.display parent))
                            ]
                        ]
                    ]
                | None -> Html.none
            ]
        ]

// --- Root ------------------------------------------------------------------

let view (model: Model) (dispatch: Msg -> unit) =
    Html.div [
        prop.className "app"
        prop.children [
            sidebar model dispatch
            graphView model dispatch
            inspector model dispatch
        ]
    ]

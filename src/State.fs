module ElmishCrawl.State

open System.Threading.Tasks
open Elmish
open Fable.Core
open Browser.Dom
open ElmishCrawl.Domain
open ElmishCrawl.Graph

// ---------------------------------------------------------------------------
// The Elmish (Model-View-Update) core. One immutable Model, one Msg union,
// one pure update function. Concurrent fetches, animation frames and user
// input all funnel through the same queue of messages, so there is no shared
// mutable state anywhere for a race to corrupt.
// ---------------------------------------------------------------------------

/// Fable 5 compiles Task<'T> to a native JS Promise, so bridging task-based
/// code into Elmish commands is a zero-cost cast.
[<RequireQualifiedAccess>]
module TaskCmd =
    let either
        (f: 'a -> Task<'r>)
        (arg: 'a)
        (ofOk: 'r -> 'msg)
        (ofError: exn -> 'msg)
        : Cmd<'msg> =
        Cmd.OfPromise.either (fun a -> f a |> unbox<JS.Promise<'r>>) arg ofOk ofError

/// The crawl session lifecycle (distinct from per-page PageState).
type Phase =
    | Idle
    | Running
    | Paused
    | Finished

type LogKind =
    | Success
    | Failure
    | Note

type LogEntry =
    { Time: float
      Kind: LogKind
      Label: string
      Detail: string }

type Model =
    { Pages: Map<string, Page>
      Edges: Set<string * string>
      Layout: Layout
      Settings: CrawlSettings
      Root: Url option
      Phase: Phase
      InFlight: int
      Selected: string option
      Hovered: string option
      Log: LogEntry list
      UrlInput: string
      Zoom: float
      Pan: Vec
      /// While true the camera tracks the graph's bounding box every frame.
      /// Any manual zoom/pan takes over; the ⌖ button hands control back.
      AutoFit: bool
      IsPanning: bool
      StartedAt: float option
      ElapsedMs: float }

type Msg =
    | UrlInputChanged of string
    | StartCrawl
    | LoadDemo
    | TogglePause
    | ResetCrawl
    | SetMaxDepth of int
    | SetMaxPages of int
    | SetConcurrency of int
    | ToggleSameHost
    | PageFetched of key: string * Result<ScrapedData, CrawlError>
    | Frame of float
    | Select of string option
    | Hover of string option
    | WheelZoom of float
    | ZoomIn
    | ZoomOut
    | ZoomReset
    | PanStart
    | PanBy of dx: float * dy: float
    | PanEnd

let init () =
    { Pages = Map.empty
      Edges = Set.empty
      Layout = Layout.empty
      Settings = CrawlSettings.defaults
      Root = None
      Phase = Idle
      InFlight = 0
      Selected = None
      Hovered = None
      Log = []
      UrlInput = ""
      Zoom = 1.0
      Pan = Vec.zero
      AutoFit = true
      IsPanning = false
      StartedAt = None
      ElapsedMs = 0.0 },
    Cmd.none

// --- Derived counts (the .Is* testers keep these one-liners) --------------

let countBy (predicate: Page -> bool) (model: Model) =
    model.Pages |> Map.fold (fun acc _ page -> if predicate page then acc + 1 else acc) 0

let scrapedCount model = model |> countBy (fun p -> p.State.IsScraped)
let fetchingCount model = model |> countBy (fun p -> p.State.IsFetching)
let queuedCount model = model |> countBy (fun p -> p.State.IsUnvisited)
let failedCount model = model |> countBy (fun p -> p.State.IsFailed)
/// Pages whose fetch has at least started — what MaxPages budgets against.
let startedCount model = model |> countBy (fun p -> not p.State.IsUnvisited)

// --- Internals -------------------------------------------------------------

let private log kind label detail model =
    { model with
        Log =
            { Time = Time.now (); Kind = kind; Label = label; Detail = detail }
            :: model.Log
            |> List.truncate 60 }

let private fetchCmd (url: Url) : Cmd<Msg> =
    let key = Url.value url

    TaskCmd.either
        Scraper.scrape
        url
        (fun result -> PageFetched(key, result))
        (fun ex -> PageFetched(key, Error(NetworkError ex.Message)))

/// The scheduler: fill free concurrency slots with the shallowest unvisited
/// pages, respecting the MaxPages budget. Pages are flipped to `Fetching`
/// in the same model update that emits their fetch command, so a page can
/// never be dispatched twice — the type system plus this single choke point
/// make double-fetches structurally impossible.
let private schedule (model: Model) : Model * Cmd<Msg> =
    if not model.Phase.IsRunning then
        model, Cmd.none
    else
        let capacity = model.Settings.Concurrency - model.InFlight
        let budget = model.Settings.MaxPages - startedCount model

        let next =
            model.Pages
            |> Map.toList
            |> List.map snd
            |> List.filter (fun p -> p.State.IsUnvisited && p.Depth <= model.Settings.MaxDepth)
            |> List.sortBy (fun p -> p.Depth)
            |> List.truncate (max 0 (min capacity budget))

        if List.isEmpty next then
            if model.InFlight = 0 then
                let finished = { model with Phase = Finished }

                finished
                |> log Note "done" $"crawl finished — {scrapedCount finished} scraped, {failedCount finished} failed",
                Cmd.none
            else
                model, Cmd.none
        else
            let now = Time.now ()

            let pages =
                next
                |> List.fold
                    (fun acc page ->
                        Map.add (Url.value page.Url) { page with State = Fetching now } acc)
                    model.Pages

            { model with
                Pages = pages
                InFlight = model.InFlight + List.length next },
            next |> List.map (fun page -> fetchCmd page.Url) |> Cmd.batch

/// Fold freshly discovered links into the graph: new eligible pages become
/// Unvisited nodes, links to already-known pages become extra edges
/// (cross-links), everything else is kept only inside ScrapedData.Links.
let private absorbLinks (source: Page) (links: Url list) (model: Model) : Model =
    let eligible (link: Url) =
        source.Depth + 1 <= model.Settings.MaxDepth
        && (not model.Settings.SameHostOnly
            || (match model.Root with
                | Some root -> Url.sameHost root link
                | None -> true))

    let sourceKey = Url.value source.Url

    let folder (pages: Map<string, Page>, layout, edges) (link: Url) =
        let key = Url.value link

        if pages.ContainsKey key then
            pages, layout, Set.add (sourceKey, key) edges
        elif eligible link && pages.Count < CrawlSettings.NodeCap then
            Map.add
                key
                { Url = link
                  State = Unvisited
                  Depth = source.Depth + 1
                  DiscoveredFrom = Some source.Url }
                pages,
            Layout.addNode key (Some sourceKey) layout,
            Set.add (sourceKey, key) edges
        else
            pages, layout, edges

    let pages, layout, edges =
        links |> List.fold folder (model.Pages, model.Layout, model.Edges)

    { model with Pages = pages; Layout = Layout.reheat layout; Edges = edges }

/// Ease the camera toward the graph's bounding box. While the simulation is
/// hot this lerps a little each frame (smooth tracking); once it settles the
/// final frame snaps exactly, since no further frames will arrive.
let private fitView (model: Model) : Model =
    if not model.AutoFit || Map.isEmpty model.Layout.Nodes then
        model
    else
        let positions =
            model.Layout.Nodes |> Map.toList |> List.map (fun (_, node) -> node.Pos)

        let xs = positions |> List.map (fun p -> p.X)
        let ys = positions |> List.map (fun p -> p.Y)
        let pad = 150.0
        let width = (List.max xs - List.min xs) + pad * 2.0
        let height = (List.max ys - List.min ys) + pad * 2.0

        let targetZoom =
            min (Layout.worldW / width) (Layout.worldH / height)
            |> max 0.5
            |> min 1.8

        let targetPan =
            { X = (List.min xs + List.max xs) / 2.0 - Layout.center.X
              Y = (List.min ys + List.max ys) / 2.0 - Layout.center.Y }

        let t = if Layout.isActive model.Layout then 0.08 else 1.0
        let lerp a b = a + (b - a) * t

        { model with
            Zoom = lerp model.Zoom targetZoom
            Pan = { X = lerp model.Pan.X targetPan.X; Y = lerp model.Pan.Y targetPan.Y } }

let private startCrawl (model: Model) : Model * Cmd<Msg> =
    let input = model.UrlInput.Trim()

    let parsed =
        match Url.tryCreate None input with
        | Some url -> Some url
        | None when not (input.Contains "://") -> Url.tryCreate None ("https://" + input)
        | None -> None

    match parsed with
    | None ->
        model |> log Failure "invalid" $"'{input}' is not a crawlable http(s) URL", Cmd.none
    | Some root ->
        let key = Url.value root

        let fresh, _ = init ()

        { fresh with
            Settings = model.Settings
            UrlInput = Url.value root
            Root = Some root
            Phase = Running
            StartedAt = Some(Time.now ())
            Pages =
                Map.ofList
                    [ key,
                      { Url = root
                        State = Unvisited
                        Depth = 0
                        DiscoveredFrom = None } ]
            Layout = Layout.addNode key None Layout.empty }
        |> log Note "start" $"crawling {Url.display root}"
        |> schedule

let update (msg: Msg) (model: Model) : Model * Cmd<Msg> =
    match msg with
    | UrlInputChanged value -> { model with UrlInput = value }, Cmd.none

    | StartCrawl -> startCrawl model

    | LoadDemo ->
        { model with UrlInput = window.location.origin + "/demo/index.html" },
        Cmd.ofMsg StartCrawl

    | TogglePause ->
        match model.Phase with
        | Running -> { model with Phase = Paused } |> log Note "pause" "crawl paused", Cmd.none
        | Paused ->
            { model with Phase = Running } |> log Note "resume" "crawl resumed" |> schedule
        | Idle
        | Finished -> model, Cmd.none

    | ResetCrawl ->
        let fresh, cmd = init ()
        { fresh with Settings = model.Settings; UrlInput = model.UrlInput }, cmd

    | SetMaxDepth depth ->
        { model with Settings = { model.Settings with MaxDepth = depth } } |> schedule

    | SetMaxPages pages ->
        { model with Settings = { model.Settings with MaxPages = pages } } |> schedule

    | SetConcurrency concurrency ->
        { model with Settings = { model.Settings with Concurrency = concurrency } }
        |> schedule

    | ToggleSameHost ->
        { model with
            Settings =
                { model.Settings with SameHostOnly = not model.Settings.SameHostOnly } },
        Cmd.none

    | PageFetched (key, result) ->
        match Map.tryFind key model.Pages with
        | None -> model, Cmd.none // page was reset away mid-flight
        | Some page ->
            let model = { model with InFlight = max 0 (model.InFlight - 1) }

            match result with
            | Ok data ->
                { model with
                    Pages = Map.add key { page with State = Scraped data } model.Pages }
                |> absorbLinks page data.Links
                |> log
                    Success
                    (Url.display page.Url)
                    $"{List.length data.Links} links · {int data.FetchMs} ms"
                |> schedule
            | Error error ->
                { model with
                    Pages = Map.add key { page with State = Failed error } model.Pages
                    Layout = Layout.reheat model.Layout }
                |> log Failure (Url.display page.Url) (CrawlError.describe error)
                |> schedule

    | Frame _timestamp ->
        let elapsed =
            match model.Phase, model.StartedAt with
            | Running, Some started -> Time.now () - started
            | _ -> model.ElapsedMs

        { model with
            Layout = Layout.step (Set.toList model.Edges) model.Layout
            ElapsedMs = elapsed }
        |> fitView,
        Cmd.none

    | Select key -> { model with Selected = key }, Cmd.none

    | Hover key -> { model with Hovered = key }, Cmd.none

    | WheelZoom delta ->
        let factor = if delta > 0.0 then 0.9 else 1.1

        { model with
            AutoFit = false
            Zoom = max 0.25 (min 4.0 (model.Zoom * factor)) },
        Cmd.none

    | ZoomIn ->
        { model with AutoFit = false; Zoom = min 4.0 (model.Zoom * 1.25) }, Cmd.none
    | ZoomOut ->
        { model with AutoFit = false; Zoom = max 0.25 (model.Zoom / 1.25) }, Cmd.none
    | ZoomReset -> fitView { model with AutoFit = true }, Cmd.none

    | PanStart -> { model with IsPanning = true; AutoFit = false }, Cmd.none

    | PanBy (dx, dy) ->
        if model.IsPanning then
            { model with Pan = { X = model.Pan.X - dx; Y = model.Pan.Y - dy } }, Cmd.none
        else
            model, Cmd.none

    | PanEnd -> { model with IsPanning = false }, Cmd.none

/// Run a requestAnimationFrame loop only while something actually moves:
/// the crawl is live (elapsed clock) or the layout still has heat in it.
/// Elmish diffs the subscription id list, so the loop is started and
/// disposed automatically as the model crosses that boundary.
let subscribe (model: Model) : Sub<Msg> =
    [ if model.Phase.IsRunning || Layout.isActive model.Layout then
          [ "animation-frame" ],
          fun dispatch ->
              let mutable running = true

              let rec loop (timestamp: float) =
                  if running then
                      dispatch (Frame timestamp)
                      window.requestAnimationFrame loop |> ignore

              window.requestAnimationFrame loop |> ignore

              { new System.IDisposable with
                  member _.Dispose() = running <- false } ]

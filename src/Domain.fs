namespace ElmishCrawl.Domain

open System
open Fable.Core

// ---------------------------------------------------------------------------
// The domain model. Everything the crawler can possibly know about the world
// is expressed here as types. The guiding rule is "make illegal states
// unrepresentable": if a combination of facts is nonsensical (a page that is
// both fetching and failed, a malformed URL, a scraped page without data),
// there is simply no value of these types that encodes it.
// ---------------------------------------------------------------------------

/// Milliseconds-precision monotonic clock (maps to performance.now()).
[<RequireQualifiedAccess>]
module Time =
    [<Emit("performance.now()")>]
    let now () : float = jsNative

/// A validated, normalized, absolute http(s) URL.
///
/// The constructor is private: the only way to obtain a `Url` is through
/// `Url.tryCreate`, which parses and normalizes the input with the browser's
/// own URL machinery. Any `Url` value flowing through the program is
/// therefore well-formed by construction — functions taking a `Url` never
/// need to re-validate it.
type Url = private Url of string

[<RequireQualifiedAccess>]
module Url =

    type private JsUrl =
        abstract href: string with get, set
        abstract protocol: string
        abstract host: string
        abstract pathname: string
        abstract hash: string with get, set

    [<Emit("new URL($0)")>]
    let private parseAbs (_href: string) : JsUrl = jsNative

    [<Emit("new URL($0, $1)")>]
    let private parseRel (_href: string) (_base: string) : JsUrl = jsNative

    /// Parse `raw` — optionally relative to `baseUrl` — into a normalized Url.
    /// Fragments are stripped (they never change the fetched document) and
    /// anything that is not well-formed http(s) yields None: mailto:,
    /// javascript:, tel:, garbage, everything.
    let tryCreate (baseUrl: string option) (raw: string) : Url option =
        try
            let parsed =
                match baseUrl with
                | Some b -> parseRel raw b
                | None -> parseAbs raw
            if parsed.protocol = "http:" || parsed.protocol = "https:" then
                parsed.hash <- ""
                Some(Url parsed.href)
            else
                None
        with _ ->
            None

    let value (Url u) = u

    let host (Url u) =
        try (parseAbs u).host with _ -> ""

    let sameHost (a: Url) (b: Url) = host a = host b

    /// Compact human-readable label, e.g. "fable.io/docs/" for graph labels.
    let display (Url u) =
        try
            let p = parseAbs u
            let path = if p.pathname = "/" then "" else p.pathname
            p.host + path
        with _ -> u

/// Everything we learned from a successfully scraped page.
type ScrapedData =
    { Title: string
      Description: string option
      Links: Url list
      Status: int
      ContentType: string
      Bytes: int
      FetchMs: float }

/// Every way a fetch can go wrong, as data — not exceptions.
type CrawlError =
    | HttpError of status: int
    | NotHtml of contentType: string
    | NetworkError of message: string

[<RequireQualifiedAccess>]
module CrawlError =
    let describe =
        function
        | HttpError status -> $"HTTP {status}"
        | NotHtml contentType -> $"Not HTML ({contentType})"
        | NetworkError message -> $"Network error: {message}"

/// The lifecycle of a single page. A page is in exactly one of these states
/// at any moment, and each state carries exactly the data that exists in it.
/// There is no `data: option` to forget to check, no `isLoading` flag to
/// desynchronize — the compiler forces every consumer to handle all four.
///
/// Fable 5 + F# 9 auto-generate `.IsUnvisited`, `.IsFetching`, `.IsScraped`
/// and `.IsFailed` testers for this union, which the scheduler uses heavily.
type PageState =
    | Unvisited
    | Fetching of startedAt: float
    | Scraped of ScrapedData
    | Failed of CrawlError

/// A node in the crawl graph.
type Page =
    { Url: Url
      State: PageState
      Depth: int
      DiscoveredFrom: Url option }

/// User-tunable crawl policy.
type CrawlSettings =
    { MaxDepth: int
      MaxPages: int
      Concurrency: int
      SameHostOnly: bool }

[<RequireQualifiedAccess>]
module CrawlSettings =
    let defaults =
        { MaxDepth = 2
          MaxPages = 40
          Concurrency = 4
          SameHostOnly = true }

    /// Hard ceiling on graph nodes so a link-farm page cannot explode the UI.
    [<Literal>]
    let NodeCap = 240

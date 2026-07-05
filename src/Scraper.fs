module ElmishCrawl.Scraper

open System
open System.Threading.Tasks
open Fable.Core
open Browser.Types
open ElmishCrawl.Domain

// ---------------------------------------------------------------------------
// The fetch-and-parse pipeline.
//
// This module is written with `task { }` — Fable 5 compiles Task<'T> directly
// to a native JS Promise, so this is idiomatic .NET-style async code that
// executes as zero-overhead browser promises. The whole pipeline returns
// Result<ScrapedData, CrawlError>: failure is a value, not a thrown
// exception, so the Elmish update loop can treat both outcomes uniformly.
//
// Requests go through the dev server's /proxy endpoint (see vite.config.js)
// because browsers refuse cross-origin reads. The proxy always answers with
// a 200 JSON envelope describing what happened upstream.
// ---------------------------------------------------------------------------

/// Shape of the /proxy JSON envelope.
type private ProxyReply =
    abstract ok: bool
    abstract status: int
    abstract finalUrl: string
    abstract contentType: string
    abstract body: string
    abstract error: string

type private FetchResponse =
    abstract json: unit -> Task<ProxyReply>

[<Emit("fetch($0)")>]
let private jsFetch (_url: string) : Task<FetchResponse> = jsNative

[<Emit("encodeURIComponent($0)")>]
let private encodeUri (_s: string) : string = jsNative

[<Emit("new DOMParser().parseFromString($0, 'text/html')")>]
let private parseHtml (_html: string) : Document = jsNative

/// Pull every <a href> out of a parsed document, resolve it against the
/// page's final URL (so relative links work), normalize, and dedupe.
/// Url.tryCreate silently discards mailto:, javascript:, tel:, fragments
/// and malformed hrefs — by the time we have a Url, it is crawlable.
let private extractLinks (baseUrl: string) (doc: Document) : Url list =
    let anchors = doc.querySelectorAll "a[href]"
    [ for i in 0 .. anchors.length - 1 do
        let href = anchors.[i].getAttribute "href"
        if not (String.IsNullOrWhiteSpace href) then
            match Url.tryCreate (Some baseUrl) href with
            | Some url -> url
            | None -> () ]
    |> List.distinct

let private extractTitle (fallback: Url) (doc: Document) =
    let title = if isNull doc.title then "" else doc.title.Trim()
    if title = "" then Url.display fallback else title

let private extractDescription (doc: Document) =
    match doc.querySelector "meta[name=description]" with
    | null -> None
    | meta ->
        meta.getAttribute "content"
        |> Option.ofObj
        |> Option.map (fun d -> d.Trim())
        |> Option.filter (fun d -> d <> "")

/// Fetch one page and turn it into domain data.
let scrape (url: Url) : Task<Result<ScrapedData, CrawlError>> =
    task {
        let started = Time.now ()

        try
            let! response = jsFetch ("/proxy?url=" + encodeUri (Url.value url))
            let! reply = response.json ()

            if not reply.ok then
                return Error(NetworkError reply.error)
            elif reply.status >= 400 then
                return Error(HttpError reply.status)
            elif not (reply.contentType.Contains "html") then
                return Error(NotHtml reply.contentType)
            else
                let baseUrl =
                    if reply.finalUrl <> "" then reply.finalUrl else Url.value url

                let doc = parseHtml reply.body

                let links =
                    extractLinks baseUrl doc
                    |> List.filter (fun link -> link <> url) // no self-loops

                return
                    Ok
                        { Title = extractTitle url doc
                          Description = extractDescription doc
                          Links = links
                          Status = reply.status
                          ContentType = reply.contentType
                          Bytes = reply.body.Length
                          FetchMs = Time.now () - started }
        with ex ->
            return Error(NetworkError ex.Message)
    }

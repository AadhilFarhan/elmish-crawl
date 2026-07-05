module ElmishCrawl.Main

open Browser.Dom
open Elmish
open Feliz
open ElmishCrawl

// React 18 root; Elmish pushes every new Model through it via setState.
let private root = ReactDOM.createRoot (document.getElementById "app")

Program.mkProgram State.init State.update View.view
|> Program.withSubscription State.subscribe
|> Program.withSetState (fun model dispatch -> root.render (View.view model dispatch))
|> Program.run

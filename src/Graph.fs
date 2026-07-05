module ElmishCrawl.Graph

// ---------------------------------------------------------------------------
// A small force-directed layout engine, written from scratch in pure F#.
// No d3, no mutation escaping this module: `Layout.step` is a pure function
// Layout -> Layout, driven by requestAnimationFrame ticks from the Elmish
// subscription. The simulation cools down via `Alpha` and the subscription
// shuts the animation loop off entirely once it settles.
// ---------------------------------------------------------------------------

type Vec = { X: float; Y: float }

[<RequireQualifiedAccess>]
module Vec =
    let zero = { X = 0.0; Y = 0.0 }

type LayoutNode =
    { Id: string
      Pos: Vec
      Vel: Vec }

type Layout =
    { Nodes: Map<string, LayoutNode>
      /// Simulation "heat" in [0, 1]. Decays every tick; forces scale by it.
      Alpha: float }

[<RequireQualifiedAccess>]
module Layout =

    // World-space canvas. The SVG viewBox maps into these coordinates.
    let worldW = 1600.0
    let worldH = 1000.0
    let center = { X = worldW / 2.0; Y = worldH / 2.0 }

    // Force tuning.
    let private repulsion = 22000.0 // inverse-square node repulsion
    let private springLength = 110.0 // resting edge length
    let private springK = 0.045 // edge spring stiffness
    let private gravity = 0.012 // pull toward canvas center
    let private damping = 0.82 // velocity retained per tick
    let private maxSpeed = 14.0
    let private alphaDecay = 0.986

    let private rng = System.Random()

    let empty = { Nodes = Map.empty; Alpha = 0.0 }

    let isActive (layout: Layout) = layout.Alpha > 0.02

    /// Bring the simulation back up to temperature (topology changed).
    let reheat (layout: Layout) = { layout with Alpha = max layout.Alpha 0.7 }

    /// Insert a node next to its parent (or at the center for roots) with a
    /// little jitter so coincident spawns don't stack on one point.
    let addNode (id: string) (parent: string option) (layout: Layout) : Layout =
        if layout.Nodes.ContainsKey id then
            layout
        else
            let anchor =
                parent
                |> Option.bind (fun p -> Map.tryFind p layout.Nodes)
                |> Option.map (fun n -> n.Pos)
                |> Option.defaultValue center

            let jitter () = (rng.NextDouble() - 0.5) * 140.0

            let node =
                { Id = id
                  Pos = { X = anchor.X + jitter (); Y = anchor.Y + jitter () }
                  Vel = Vec.zero }

            { Nodes = Map.add id node layout.Nodes; Alpha = 1.0 }

    /// Advance the physics by one tick. Pure — returns a new Layout.
    let step (edges: (string * string) list) (layout: Layout) : Layout =
        if not (isActive layout) then
            { layout with Alpha = 0.0 }
        else
            let nodes = layout.Nodes |> Map.toArray |> Array.map snd
            let n = nodes.Length

            if n = 0 then
                { layout with Alpha = 0.0 }
            else
                let index =
                    nodes |> Array.mapi (fun i node -> node.Id, i) |> Map.ofArray

                let fx = Array.zeroCreate n
                let fy = Array.zeroCreate n

                // Pairwise inverse-square repulsion. O(n²), which is fine for
                // the capped node counts this UI renders (≤ ~240).
                for i in 0 .. n - 1 do
                    for j in i + 1 .. n - 1 do
                        let dx = nodes.[i].Pos.X - nodes.[j].Pos.X
                        let dy = nodes.[i].Pos.Y - nodes.[j].Pos.Y
                        let d2 = max 60.0 (dx * dx + dy * dy)
                        let d = sqrt d2
                        let f = repulsion / d2
                        fx.[i] <- fx.[i] + f * dx / d
                        fy.[i] <- fy.[i] + f * dy / d
                        fx.[j] <- fx.[j] - f * dx / d
                        fy.[j] <- fy.[j] - f * dy / d

                // Hooke springs along edges.
                for (source, target) in edges do
                    match Map.tryFind source index, Map.tryFind target index with
                    | Some si, Some ti ->
                        let dx = nodes.[ti].Pos.X - nodes.[si].Pos.X
                        let dy = nodes.[ti].Pos.Y - nodes.[si].Pos.Y
                        let d = max 1.0 (sqrt (dx * dx + dy * dy))
                        let f = springK * (d - springLength)
                        fx.[si] <- fx.[si] + f * dx / d
                        fy.[si] <- fy.[si] + f * dy / d
                        fx.[ti] <- fx.[ti] - f * dx / d
                        fy.[ti] <- fy.[ti] - f * dy / d
                    | _ -> ()

                // Gentle gravity toward the canvas center keeps disconnected
                // clusters from drifting off-screen.
                for i in 0 .. n - 1 do
                    fx.[i] <- fx.[i] + (center.X - nodes.[i].Pos.X) * gravity
                    fy.[i] <- fy.[i] + (center.Y - nodes.[i].Pos.Y) * gravity

                // Semi-implicit Euler with damping and a speed cap.
                let alpha = layout.Alpha

                let stepped =
                    nodes
                    |> Array.map (fun node ->
                        let i = index.[node.Id]

                        let vx = (node.Vel.X + fx.[i] * alpha) * damping
                        let vy = (node.Vel.Y + fy.[i] * alpha) * damping

                        let speed = sqrt (vx * vx + vy * vy)

                        let scale =
                            if speed > maxSpeed then maxSpeed / speed else 1.0

                        let vel = { X = vx * scale; Y = vy * scale }

                        { node with
                            Vel = vel
                            Pos = { X = node.Pos.X + vel.X; Y = node.Pos.Y + vel.Y } })

                { Nodes = stepped |> Array.map (fun node -> node.Id, node) |> Map.ofArray
                  Alpha = alpha * alphaDecay }

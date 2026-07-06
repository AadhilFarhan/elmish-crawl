# Running locally

Everything runs on your machine — there is no hosted backend. You need two
toolchains: **.NET** (compiles the F# to JavaScript via Fable) and **Node**
(serves the app via Vite).

## 1. Prerequisites

| Tool | Version | Check with |
|---|---|---|
| .NET SDK | 8.0 or newer | `dotnet --version` |
| Node.js | 18 or newer | `node --version` |

Install if missing:

```bash
# macOS
brew install dotnet node

# Windows
winget install Microsoft.DotNet.SDK.8 OpenJS.NodeJS.LTS

# Ubuntu/Debian
sudo apt-get install -y dotnet-sdk-8.0 nodejs npm
```

> Any newer SDK (9, 10…) works too — the project targets `net9.0` but Fable
> only needs the SDK to parse the code; nothing runs on the .NET runtime.

## 2. Clone and install

```bash
git clone https://github.com/AadhilFarhan/elmish-crawl
cd elmish-crawl
npm install
```

`npm install` does two things: installs the JS dependencies (React, Vite) and
runs `dotnet tool restore` via the postinstall hook, which fetches the Fable
compiler pinned in `dotnet-tools.json`. No global installs.

## 3. Start it

```bash
npm start
```

This runs `dotnet fable watch src/App.fsproj -o build --run vite`:

1. Fable compiles the six `.fs` files to JavaScript in `build/` — the **first
   compile takes a minute or two** (NuGet package download + full typecheck);
   afterwards incremental recompiles take ~2 seconds.
2. Vite serves the app at **http://localhost:5173** with hot reload.

Open the URL and press **“▶ Crawl the demo site”**. You should see the graph
grow to 11 cyan (scraped) nodes and 1 red (failed — an intentionally broken
link). That's the built-in smoke test: if you see that, everything works.

To crawl something real, paste any URL into the **Seed** field (bare domains
like `fable.io` work — `https://` is assumed) and press **Crawl**. Tune depth,
page budget and concurrency in the **Policy** section while it runs.

## 4. Editing the code

- Save any `.fs` file → Fable recompiles → Vite reloads the page.
- Save `styles/global.css` → instant hot reload, no F# rebuild.
- One-off compile check without the dev server:

  ```bash
  dotnet fable src/App.fsproj -o build
  ```

## 5. Production build (optional)

```bash
npm run build      # bundles to dist/ (~69 KB gzipped)
npm run preview    # serves dist/ for a look
```

⚠️ The `/proxy` endpoint that fetches pages on the crawler's behalf is Vite
**dev-server** middleware — it exists under `npm start` only. The production
bundle renders fine under `preview`, but crawling external sites won't work
without hosting an equivalent proxy yourself. This is deliberate: the dev
proxy fetches whatever URL it's given and must not be exposed publicly.

## Troubleshooting

**`dotnet: command not found` right after installing (macOS)** — your shell
hasn't picked up Homebrew's path yet. `export PATH="/opt/homebrew/bin:$PATH"`
or open a new terminal.

**`fable: command not found` / tool errors** — the tool manifest wasn't
restored. Run `dotnet tool restore` in the repo root.

**Port 5173 is taken** — `npm start` fails with `EADDRINUSE`. Either stop the
other process or change the port in `vite.config.js` (`server.port`).

**First `npm start` sits silent for a while** — that's NuGet restoring
packages and Fable's cold-start typecheck. Watch for
`Fable compilation finished`; it's fast from then on.

**A site scrapes as `Failed · Network error`** — some sites block unknown
user agents or time out; the proxy gives up after 15 s. Try another seed —
the crawler's error handling is working as designed, that's what the red
nodes are for.

**Every page of a site fails instantly** — check whether you're behind a
corporate proxy/VPN; the dev server's outbound `fetch` inherits your
machine's network restrictions.

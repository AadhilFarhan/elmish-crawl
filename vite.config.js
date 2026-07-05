import { defineConfig } from "vite";

/**
 * Dev-server crawl proxy.
 *
 * Browsers block cross-origin reads (CORS), so the F# crawler running in the
 * page asks the Vite dev server to fetch pages on its behalf:
 *
 *   GET /proxy?url=https://example.com
 *   -> { ok, status, finalUrl, contentType, body }
 *
 * The response is always a 200 JSON envelope so the F# side can model every
 * outcome (HTTP errors, network failures, non-HTML content) as domain values
 * instead of exceptions.
 */
const FETCH_TIMEOUT_MS = 15_000;
const MAX_BODY_BYTES = 2_000_000;

function crawlProxy() {
  return {
    name: "elmish-crawl-proxy",
    configureServer(server) {
      server.middlewares.use("/proxy", async (req, res) => {
        res.setHeader("content-type", "application/json");

        const send = (payload) => res.end(JSON.stringify(payload));
        const fail = (error) =>
          send({ ok: false, status: 0, finalUrl: "", contentType: "", body: "", error });

        let target;
        try {
          target = new URL(new URL(req.url, "http://localhost").searchParams.get("url"));
        } catch {
          return fail("Invalid or missing ?url= parameter");
        }
        if (target.protocol !== "http:" && target.protocol !== "https:") {
          return fail(`Unsupported protocol: ${target.protocol}`);
        }

        const abort = new AbortController();
        const timer = setTimeout(() => abort.abort(), FETCH_TIMEOUT_MS);
        try {
          const upstream = await fetch(target, {
            signal: abort.signal,
            redirect: "follow",
            headers: {
              "user-agent": "ElmishCrawl/0.1 (+https://github.com/elmish-crawl; educational crawler)",
              accept: "text/html,application/xhtml+xml;q=0.9,*/*;q=0.5",
            },
          });
          const contentType = upstream.headers.get("content-type") ?? "";
          const isText = /text|html|xml|json/i.test(contentType);
          const body = isText ? (await upstream.text()).slice(0, MAX_BODY_BYTES) : "";
          send({
            ok: true,
            status: upstream.status,
            finalUrl: upstream.url,
            contentType,
            body,
            error: "",
          });
        } catch (err) {
          fail(err.name === "AbortError" ? `Timed out after ${FETCH_TIMEOUT_MS / 1000}s` : String(err.message ?? err));
        } finally {
          clearTimeout(timer);
        }
      });
    },
  };
}

export default defineConfig({
  // "mpa" disables the SPA history fallback so missing demo pages return a
  // real 404 — the crawler's Failed state depends on honest status codes.
  appType: "mpa",
  plugins: [crawlProxy()],
  server: { port: 5173 },
  build: { outDir: "dist" },
});

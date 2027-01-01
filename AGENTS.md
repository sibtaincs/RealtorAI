# AGENTS.md

## Layout and entrypoints

- No root `package.json` and no `.sln`. `backend/` (.NET 9) and `frontend/` (Angular 22) are independent; run commands from inside each directory.
- Backend wiring is all in `backend/Program.cs` (DI, seeding, CORS, DB provider selection, `/` and `/api/health`). Controllers are thin; logic lives in `backend/Services/`.
- `backend/Data/DbSeeder.cs` runs on every startup, applies EF migrations from `backend/Data/Migrations`, and creates the admin and agent users plus seed listings.
- Frontend uses lazy standalone routes in `frontend/src/app/app.routes.ts`. All HTTP goes through `frontend/src/app/core/api.ts`; the JWT interceptor reads `localStorage['reai_token']`.
- `tests/RealEstateAI.Api.Tests/` is an xUnit integration project using `WebApplicationFactory<Program>`; `Program.cs` ends with `public partial class Program;` for that reason.

## Commands

- Backend: `cd backend && dotnet run` → `http://localhost:5000`. Build check: `dotnet build backend/RealEstateAI.Api.csproj`.
- New migration: `dotnet ef migrations add <Name> --project backend --startup-project backend --context AppDbContext --output-dir Data/Migrations` from repo root. **Rebuild after adding one** — EF generates the files after its build, so a stale DLL reports "No migrations were found in assembly".
- Frontend: `cd frontend && npm ci && npm start` → `http://localhost:4200`. Production check: `npm run build` (**not** plain `ng build` — the script also regenerates `_redirects`).
- Backend tests: `dotnet test tests/RealEstateAI.Api.Tests/RealEstateAI.Api.Tests.csproj` — boots the real API in-process and needs the local Postgres container running (`docker compose up -d db`); tests are read-only. Single class or test: `--filter "FullyQualifiedName~TrustTests"` / `--filter "FullyQualifiedName~TrustTests.MethodName"`.
- Frontend tests: `cd frontend && npm test` — `angular.json` has a `test` target using `@angular/build:unit-test` with the Vitest runner, `tsconfig.spec.json` and `src/test-providers.ts` (`provideHttpClientTesting()`); specs live beside their subjects as `*.spec.ts`. One file: `npx ng test --include src/app/core/api.spec.ts --watch=false`; by name: `npx ng test --filter "^AuthService" --watch=false`. Still finish with a browser smoke test of the affected page.
- Demo logins (seeded every startup): admin `admin@realestateai.pk` / `Admin@123`, agent `agent@realestateai.pk` / `Agent@123`.
- Ollama (local AI chat): `ollama list`; model `llama3.2` (pull: `ollama pull llama3.2`). Start server: `ollama serve` (restart with long/large timeout — background-shell timeout kills it, exit 143). Missing `llama-server` binary → serve fails → AI chat falls back local.

## Runtime quirks

- **PostgreSQL is the only provider**, local and hosted (Phase 4 M1.1). Local development runs the `db` service in `docker-compose.yml` (`docker compose up -d db`): database `RealEstateAI`, user `realestateai`, password `localdev`, port 5432. SQL Server and SQLite support was removed, including their packages — do not reintroduce a second provider, it was the source of the migration drift this replaced.
- `DbSeeder.MigrateAsync` applies migrations on every startup. A database created by the old `EnsureCreated` path has no `__EFMigrationsHistory`, so the seeder baselines it: it records every known migration as applied, patches the legacy `AspNetUsers` columns, then migrates. Do not remove that baseline branch until the hosted database is known to be migration-tracked.
- `Program.cs` requires `ConnectionStrings:DefaultConnection` and fails fast without it. It converts Render's `postgres://` URL and defaults the port to 5432 when absent — do not remove that fallback; it previously caused `Invalid port: -1` and a startup crash.
- AI chat backend calls Ollama OpenAI-compatible endpoint: `Ai:ApiKey: "ollama"`, `Ai:Ollama:Endpoint` `http://localhost:11434/v1/chat/completions`, model `llama3.2`. Flow: frontend ChatWidget -> frontend AiService -> backend AiController -> backend AiService -> WebSearchService. Blank `Ai:ApiKey` means deterministic local agent, no external calls; configured key falls back to local on failure.
- Local Ollama gotchas: `ollama serve` run via background shell gets killed by timeout (exit 143) — restart with long/large timeout. Missing `llama-server` binary causes Ollama error → API falls back to local deterministic agent. Restart backend after `appsettings.json` AI/Ollama change. OCR uses `tesseract.js` in browser, keep it in `allowedCommonJsDependencies` in `angular.json`.
- AI cost controls live in `Ai:Limits` (`Enabled` kill switch, `MonthlyTokenCeilingPerClient`, `MonthlyTokenCeilingGlobal`, `CostPerMillionTokensUsd`), overridable as `Ai__Limits__Enabled` etc. Set `Ai__Limits__Enabled=false` on Render to stop all model spend immediately; the app keeps answering from the local agent. Ceilings count tokens in the current UTC calendar month from `AiUsageRecords`; 0 disables a check. Ollama and some proxies omit `usage`, so those calls record as 0 tokens and do not consume a ceiling.
- Rate limit policies in `Program.cs`: `auth-login` 10/min, `ai` 20/min, `submit` 5/min, each partitioned per user or per IP. `app.UseRateLimiter()` must stay after `UseAuthentication()` or the partition key cannot see the user. The anonymous `POST /api/leads` also has a `website` honeypot field: filled means bot, and the API answers 200 without saving so the bot cannot tell.
- RAG config is `Ai:Embedding` (`Endpoint`, `Model`, `Dimensions`, `BatchSize`, `TimeoutSeconds`) and `Ai:Rag` (`Enabled`, `ReindexOnStartup`, `ChunkTokens`, `ChunkOverlapTokens`, `TopK`, `MaxContextTokens`, `MinScore`). Local default needs `ollama pull nomic-embed-text`; without it the embeddings endpoint 404s, the log says `Embeddings endpoint returned 404; using the local hashing embedder`, and the index is written with `EmbeddingModel = local-hash-v1`. That is not broken, but those chunks re-embed on every startup because the stored model no longer matches `Ai:Embedding:Model` — the reindex line then reads `~57` updated instead of `=57` unchanged. `EmbeddingService` gets its own typed `HttpClient` so a dead Ollama times out in `TimeoutSeconds`, not the 100-second default. `Ai__Rag__Enabled=false` turns retrieval off and chat falls back to the 24-listing context. `RetrievalService` caches the chunk table for 60 seconds, so a fresh reindex is not visible to chat for up to a minute.
- `Cors:AllowedOrigins` is a comma-separated string in config/env (not an array), read from `Cors__AllowedOrigins` in the environment.
- Uploads: the `Storage` config section (`Storage__Endpoint`, `Storage__Bucket`, `Storage__AccessKey`, `Storage__SecretKey`, `Storage__PublicBaseUrl`, optional `Storage__Prefix`) switches `IImageService` to `ObjectStorageImageService` against Cloudflare R2. All five must be set or it silently falls back to local disk at `backend/wwwroot/uploads`, which Render wipes on every redeploy. R2 needs `ForcePathStyle = true`, checksum mode `WHEN_REQUIRED` and `DisablePayloadSigning` -- do not remove those, R2 rejects the default AWS streaming signature. `DisablePayloadSigning` is gated on `StorageOptions.CanDisablePayloadSigning` because the SDK throws `AmazonClientException` if it is set over plain HTTP. `ObjectStorageImageService` must funnel every storage failure into `InvalidOperationException` (SDK v4 lets `HttpRequestException` through unwrapped), which `UploadsController` turns into a 503; miss one and the endpoint returns an unhandled 500. The bucket must allow public reads; `PublicBaseUrl` is baked into stored URLs, so changing it later breaks existing listings and needs another `UploadUrlBackfill`-style rewrite.

## Deployment

- `.github/workflows/ci.yml` runs backend build + the xUnit integration tests against a `postgres:16-alpine` service container on every push/PR, then builds the frontend, runs `npm test`, and uploads the site as the `frontend-site` artifact. Deploy jobs only run on `main`.
- CI needs repo secrets `RENDER_DEPLOY_HOOK`, `NETLIFY_AUTH_TOKEN`, `NETLIFY_SITE_ID`. Without them, CI passes and deploy steps warn + skip. The Netlify site is an agent-runner project, so if `netlify-cli deploy` cannot target it, upload the `frontend-site` artifact as a new version manually.
- Render must be created as a **Blueprint** from `render.yaml`, not via New → Web Service. Service `realestateai-api` → `https://realestateai-api-p1nb.onrender.com` (the plain subdomain is taken globally); health check `/api/health`.
- `netlify.toml` publishes `dist/real-estate-ai/browser` — Angular 22 nests output under `browser/`, not the parent folder.
- The live frontend is a public Netlify agent-runner site (`https://polite-paletas-4014d8.netlify.app`) deployed by ZIP upload, not connected to Git. That flow ignores `_redirects`, so `core/api.ts` uses the absolute Render origin in production. Any new frontend origin must be added to Render `Cors__AllowedOrigins` or API calls fail.
- Render free tier sleeps after ~15 minutes idle; the first request can take 30–60 seconds.

## Coding workflow

1. Check `git status` first; treat uncommitted work as the user's and don't overwrite it. Read the relevant service/controller or component before editing.
2. Keep backend logic in `backend/Services/` (controllers stay thin) and frontend HTTP in `frontend/src/app/core/` services; don't scatter fetch calls in components.
3. Verify in this order: `dotnet build backend/RealEstateAI.Api.csproj` → `dotnet test tests/RealEstateAI.Api.Tests/RealEstateAI.Api.Tests.csproj` → `cd frontend && npm run build` → `npm test` (both if frontend changed) → browser smoke test of the affected page/endpoint.
4. Schema/entity change: add an EF migration, rebuild, restart, and confirm `DbSeeder` still seeds. New frontend origin: add it to Render `Cors__AllowedOrigins`.
5. Commit with a scoped message and push `main`; CI gates deploys on green builds/tests. If deploy secrets are not configured, fall back to **Manual Deploy → Deploy latest commit** on Render and a rebuilt ZIP upload as a new Netlify version.
6. Never commit secrets; use environment variables and keep dev defaults only in `appsettings.json`.

## Feature backlog (benchmarked against leading portals)

**The executable plan is `docs/PLAN_PHASE4.md`** — milestones M1–M7 with sequencing, production blockers, the trust engine and the AI roadmap. Read it before starting any item below; this section is the short index.

Reference sites used for comparison: Zameen.com and Graana (Pakistan), Bayut and Property Finder (UAE), Zillow and Redfin (US), Rightmove (UK). Items are ordered by value per unit of work; each names the code it should reuse. Phase 3 (`docs/PLAN.md` M1–M6) is already shipped.

**P0 — fixes a real defect or a missing basic**

1. **Off-disk image storage.** Render has no persistent disk, so photos on live listings disappear on every redeploy. Replace the `IImageService` implementation (S3, Cloudflare R2, or Cloudinary); keep the interface so controllers do not change. Every portal above stores media off the app server.
2. **Listing views and contact analytics.** Nothing counts views, impressions or contact clicks today. Add a `ListingView` entity plus increments in `PropertiesController`, aggregate in the existing `DashboardService`, and surface "views / calls / WhatsApp clicks (7d)" per listing. This is Zameen's and Zillow's core seller hook, and it later feeds ranking.
3. **Phone OTP verification for agents and dealers.** Documents are verified but `ContactMobile` is not, so fake listings are cheap. Send the code through the existing `WhatsAppService` (no SMS gateway cost) and show a "verified dealer" chip next to the current `isTrusted` badge. Compare Bayut TruCheck and Zameen's verified-agency programme.

**P1 — differentiators**

4. **Semantic search over listings.** Current search and chat use `Contains` matching. Store an embedding per listing (Ollama `nomic-embed-text` locally, any OpenAI-compatible endpoint hosted), cosine-rank the query, and pass the top N into `AiService.ChatAsync` as context so "3 bed near a good school in DHA under 2 crore" works. No portal in Pakistan does this well; it is the clearest reason to pick this product.
5. **In-app buyer↔agent thread.** A lead is currently one message plus a `wa.me` link. Add `Conversation` / `Message` entities on top of `NotificationService` so the exchange stays on-platform, gives moderation a record, and makes the response-time metric in `DashboardService` real. Zillow, Rightmove and Property Finder all keep contact in-product.
6. **Computed locality price index and price history.** `AreaTrendContent` and `PriceIndexContent` are hand-entered editorial. Add a nightly job that snapshots median PKR/marla by city + locality + type into a `PriceSnapshot` table, then drive the Market page, the sell-price advisor and the fraud check from it. Compare Zameen's area trends and Redfin's market data.
7. **Saved-search digest delivery.** Alert delivery exists per match; add a daily or weekly digest of the top five matches with an unsubscribe link, honouring the `NotificationPreference` quiet hours already in the schema.
8. **Map-based plot collections.** `/map` and `/explore` plot finder exist, but agents cannot group plots and share them. Add a named collection of listings with a public share link — Zameen's agent "collections" feature, and the closest thing to a daily-use agent tool.

**P2 — monetization and depth**

9. **Featured-listing purchase and agent plans.** `IsFeatured` has no way to buy it. Add `Order` / `Subscription` entities and a Pakistani gateway (JazzCash, Easypaisa or Safepay). This is the step from demo to business and the largest scope on the list.
10. **Payment plans for plot files and instalments.** `InstallmentAvailable` is a bare bool. Model down payment, instalment count, amount and possession date; the `monthlyInstallment` helper in `frontend/src/app/core/tools.ts` already does the maths.
11. **Mortgage and affordability journey.** `tools.ts` has EMI and stamp duty; wire them into property detail as "what this costs per month" with bank rate presets, as Property Finder and Rightmove do.
12. **Rich media.** `VideoUrlsJson` and `FloorPlanUrlsJson` exist on `PropertyListing` but are only links. Add a gallery with video, floor-plan viewer and optional 360 embed.

When picking up any item: read the service it names first, keep logic in `backend/Services/` and HTTP in `frontend/src/app/core/`, and follow the verification order in **Coding workflow** above.

## UI conventions

- `frontend/src/styles.scss` holds the whole design system: CSS custom properties for colour, radius, elevation, layout and type, plus the shared `.wrap`, `.panel`, `.field`, `.btn-*`, `.auto-grid` and `.table-scroll` classes. Page and component stylesheets must consume those tokens — never hard-code a brand hex, because a theme change then has to be chased through 40 files (it was, once).
- Theme is "Kashi": cobalt `--primary` with turquoise `--accent`, cool-paper background, gold `--gold` reserved for trust signals (verified, featured) so a gold badge always means something was checked.
- Headings use Archivo (`--font-head`), body text Inter (`--font-body`); both load from Google Fonts in `src/index.html`.
- Responsive rules: the content column is `--content-max` (1280px) with a fluid `--gutter`; primary navigation collapses into the hamburger menu at ≤1024px because the link set is long; card collections use `repeat(auto-fill, minmax(...))` rather than fixed column counts; interactive targets are at least `--control-h` (44px); inputs are 16px on small screens so iOS Safari does not zoom; `prefers-reduced-motion` is honoured globally.
- Check any UI change at 390px, 768px and 1440px before calling it done.

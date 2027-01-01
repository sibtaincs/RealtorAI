# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

`AGENTS.md` in this directory holds the runtime quirks, deployment details, and coding workflow for this repo and is still authoritative for those; this file covers commands and the big-picture architecture. Where the two disagree, the commands and facts below were verified against the current tree.

## Repository shape

Two independent apps, no root `package.json` and no `.sln`:

- `backend/` — ASP.NET Core 9 Web API (`RealEstateAI.Api`), serves `http://localhost:5000`.
- `frontend/` — Angular 22 standalone SPA, serves `http://localhost:4200`.
- `tests/RealEstateAI.Api.Tests/` — xUnit integration tests that boot the real API in-process.
- `docs/` — guides and the Phase 3 roadmap (`docs/PLAN.md`).

Run every command from inside the relevant directory, or pass the project path explicitly as shown below.

## Commands

```bash
# Backend
cd backend && dotnet run                                   # API on :5000
dotnet build backend/RealEstateAI.Api.csproj               # build check

# Backend tests (needs the local Postgres container: docker compose up -d db; tests are read-only)
dotnet test tests/RealEstateAI.Api.Tests/RealEstateAI.Api.Tests.csproj
dotnet test tests/RealEstateAI.Api.Tests/RealEstateAI.Api.Tests.csproj \
  --filter "FullyQualifiedName~TrustTests"                 # one class
dotnet test tests/RealEstateAI.Api.Tests/RealEstateAI.Api.Tests.csproj \
  --filter "FullyQualifiedName~TrustTests.MethodName"      # one test

# EF migration (from repo root), then rebuild — EF writes the files after its
# build, so a stale DLL reports "No migrations were found in assembly"
dotnet ef migrations add <Name> --project backend --startup-project backend \
  --context AppDbContext --output-dir Data/Migrations

# Frontend
cd frontend && npm ci && npm start                         # dev server on :4200
npm run build                                              # NOT plain `ng build` —
                                                           # the script also regenerates _redirects
npm test                                                   # Vitest via @angular/build:unit-test
npx ng test --include src/app/core/api.spec.ts --watch=false   # one spec file
npx ng test --filter "^AuthService" --watch=false               # by suite/test name
```

Demo logins seeded on every startup: `admin@realestateai.pk` / `Admin@123` (Admin) and `agent@realestateai.pk` / `Agent@123` (Agent).

Verification order for a change: backend build → backend tests → `npm run build` (if the frontend changed) → `npm test` → browser smoke test of the affected page. `.opencode/commands/verify.md` encodes the first three.

## Backend architecture

- **All wiring lives in `backend/Program.cs`**: DB provider selection, Identity + JWT, the full DI service list, rate limiting (the `auth-login`, `ai` and `submit` policies), CORS, the `AlertWorker` hosted service, startup seeding, and the `/` and `/api/health` endpoints. `Program.cs` ends with `public partial class Program;` purely so `WebApplicationFactory<Program>` works in the tests — do not remove it.
- **PostgreSQL is the only provider**, local and hosted. Local development runs the `db` service in `docker-compose.yml` (`docker compose up -d db`): database `RealEstateAI`, user `realestateai`, password `localdev`, port 5432. `Program.cs` requires `ConnectionStrings:DefaultConnection` and fails fast without it; SQL Server and SQLite support and their packages were removed, so do not reintroduce a second provider. `Program.cs` still converts Render's `postgres://` URL and defaults the port to 5432 when the URL omits it; removing that fallback previously caused `Invalid port: -1` and a startup crash.
- **Controllers are thin** (~21 of them in `backend/Controllers/`); all logic sits in `backend/Services/`, each behind an interface registered in `Program.cs`. When adding behaviour, extend or add a service rather than growing a controller.
- **`backend/Data/DbSeeder.cs` runs on every startup** and applies the EF migrations in `backend/Data/Migrations` with `MigrateAsync()`. A database created by the old `EnsureCreated` path has no `__EFMigrationsHistory`, so the seeder baselines it first: it records every known migration as applied, patches the legacy `AspNetUsers` columns, then migrates. Any schema change must still leave the seeder working.
- **AI spend is capped in three places (M1.5).** The `ai` rate-limit policy (20/min) and `submit` policy (5/min) partition by user id when authenticated and by client IP otherwise -- never by a constant key, which would let one abuser lock out everyone. `AiBudgetService` then enforces `Ai:Limits`: the `Enabled` kill switch, a per-caller and a global monthly token ceiling (UTC calendar month, 0 disables that check), and it writes an `AiUsageRecord` per model call with an estimated cost. Every check and record hangs off the single call site `AiService.CallModelAsync`, so a new AI endpoint inherits them; failed calls are recorded too, or a timeout storm leaves no trace. Exceeding a ceiling is not an error: the caller silently drops to the local rule-based agent.
- **RAG is three files and degrades like everything else AI (M5.1).** `RagIndexer` rebuilds `RagChunks` from Active listings and all content items on startup (`RagIndexWorker`); chunk identity is the unique `(SourceKind, SourceId, ChunkIndex)`, and an unchanged `ContentHash` plus an unchanged `EmbeddingModel` means the stored vector is reused, so a restart makes no embedding calls. `EmbeddingService` calls an OpenAI-compatible `/v1/embeddings` and falls back to a deterministic hashing embedder stamped `local-hash-v1`; provider and local vectors must never be scored against each other, which is why every chunk stores the model that made it. `RetrievalService` caches the table for 60s and scores `0.75 * cosine + 0.25 * lexical` in C# — no pgvector, the corpus is hundreds of chunks — and returns numbered passages that `AiService.ChatAsync` puts in the prompt for `[1]`-style citations. Any failure returns `RagContext.Empty` and chat answers exactly as it did before RAG. Embedding calls go through `AiBudgetService`, so they share the M1.5 ceilings.
- **AI is optional and degrades locally.** `backend/Services/AiService.cs` (the largest service) exposes chat, lead scoring, description generation, price estimation, listing generation, sell-price advice, quality scoring, and WhatsApp replies. With `Ai:ApiKey` blank it uses a built-in rule-based agent and makes no external calls; with a key it calls an OpenAI-compatible endpoint and falls back to the local agent on failure. Local default is Ollama (`Ai:ApiKey: "ollama"`, endpoint `http://localhost:11434/v1/chat/completions`, model `llama3.2`). Request flow: frontend `ChatWidget` → `AiService` (frontend) → `AiController` → `AiService` (backend) → `WebSearchService`. Restart the backend after changing AI settings in `appsettings.json`.
- **Editorial content is polymorphic by design.** `ContentItem` stores `Kind` + `PayloadJson`; `ContentPayloadValidator` maps each kind string (`project`, `agency`, `society`, `land-record`, `article`, `area-guide`, `area-trend`, `price-index`) to a DTO type and validates the JSON against it. Adding a content kind means adding the DTO, the switch entry, and the typed projection — not a new controller.
- **Trust/verification is derived, not stored as a flag.** `TrustService` and `DocumentService` compute `verifiedDocuments` / `totalDocuments` / `isTrusted` (≥60% verified, minimum 3) onto property responses; document OCR happens in the browser with `tesseract.js` and the backend only verifies matching checklist items.
- `backend/Middleware/RequestObservability.cs` adds correlation IDs and feeds the metrics snapshot returned by `/api/health`.
- **Uploads go to object storage when configured.** `Program.cs` binds the `Storage` section to `StorageOptions` and registers `ObjectStorageImageService` (S3-compatible, Cloudflare R2 on Render) only when endpoint, bucket, both keys and `PublicBaseUrl` are all set; otherwise it falls back to the local-disk `ImageService`, whose `backend/wwwroot/uploads` files do not survive a Render deploy. Validation is shared via `UploadRules`, and `UploadUrlBackfill` rewrites legacy `/uploads/...` values to absolute bucket URLs on startup. Stored URLs are absolute, which `assetUrl()` and `AiService` already pass through.

## Frontend architecture

- Standalone components with **lazy routes in `frontend/src/app/app.routes.ts`** — one `loadComponent` per page, guarded by `authGuard` or `adminGuard` from `core/auth.guard.ts`. Providers are in `app.config.ts`.
- **All HTTP goes through `frontend/src/app/core/`**: `api.ts` resolves the API base (localhost detection → `http://localhost:5000/api`, otherwise the hard-coded Render origin, because the Netlify ZIP-upload flow ignores `_redirects`) and `assetUrl()` resolves upload paths; one feature service per domain (`property.service.ts`, `lead.service.ts`, `ai.service.ts`, …). Do not scatter `fetch`/`HttpClient` calls into components.
- Two interceptors: `auth.interceptor.ts` attaches the JWT from `localStorage['reai_token']`; `retry.interceptor.ts` retries GETs twice.
- **The app is English-only.** `core/i18n.service.ts` + `i18n.en.ts` are the whole i18n layer (the `lang` signal is typed `'en'`), voice search uses `en-PK`, and backend copy, AI prompts, fallback text and keyword matching are English. Earlier versions shipped Roman Urdu throughout — do not reintroduce it, in UI copy, AI output, or input keyword lists.
- Shared UI lives in `frontend/src/app/shared/` (`property-card`, `chat-widget`, `document-checklist`); each component is a `.ts`/`.html`/`.scss` trio next to its siblings in `pages/`.
- `tesseract.js` must stay in `allowedCommonJsDependencies` in `angular.json`.

## Testing notes

- Backend tests share one in-process API via `ApiFixture`/`ApiCollection` (xUnit collection `"API"`) and run against the same local `RealEstateAI` database, so they are read-only by convention — keep new tests that way or they will corrupt the dev data.
- The frontend does have a test suite: `angular.json` defines a `test` target using `@angular/build:unit-test` with the Vitest runner, `tsconfig.spec.json`, and `src/test-providers.ts` (which supplies `provideHttpClientTesting()`). Specs sit beside their subjects as `*.spec.ts`. CI runs `npm test` for the frontend.

## CI/CD

`.github/workflows/ci.yml`: backend build + tests against a `postgres:16-alpine` service container, frontend `npm ci && npm run build && npm test` with `dist/real-estate-ai/browser` uploaded as the `frontend-site` artifact. Deploy jobs run only on pushes to `main` and warn-and-skip when `RENDER_DEPLOY_HOOK` / `NETLIFY_AUTH_TOKEN` / `NETLIFY_SITE_ID` are absent. Render must be created as a **Blueprint** from `render.yaml`; the live API is `https://realestateai-api-p1nb.onrender.com` with health check `/api/health`, and free-tier instances sleep after ~15 minutes idle. Any new frontend origin must be added to Render's `Cors__AllowedOrigins` (a comma-separated string, not an array) or API calls fail CORS.

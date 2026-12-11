# AGENTS.md

## Layout and entrypoints

- No root `package.json` and no `.sln`. `backend/` (.NET 9) and `frontend/` (Angular 22) are independent; run commands from inside each directory.
- Backend wiring is all in `backend/Program.cs` (DI, seeding, CORS, DB provider selection, `/` and `/api/health`). Controllers are thin; logic lives in `backend/Services/`.
- `backend/Data/DbSeeder.cs` runs on every startup and creates the admin and agent users plus seed listings. Local SQL Server schema is versioned by EF migrations in `backend/Data/Migrations`.
- Frontend uses lazy standalone routes in `frontend/src/app/app.routes.ts`. All HTTP goes through `frontend/src/app/core/api.ts`; the JWT interceptor reads `localStorage['reai_token']`.
- `tests/RealEstateAI.Api.Tests/` is an xUnit integration project using `WebApplicationFactory<Program>`; `Program.cs` ends with `public partial class Program;` for that reason.

## Commands

- Backend: `cd backend && dotnet run` → `http://localhost:5000`. Build check: `dotnet build backend/RealEstateAI.Api.csproj`.
- New migration: `dotnet ef migrations add <Name> --project backend --startup-project backend --context AppDbContext --output-dir Data/Migrations` from repo root. **Rebuild after adding one** — EF generates the files after its build, so a stale DLL reports "No migrations were found in assembly".
- Frontend: `cd frontend && npm ci && npm start` → `http://localhost:4200`. Production check: `npm run build` (**not** plain `ng build` — the script also regenerates `_redirects`).
- Backend tests: `dotnet test tests/RealEstateAI.Api.Tests/RealEstateAI.Api.Tests.csproj` — boots the real API in-process and needs SQLEXPRESS running; tests are read-only. Single class or test: `--filter "FullyQualifiedName~TrustTests"` / `--filter "FullyQualifiedName~TrustTests.MethodName"`.
- Frontend tests: `cd frontend && npm test` — `angular.json` has a `test` target using `@angular/build:unit-test` with the Vitest runner, `tsconfig.spec.json` and `src/test-providers.ts` (`provideHttpClientTesting()`); specs live beside their subjects as `*.spec.ts`. One file: `npx ng test --include src/app/core/api.spec.ts --watch=false`; by name: `npx ng test --filter "^AuthService" --watch=false`. Still finish with a browser smoke test of the affected page.
- Demo logins (seeded every startup): admin `admin@realestateai.pk` / `Admin@123`, agent `agent@realestateai.pk` / `Agent@123`.
- Ollama (local AI chat): `ollama list`; model `llama3.2` (pull: `ollama pull llama3.2`). Start server: `ollama serve` (restart with long/large timeout — background-shell timeout kills it, exit 143). Missing `llama-server` binary → serve fails → AI chat falls back local.

## Runtime quirks

- Local DB is SQL Server Express at `localhost\SQLEXPRESS` (Windows auth), database `RealEstateAI`; SQLite is only a fallback connection-string option.
- SQL Server uses `Database.MigrateAsync()` in `DbSeeder`; hosted PostgreSQL still uses `EnsureCreated` (fresh DB per deploy). Migrations are generated for SQL Server — do not apply them to Postgres.
- `Program.cs` picks the provider by connection string: `Host=` → Npgsql, `Server=` → SQL Server, otherwise SQLite. It converts Render's `postgres://` URL and defaults the port to 5432 when absent — do not remove that fallback; it previously caused `Invalid port: -1` and a startup crash.
- AI chat backend calls Ollama OpenAI-compatible endpoint: `Ai:ApiKey: "ollama"`, `Ai:Ollama:Endpoint` `http://localhost:11434/v1/chat/completions`, model `llama3.2`. Flow: frontend ChatWidget -> frontend AiService -> backend AiController -> backend AiService -> WebSearchService. Blank `Ai:ApiKey` means deterministic local agent, no external calls; configured key falls back to local on failure.
- Local Ollama gotchas: `ollama serve` run via background shell gets killed by timeout (exit 143) — restart with long/large timeout. Missing `llama-server` binary causes Ollama error → API falls back to local deterministic agent. Restart backend after `appsettings.json` AI/Ollama change. OCR uses `tesseract.js` in browser, keep it in `allowedCommonJsDependencies` in `angular.json`.
- `Cors:AllowedOrigins` is a comma-separated string in config/env (not an array), read from `Cors__AllowedOrigins` in the environment.
- Uploads go to `backend/wwwroot/uploads` and are ephemeral on Render (no persistent disk).

## Deployment

- `.github/workflows/ci.yml` runs backend build + the xUnit integration tests against a SQL Server 2022 service container on every push/PR, then builds the frontend, runs `npm test`, and uploads the site as the `frontend-site` artifact. Deploy jobs only run on `main`.
- CI needs repo secrets `RENDER_DEPLOY_HOOK`, `NETLIFY_AUTH_TOKEN`, `NETLIFY_SITE_ID` (optional `CI_SA_PASSWORD`). Without them, CI passes and deploy steps warn + skip. The Netlify site is an agent-runner project, so if `netlify-cli deploy` cannot target it, upload the `frontend-site` artifact as a new version manually.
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

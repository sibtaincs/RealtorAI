# Phase 4 Roadmap — Trust, Production Hardening and AI

Last updated: 2026-12-31
Status: Draft for execution. Milestones are ordered; inside a milestone, items are ordered too.

## 1. Where the product stands

Shipped: MVP (listings, search, AI chat, price estimator, leads, auth, map), Phase 1 (listing copilot, sell-price advisor, quality score, lead scoring, AI WhatsApp replies), Phase 2 (browser OCR document scan, verified badges, duplicate/fraud check, market check, voice search), Phase 3 per `docs/PLAN.md` (agent dashboard, alert delivery channels, map discovery, reviews and moderation, PWA/SEO basics, observability middleware, frontend Vitest suite).

What that adds up to: a feature-complete demo. It is not yet a product a stranger would trust with a 2-crore decision, and Google cannot see it.

## 2. Strategy

We cannot beat Zameen.com on inventory or domain authority, and we should not try. Their supply is larger and their SEO is a decade old. The wedge is **verified supply and work done on the user's behalf**:

> Every listing here is real, de-duplicated, priced against a model, with its papers and its housing-society approval checked.

Every milestone below either removes a reason not to trust the site, or removes a reason the site is invisible. Features that do neither wait.

Three constraints that shape the whole phase:

- **Supply comes from dealers.** Dealer-side tooling (free CRM, autonomous first response, collections) is the acquisition channel for listings; buyer features are worthless without supply.
- **Trust is the differentiator, so trust claims must be defensible.** A badge that can be gamed is worse than no badge. Every automated verdict needs a reason string and an audit trail.
- **AI spend is a real cost.** Every AI feature needs a per-user quota, a cached path, and a deterministic fallback — the pattern `AiService` already uses when `Ai:ApiKey` is blank.

## 3. M1 — Production blockers (P0)

Nothing in M2 onward matters until these land. These are defects, not features.

### M1.1 Postgres migration path — DONE (2026-12-12)
Shipped in `188adf2`: Postgres is the only provider locally, in CI and on Render; the 17 SQL Server migrations are squashed into one `InitialCreate`; `DbSeeder` baselines a pre-migration database then calls `MigrateAsync()`. Verified against the live Render database on deploy.

<details><summary>Original item</summary>

Hosted Postgres currently runs `EnsureCreatedAsync()` in `backend/Data/DbSeeder.cs`, so every schema change on live means dropping the database. Local SQL Server migrations in `backend/Data/Migrations` cannot be applied to Postgres.
- Decide the provider story: either a second migrations assembly per provider, or standardise on Postgres for local development too (preferred — it removes a whole class of divergence).
- Replace `EnsureCreated` with `MigrateAsync()` on both providers.
- Verify: migrate a seeded database forward and back, confirm `DbSeeder` still seeds, confirm no data loss.

</details>

### M1.2 Off-disk image storage — IN PROGRESS (2026-12-12)
Code landed: `ObjectStorageImageService` (AWSSDK.S3 against Cloudflare R2), `UploadRules` shared validation, `UploadUrlBackfill` for legacy `/uploads/` values, `Storage` config section, `render.yaml` env vars. **Not yet live** — the R2 bucket, API token and the five `Storage__*` values on Render are still outstanding, and until they are set production keeps using ephemeral local disk. A CDN/custom domain and image resizing are not done.

<details><summary>Original item</summary>

`backend/wwwroot/uploads` has no persistent disk on Render; photos vanish on redeploy.
- New `IImageService` implementation against S3, Cloudflare R2 or Cloudinary. Keep the interface so controllers and `UploadsController` do not change.
- Serve through a CDN URL; store the key, not a local path. Add a one-off migration for existing `imageUrls` values.

</details>

### M1.3 Server-side rendering and real sitemaps
The app is client-rendered, so a crawler sees an empty shell. This is the main reason a new portal stays invisible.
- Enable Angular SSR (or prerender for listing and area-guide routes), with per-listing title, description, canonical, Open Graph and `Product`/`Residence` JSON-LD from `SeoService`.
- Generate `sitemap.xml` from the database (listings, agents, projects, area guides), not the static file in `frontend/public`.
- Verify with a crawl of the rendered HTML, not the browser DOM.

### M1.4 Always-on hosting and backups
- Move the API off the free Render tier: a 15-minute cold start is fatal for crawling and first impressions.
- Automated Postgres backups with a documented, tested restore. Record the restore drill in this file when done.

### M1.5 Abuse and cost controls — DONE (2026-12-14)
Rate limit policies `ai` (20/min) and `submit` (5/min) partitioned per user or IP, and `auth-login` fixed from a constant partition key to the same scheme. `AiBudgetService` adds a kill switch (`Ai:Limits:Enabled`), per-caller and global monthly token ceilings, and per-call cost logging in the new `AiUsageRecords` table, all hung off `AiService.CallModelAsync`. Honeypot `website` field on the anonymous lead POST. **CAPTCHA was not added** — the honeypot plus the 5/min limit was judged enough for now; revisit if spam gets through. Inquiry/review/report submissions are rate limited but only the lead form has a honeypot.

<details><summary>Original item</summary>

- Rate limiting currently covers only the `auth-login` policy in `backend/Program.cs`. Add per-user and per-IP policies for every AI endpoint, plus a monthly token ceiling per user and a global kill switch.
- CAPTCHA or honeypot plus rate limit on lead, inquiry, review and report submission.
- Log AI cost per request so the ceiling is enforceable.

</details>

### M1.6 Auth hardening
- Remove the development `Jwt:Key` default from `appsettings.json` and fail fast when the key is absent.
- Refresh tokens with revocation; Identity lockout settings; email verification before a listing can be posted.

### M1.7 Observability and alerting
- Error tracking (Sentry or Application Insights) on both backend and frontend.
- Ship structured logs with the correlation id `RequestObservabilityMiddleware` already sets; define SLOs (API p95 latency, 5xx rate, alert-worker lag) and alert on them.

### M1.8 Supply-chain and dependency hygiene
- Dependabot, `dotnet list package --vulnerable` and `npm audit` as CI gates.

## 4. M2 — Trust engine (P0, the differentiator)

### M2.1 Duplicate detection and image forensics
The top complaint about existing portals: the same house posted by eight dealers, often with stolen photos.
- Embed every uploaded photo (CLIP-class model), store vectors, cluster near-duplicates.
- Collapse a cluster into one canonical property with multiple dealer contacts, ranked by response time and verification — do not delete the duplicates, link them.
- Flag photos reused across cities or lifted from other listings, and stock imagery.
- Extends the existing text-and-price duplicate check rather than replacing it.

### M2.2 Housing-society and NOC approval register
Where Pakistani buyers actually lose money: unapproved or litigated schemes.
- Maintain an approval register sourced from LDA, CDA, RDA, SBCA and equivalent authorities: scheme name, authority, status, reference, as-of date.
- Fuzzy-match messy locality text in listings against the register; warn clearly on unapproved, litigated or unknown status, with the authority reference shown.
- Mostly data engineering; the AI part is name matching. Status must be sourced and dated — never inferred.

### M2.3 Document field extraction and cross-check
Browser OCR already reads Registry/Fard/CNIC/NOC images via `tesseract.js`.
- Extract fields (khasra or plot number, area, owner name, mutation date) and cross-check against the listing's own claims.
- Surface mismatches plainly: "papers say 4.8 marla, listing says 5 marla", "mutation dated 2019, listing claims fresh transfer".
- Feed results into `TrustService` so `isTrusted` reflects field agreement, not just document count.

### M2.4 Photo quality gate
Auto-reject blurry, watermarked, duplicated or irrelevant images at upload, with a specific reason shown to the uploader.

### M2.5 Fraud-ring detection
Graph over phone numbers, dealer accounts and photo clusters; flag rings posting the same property across accounts. Admin review queue, never an automatic ban.

## 5. M3 — Price intelligence (P1)

### M3.1 Trained price model
Replace the comparables average in `AiService.EstimatePriceAsync` with a gradient-boosted model over locality, type, area, bedrooms, age, amenities and time, returning a point estimate, a confidence interval and the comparables used.
- Ship the deterministic comparables path as the fallback when the model is unavailable.
- State the verdict plainly on the listing: "asking price is 18% above model for this locality".

### M3.2 Days-to-sell estimate
Train on listing lifetime (`CreatedAt` to sold/closed) to replace the heuristic in the sell-in-X-days advisor.

### M3.3 Locality price index and history
`AreaTrendContent` and `PriceIndexContent` are hand-entered editorial today. Add a nightly job writing `PriceSnapshot` rows (median PKR per marla by city, locality and type), then drive the Market page, the advisor and the fraud check from computed data.

## 6. M4 — Engagement and retention (P1)

### M4.1 Listing analytics for sellers
No view, impression or contact-click counter exists. Add a `ListingView` entity, increment in `PropertiesController`, aggregate in `DashboardService`, and show views, calls and WhatsApp clicks over 7 and 30 days per listing. This is the seller's reason to come back, and it later feeds ranking.

### M4.2 In-app buyer↔agent thread
A lead is one message plus a `wa.me` link. Add `Conversation` and `Message` on top of `NotificationService` so exchanges stay on-platform, moderation has a record, and the response-time metric becomes real and publishable.

### M4.3 Standing-brief buyer agent
The user writes a brief once in plain language. The agent watches new supply, scores each match against the brief with reasons, says what is wrong with each one, and sends a digest. Built on the existing `SavedSearch` and `AlertWorker` plumbing plus M5.1 embeddings.

### M4.4 Digest delivery and web push
Daily or weekly digest of the top five matches honouring the `NotificationPreference` quiet hours already in the schema, with one-click unsubscribe. Add web push to the existing PWA.

### M4.5 Listing freshness
Expiry and refresh cycle, a public "last updated" on every listing, and a response-time badge on agent profiles. Stale inventory is the other big complaint about incumbents.

## 7. M5 — Discovery (P1)

### M5.1 Semantic search — DONE for chat (2026-12-31)
`RagIndexer` chunks every Active listing and every content item into `RagChunks` and embeds them through `EmbeddingService` (Ollama `nomic-embed-text` by default, any OpenAI-compatible endpoint hosted, deterministic local hashing embedder when there is no key or the endpoint is down). `RetrievalService` scores `0.75 * cosine + 0.25 * lexical overlap` over an in-memory snapshot of the table and feeds the top passages into `AiService.ChatAsync`. Embedding spend goes through the same `AiBudgetService` ceilings as chat (M1.5), and a re-index re-embeds only chunks whose text or embedder changed, so a restart normally costs nothing. **Property search itself still uses SQL `Contains`** — only chat is semantic; wiring retrieval into `/api/properties` search is the remaining half and belongs with M5.2.

<details><summary>Original item</summary>

Search and chat use SQL `Contains` matching. Store a listing embedding (Ollama `nomic-embed-text` locally, any OpenAI-compatible endpoint hosted), rank by cosine similarity, and pass the top N into `AiService.ChatAsync` as context so "3 bed near a good school in DHA under 2 crore" works.

</details>

### M5.2 Scalable search backend
Postgres full-text plus trigram, or Meilisearch/Typesense, with caching for hot queries. `Contains` over the table will not survive real inventory.

### M5.3 Visual search
"Find homes that look like this" from an uploaded photo, reusing the M2.1 image embeddings.

### M5.4 Neighbourhood answers grounded in data — PARTIAL (2026-12-31)
The retrieval half is in place: area guides, area trends and price indices are indexed as content items, `ChatAsync` hands the model numbered passages and instructs it to cite them as `[1]`/`[2]` and to make no neighbourhood claim a passage does not support, and `AppendSources` lists back only the passages the answer actually cited. **Open data is not ingested** — schools, water availability, load-shedding, flood exposure and commute times are still not in the corpus, so grounding is only as good as the editorial area guides. Citation is also instructed, not enforced: nothing rejects an answer that makes an uncited claim.

<details><summary>Original item</summary>

RAG over area guides plus open data (schools, water availability, load-shedding, flood exposure, commute times) with citations. Answers must cite; no unsourced neighbourhood claims.

</details>

### M5.5 Map-based plot collections
Agents group plots into a named collection with a public share link — the closest thing to a daily-use agent tool, and a direct answer to Zameen's agent collections.

## 8. M6 — Dealer growth and monetization (P2)

### M6.1 Phone OTP and dealer KYC
`ContactMobile` is unverified, so fake listings are cheap. Send the code through the existing `WhatsAppService` (no SMS gateway cost), store KYC records for dealers, and show a verified-dealer chip beside `isTrusted`.

### M6.2 Dealer CRM and autonomous first response
Extend lead scoring and AI replies in `LeadService` and `AiService` into a first-response agent with explicit human handoff. Free CRM is how we win supply.

### M6.3 Featured listings and agent plans
`IsFeatured` has no purchase path. Add `Order` and `Subscription` entities and a Pakistani gateway (JazzCash, Easypaisa or Safepay). Gateway holds card data; we never touch it.

### M6.4 Payment plans for plot files
`InstallmentAvailable` is a bare bool. Model down payment, instalment count, amount and possession date; `monthlyInstallment` in `frontend/src/app/core/tools.ts` already does the arithmetic.

### M6.5 Mortgage and affordability journey
Wire the existing EMI and stamp-duty helpers into property detail as "what this costs per month", with bank rate presets.

### M6.6 Rich media
`VideoUrlsJson` and `FloorPlanUrlsJson` exist but are only links. Gallery with video, floor-plan viewer and optional 360 embed.

## 9. M7 — Voice and advisory AI (P2)

### M7.1 Voice agent on a phone call
Many dealers and sellers will not type. An Urdu and English voice agent that takes a listing or a buyer brief over a call is a genuine moat in this market. Telephony plus STT/TTS; start with inbound listing intake.

### M7.2 Negotiation and offer coach
Given a listing plus comparables, produce an offer range, the leverage points (days on market, unverified papers, price drops) and a ready WhatsApp script.

## 10. Cross-cutting work

- **Testing.** 29 read-only integration tests, no service unit tests. Add unit coverage for the money logic first: `TrustService`, `AiService` scoring paths, `LeadService` lead scoring, and the M3.1 price model. Add Playwright smoke tests for post-listing, search and lead submission.
- **Accessibility.** Keyboard-complete flows, visible focus, contrast audit, screen-reader pass on search and property detail.
- **Legal and privacy.** Privacy data export and delete, consent records, listing-accuracy disclaimer, takedown flow, dealer KYC retention policy. Admin actions already write to `AuditLog` — extend coverage and expose a review view.
- **AI governance.** Every automated verdict (trust, price, fraud, approval status) stores its inputs, model version and reason strings, and is explainable to the user and reversible by an admin.
- **UI.** Follow the token system and responsive rules in the **UI conventions** section of `AGENTS.md`; check 390px, 768px and 1440px before calling any UI change done.

## 11. Sequencing

1. **Weeks 1–3:** M1.1, M1.2, M1.5, M1.6, M1.7 — stop the data-loss and cost-abuse risks.
2. **Weeks 3–5:** M1.3, M1.4 — become visible and stay awake.
3. **Weeks 5–10:** M2.1, M2.2, M2.3 — the trust engine, in that order; this is the launch story.
4. **Weeks 10–13:** M3.1, M3.3, M4.1 — priced against a model, with analytics that bring sellers back.
5. **Weeks 13–16:** M5.1, M5.2, M4.3 — discovery and the standing-brief agent.
6. **Then:** M6 for supply and revenue, M7 once the above is stable.

Items not in a numbered step above are opportunistic: pick them up when adjacent code is already open.

## 12. Definition of done (every item)

- Backend logic in `backend/Services/`, controllers thin; frontend HTTP in `frontend/src/app/core/`.
- Schema change means an EF migration that runs on both providers, plus a confirmed `DbSeeder` run.
- Verified in this order: `dotnet build backend/RealEstateAI.Api.csproj` → `dotnet test tests/RealEstateAI.Api.Tests/RealEstateAI.Api.Tests.csproj` → `cd frontend && npm run build` → `npm test` → browser check of the affected page at three widths.
- New tests for the behaviour added, not just a green existing suite.
- Any AI path has a deterministic fallback, a per-user quota and a cached route.
- Any user-facing verdict shows its reasons and its as-of date.

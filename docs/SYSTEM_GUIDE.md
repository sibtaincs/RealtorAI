# RealEstateAI — System Guide (Frontend + Backend)

## Stack
- Frontend: Angular 22 SPA, `frontend/src`, HTTP via `core/api.ts`.
- Backend: ASP.NET Core 9 (.NET), controllers thin, logic in `backend/Services/`.
- DB: EF Core, PostgreSQL/Npgsql or SQL Server/SQLite by connection string.
- AI: backend AiService → Ollama/OpenAI-compatible; WebSearchService fallback.

## Flow
Frontend ChatWidget → frontend AiService → backend AiController → AiService → DB context + Ollama/WebSearch → reply.

## Deploy
Render (API + Postgres) + Netlify (frontend). CI: backend build/tests, frontend build, Netlify deploy, Render hook.

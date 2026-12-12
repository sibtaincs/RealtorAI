# RealEstateAI — Developer Guide

## Commands
- Backend build: `dotnet build backend/RealEstateAI.Api.csproj`
- Backend run: `cd backend && dotnet run` → `http://localhost:5000`
- Backend tests: `dotnet test tests/RealEstateAI.Api.Tests/RealEstateAI.Api.Tests.csproj`
- Frontend build: `cd frontend && npm run build`
- Frontend run: `cd frontend && npm start` → `http://localhost:4200`

## AI
- Ollama: `ollama serve`, `ollama pull llama3.2`.
- Backend env: `Ai:ApiKey` (blank = local deterministic), `Ai:Endpoint`, `Ai:Model`.
- Restart backend after AI/Ollama config change.

## DB
- Local SQL Server: EF migrations (`dotnet ef migrations add ...`).
- Hosted Postgres: EnsureCreated + idempotent user-column DDL.

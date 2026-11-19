# CarInterior.pk ASP.NET backend

See `BACKEND-SPEC.md` for phases. Solution file: `CarInterior.slnx` (.NET 10). Marketplace behaviour reference: `BUGS-ARCHIVE-GAS.md`.

## Local development (BE-P1)

1. PostgreSQL 17+ on `127.0.0.1` (or set `ConnectionStrings__Default`).
2. Set user env `CARINTERIOR_TEST_PG`, then `.\scripts\verify-backend.ps1` (or `dotnet test` with `CARINTERIOR_REQUIRE_DB=1`)
3. Apply schema + import catalog: `.\scripts\import-catalog.ps1`
4. Run API: `dotnet run --project src/CarInterior.Api`

Health: `GET /health` and `GET /api/v1/health` (minimal JSON when DB is up).

Windows Service hosting is enabled (`UseWindowsService()`); install with `sc create` in the BE-P6 runbook.
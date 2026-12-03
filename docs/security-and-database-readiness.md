# Security and database readiness (post–25-phase hardening)

## Vulnerable package investigation

Command: `dotnet list src/Aran.Api/Aran.Api.csproj package --vulnerable --include-transitive`

| Package | Resolved (before) | Severity | Advisories |
|---------|-------------------|----------|------------|
| `System.Security.Cryptography.Pkcs` | 9.0.0 | High + Moderate | [GHSA-846f-f764-76mx](https://github.com/advisories/GHSA-846f-f764-76mx), [GHSA-2fmv-rv2c-59x7](https://github.com/advisories/GHSA-2fmv-rv2c-59x7) |

**Dependency chain:**  
`Microsoft.EntityFrameworkCore.Design` 10.0.0 → `Microsoft.CodeAnalysis.Workspaces.MSBuild` → `Microsoft.Build.Tasks.Core` 17.14.28 → `System.Security.Cryptography.Pkcs` 9.0.0

**Resolution:** Direct package pin to patched `System.Security.Cryptography.Pkcs` **10.0.13** (first patched .NET 10 line per advisory). Warnings were not suppressed (`NoWarn` not used).

## EF migration / PostgreSQL compatibility

Migration: `20261202163506_RescueLinkDisasterRelief`

- Creates only RescueLink tables: `Disasters`, `PreparednessGuidance`, `Shelters`, `EvacuationGuidance`, `ReliefRequests`, `ReliefRequestItems`, `ReliefRequestStatusHistory`.
- PostgreSQL types used: `uuid`, `character varying(n)`, `text`, `integer`, `boolean`, `double precision`, `numeric(12,2)`, `timestamp with time zone`.
- Check constraint `CK_Shelter_Capacity` (`"AvailablePlaces" <= "Capacity"`) is valid PostgreSQL.
- Enums stored as `integer` (matches numeric JSON contract).
- Indexes and cascade FKs are PostgreSQL-compatible.
- **Applied (2026-12-02):** isolated local database `aran_rescuelink_test` on `localhost:5432` as `aran_test_user` (PostgreSQL 19.0). Shared Supabase was not touched.
- Verified objects: 7 RescueLink tables + `__EFMigrationsHistory`, 4 FKs, `CK_Shelter_Capacity`, planned indexes. EF reports migration `20261202163506_RescueLinkDisasterRelief` applied; provider Npgsql; data source `tcp://localhost:5432`.

Connection for local work uses User Secrets (`ConnectionStrings:Default`), not committed files. Helper: `scripts/set-local-db-secret.ps1`.

## Production JWT / identity integration

| Setting | Status |
|---------|--------|
| `Authentication:JwtSigningKey` (≥32 UTF-8 bytes) | Required at startup (all environments) |
| `Authentication:Issuer` / `Audience` | **Required in Production**; optional in Development/test |
| Shared identity provider / role store | **Unresolved** — not in this repository |
| `IJwtTokenService` | Local/test HS256 issuance only; not a production IdP |

**Unresolved identity work (outside Developer 01):** wire production tokens from the shared issuer so `sub`/NameIdentifier and `Admin` role claims match validation; retire reliance on local token minting for non-test environments.

## Developer 01 requirements residual check

| Area | Status |
|------|--------|
| Modules 03/04/06/12 — 23 routes | Complete |
| Response privacy / cycle-safe DTOs | Complete |
| Relief workflow + fulfillment non-claims | Complete |
| Dashboard / relief reports | Complete |
| SOS + donations/deliveries | Explicit 501 blockers |
| Preparedness write APIs | Out of 23-route scope |
| Migration applied to isolated PG | Done (`aran_rescuelink_test` / localhost) |
| PG integration regression | Done (`RescueLinkPostgresApiTests`) |
| Shared Supabase | Not touched |

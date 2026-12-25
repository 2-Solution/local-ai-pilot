# 0011 Persistence on Entity Framework Core

Status: accepted 2026-12-25

## Context

The first version kept its state in JSON files in the data folder (`state.json`, `snapshot.json`, `metadata.json`,
`findings.json`), each rewritten whole on every save. That is enough for one container, but it keeps no history
(only the last snapshot and the last daily check), cannot be shared or backed up with the operator's other
databases, and the stack standard of 2Solution is Entity Framework Core for database access.

Existing software checked: plain files (the old store), LiteDB (embedded document store, no PostgreSQL), Marten
(document store on PostgreSQL only), Dapper with hand-written SQL, EF Core with SQLite and Npgsql. EF Core is the
stack standard, supports both an embedded file database (no extra container for small installs) and PostgreSQL (for
operators who already run one), and its migrations upgrade the schema at start.

## Decision

- **EF Core 10** in Infrastructure (`Persistence/`): `PilotDbContext`, `EfStateStore` (implements the `IStateStore`
  and `IStoreHealth` ports). Domain and Application do not know EF Core (ArchUnitNET rule).
- **Providers**: `Database:Provider` = `sqlite` (default; the file `local-ai-pilot.db` in `Data:Dir`) or `postgres`
  (Npgsql; `Database:ConnectionString` or `Database:ConnectionStringFile` for a secret file, so the password never
  sits in the environment of the container). The connection string is never logged.
- **One migration set for both providers**, written by hand: column types come from each provider's mapping of the CLR
  type, JSON documents are `jsonb` on PostgreSQL and `TEXT` on SQLite (decided by `ActiveProvider`), identity columns
  carry both providers' annotations. There is no model snapshot, so the pending-model-changes warning is switched off;
  a new migration is added by hand in the same style.
- **Tables** (snake_case): `choices` (selected use cases, applied/previous setup, tool probes), `history`, `ratings`
  (one row per rating id), `pending_switch`, `snapshots` (the last 5 source snapshots, newest wins), `source_status`
  (one row per source: last refresh, rows, dropped, unmapped, error), `findings` (the last 30 daily checks),
  `metadata` (the Hugging Face metadata cache). Snapshots and findings are JSON documents: they are read whole and
  their shape follows the Source Protocol, not a relational model.
- **Every save is one transaction**; a short-lived context per operation (the store is a singleton).
- **Start-up**: migrations run on the first use (and are retried on the next use if the database was not reachable).
  The JSON files of the old file store are imported once when the database has no such data yet, and renamed to
  `*.imported` (`Database:ImportFiles`, default on). A failing import is logged and never blocks the service.
- **Tests**: the same contract test class runs on SQLite in memory (shared cache, kept alive by an open connection)
  and on a real PostgreSQL started by Testcontainers. Without Docker the PostgreSQL tests are skipped locally; in CI
  (`CI` set) a missing Docker fails them.

## Consequences

- Small installs need nothing new (SQLite file in the existing data volume); the first start after the upgrade moves
  the files into the database.
- PostgreSQL installs get history, backups with their other databases, and `jsonb` queries on snapshots.
- Two providers must stay compatible by hand in migrations; the contract tests on both catch drift.
- The `FileStateStore` stays only as the reader for the import.

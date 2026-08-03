# SQL Log Analyzer

A tool for analyzing Microsoft SQL Server transaction logs (`.ldf` files and `.trn`
log backups) **directly at the binary level — no SQL Server required at runtime** — to
inspect the data changes recorded in the log and **recover deleted rows**.

It is inspired by commercial tools such as *SysTools SQL Log Analyzer*, and aims to
cover as many of their features as possible with a transparent, open, and
independently‑verifiable implementation.

> **Status:** working and verified for the core scenarios (see the feature matrix
> below). The row‑decoding engine is validated byte‑for‑byte against a live SQL
> Server 2022 instance across **two independent datasets**, and recovered rows have been
> **restored back into a live database and confirmed byte‑exact** (see
> `tools/testdata/verify_restore.sh`). Raw binary parsing of the `.ldf` format is
> genuinely hard (the format is undocumented) — the [roadmap](docs/ROADMAP.md) is
> explicit about what is done and what is still a research frontier.

---

## What it does today

- **Opens raw `.ldf` transaction log files and `.trn` log backups** and walks their
  physical structure (file header page, log blocks, log records) with no dependency on
  a running SQL Server.
- **Handles very large logs** — the file is streamed and scanned in bounded, overlapping
  windows, never loaded whole, so multi-hundred-GB `.ldf` files work in a fixed memory
  footprint (a 3 GB file scans in ~90 MB of RAM; a 100 GB file uses the same).
- **Reconstructs INSERT, DELETE and UPDATE changes**, decoding every column into typed,
  human‑readable values. For UPDATEs it recovers the **old → new** value of each changed
  column by replaying the log delta onto the row's full image.
- **Recovers deleted data**: generates a ready‑to‑review T‑SQL script of `INSERT`
  statements that restore the deleted rows exactly as they were — plus an **UPDATE
  rollback** script that reverts changed columns to their original values.
- **Survives schema changes.** `ALTER TABLE ADD`/`DROP COLUMN` is metadata‑only in SQL
  Server — existing rows are never rewritten — so a log that spans a schema change holds
  row images in several different physical layouts, and a row deleted *today* may still
  be in a layout the table no longer has. Give the analyzer the table's migration script
  (the `CREATE` plus the `ALTER`s) and it replays it into one layout per shape, decodes
  each row with the layout it was actually written under, and reports which one matched.
  See [Recovering across a schema change](#recovering-across-a-schema-change).
- **Attaches a timestamp and session (SPID)** to every change (from the transaction's
  begin record), and supports **date‑range filtering**.
- **Previews changes** in a grid (time, operation, table, LSN, per‑column values, a
  column‑updates tab) via a cross‑platform CLI and a Windows WPF desktop app.
- **Exports** to a SQL recovery script or CSV.
- **Restores rows with IDENTITY columns** correctly (wraps the inserts in
  `SET IDENTITY_INSERT`), and handles non‑`dbo` schemas.
- **Is honest about uncertainty**: rows whose image crosses a 512‑byte sector boundary
  (where SQL Server stamps a torn‑write parity byte) are flagged for verification
  rather than silently returned as (possibly) corrupt. Raw‑scan LSNs are reported at
  block granularity (`vlf:block:????`) because the in‑block slot isn't a header field.

### Supported column types (all verified against real SQL Server 2022 storage)

`bit` (incl. bit‑packing) · `tinyint` · `smallint` · `int` · `bigint` · `decimal`/`numeric`
· `smallmoney` · `money` · `real` · `float` · `date` · `time` · `smalldatetime` ·
`datetime` · `datetime2` · `datetimeoffset` · `uniqueidentifier` · `char` · `varchar` ·
`nchar` · `nvarchar` · `binary` · `varbinary`. The test suite covers NULLs (in both fixed
and variable columns), empty strings, negatives and type extremes (bigint min/max, money
max, `decimal(38,10)` beyond .NET `System.Decimal`), non‑trailing NULL variable columns,
pure fixed‑length records, embedded quotes, and Unicode incl. emoji (surrogate pairs).

---

## Feature matrix vs. SysTools SQL Log Analyzer

| Capability | Status |
| --- | --- |
| Open & read offline `.ldf` transaction logs | ✅ Done |
| Read `.trn` transaction‑log backups | ✅ Done (same reader) |
| Analyze **INSERT** operations | ✅ Done |
| Analyze **DELETE** operations | ✅ Done |
| Analyze **UPDATE** (before/after values) | ✅ Done (`LOP_MODIFY_ROW`, fixed columns) |
| Recover / roll back deleted records | ✅ Done (INSERT restore script) |
| Roll back UPDATEs to original values | ✅ Done (UPDATE revert script) |
| Decode all common data types | ✅ Done & verified |
| Transaction **time** & **session (SPID)** columns | ✅ Done (`LOP_BEGIN_XACT`) |
| Filter by **date range** | ✅ Done (`--from` / `--to`) |
| Preview grid: time, operation, table, LSN, column values | ✅ Done |
| Filter by operation type / table | ✅ Done |
| Export to SQL script / CSV | ✅ Done |
| Recover rows across an **ALTER TABLE** (added / dropped columns) | ✅ Done (replays the DDL into one layout per shape) |
| Analyze **UPDATE** on variable-length columns | 🚧 `LOP_MODIFY_COLUMNS` on the [roadmap](docs/ROADMAP.md) |
| Login **name** (SID → login) | 🚧 Roadmap (SPID is shown today) |
| Analyze **DDL** operations as log events | 🚧 Roadmap (the *effect* of ALTER on row layout is handled) |
| Export directly to a live database | 🚧 Roadmap (the generated script runs against a live DB today) |
| Live (online) database analysis via `fn_dblog` | 🚧 Roadmap |
| Automatic schema discovery from the `.mdf` | 🚧 Roadmap (schema is supplied as JSON today) |

See [`docs/ROADMAP.md`](docs/ROADMAP.md) for details and the reasoning behind each item.

---

## How it works

SQL Server's transaction‑log format is proprietary and undocumented, so this project
**reverse‑engineers it with a live SQL Server as an oracle**: it generates a log with
known INSERT/DELETE activity, captures SQL Server's own `fn_dblog()` interpretation as
ground truth, and builds a decoder that reproduces it from raw bytes. The findings are
written up in [`docs/LDF-FORMAT.md`](docs/LDF-FORMAT.md).

The pipeline:

1. **`TransactionLogFile`** memory‑maps the `.ldf`/`.trn` and locates log blocks
   (8 KB header page; blocks at `0x2000 + blockNumber × 512`).
2. **`LogScanner`** finds physical row images belonging to your table(s), confirms each
   by locating the enclosing log‑record header (fixed‑length marker + operation code),
   and reads the operation and LSN.
3. **`DataRecordParser` + `SqlTypeReader`** decode each row image into typed values —
   this is the same physical record format a deleted row is stored in.
4. **`RecoveryScriptWriter`** turns deleted rows back into `INSERT` statements.

Architecture details: [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md).

---

## Getting started

### Prerequisites
- .NET 8 SDK (for the engine, CLI, and tests — cross‑platform)
- Windows + .NET 8 Desktop workload (only for the WPF desktop app)

### Build & test (cross‑platform)

```bash
dotnet build SqlLogAnalyzer.sln
dotnet test  SqlLogAnalyzer.sln
```

### Analyze a log from the CLI

You tell it which table(s) to decode with a schema file — either a **`CREATE TABLE`
script** (the DDL you probably already have) or a small **JSON** descriptor. Columns are
taken in declared order.

```bash
# Point --schema at your CREATE TABLE .sql ...
dotnet run --project src/SqlLogAnalyzer.Cli -- \
    path/to/YourDb_log.ldf \
    --schema path/to/create_tables.sql \
    --recover restore_deleted.sql

# ... or at a JSON descriptor (see tools/testdata/recovery_schema.json)
dotnet run --project src/SqlLogAnalyzer.Cli -- YourDb_log.ldf --schema your_tables.json
```

The DDL parser handles **SSMS "Script Table as → CREATE" output** — bracketed *names and
types* (`[Id] [int]`, `[Name] [nvarchar](50)`), `COLLATE`, `IDENTITY`, typed facets
(`decimal(18,4)`, `time(0)`, `varchar(max)`), `PRIMARY KEY CLUSTERED (…) WITH (…) ON
[PRIMARY]`, comments and `GO` batch separators — and ignores non-`CREATE TABLE`
statements, table-level constraints and computed columns. Point it straight at your real
schema script.

Output:

```
Found 9 row image(s): 5 INSERT, 4 DELETE; 6 column update(s) reconstructed

2026-07-20 06:07:21 spid55  LOP_DELETE_ROWS  sales.Orders
    OrderId=2, RowVer=-9223372036854775808, Qty=NULL, ...
...
UPDATE changes (reconstructed old -> new):
    2026-07-20 06:07:20 spid55  sales.Orders.Qty (OrderId=1): 3  ->  5
    2026-07-20 06:07:21 spid55  sales.Orders.Total (OrderId=1): 250.75  ->  999.99
...
Wrote recovery script for 4 deleted row(s) to restore_deleted.sql
Wrote UPDATE rollback script (6 change(s)) to restore_deleted.revert-updates.sql
```

### Recovering across a schema change

If the table has been altered since the rows you want were written, hand the analyzer the
table's **migration history** — the `CREATE TABLE` plus every `ALTER TABLE` that followed
it — rather than its definition as it stands today:

```sql
CREATE TABLE dbo.Orders ( ... , Weight REAL NOT NULL, ... , Notes NVARCHAR(100) NULL, ... );
GO
ALTER TABLE dbo.Orders DROP COLUMN Weight;
ALTER TABLE dbo.Orders DROP COLUMN Notes;
ALTER TABLE dbo.Orders ADD Priority TINYINT NOT NULL CONSTRAINT DF_Priority DEFAULT (5);
ALTER TABLE dbo.Orders ADD Comment  VARCHAR(50) NULL;
```

```
Loaded 1 table schema(s) from alter_schema.sql
  dbo.Orders: 4 physical layout(s) over its history
    v1 as created: 15 columns
    v2 dropped Weight; dropped Notes; added Priority: 16 columns, incl. 2 dropped placeholder(s)
    ...
2026-08-03 22:00:43 spid51  LOP_DELETE_ROWS  dbo.Orders [v1 as created]
    OrderId=7, CustomerId=2119, ...
2026-08-03 22:00:44 spid51  LOP_DELETE_ROWS  dbo.Orders [v4 added Comment]
    OrderId=101, CustomerId=2001, ...
```

Why this matters, and why the current definition is not enough:

- Dropping a column **does not free its storage**. A dropped fixed‑length column keeps
  its byte range in every row written afterwards; a dropped variable‑length column keeps
  its ordinal. Decode with a schema that omits them and every column after the hole is
  read from the wrong bytes.
- Added columns are **appended**, never backfilled into that hole.
- So the fixed‑region size can come out *identical* on both sides of a schema change —
  in the example above, dropping 4 bytes and adding 1 + 3 leaves it unchanged. Matching
  on size alone would silently decode old rows as new ones. The analyzer also matches the
  record's own column count, which `ADD COLUMN` always raises, and flags any row whose
  layout it cannot identify exactly rather than quietly guessing.

The generated restore script targets the table **as it is now**: columns dropped since a
row was written are left out of the `INSERT` (their recovered data is preserved in a
trailing comment, since there is nowhere to put it back), and columns added since are
left out too, so the table's own `DEFAULT` applies — which is the value SQL Server itself
served for that row.

```sql
INSERT INTO [dbo].[Orders] ([OrderId], [CustomerId], ...) VALUES (7, 2119, ...);
  -- LSN 0000002a:00000220:???? | layout v1 as created
  -- | predates Priority, ShippedOn, Comment (DEFAULT applies)
  -- | dropped column data NOT restorable: Weight=176.56, Notes=Order note 7 …
```

A caveat the log itself imposes: a `DROP COLUMN` with no `ADD` alongside it changes
nothing observable in a row image, so rows written on either side of one are
indistinguishable. Layouts that are byte‑identical are merged, keeping the earlier one's
column names.

### The Windows desktop app

Open **`SqlLogAnalyzer.Desktop.sln`** in Visual Studio on Windows (or
`dotnet build src/SqlLogAnalyzer.Wpf/SqlLogAnalyzer.Wpf.csproj`) and run. The app:

1. **Schema** — paste a `CREATE TABLE` script (SSMS *Script Table as → CREATE* output
   works, brackets and all) or JSON into the text box and click **Apply Schema**, click
   **Load Example** to see the format, or **Load from File…**. The panel reports which
   tables were loaded (or tells you if none were found).
2. **Open Log** (`.ldf`/`.trn`) → **Scan**. The scan runs on a background thread, so the
   window stays responsive: a loader overlay shows a live, byte‑accurate progress bar
   (and running row/change counts) with a **Cancel** button — a multi‑gigabyte `.ldf`
   no longer freezes the UI.
3. Preview the grid (time, operation, table, values), the **Column updates** tab, then
   **Export Recovery SQL** / **Export UPDATE Rollback** / **Export CSV**.

> The WPF project sets `EnableWindowsTargeting`, so it also *compiles* on Linux/macOS
> (`dotnet build …/SqlLogAnalyzer.Wpf.csproj`) for CI checks — it just can't *run* there.

---

## Generating your own test data

The whole reverse‑engineering / validation loop is reproducible with Docker
(see [`tools/testdata/`](tools/testdata/)):

```bash
# starts SQL Server 2022, creates a DB, inserts & deletes rows, captures ground truth,
# and copies out RecoveryTest_log.ldf / .mdf / .trn
docker run -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='L0gAnalyz3r!Pass' -e MSSQL_PID=Developer \
    -p 1433:1433 --name sqllog -d mcr.microsoft.com/mssql/server:2022-latest
bash tools/testdata/generate.sh        # dataset 1: RecoveryTest (readable + all types)
bash tools/testdata/generate_shop.sh   # dataset 2: ShopDB (identity, edge cases, updates)
```

Then point the CLI at `tools/testdata/generated/RecoveryTest_log.ldf` (or `ShopDB_log.ldf`).

**Prove recovery end‑to‑end** — scan a raw `.ldf`, generate the restore script, run it
back into the live database, and confirm the rows return:

```bash
bash tools/testdata/verify_restore.sh
```

---

## Project layout

```
src/SqlLogAnalyzer.Core   The parsing/recovery engine (netstandard2.0, no 3rd‑party deps)
src/SqlLogAnalyzer.Cli    Cross‑platform command‑line front end
src/SqlLogAnalyzer.Wpf    Windows desktop UI (read & preview, export)
tests/SqlLogAnalyzer.Tests xUnit tests, incl. real captured row images as fixtures
tools/testdata            SQL scripts + Docker workflow to generate/validate fixtures
docs                      Architecture, the reverse‑engineered format, and the roadmap
```

---

## Important limitations & safety

- **Review recovery scripts before running them.** They are wrapped in `BEGIN TRAN`
  with a commented `COMMIT` so you can verify first.
- Rows flagged **“crosses sector boundary”** (⚠ in the UI) have one byte that may be a
  torn‑write stamp — verify those specific rows.
- You must provide the correct table **schema** (column order and types). An incorrect
  schema yields incorrect decoding.
- `text`/`ntext`/`image` and off‑row LOB / row‑overflow data are not decoded in‑log yet.

## License

See [`LICENSE`](LICENSE).

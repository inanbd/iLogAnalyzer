# Roadmap

Where the project is, and what it will take to reach fuller *SysTools‑class* coverage.
Raw `.ldf` parsing is hard because the format is undocumented; each item below is scoped
so progress stays honest and verifiable against the SQL Server oracle in
`tools/testdata/`.

## Done ✅
- Physical data‑record decoder for all common types, verified byte‑for‑byte against
  **two** independent datasets (incl. identity, non‑`dbo` schemas, `decimal(38,10)`
  beyond `System.Decimal`, NULL fixed columns, non‑trailing NULL variable columns,
  pure fixed‑length records, emoji / embedded quotes).
- Raw `.ldf` / `.trn` container reading and log‑block enumeration.
- INSERT / DELETE detection with operation + block‑level LSN, via the log‑record header.
- Deleted‑row recovery → reviewable `INSERT` restore script, with `SET IDENTITY_INSERT`
  for identity tables and type‑correct temporal / big‑numeric literals.
- **Live round‑trip proven**: recovered rows restored into a real SQL Server and
  confirmed byte‑exact (`tools/testdata/verify_restore.sh`).
- **UPDATE reconstruction** (`LOP_MODIFY_ROW`): typed old→new values via Page:Slot
  correlation, plus an UPDATE‑rollback script — verified live across smallint/money/
  date/bigint/bit.
- **Transaction metadata** (`LOP_BEGIN_XACT`): each change carries a begin **time** and
  **SPID**, and **date‑range filtering** (`--from`/`--to`) keys off them.
- CLI + WPF preview (with Time/Session + a Column‑updates tab), CSV / SQL export,
  table & operation filters.
- Sector‑boundary awareness (flags rows affected by torn‑write parity stamps).
- Graceful handling of non‑log input (`.mdf`, random bytes) with zero false positives.
- **Very large logs**: streamed window scanning in a fixed memory footprint (a 3 GB file
  scans in ~90 MB RAM), so files well beyond the 2 GB `byte[]` limit — up to hundreds of
  GB — are supported.
- Table schema from a `CREATE TABLE` script (incl. SSMS output) or JSON, file or pasted.

## Near term 🚧

1. **UPDATE for variable-length / multi-column changes (`LOP_MODIFY_COLUMNS`).** In-place
   fixed-column updates (`LOP_MODIFY_ROW`) are done; extend the same replay approach to
   the more complex `LOP_MODIFY_COLUMNS` records (variable-length grows/shrinks).
2. **Sector‑stamp reconstruction.** Recover the one content byte displaced by each
   sector parity stamp so boundary‑crossing rows decode losslessly instead of being
   flagged.
3. **Group rows into transactions.** Present a transaction tree (begin → operations →
   commit/abort) and let recovery honor transaction boundaries and commit state.
4. **Resolve the in‑block LSN slot.** Enumerate every record in a block sequentially so
   the reported LSN is the full `vlf:block:slot` that matches fn_dblog, instead of the
   current block‑granularity `vlf:block:????`.
5. **User SID → login name.** Surface the transaction owner's login (needs SID mapping).

## Medium term 🔭

6. **Automatic schema discovery from the `.mdf`.** Parse the system base tables
   (`sys.sysschobjs`, `sys.sysrscols`, `sys.sysallocunits`) so the user no longer has to
   supply a JSON schema, and so `AllocUnitId` → table resolution works from the files
   alone.
7. **DDL operations recorded *in the log*.** Surface `CREATE` / `ALTER` / `DROP` as
   events, and ideally recover a table's schema history from the log itself. Recovering
   rows *across* an `ALTER TABLE ADD`/`DROP COLUMN` is already done — the caller supplies
   the migration script and the analyzer replays it into one physical layout per shape
   (see `TableLayoutHistory` and §3.1 of `LDF-FORMAT.md`) — but deriving that history
   without the script is not.
7b. **Repairing sector‑stamped bytes from a second image.** SQL Server overwrites one
   byte at each 512‑byte sector start (§1.1), which the analyzer flags but cannot undo.
   In practice the log often holds another image of the same row at the same Page:Slot
   (its INSERT, say) whose stamped bytes fall elsewhere; where two images agree except at
   sector starts, the intact bytes could be substituted safely. In dataset 3 this would
   turn 8 of 11 byte‑exact recovered rows into 10 of 11.
8. **Off‑row LOB & row‑overflow.** Decode `text` / `ntext` / `image` and `(max)` values
   that live on separate pages / allocation units.
9. **Multi‑VLF & wrapped logs.** Full VLF header parsing and sequencing for large logs
   that have wrapped, plus robust handling of parity‑flip on reuse.

## Longer term 🌅

10. **Live database mode via `fn_dblog` / `fn_dump_dblog`.** Analyze an online database or
    a log‑backup chain by reading through SQL Server, complementing the offline reader.
11. **Direct export to a live database.** Apply recovery straight to a target connection
    (today the generated script is run manually).
12. **Version breadth.** Verify the format across SQL Server 2012–2022 and note any
    differences (the physical record format has been stable for years, but this should
    be proven, not assumed).
13. **Performance.** Large `.ldf` files are already streamed in bounded windows (fixed
    memory, single I/O pass) so hundreds‑of‑GB logs work. Remaining: parallelize the scan
    across windows and add SIMD/Boyer‑Moore prefiltering to speed the byte walk.

## Non‑goals
- Bypassing security or licensing on databases you are not authorized to access. This
  tool is for recovering **your own** data and for education/forensics on logs you are
  entitled to read.

# Roadmap

Where the project is, and what it will take to reach fuller *SysTools‑class* coverage.
Raw `.ldf` parsing is hard because the format is undocumented; each item below is scoped
so progress stays honest and verifiable against the SQL Server oracle in
`tools/testdata/`.

## Done ✅
- Physical data‑record decoder for all common types, verified byte‑for‑byte.
- Raw `.ldf` / `.trn` container reading and log‑block enumeration.
- INSERT / DELETE detection with operation + LSN, via the log‑record header.
- Deleted‑row recovery → reviewable `INSERT` restore script.
- CLI + WPF preview, CSV / SQL export, table & operation filters.
- Sector‑boundary awareness (flags rows affected by torn‑write parity stamps).

## Near term 🚧

1. **UPDATE (`LOP_MODIFY_ROW` / `LOP_MODIFY_COLUMNS`).** The operation is already
   detected; decode the before/after value fragments so updates show old→new and can be
   rolled back. Ground truth: `fn_dblog` `[RowLog Contents 0/1]`.
2. **Transaction metadata (`LOP_BEGIN_XACT`).** Parse transaction name, SPID, **begin
   time**, and user SID. Unlocks the *Time* and *Login* preview columns and **date‑range
   filtering** — both first‑class SysTools features.
3. **Sector‑stamp reconstruction.** Recover the one content byte displaced by each
   sector parity stamp so boundary‑crossing rows decode losslessly instead of being
   flagged.
4. **Group rows into transactions.** Present a transaction tree (begin → operations →
   commit/abort) and let recovery honor transaction boundaries and commit state.

## Medium term 🔭

5. **Automatic schema discovery from the `.mdf`.** Parse the system base tables
   (`sys.sysschobjs`, `sys.sysrscols`, `sys.sysallocunits`) so the user no longer has to
   supply a JSON schema, and so `AllocUnitId` → table resolution works from the files
   alone.
6. **DDL operations.** Surface `CREATE` / `ALTER` / `DROP` recorded in the log.
7. **Off‑row LOB & row‑overflow.** Decode `text` / `ntext` / `image` and `(max)` values
   that live on separate pages / allocation units.
8. **Multi‑VLF & wrapped logs.** Full VLF header parsing and sequencing for large logs
   that have wrapped, plus robust handling of parity‑flip on reuse.

## Longer term 🌅

9. **Live database mode via `fn_dblog` / `fn_dump_dblog`.** Analyze an online database or
   a log‑backup chain by reading through SQL Server, complementing the offline reader.
10. **Direct export to a live database.** Apply recovery straight to a target connection
    (today the generated script is run manually).
11. **Version breadth.** Verify the format across SQL Server 2012–2022 and note any
    differences (the physical record format has been stable for years, but this should
    be proven, not assumed).
12. **Performance.** Memory‑map very large `.ldf` files instead of loading them whole;
    parallelize scanning.

## Non‑goals
- Bypassing security or licensing on databases you are not authorized to access. This
  tool is for recovering **your own** data and for education/forensics on logs you are
  entitled to read.

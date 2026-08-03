# Test‑data generation & the reverse‑engineering oracle

These scripts stand up a real SQL Server 2022 instance, create known data, delete some
of it, and capture both the **raw `.ldf`** and SQL Server's **own interpretation** of the
log (`fn_dblog`). The captured row images are the ground truth the decoder is validated
against — this is how an undocumented binary format is reverse‑engineered safely.

## Files

| File | Purpose |
| --- | --- |
| `01_create_and_populate.sql` | Dataset 1 (`RecoveryTest`): a readable `Employees` table and a `TypeSamples` table covering every supported type. |
| `02_capture_ground_truth.sql` | Emits `Operation \| AllocUnit \| LSN \| RowImageHex` for each INSERT/DELETE from `fn_dblog`. |
| `generate.sh` | Runs dataset 1 and copies out `RecoveryTest_log.ldf` / `.mdf` / `.trn` plus `ground_truth.txt`. |
| `recovery_schema.json` | JSON schema for dataset 1, for the CLI/WPF. |
| `10_shop_create_and_populate.sql` | Dataset 2 (`ShopDB`): identity column, non‑`dbo` schemas, `decimal(38,10)`, NULL fixed columns, non‑trailing NULL variable, pure fixed‑length table, UPDATEs, emoji, embedded quote. |
| `11_shop_capture_ground_truth.sql` | Ground‑truth capture for ShopDB (incl. MODIFY records). |
| `generate_shop.sh` / `shop_schema.json` | Runs dataset 2 and its schema. |
| `20_alter_era1.sql` | Dataset 3 (`AlterTest`), part 1: a 15‑column `Orders` heap, 100 rows of deterministic pseudo‑random data, then 5 deletes — all in the original layout. |
| `21_alter_ddl_and_era2.sql` | Part 2: drops 2 columns (one fixed, one variable), adds 3, then inserts and deletes rows under the new layout — plus deletes two untouched Era‑1 rows and update‑then‑deletes a third. |
| `22_alter_capture_layout.sql` | Dumps the *physical* layout from `sys.system_internals_partition_columns` (leaf offsets, null bits, `is_dropped`). Run before and after the DDL; this is the ground truth for what `ALTER TABLE` really does. |
| `23_alter_capture_ground_truth.sql` / `24_alter_expected_rows.sql` | `fn_dblog` row images, and the deleted rows as SQL Server held them at the moment of deletion. |
| `26_alter_compare_restored.sql` | Column‑by‑column comparison of restored rows against that snapshot. |
| `generate_alter.sh` / `alter_schema.sql` | Runs dataset 3 and its schema input (the table's whole migration history, not its current definition). |
| `verify_restore.sh` | End‑to‑end proof: scan → generate restore script → run it into the live DB → confirm the rows return. |
| `verify_restore_alter.sh` | The same for dataset 3, comparing every restored column against SQL Server's own pre‑delete values. |
| `generated/` | Output (git‑ignored — large binaries + ground truth). |

## Run it

```bash
docker run -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='L0gAnalyz3r!Pass' -e MSSQL_PID=Developer \
    -p 1433:1433 --name sqllog -d mcr.microsoft.com/mssql/server:2022-latest
# wait until the log says "SQL Server is now ready for client connections", then:
bash tools/testdata/generate.sh
bash tools/testdata/generate_shop.sh
bash tools/testdata/generate_alter.sh
```

Dataset 3 additionally proves the recovery end to end against the live database:

```bash
bash tools/testdata/verify_restore_alter.sh
```

It restores the 11 deleted rows — written under two different physical layouts, neither
of which matches the table's definition today — and diffs every column against SQL
Server's own pre‑delete snapshot. Expect 8 exact matches, plus 3 rows the log itself
damaged with torn‑write sector stamps (§1.1 of `LDF-FORMAT.md`), each of which the
analyzer flags.

## Refreshing the committed test fixture

The xUnit tests decode real row images from a small committed fixture
(`tests/SqlLogAnalyzer.Tests/Fixtures/real_row_images.txt`). To refresh it after
changing the tables:

```bash
cp tools/testdata/generated/ground_truth.txt tests/SqlLogAnalyzer.Tests/Fixtures/real_row_images.txt
dotnet test SqlLogAnalyzer.sln
```

If you change column definitions, update `TestSchemas.cs` and `recovery_schema.json` to
match (columns in creation order).

Dataset 3 uses two fixtures, `alter_row_images.txt` (a trimmed copy of
`alter_ground_truth.txt`) and `alter_expected_rows.txt` (copied verbatim), with its DDL
mirrored in `AlterTableSchemas.cs`. If you change that dataset, refresh all three.

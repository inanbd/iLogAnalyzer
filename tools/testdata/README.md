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
| `verify_restore.sh` | End‑to‑end proof: scan → generate restore script → run it into the live DB → confirm the rows return. |
| `generated/` | Output (git‑ignored — large binaries + ground truth). |

## Run it

```bash
docker run -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='L0gAnalyz3r!Pass' -e MSSQL_PID=Developer \
    -p 1433:1433 --name sqllog -d mcr.microsoft.com/mssql/server:2022-latest
# wait until the log says "SQL Server is now ready for client connections", then:
bash tools/testdata/generate.sh
```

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

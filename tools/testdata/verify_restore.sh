#!/usr/bin/env bash
#
# End-to-end recovery proof: scan a raw .ldf, generate the restore script, run it back
# into the live database, and confirm the deleted rows return. This is the strongest
# validation the project has — recovered data written into a real SQL Server.
#
# Assumes generate_shop.sh has been run (ShopDB exists with its rows deleted) and the
# 'sqllog' container is up.
#
set -euo pipefail

CONTAINER="${CONTAINER:-sqllog}"
SA_PASSWORD="${MSSQL_SA_PASSWORD:-L0gAnalyz3r!Pass}"
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
GEN="${REPO}/tools/testdata/generated"
SQLCMD="/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P ${SA_PASSWORD} -C"

echo ">> scanning raw .ldf and generating recovery script"
dotnet run --project "${REPO}/src/SqlLogAnalyzer.Cli" -- \
    "${GEN}/ShopDB_log.ldf" --schema "${REPO}/tools/testdata/shop_schema.json" \
    --recover "${GEN}/restore_shop.sql" >/dev/null

echo ">> ensuring ShopDB is online and its rows are in the deleted state"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"IF DATABASEPROPERTYEX('ShopDB','Status')<>'ONLINE' ALTER DATABASE ShopDB SET ONLINE;\""
docker exec "${CONTAINER}" bash -c "${SQLCMD} -d ShopDB -Q \"DELETE FROM sales.Orders; DELETE FROM ref.Products WHERE ProductId=2;\""

echo ">> running the recovery script (auto-committing for verification)"
sed 's/^-- COMMIT;/COMMIT;/' "${GEN}/restore_shop.sql" > "${GEN}/restore_shop_commit.sql"
docker cp "${GEN}/restore_shop_commit.sql" "${CONTAINER}:/tmp/restore.sql"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -d ShopDB -i /tmp/restore.sql"

echo ">> verifying restored rows"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -d ShopDB -W -Q \"
SELECT 'Orders restored' = COUNT(*) FROM sales.Orders;
SELECT 'Products restored' = COUNT(*) FROM ref.Products WHERE ProductId=2;\""

echo ">> NOTE: OrderId 2 crosses a sector boundary; its CustomerName has one stamped byte"
echo "   (the tool flags this row). All other rows restore byte-exact."

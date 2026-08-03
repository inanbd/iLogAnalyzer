#!/usr/bin/env bash
#
# End-to-end recovery proof for dataset 3 (a table whose schema changed mid-log):
# scan the raw .ldf, generate the restore script, run it back into the live database,
# and compare every restored row against the values SQL Server itself reported before
# the rows were deleted.
#
# The rows being restored were written under two different physical layouts, and the
# table's definition today matches neither of them exactly — which is the whole point.
#
# Assumes generate_alter.sh has been run (AlterTest exists with its rows deleted) and
# the 'sqllog' container is up.
#
set -euo pipefail

CONTAINER="${CONTAINER:-sqllog}"
SA_PASSWORD="${MSSQL_SA_PASSWORD:-L0gAnalyz3r!Pass}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "${SCRIPT_DIR}/../.." && pwd)"
GEN="${REPO}/tools/testdata/generated"
SQLCMD="/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P ${SA_PASSWORD} -C"

echo ">> scanning raw .ldf and generating recovery script"
dotnet run --project "${REPO}/src/SqlLogAnalyzer.Cli" -- \
    "${GEN}/AlterTest_log.ldf" --schema "${REPO}/tools/testdata/alter_schema.sql" \
    --deletes-only --recover "${GEN}/restore_alter.sql" >/dev/null

echo ">> bringing AlterTest online"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"IF DATABASEPROPERTYEX('AlterTest','Status')<>'ONLINE' ALTER DATABASE AlterTest SET ONLINE;\""

echo ">> clearing any previously restored rows so the run starts from the deleted state"
# The second DELETE removes rows restored under a torn-write-corrupted key: every Era-1
# CustomerName embeds its own OrderId, so a row whose key disagrees with its name is one
# whose key byte the log stamped over. Leaving those behind would accumulate across runs.
docker exec "${CONTAINER}" bash -c "${SQLCMD} -d AlterTest -Q \
    \"DELETE FROM dbo.Orders WHERE OrderId IN (7,23,42,58,91,101,103,105,12,77,33);
      DELETE FROM dbo.Orders
       WHERE CustomerName LIKE '%#%'
         AND SUBSTRING(CustomerName, CHARINDEX('#', CustomerName) + 1, 10) <> CAST(OrderId AS VARCHAR(10));\""

echo ">> running the recovery script (auto-committing for verification)"
sed 's/^-- COMMIT;/COMMIT;/' "${GEN}/restore_alter.sql" > "${GEN}/restore_alter_commit.sql"
docker cp "${GEN}/restore_alter_commit.sql" "${CONTAINER}:/tmp/restore_alter.sql"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -d AlterTest -i /tmp/restore_alter.sql"

echo ">> comparing every restored row against SQL Server's own pre-delete snapshot"
docker cp "${SCRIPT_DIR}/26_alter_compare_restored.sql" "${CONTAINER}:/tmp/26.sql"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -W -i /tmp/26.sql"

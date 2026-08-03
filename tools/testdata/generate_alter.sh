#!/usr/bin/env bash
#
# Generates dataset 3 (AlterTest): a table whose schema changes half-way through
# its life, so the transaction log ends up holding row images in more than one
# physical layout for the same table.
#
# Outputs (into tools/testdata/generated/, which is git-ignored):
#   alter_layout_era1.txt     physical column layout BEFORE the ALTER TABLEs
#   alter_layout_era2.txt     physical column layout AFTER  the ALTER TABLEs
#   alter_ground_truth.txt    pipe-delimited log records (Operation|AllocUnit|LSN|RowImageHex)
#   alter_expected_rows.txt   the deleted rows as SQL Server saw them, for verification
#   AlterTest.mdf             detached data file
#   AlterTest_log.ldf         detached transaction log file  <-- the offline parse target
#   AlterTest_log.trn         transaction-log backup
#
# Prerequisites: a running container named "sqllog" from mcr.microsoft.com/mssql/server:2022-latest.
#
set -euo pipefail

CONTAINER="${CONTAINER:-sqllog}"
SA_PASSWORD="${MSSQL_SA_PASSWORD:-L0gAnalyz3r!Pass}"
SQLCMD="/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P ${SA_PASSWORD} -C -b"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT_DIR="${SCRIPT_DIR}/generated"

mkdir -p "${OUT_DIR}"

run_sql() {  # run_sql <local.sql> [extra sqlcmd args...]
    local file="$1"; shift
    docker cp "${file}" "${CONTAINER}:/tmp/$(basename "${file}")" >/dev/null
    docker exec "${CONTAINER}" bash -c "${SQLCMD} $* -i /tmp/$(basename "${file}")"
}

# Strips sqlcmd's headers/footers, keeping only the pipe-delimited data lines.
keep_data_lines() { sed 's/[[:space:]]*$//' | grep -E "$1"; }

echo ">> preparing container directories"
docker exec "${CONTAINER}" mkdir -p /var/opt/mssql/backup

echo ">> [20] create database, 100 random rows, Era-1 deletes"
run_sql "${SCRIPT_DIR}/20_alter_era1.sql"

echo ">> [22] capture Era-1 physical layout"
run_sql "${SCRIPT_DIR}/22_alter_capture_layout.sql" | keep_data_lines '^[0-9]+\|' > "${OUT_DIR}/alter_layout_era1.txt"
echo "   $(wc -l < "${OUT_DIR}/alter_layout_era1.txt") physical columns before the ALTERs"

echo ">> [21] ALTER TABLE (drop 2, add 3), Era-2 inserts / update / deletes"
run_sql "${SCRIPT_DIR}/21_alter_ddl_and_era2.sql"

echo ">> [22] capture Era-2 physical layout"
run_sql "${SCRIPT_DIR}/22_alter_capture_layout.sql" | keep_data_lines '^[0-9]+\|' > "${OUT_DIR}/alter_layout_era2.txt"
echo "   $(wc -l < "${OUT_DIR}/alter_layout_era2.txt") physical columns after the ALTERs"

echo ">> [23] capture fn_dblog ground truth"
# -y 0 => unlimited variable-length display width so large row-image hex is not truncated.
run_sql "${SCRIPT_DIR}/23_alter_capture_ground_truth.sql" -y 0 | keep_data_lines '^LOP_' > "${OUT_DIR}/alter_ground_truth.txt"
echo "   captured $(wc -l < "${OUT_DIR}/alter_ground_truth.txt") log records"

echo ">> [24] capture the deleted rows as SQL Server saw them (expected recovery output)"
run_sql "${SCRIPT_DIR}/24_alter_expected_rows.sql" -y 0 | keep_data_lines '^ROW\|' > "${OUT_DIR}/alter_expected_rows.txt"
echo "   $(wc -l < "${OUT_DIR}/alter_expected_rows.txt") expected deleted rows"

echo ">> [25] back up the log, then take the database offline to release file locks"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"BACKUP LOG AlterTest TO DISK=N'/var/opt/mssql/backup/AlterTest_log.trn' WITH INIT\""
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"ALTER DATABASE AlterTest SET OFFLINE WITH ROLLBACK IMMEDIATE\""

echo ">> copying physical files out of the container"
docker cp "${CONTAINER}:/var/opt/mssql/data/AlterTest.mdf"     "${OUT_DIR}/AlterTest.mdf"
docker cp "${CONTAINER}:/var/opt/mssql/data/AlterTest_log.ldf" "${OUT_DIR}/AlterTest_log.ldf"
docker cp "${CONTAINER}:/var/opt/mssql/backup/AlterTest_log.trn" "${OUT_DIR}/AlterTest_log.trn"

echo ">> bringing database back online"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"ALTER DATABASE AlterTest SET ONLINE\"" || true

echo ">> done. artifacts in ${OUT_DIR}:"
ls -la "${OUT_DIR}"

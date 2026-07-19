#!/usr/bin/env bash
#
# Generates real SQL Server test fixtures for SqlLogAnalyzer using a Dockerized
# SQL Server 2022 instance as a development oracle.
#
# Outputs (into tools/testdata/generated/, which is git-ignored):
#   ground_truth.txt          pipe-delimited log records (Operation|AllocUnit|LSN|RowImageHex)
#   RecoveryTest.mdf          detached data file
#   RecoveryTest_log.ldf      detached transaction log file  <-- the offline parse target
#   RecoveryTest_log.trn      transaction-log backup (also parseable via fn_dump_dblog)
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

echo ">> preparing container directories"
docker exec "${CONTAINER}" mkdir -p /var/opt/mssql/backup

echo ">> [01] create database, populate, delete rows"
docker cp "${SCRIPT_DIR}/01_create_and_populate.sql" "${CONTAINER}:/tmp/01.sql"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -i /tmp/01.sql"

echo ">> [02] capture fn_dblog ground truth"
docker cp "${SCRIPT_DIR}/02_capture_ground_truth.sql" "${CONTAINER}:/tmp/02.sql"
# -y 0 => unlimited variable-length display width so large row-image hex is not truncated.
# (-y conflicts with both -W and -h, so headers/whitespace are stripped afterwards;
# every data line begins with the operation name, so we keep only LOP_* lines.)
docker exec "${CONTAINER}" bash -c "${SQLCMD} -y 0 -i /tmp/02.sql" > "${OUT_DIR}/ground_truth.raw"
sed 's/[[:space:]]*$//' "${OUT_DIR}/ground_truth.raw" | grep '^LOP_' > "${OUT_DIR}/ground_truth.txt"
rm -f "${OUT_DIR}/ground_truth.raw"
echo "   captured $(wc -l < "${OUT_DIR}/ground_truth.txt") log records"

echo ">> [03] back up the log, then take the database offline to release file locks"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"BACKUP LOG RecoveryTest TO DISK=N'/var/opt/mssql/backup/RecoveryTest_log.trn' WITH INIT\""
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"ALTER DATABASE RecoveryTest SET OFFLINE WITH ROLLBACK IMMEDIATE\""

echo ">> copying physical files out of the container"
docker cp "${CONTAINER}:/var/opt/mssql/data/RecoveryTest.mdf"     "${OUT_DIR}/RecoveryTest.mdf"
docker cp "${CONTAINER}:/var/opt/mssql/data/RecoveryTest_log.ldf" "${OUT_DIR}/RecoveryTest_log.ldf"
docker cp "${CONTAINER}:/var/opt/mssql/backup/RecoveryTest_log.trn" "${OUT_DIR}/RecoveryTest_log.trn"

echo ">> bringing database back online"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"ALTER DATABASE RecoveryTest SET ONLINE\"" || true

echo ">> done. artifacts in ${OUT_DIR}:"
ls -la "${OUT_DIR}"

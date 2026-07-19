#!/usr/bin/env bash
#
# Generates the second ("ShopDB") test dataset. Same oracle workflow as generate.sh:
# create known data in a real SQL Server, capture fn_dblog ground truth, and copy out
# the raw physical files for offline analysis.
#
# Outputs (into tools/testdata/generated/, git-ignored):
#   ground_truth_shop.txt   pipe-delimited log records
#   ShopDB.mdf / ShopDB_log.ldf / ShopDB_log.trn
#
set -euo pipefail

CONTAINER="${CONTAINER:-sqllog}"
SA_PASSWORD="${MSSQL_SA_PASSWORD:-L0gAnalyz3r!Pass}"
SQLCMD="/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P ${SA_PASSWORD} -C -b"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT_DIR="${SCRIPT_DIR}/generated"

mkdir -p "${OUT_DIR}"
docker exec "${CONTAINER}" mkdir -p /var/opt/mssql/backup

echo ">> [10] create ShopDB, populate, update, delete"
docker cp "${SCRIPT_DIR}/10_shop_create_and_populate.sql" "${CONTAINER}:/tmp/10.sql"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -i /tmp/10.sql"

echo ">> [11] capture fn_dblog ground truth"
docker cp "${SCRIPT_DIR}/11_shop_capture_ground_truth.sql" "${CONTAINER}:/tmp/11.sql"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -y 0 -i /tmp/11.sql" > "${OUT_DIR}/ground_truth_shop.raw"
sed 's/[[:space:]]*$//' "${OUT_DIR}/ground_truth_shop.raw" | grep '^LOP_' > "${OUT_DIR}/ground_truth_shop.txt"
rm -f "${OUT_DIR}/ground_truth_shop.raw"
echo "   captured $(wc -l < "${OUT_DIR}/ground_truth_shop.txt") log records"

echo ">> [12] back up log, take offline, copy files out"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"BACKUP LOG ShopDB TO DISK=N'/var/opt/mssql/backup/ShopDB_log.trn' WITH INIT\""
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"ALTER DATABASE ShopDB SET OFFLINE WITH ROLLBACK IMMEDIATE\""
docker cp "${CONTAINER}:/var/opt/mssql/data/ShopDB.mdf"     "${OUT_DIR}/ShopDB.mdf"
docker cp "${CONTAINER}:/var/opt/mssql/data/ShopDB_log.ldf" "${OUT_DIR}/ShopDB_log.ldf"
docker cp "${CONTAINER}:/var/opt/mssql/backup/ShopDB_log.trn" "${OUT_DIR}/ShopDB_log.trn"
docker exec "${CONTAINER}" bash -c "${SQLCMD} -Q \"ALTER DATABASE ShopDB SET ONLINE\"" || true

echo ">> done:"
ls -la "${OUT_DIR}" | grep -i shop

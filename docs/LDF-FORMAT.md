# The SQL Server transaction log (`.ldf`) format — reverse‑engineered notes

The `.ldf` format is proprietary and undocumented. Everything here was determined
**empirically** against **SQL Server 2022** on Linux, using the engine's own
`fn_dblog()` / `[Log Record]` output as ground truth (see `tools/testdata/`). Offsets
and encodings marked *verified* are backed by tests in `SqlLogAnalyzer.Tests`.

Byte order is little‑endian throughout.

---

## 1. Physical file layout

```
+----------------------+  offset 0
| File header page     |  8 KB (0x2000)
+----------------------+  offset 0x2000
| Log blocks …         |  the log body
+----------------------+
```

- **Log blocks** begin at `fileOffset = 0x2000 + BlockNumber × 512`, where
  `BlockNumber` is the middle group of an LSN. *(Verified: a record whose LSN block is
  `0x1C0` lives at `0x2000 + 0x1C0·512 = 0x3A000`.)*
- A **log block** is a run of 512‑byte sectors. Block header (partial):

  | Offset | Size | Meaning |
  | ---: | ---: | --- |
  | +0x08 | 4 | format marker `0x10000003` (low 28 bits stable; top bits are parity) |
  | +0x0C | 4 | VLF sequence number (LSN high group) *(verified)* |
  | +0x10 | 4 | block number (LSN middle group) *(verified)* |

### 1.1 Sector parity stamp (torn‑write protection)

**The first byte of every 512‑byte sector is a parity/stamp byte** (observed values
`0x40`, `0x48`, `0x50`), not log content. Where a log record crosses a sector boundary,
the content byte at that boundary is overwritten by the stamp. *(Verified: a deleted
row whose `nvarchar` value straddled `0x3A200` decoded as `Lo@g tenure` instead of
`Long tenure` — the `0x6E` `'n'` was replaced by the `0x40` stamp.)*

The scanner therefore **flags any row image that crosses a sector boundary**
(`RecoveredRow.SpansSectorBoundary`). Reconstructing the displaced byte from wherever
SQL Server preserves it is on the [roadmap](ROADMAP.md).

---

## 2. Log record header (DML row operations)

Layout of a `LOP_INSERT_ROWS` / `LOP_DELETE_ROWS` record, from the record start.
*(Verified across 5 inserts + 2 deletes across two transactions.)*

| Offset | Size | Meaning |
| ---: | ---: | --- |
| 0x00 | 2 | (record framing) |
| 0x02 | 2 | **fixed‑length marker `0x003E`** — used to find record starts *(verified)* |
| 0x04 | 4 | current LSN — VLF sequence *(verified)* |
| 0x08 | 4 | current LSN — block number *(verified)* |
| 0x0C | 2 | **previous** record's slot — a back-link, **not** this record's slot *(verified across two datasets)* |
| 0x10 | 4 | **transaction id (low)** — same offset for every record type *(verified)* |
| 0x14 | 2 | transaction id (high) |
| 0x16 | 1 | **operation code**: `0x02`=INSERT_ROWS, `0x03`=DELETE_ROWS, `0x04`=MODIFY_ROW, `0x80`=BEGIN_XACT *(verified)* |
| 0x17 | 1 | context (`0x01` = `LCX_HEAP`) *(verified)* |
| 0x18 | 4 | **data page number** — the row's page in the .mdf *(verified)* |
| 0x1C | 2 | **data file id** *(verified)* |
| 0x1E | 2 | **slot** on the data page *(verified)* |
| … | | flag bits, previous‑LSN back‑link, reserve, RowLog Contents descriptors |

The `(file, page, slot)` triple (offsets 0x18/0x1C/0x1E) is the row's physical address.
For a heap it is stable across the row's life, so it correlates a row's INSERT, MODIFY
and DELETE records — the key to UPDATE reconstruction.

After the fixed header and the RowLog Contents descriptors comes the **row image**
(`[RowLog Contents 0]`). The header length before the image was 72 bytes for INSERT and
68 bytes for DELETE in the heap case observed (the difference is the width of the
content‑length fields).

### 2.2 LOP_MODIFY_ROW body (in-place UPDATE)

An in-place fixed-column update logs only the bytes that changed, at these offsets from
the record start *(verified for single-region heap modifications)*:

| Offset | Size | Meaning |
| ---: | ---: | --- |
| 0x38 | 2 | offset of the change **within the row** |
| 0x3A | 2 | length of the changed region (L) |
| 0x4C | L | old bytes (`[RowLog Contents 0]`) |
| 0x4C + roundup(L,4) | L | new bytes (`[RowLog Contents 1]`) |

Because only the differing bytes are logged, a delta is decoded to a value by overlaying
it onto the row's full image (found via the Page:Slot triple) and re-decoding — never by
guessing the untouched bytes.

### 2.3 LOP_BEGIN_XACT (transaction metadata)

| Offset | Size | Meaning |
| ---: | ---: | --- |
| 0x02 | 2 | fixed-length marker `0x004C` (distinguishes BEGIN_XACT from DML's `0x003E`) |
| 0x10 | 4 | transaction id (low) |
| 0x16 | 1 | operation `0x80` |
| 0x18 | 2 | **SPID** (session id) *(verified)* |
| 0x28 | 8 | **begin time** as a `datetime` (ticks then days) *(verified)* |
| 0x4E | 2 | transaction name length in bytes |
| 0x54 | — | transaction name (UTF-16) |

Joining a DML record's transaction id (0x10) to the begin record gives each change a
**timestamp and session**, which also powers date-range filtering.

### 2.1 The LSN slot is not stored in the record

A record's own slot (the third LSN group) is **not** a field in its header — offset 0x0C
holds the *previous* record's slot (a back‑link). The current slot is the record's
ordinal among **all** log records in its block, which a targeted scan does not
enumerate. The reader therefore reports LSNs at **block granularity**
(`vlf:block:????`); the VLF and block are exact. *(Verified: reading offset 0x0C as the
slot produced values one step behind fn_dblog across both datasets.)*

---

## 3. Physical data record (the row image)

This is the format of an in‑row data record on a data page **and** of the row image
carried by INSERT/DELETE log records — which is what makes deleted‑row recovery
possible. Implemented in `DataRecordParser`.

```
[0]      Status Bits A
[1]      Status Bits B
[2..4)   ushort  columnCountOffset  (end of the fixed-length region)
[4..F)   fixed-length column data
[F..F+2) ushort  column count (N)
[F+2..]  NULL bitmap, ceil(N/8) bytes
(if Status A bit 5 set:)
[..]     ushort  variable column count (M)
[..]     M × ushort  variable-column end offsets (high bit 0x8000 = off-row pointer)
[..]     variable-length column data
```

**Status Bits A**: bits 1‑3 = record type (0 = primary); bit 4 = has NULL bitmap;
bit 5 = has variable columns; bit 6 = has versioning.

Notes learned the hard way:

- **Bit columns are bit‑packed**: consecutive `bit` columns share one byte in the fixed
  region. *(Verified: two adjacent `bit`s decoded from bits 0 and 1 of a single byte.)*
- **Trailing NULL variable columns are omitted** from the variable section entirely;
  non‑trailing NULLs keep their (zero‑length) offset slot. The NULL bitmap is
  authoritative. *(Verified.)*
- **The record's own column count is authoritative — including for INSERT images.**
  Measured across all three datasets (114 INSERT and 20 DELETE images), the field at
  `columnCountOffset` always equalled the number of columns the row was written with.
  It sizes the NULL bitmap, and therefore fixes where the variable‑length section
  begins, so it must be read from the record rather than assumed from the schema: a row
  written under a different layout than the one supplied would otherwise have its whole
  variable section misplaced. *(Verified — an earlier note here claimed INSERT images
  stored `columnCountOffset` in this field instead; that is not what the bytes show.)*

### 3.1 What `ALTER TABLE` does to the layout

Verified against `sys.system_internals_partition_columns` on SQL Server 2022 (dataset 3).
`ADD COLUMN` and `DROP COLUMN` are **metadata‑only**: existing rows are never rewritten,
so one table's log holds row images in as many physical layouts as it has had shapes.

- **`DROP COLUMN` reserves the column's storage forever** (until a rebuild). A
  fixed‑length column keeps its byte range — a hole that every subsequently inserted row
  still pays for — a variable‑length column keeps its ordinal in the offset array, and
  both keep their NULL‑bitmap bit and their place in the record's column count. The
  dropped column even keeps its *data* in rows written before the drop, and an UPDATE
  that rewrites such a row leaves those bytes untouched. *(Verified: dropping a `real`
  left `leaf_offset` 25 occupied with `is_dropped = 1`, and the recovered data was still
  readable there afterwards.)*
- **`ADD COLUMN` appends, never backfills.** A fixed‑length column goes after the current
  end of the fixed region, not into a hole a dropped column left; a variable‑length
  column takes the next free ordinal. *(Verified: after dropping a 4‑byte `real` at
  offset 25, a new `tinyint` landed at offset 58, not 25.)*
- **The two DDL verbs move the discriminators differently**, which is what makes layouts
  separable from a row image alone: `DROP` changes neither the fixed‑region size nor the
  column count, while `ADD` always raises the count (and the size too, for a fixed type).
  The count therefore never falls over a table's history, so no two of its layouts
  collide — but a drop‑only change is *invisible* in the log, and rows written on either
  side of one cannot be told apart.
- A consequence worth stating plainly: dropping a 4‑byte column and adding 1 + 3 bytes of
  new ones leaves the fixed‑region size **unchanged**, so matching on size alone silently
  accepts rows of the wrong vintage. Dataset 3 is built to reproduce exactly that.

---

## 4. Data‑type encodings (all *verified*)

| Type | Storage |
| --- | --- |
| `tinyint` / `smallint` / `int` / `bigint` | 1/2/4/8‑byte little‑endian (signed except tinyint) |
| `bit` | one bit within a packed byte |
| `real` / `float` | 4/8‑byte IEEE‑754 |
| `smallmoney` / `money` | 4/8‑byte **plain little‑endian** integer of ten‑thousandths |
| `decimal` / `numeric(p,s)` | 1 sign byte (`01`=+) then little‑endian mantissa; value = mantissa / 10ˢ. Size: 5/9/13/17 bytes for p≤9/19/28/38 |
| `date` | 3‑byte day count since `0001‑01‑01` |
| `time(s)` | 3–5 bytes; integer of 10⁻ˢ‑second units since midnight |
| `smalldatetime` | **`[minutes:2][days‑since‑1900:2]`** — time first |
| `datetime` | **`[⅟₃₀₀‑sec ticks:4][days‑since‑1900:4]`** — time first |
| `datetime2(s)` | `[time(s)][date:3]` |
| `datetimeoffset(s)` | `[datetime2 (UTC)][offset‑minutes:2]` |
| `uniqueidentifier` | 16 bytes; matches .NET `Guid` byte order |
| `char`/`nchar` | fixed, space‑padded (single‑byte / UTF‑16LE) |
| `varchar`/`nvarchar` | variable (single‑byte / UTF‑16LE) |
| `binary`/`varbinary` | raw bytes |

The two encodings that most references get wrong (and that the row images proved):
**`money` is a plain little‑endian int64** (not dword‑swapped on disk), and **`datetime`
/ `smalldatetime` store the time portion *before* the date portion.**

---

## 5. What is parsed now, and what is not

Parsed and verified: INSERT / DELETE row images; **LOP_MODIFY_ROW UPDATE deltas**
(reconstructed to typed old/new values via Page:Slot correlation); **LOP_BEGIN_XACT**
transaction begin time, SPID and name (→ per-change timestamps + date-range filtering).

Not yet parsed:

- `LOP_MODIFY_COLUMNS` — variable-length / multi-column UPDATE deltas (fixed-column
  in-place updates via `LOP_MODIFY_ROW` are done).
- User **SID → login name** mapping (the SID needs the server to resolve; the SPID is
  surfaced today).
- DDL operations (`CREATE` / `ALTER` / `DROP`) **as log records**. The *effect* of
  `ALTER TABLE ADD`/`DROP COLUMN` on the row layout is handled (see §3.1) by replaying
  the DDL the caller supplies; what is not done is recovering that DDL history from the
  log itself, so a table altered without a migration script to hand still needs its
  layouts described by hand.
- Layouts produced by a **table or clustered‑index rebuild**, which is what actually
  reclaims dropped columns' space and compacts the layout. No layout derived from DDL
  alone can predict the result.
- Multi‑VLF traversal and per‑VLF sequencing for large, wrapped logs.
- Sector‑stamp byte reconstruction.
- Off‑row LOB / row‑overflow (`text`, `ntext`, `image`, `(max)` spilled off‑row).
- `AllocUnitId` → object/table resolution from the log alone (today the caller supplies
  the schema; MODIFY deltas are attributed to a table via Page:Slot correlation).

See [`ROADMAP.md`](ROADMAP.md).

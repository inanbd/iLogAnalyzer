# Architecture

## Design goals

1. **The decoder is the crown jewel and must be trustworthy.** The physical‑record and
   type decoders live in `SqlLogAnalyzer.Core` with **no third‑party dependencies**
   (only first‑party `System.Memory` and `System.Text.Json`), so they can be audited
   and unit‑tested in isolation against real SQL Server bytes.
2. **The engine is reusable across front ends.** The same `Core` library backs the
   cross‑platform CLI and the Windows WPF app. `Core` targets `netstandard2.0` so it can
   also be consumed from .NET Framework hosts.
3. **Honesty over false confidence.** Where the raw format is uncertain (e.g. sector
   parity stamps), the engine flags the result rather than silently returning
   possibly‑wrong data.

## Layers (bottom to top)

```
Primitives      SpanReader, Hex            little-endian byte reading
   │
Schema          SqlDataType, ColumnSchema, TableSchema, SchemaJsonLoader
   │            (what a table looks like physically)
TypeSystem      SqlValue, SqlTypeReader    raw bytes  ->  typed values
   │
Records         DataRecordParser, DataRecord   row image  ->  columns
   │            (the physical FixedVar record format)
Logging         TransactionLogFile, LogBlock, LogSequenceNumber, LogOperation,
   │            PageSlot, TransactionId, TransactionInfo
   │            (the .ldf container + log-record framing + transaction metadata)
Analysis        LogScanner, LogAnalyzer, RecoveredRow, RawRowModification,
                RowReconstructor, UpdateEvent, RecoveryScriptWriter
                (find + classify + decode + reconstruct updates + recover)
```

Each layer depends only on the ones below it.

### Scanning very large logs

A `.ldf` can be hundreds of GB — far more than a `byte[]`/`Span` can address (~2 GB) or
than fits in RAM. So the file is never loaded whole. `LogScanner.ScanAll` streams it in
bounded, overlapping windows (64 MB of candidate starts per read, plus a small back/forward
context so a record straddling a window edge is still fully readable and emitted exactly
once), running the image / MODIFY / BEGIN_XACT detectors together in a **single I/O pass**.
Memory stays fixed (one reused buffer) regardless of file size; only the matched results
grow. In-memory buffers (tests, small logs) scan directly with the same detectors.

### Core types

| Type | Responsibility |
| --- | --- |
| `SpanReader` | Forward‑only little‑endian reader over `ReadOnlySpan<byte>`. |
| `TableSchema` / `ColumnSchema` | Physical description of a table (column order, fixed vs. variable, storage sizes). Built fluently or from JSON. |
| `SqlTypeReader` | Decodes one column's bytes to a `SqlValue` (typed value + display + `ToSqlLiteral`). |
| `DataRecordParser` | Decodes a full physical record (status bits → fixed region → NULL bitmap → variable region), incl. bit‑packing and the column‑count clamp. |
| `TransactionLogFile` | References a `.ldf`/`.trn` by path + length WITHOUT reading it (so files &gt; 2 GB are fine), or wraps an in‑memory buffer for tests. Also streams log‑block enumeration. |
| `LogScanner` | Finds row images, MODIFY deltas and BEGIN_XACT metadata in ONE streamed pass; confirms images via the log‑record header; returns `RecoveredRow`s (operation, LSN, Page:Slot, txn id), `RawRowModification`s and `TransactionInfo`. |
| `RowReconstructor` | Replays MODIFY deltas onto a row's real image (Page:Slot‑correlated) to recover typed old→new UPDATE values, gated by a per‑delta consistency check. |
| `RecoveryScriptWriter` | Emits `INSERT` statements that restore deleted rows, and `UPDATE` statements that revert reconstructed changes. |
| `LogAnalyzer` | Convenience façade: register tables, analyze a file, get an `AnalysisResult`. |

## Why a "scanner" rather than a strict sequential parser?

Fully parsing every `LOP_*` log record — across SQL Server versions, compression modes,
and page types — is the multi‑year effort commercial vendors have invested in. Rather
than claim that, the scanner takes a **precision‑first** approach that is fully
validated for the DML‑recovery use case:

1. Find a byte run that is structurally a physical data record for one of the known
   tables (status byte + fixed‑region size match).
2. Confirm it by locating the enclosing DML log‑record header (fixed‑length marker +
   operation code + context). This eliminates false positives and yields the operation
   and LSN.
3. Decode with the verified `DataRecordParser`.

This trades some recall (records whose header we can't frame are skipped) for high
precision and correctness — the right trade for data recovery, where a wrong row is
worse than a missing one. Recall improvements are tracked in the [roadmap](ROADMAP.md).

## Testing strategy

- **Golden bytes, two datasets.** Real row images captured from SQL Server 2022
  (`fn_dblog`) are committed as fixtures (`tests/…/Fixtures/*.txt`) and decoded in tests
  that assert the exact inserted values. `RecoveryTest` covers every supported type plus
  NULLs/empties/negatives/Unicode; `ShopDB` adds an identity column, a non‑`dbo` schema,
  `decimal(38,10)` beyond `System.Decimal`, NULL fixed columns, a non‑trailing NULL
  variable column, a pure fixed‑length record, an embedded quote, and an emoji.
- **Live round trip.** `tools/testdata/verify_restore.sh` runs the generated recovery
  script back into SQL Server and confirms the rows return — end‑to‑end proof, not just
  decode assertions.
- **Negative paths.** Random bytes and `.mdf` input are asserted to produce zero rows
  (no phantom recoveries).
- **Synthetic log.** `LogScannerTests` builds an in‑memory log (header page + a minimal
  valid log‑record header + a real row image) so the scanner's framing is covered
  without committing a multi‑megabyte `.ldf`.
- **Reproducible oracle.** `tools/testdata/` regenerates everything from a Dockerized
  SQL Server, so the fixtures can be refreshed and the format claims re‑verified.

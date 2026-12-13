# 1. Store data in DuckDB

## Status

Accepted

## Context

The pipeline runs as a short-lived console job with no server available. It needs to keep spill history
and recent rainfall between runs, and later to aggregate them for export and model training.

## Decision

Use a single DuckDB file, accessed through DuckDB.NET.

## Consequences

- There is nothing to host or pay for, and the whole state is one file.
- Aggregations over rainfall and spill history are fast and written in SQL.
- Only one process can write at a time, which suits one scheduled job.
- The file has to be carried from one run to the next by the job itself. It is not committed to Git.
- Writes delete matching rows and insert the new ones, so no primary key indexes are kept.
  Uniqueness of spill events is guaranteed by the detector and covered by tests.

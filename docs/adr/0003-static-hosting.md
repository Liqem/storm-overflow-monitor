# 3. Host as static files updated by a scheduled job

## Status

Accepted

## Context

The site has to stay online at no cost, with no server to look after. The data changes about hourly.

## Decision

A scheduled GitHub Actions job runs the pipeline and writes JSON files, to be served from GitHub Pages.
The database is carried between runs as a release asset.

History is split into 128 files by a hash of the overflow id, and rainfall into one file per gauge, so
opening an overflow downloads a few small files rather than everything.

## Consequences

- Nothing runs between updates, so there is nothing to pay for or patch.
- Data on the site can be an hour or more old. The export records when it was made and when each source
  last succeeded, so the site can say so.
- Scheduled runs are best effort: they can be late, and stop after 60 days without repository activity.
- A release asset is a simple store, not a database service. Runs are serialised, the new copy is
  uploaded before old ones are removed, and a failed download stops the job.

# Storm Overflow Monitor

Tracks sewage storm overflow discharges in England and Scotland and links them to nearby rainfall.

Work in progress. The pipeline runs hourly on GitHub Actions; the web app and risk model are not built yet.

## Data sources

All endpoints were checked on 13 December 2026. Their addresses are in
[appsettings.json](src/StormOverflow.Ingestion/appsettings.json).

| Source | Used for | Licence and attribution | Limits |
|---|---|---|---|
| [National Storm Overflow Hub](https://www.streamwaterdata.co.uk/pages/storm-overflows-data) (Stream) | Overflow status for Anglian, Northumbrian, Severn Trent, South West, Southern, Thames, United Utilities, Wessex and Yorkshire Water | CC BY 4.0, credit each water company | No published request limit found |
| [Scottish Water overflow map API](https://www.scottishwater.co.uk/Help-and-Resources/Open-Data/Overflow-Map-Data) | Overflow status in Scotland | "Open license"; Scottish Water must be cited | Asks users to respect rate limits and cache |
| [Environment Agency flood-monitoring API](https://environment.data.gov.uk/flood-monitoring/doc/rainfall) | Rainfall in England | Open Government Licence v3. This uses Environment Agency rainfall data from the real-time data API (Beta) | No numeric limit published |
| [SEPA time series service](https://timeseriesdoc.sepa.org.uk/api-documentation/before-you-start/what-controls-there-are-on-access) | Rainfall in Scotland | Open Government Licence, credit SEPA | Daily credit allowance; anonymous access has 5000 |

SEPA asks web products to register. The pipeline batches its requests, and can send a `Referer`
header (`Ingestion:SepaReferer`) to get its own allowance.

## How it runs

[Update data](.github/workflows/update-data.yml) runs every hour: it restores the database, runs the
pipeline, saves the database again and exports the files the web app will read.
The database is kept as an asset on a release tagged `state`, so it never enters Git history.

GitHub can delay or skip scheduled runs, and disables them in a repository with no activity for 60 days.

## Run it locally

You need the .NET 10 SDK.

```sh
dotnet test
dotnet run --project src/StormOverflow.Ingestion -- --Ingestion:DatabasePath=data/storm.duckdb
```

A run fetches every source, records spills in DuckDB and matches each overflow to its nearest rain
gauges. Add `--Ingestion:ExportDirectory=snapshot` to write the JSON files. It is safe to repeat.
A source that fails is logged and skipped, and the run only returns an error if no overflow feed could
be read.

On Windows, keep the repository in a short path such as `C:\dev`. The test runner fails to start if
the path to the build output is too long.

## Layout

| Path | Contents |
|---|---|
| `src/StormOverflow.Core` | Overflows, spill detection, gauge matching |
| `src/StormOverflow.Ingestion` | Feed and rainfall clients, DuckDB storage, pipeline |
| `tests/` | xUnit tests, using made-up fixtures and no network |
| `docs/adr/` | Decision records |

## Limitations

- The overflow data is near real time and has not been audited. Monitors can be offline or give false alerts.
- The live feeds only describe the latest one or two events, so history builds up from repeated runs.
  A spill that starts and ends between two runs can be missed if a later one replaces it in the feed.
- Some spill times are estimates, and are flagged as such in the database.
- Welsh Water has no feed on the Hub, so its overflows are not included.
- Overflows with no rain gauge within 20 km are not matched to one.

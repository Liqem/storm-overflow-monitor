# Storm Overflow Monitor

Tracks sewage storm overflow discharges in England and Scotland and links them to nearby rainfall.

**[Open the live map](https://liqem.github.io/storm-overflow-monitor/)**

The map shows which overflows were spilling at the last update or did in the 24 hours before it. Open one to see its spills
against rainfall from a nearby gauge, or filter by water company, river and date.

For quiet overflows in England it also shows an estimate of the chance of a spill in the next 24 hours.

## Spill risk estimate

A logistic regression on recent rainfall and each overflow's spill history, trained with ML.NET and tested
on January to September 2026, a period it did not learn from.

| Method | Flags followed by a spill | Spills caught |
|---|---|---|
| This model, flagging from 10% | 24.5% | 46.4% |
| "It spilled the last time it rained this much" | 30.6% | 20.6% |

Made to catch the same 20.6% as the simple rule, the model's flags were right 40.9% of the time. It is an
estimate, not a forecast: it does not know what rain is coming, and most flags are not followed by a spill.
The details are in the [decision record](docs/adr/0004-spill-risk-model.md).

## Data sources

All endpoints were checked on 13 December 2026. Their addresses are in
[appsettings.json](src/StormOverflow.Ingestion/appsettings.json).

| Source | Used for | Licence and attribution | Limits |
|---|---|---|---|
| [National Storm Overflow Hub](https://www.streamwaterdata.co.uk/pages/storm-overflows-data) (Stream) | Overflow status for Anglian, Northumbrian, Severn Trent, South West, Southern, Thames, United Utilities, Wessex and Yorkshire Water | CC BY 4.0, credit each water company | No published request limit found |
| [Scottish Water overflow map API](https://www.scottishwater.co.uk/Help-and-Resources/Open-Data/Overflow-Map-Data) | Overflow status in Scotland | "Open license"; Scottish Water must be cited | Asks users to respect rate limits and cache |
| [Environment Agency flood-monitoring API](https://environment.data.gov.uk/flood-monitoring/doc/rainfall) | Rainfall in England | Open Government Licence v3. This uses Environment Agency rainfall data from the real-time data API (Beta) | No numeric limit published |
| [Environment Agency storm overflow start and stop data](https://environment.data.gov.uk/dataset/e9677ac1-fd32-4ceb-88a0-2735be5f27c7) | Past spills in England, for training | Open Government Licence v3 | Annual downloads; 2026 runs to September |
| [Environment Agency hydrology API](https://environment.data.gov.uk/hydrology/doc/reference) | Past rainfall in England, for training | Open Government Licence v3 | No numeric limit published |
| [SEPA time series service](https://timeseriesdoc.sepa.org.uk/api-documentation/before-you-start/what-controls-there-are-on-access) | Rainfall in Scotland | Open Government Licence, credit SEPA | Daily credit allowance; anonymous access has 5000 |

SEPA asks web products to register. The pipeline batches its requests, and can send a `Referer`
header (`Ingestion:SepaReferer`) to get its own allowance.

## How it runs

[Update data](.github/workflows/update-data.yml) is scheduled hourly, but GitHub often delays it, so updates
usually arrive every 3 to 10 hours. Each run restores the database, runs the
pipeline, saves the database again, exports JSON files and publishes them with the web app to GitHub Pages.
There is no server: the browser reads those files directly.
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

To retrain the model:

```sh
dotnet run -c Release --project src/StormOverflow.Ingestion -- train
```

This downloads about 500 MB into `data/training`, which takes around 20 minutes the first time, and writes
`src/StormOverflow.Model/model.json`.

For the web app you also need Node 24. Put an export where the development server can find it,
then start it:

```sh
dotnet run --project src/StormOverflow.Ingestion -- --Ingestion:DatabasePath=data/storm.duckdb --Ingestion:ExportDirectory=web/public/data
cd web
npm ci
npm start
```

Checks for the web app, from the `web` folder:

```sh
npm test -- --no-watch
npm run lint
npm run build:pages
npx playwright install chromium
npm run e2e
npm run lighthouse
```

## Layout

| Path | Contents |
|---|---|
| `src/StormOverflow.Core` | Overflows, spill detection, gauge matching |
| `src/StormOverflow.Model` | History files, features, training, evaluation and the trained model |
| `src/StormOverflow.Ingestion` | Feed and rainfall clients, DuckDB storage, pipeline |
| `web/` | Angular app: map, filters and history chart |
| `tests/` | xUnit tests, using made-up fixtures and no network |
| `docs/adr/` | Decision records |

## Limitations

- The overflow data is near real time and has not been audited. Monitors can be offline or give false alerts.
- The live feeds only describe the latest one or two events, so history builds up from repeated runs.
  A spill that starts and ends between two runs can be missed if a later one replaces it in the feed.
- Some spill times are estimates, and are flagged as such in the database.
- The date filter reaches back 90 days, and history from before collection began is incomplete.
- Each overflow's rainfall comes from a nearby gauge, which may not reflect rain over the sewers that feed it.
- The map's background tiles come from OpenStreetMap's public server, which suits light traffic only.
- Welsh Water has no feed on the Hub, so its overflows are not included.
- Overflows with no rain gauge within 20 km are not matched to one.
- The risk estimate was tested on checked rainfall records, but runs on unchecked real-time readings. Its
  live accuracy has not been measured.
- It uses no rainfall forecast, and above 50% it overstates the chance.
- Offline monitors are not marked in the published history, so they count as days without a spill.
- There is no estimate for Scotland, or for overflows without history or recent rainfall.

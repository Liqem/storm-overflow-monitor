# 4. Estimate spill risk with logistic regression

## Status

Accepted

## Context

The site should point at overflows that may spill next, in a way that can be explained to a visitor and
checked against something simpler. There is rainfall from nearby gauges and, for England, the Environment
Agency's published start and stop times of past spills.

## Decision

Estimate the chance that a quiet, monitored overflow spills in the next 24 hours, with logistic regression
in ML.NET on five inputs: rain in the last 6 hours, rain in the last 24 hours, rain in the 6 days before
that, hours since the last spill ended (capped at 720), and the share of past days on which this overflow
spilled. No rainfall forecast is used.

Overflows already spilling are left out of both training and use. Including them would make the scores look
far better while saying nothing useful.

The data is split by time, never shuffled:

| Period | Use |
|---|---|
| March 2024 to June 2025 | Fitting the weights |
| July to December 2025 | Choosing the cut-off for "higher risk" (10%) |
| January to September 2026 | Testing, once |

It is compared with a rule that needs no model: an overflow is flagged if it spilled the last time it
rained at least this much in 24 hours.

## Results

12,470 overflows and 902 rain gauges, with 5,105,774 training cases and 3,014,137 test cases.
A spill followed in 4.2% of test cases.

| On the test period | Precision | Recall | F1 |
|---|---|---|---|
| Logistic regression, flagging from 10% | 24.5% | 46.4% | 0.320 |
| Baseline rule | 30.6% | 20.6% | 0.246 |
| Logistic regression, at the baseline's recall | 40.9% | 20.6% | |

Expected calibration error is 0.4% over ten bands, and the Brier score is 0.035.

## Consequences

- The model finds more than twice as many spills as the rule, at the cost of more false alarms. At equal
  recall it is right more often. Most flags are still not followed by a spill, so the app says "higher
  risk", never "will spill".
- The low calibration error is mostly the many low estimates. Above 50% the model is too confident: for
  estimates between 70% and 80%, a spill followed 63% of the time.
- The test used the Environment Agency's checked rainfall records. The live site uses unchecked real-time
  readings, and its live accuracy has not been measured.
- A monitor that was offline looks the same in the history as an overflow that did not spill.
- There is no published history for Scotland, so no estimates there.
- The model is retrained by hand (`train`), and `model.json` is committed so that every run scores with a
  version that can be reviewed.

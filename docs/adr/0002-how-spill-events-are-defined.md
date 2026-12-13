# 2. How spill events are defined

## Status

Accepted

## Context

No feed publishes a history. Each gives a current status and the times of the latest one or two events.
Companies differ in which of those fields they fill in, monitors go offline, and runs can be hours apart.

## Decision

A spill event is one continuous discharge from one overflow, with a start and, once it is over, an end.

- Times reported by the feed are used whenever they exist.
- Events that overlap or touch are merged into one, so a repeated or revised report never adds a second event.
- Reports with no duration, a negative duration or a time more than 15 minutes in the future are ignored.
- An event with no reported start takes the time it was first seen, and is flagged as an estimate.
- When a discharge stops and no end is reported, the status change time is used if it is later than the
  last time the discharge was seen. Otherwise the last sighting is used. Either is flagged as an estimate,
  and a reported time replaces it if one appears.
- A monitor going offline does not end an event, because it says nothing about the discharge.
- If a new start is later than our last sighting of an open event, the earlier one is closed and a new
  one begins.

## Consequences

- Running the pipeline twice on the same data gives the same result.
- Durations built from estimates are lower bounds or approximations, and can be told apart.
- Short events that happen entirely between runs, and are replaced in the feed before the next one, are missed.
- This is not the Environment Agency's 12/24 hour spill counting method, so counts will differ from
  annual returns.

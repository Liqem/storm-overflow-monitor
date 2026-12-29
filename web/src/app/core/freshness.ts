import { formatDateTime } from './format';
import { StatusFile } from './models';

/**
 * The data job is scheduled hourly, but GitHub often starts it hours late: over 50 runs in December
 * 2026 the longest gap was 10.6 hours. Warn only when the data is older than that.
 */
export const STALE_AFTER_MS = 12 * 60 * 60 * 1000;

/** How long an overflow can be absent from its feed, as of the last update, before the panel says so. */
export const MISSING_FROM_FEED_AFTER_MS = 3 * 60 * 60 * 1000;

export function warnings(status: StatusFile, now: number): string[] {
  const messages: string[] = [];

  if (now - Date.parse(status.generatedAt) > STALE_AFTER_MS) {
    messages.push(
      `This data is out of date. It was last updated ${formatDateTime(status.generatedAt)}.`,
    );
  }

  for (const source of status.sources.filter((s) => !s.succeeded)) {
    const since = source.lastSuccess
      ? `Showing what it sent on ${formatDateTime(source.lastSuccess)}.`
      : 'No data from it is shown.';
    messages.push(`${source.name} was unavailable at the last update. ${since}`);
  }

  return messages;
}

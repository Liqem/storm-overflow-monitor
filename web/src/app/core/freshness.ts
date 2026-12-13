import { formatDateTime } from './format';
import { StatusFile } from './models';

/** The data job runs hourly and GitHub can delay it, so allow two missed runs before warning. */
export const STALE_AFTER_MS = 3 * 60 * 60 * 1000;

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

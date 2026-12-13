const dateTime = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Europe/London',
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
});

const date = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Europe/London',
  day: 'numeric',
  month: 'short',
});

/** UK local time, which is what visitors will compare against. */
export function formatDateTime(value: string | number): string {
  return dateTime.format(new Date(value));
}

export function formatDay(value: string | number): string {
  return date.format(new Date(value));
}

export function formatDuration(milliseconds: number): string {
  const minutes = Math.max(0, Math.round(milliseconds / 60_000));
  if (minutes < 60) {
    return `${minutes} min`;
  }

  const hours = Math.floor(minutes / 60);
  if (hours < 48) {
    return `${hours} h ${minutes % 60} min`;
  }

  return `${Math.floor(hours / 24)} days ${hours % 24} h`;
}

/** A share from 0 to 1 as a whole percentage, without claiming certainty at either end. */
export function formatPercent(share: number): string {
  if (share < 0.01) {
    return 'under 1%';
  }

  return share > 0.99 ? 'over 99%' : `${Math.round(share * 100)}%`;
}

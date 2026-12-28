export const number = (value: number | null | undefined): string =>
  value == null ? '—' : new Intl.NumberFormat('en', { maximumFractionDigits: 1 }).format(value);
export const date = (value: string | null | undefined): string =>
  value
    ? new Intl.DateTimeFormat('en', { month: 'short', day: 'numeric', year: 'numeric' }).format(
        new Date(value),
      )
    : 'No record';
export const size = (value: number | null | undefined): string => {
  if (value == null) return 'Unknown';
  if (value >= 1024 ** 4) return `${number(value / 1024 ** 4)} TB`;
  if (value >= 1024 ** 3) return `${number(value / 1024 ** 3)} GB`;
  if (value >= 1024 ** 2) return `${number(value / 1024 ** 2)} MB`;
  if (value >= 1024) return `${number(value / 1024)} KB`;
  return `${number(value)} ${value === 1 ? 'byte' : 'bytes'}`;
};
export const titleCase = (value: string): string => value.charAt(0).toUpperCase() + value.slice(1);
export const dateTime = (value: string | null | undefined): string =>
  value
    ? new Intl.DateTimeFormat('en', { dateStyle: 'medium', timeStyle: 'short' }).format(
        new Date(value),
      )
    : 'No record';

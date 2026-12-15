import { ApiError } from '../api/client';

export const errorMessage = (error: unknown) => {
  if (typeof error === 'string') {
    return error;
  }
  return error instanceof ApiError || error instanceof Error
    ? error.message
    : 'Request failed.';
};

export const when = (value: string) => new Date(value).toLocaleString();

/** A runtime failure can be a multi-line body. Keep the first line and a bound. */
export const oneLine = (value: string, max = 240) => {
  const line = value.split(/\r?\n/)[0].trim();
  return line.length > max ? `${line.slice(0, max)}…` : line;
};

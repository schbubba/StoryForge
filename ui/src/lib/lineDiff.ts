export type DiffLineKind = 'same' | 'added' | 'removed';

export interface DiffLine {
  kind: DiffLineKind;
  text: string;
}

export interface LineDiffResult {
  lines: DiffLine[];
  added: number;
  removed: number;
}

const MAX_LINES = 20_000;
const MAX_PAIRS = 4_000_000;

export class LineDiffTooLargeError extends Error {
  constructor() {
    super('The line diff is too large to display.');
    this.name = 'LineDiffTooLargeError';
  }
}

function splitLines(text: string) {
  if (text.length === 0) {
    return [];
  }
  return text.replace(/\r\n?/g, '\n').split('\n');
}

/** Deterministic line diff with bounded work for the browser. */
export function diffLines(before: string, after: string): LineDiffResult {
  const oldLines = splitLines(before);
  const newLines = splitLines(after);
  if (oldLines.length > MAX_LINES || newLines.length > MAX_LINES) {
    throw new LineDiffTooLargeError();
  }

  let start = 0;
  while (
    start < oldLines.length &&
    start < newLines.length &&
    oldLines[start] === newLines[start]
  ) {
    start += 1;
  }

  let oldEnd = oldLines.length;
  let newEnd = newLines.length;
  while (
    oldEnd > start &&
    newEnd > start &&
    oldLines[oldEnd - 1] === newLines[newEnd - 1]
  ) {
    oldEnd -= 1;
    newEnd -= 1;
  }

  const oldMiddle = oldLines.slice(start, oldEnd);
  const newMiddle = newLines.slice(start, newEnd);
  const rows = oldMiddle.length + 1;
  const columns = newMiddle.length + 1;
  if (rows * columns > MAX_PAIRS) {
    throw new LineDiffTooLargeError();
  }

  const table = new Uint32Array(rows * columns);
  for (let row = oldMiddle.length - 1; row >= 0; row -= 1) {
    for (let column = newMiddle.length - 1; column >= 0; column -= 1) {
      const index = row * columns + column;
      table[index] =
        oldMiddle[row] === newMiddle[column]
          ? table[(row + 1) * columns + column + 1] + 1
          : Math.max(
              table[(row + 1) * columns + column],
              table[row * columns + column + 1],
            );
    }
  }

  const lines: DiffLine[] = [];
  for (let index = 0; index < start; index += 1) {
    lines.push({ kind: 'same', text: oldLines[index] });
  }

  let row = 0;
  let column = 0;
  while (row < oldMiddle.length && column < newMiddle.length) {
    if (oldMiddle[row] === newMiddle[column]) {
      lines.push({ kind: 'same', text: oldMiddle[row] });
      row += 1;
      column += 1;
    } else if (
      table[(row + 1) * columns + column] >=
      table[row * columns + column + 1]
    ) {
      lines.push({ kind: 'removed', text: oldMiddle[row] });
      row += 1;
    } else {
      lines.push({ kind: 'added', text: newMiddle[column] });
      column += 1;
    }
  }
  while (row < oldMiddle.length) {
    lines.push({ kind: 'removed', text: oldMiddle[row] });
    row += 1;
  }
  while (column < newMiddle.length) {
    lines.push({ kind: 'added', text: newMiddle[column] });
    column += 1;
  }

  for (let index = oldEnd; index < oldLines.length; index += 1) {
    lines.push({ kind: 'same', text: oldLines[index] });
  }

  return {
    lines,
    added: lines.filter((line) => line.kind === 'added').length,
    removed: lines.filter((line) => line.kind === 'removed').length,
  };
}

export function localDateTime(utc: string | null | undefined) {
  if (utc == null) return "";
  const date = new Date(utc);
  const local = new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 19);
  return local.endsWith(":00") ? local.slice(0, 16) : local;
}

export function utcFromLocalDateTime(value: string) {
  if (value === "") return null;
  const date = new Date(value);
  const canonical = value.length === 19 && value.endsWith(":00") ? value.slice(0, 16) : value;
  if (!Number.isFinite(date.getTime()) || localDateTime(date.toISOString()) !== canonical)
    throw new Error("Enter a valid opening or closing time in your local timezone.");
  return date.toISOString();
}

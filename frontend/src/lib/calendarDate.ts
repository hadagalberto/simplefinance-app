/**
 * Display helpers for dates that name a calendar day.
 *
 * Pluggy sends transaction dates in UTC, and a day without a time arrives as midnight UTC
 * ("2021-04-12T00:00:00.000Z"). The API keeps that value, and date-only fields such as a goal's
 * target date are stored the same way. Formatting midnight UTC in the browser's time zone shows
 * the previous day anywhere west of UTC, including all of Brazil. These helpers format such
 * values in UTC so the day stays the same, and format real timestamps in local time.
 */

const DATE_ONLY = /^\d{4}-\d{2}-\d{2}$/
const UTC_MIDNIGHT = /^\d{4}-\d{2}-\d{2}T00:00(?::00(?:\.0+)?)?(?:Z|[+-]00:?00)$/

/** True for "YYYY-MM-DD" and for midnight UTC, the two forms that mean a whole day. */
export function isCalendarDay(value: string): boolean {
  return DATE_ONLY.test(value) || UTC_MIDNIGHT.test(value)
}

/**
 * Formats `value` with `options`. A calendar day keeps its date in every time zone; any other
 * timestamp is shown in the browser's time zone. An unparseable value is returned unchanged.
 */
export function formatCalendarDate(
  value: string,
  options: Intl.DateTimeFormatOptions,
  locale: string = 'pt-BR',
): string {
  const calendarDay = isCalendarDay(value)
  const date = new Date(DATE_ONLY.test(value) ? `${value}T00:00:00Z` : value)
  if (Number.isNaN(date.getTime())) return value
  return new Intl.DateTimeFormat(locale, calendarDay ? { ...options, timeZone: 'UTC' } : options).format(date)
}

/** The "YYYY-MM-DD" value an <input type="date"> needs for a stored calendar day. */
export function toDateInputValue(value: string | null | undefined): string {
  if (!value) return ''
  if (isCalendarDay(value)) return value.slice(0, 10)
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return ''
  const month = String(date.getMonth() + 1).padStart(2, '0')
  const day = String(date.getDate()).padStart(2, '0')
  return `${date.getFullYear()}-${month}-${day}`
}

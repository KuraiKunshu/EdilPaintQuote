// Shared by generated workflows and offline boundary tests. Europe/Rome follows DST.
export const BUSINESS_TIMEZONE = 'Europe/Rome';
export const SYNC_CRON = '0 */15 7-17 * * 1-5';
export const TEN_MINUTE_CRON = '0 */10 7-17 * * 1-5';
export const PHOTO_RECOVERY_CRON = '0 0 7 * * 1-5';

export function isBusinessTime(value = new Date()) {
  const date = new Date(value);
  if (!Number.isFinite(date.valueOf())) return false;
  const parts = new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Europe/Rome', weekday: 'short', hour: '2-digit', hourCycle: 'h23',
  }).formatToParts(date);
  const weekday = parts.find(part => part.type === 'weekday')?.value;
  const hour = Number(parts.find(part => part.type === 'hour')?.value);
  return ['Mon', 'Tue', 'Wed', 'Thu', 'Fri'].includes(weekday) && hour >= 7 && hour < 18;
}

export function photoDispatchInput(body, value = new Date()) {
  if (!isBusinessTime(value) || !body || typeof body !== 'object' ||
      !/^[a-f0-9]{24}$/.test(body.cardId) || !/^[A-Fa-f0-9]{64}$/.test(body.dispatchToken)) return [];
  // The caller cannot choose recovery mode or start arbitrary cards. SQL validates this ticket.
  return [{ json: { mode: 'dispatch', cardId: body.cardId, dispatchToken: body.dispatchToken } }];
}

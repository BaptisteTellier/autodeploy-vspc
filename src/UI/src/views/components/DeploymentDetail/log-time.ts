/**
 * The engine writes "HH:MM:SS text" in the time zone of the server. Shows the line in the time zone of the browser,
 * as the dates of the page.
 */
export const localLogTime = (line: string, serverOffsetMinutes: number, browserOffsetMinutes = -new Date().getTimezoneOffset()): string => {
    const match = /^(\d\d):(\d\d)(:\d\d.*)$/s.exec(line);
    if (!match) { return line; }
    const day = 24 * 60;
    const minutes = (((Number(match[1]) * 60 + Number(match[2]) + browserOffsetMinutes - serverOffsetMinutes) % day) + day) % day;
    const two = (n: number) => String(n).padStart(2, '0');
    return `${two(Math.floor(minutes / 60))}:${two(minutes % 60)}${match[3]}`;
};

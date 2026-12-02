/**
 * Длительность цели SLA: ввод как в Usedesk («15м», «1ч 30м», «2д») или по-английски («15m», «1h 30m», «2d»);
 * просто число — минуты. Хранится в секундах.
 */
export function parseDuration(text: string): number | null {
  const value = text.trim().toLowerCase()
  if (!value) return null
  if (/^\d+$/.test(value)) return Number(value) * 60
  const units: Record<string, number> = { d: 86400, д: 86400, h: 3600, ч: 3600, m: 60, м: 60, s: 1, с: 1 }
  let total = 0
  let rest = value
  const part = /^\s*(\d+)\s*([dдhчmмsс])/
  for (let m = part.exec(rest); m; m = part.exec(rest)) {
    total += Number(m[1]) * units[m[2]]
    rest = rest.slice(m[0].length)
  }
  return rest.trim() === '' && total > 0 ? total : null
}

/**
 * Секунды → «1d 2h 30m». Обратный отсчёт (по умолчанию) — секунды, только если осталось меньше минуты;
 * exact — цель политики, без потери секунд («1m 30s»).
 */
export function formatDuration(seconds: number, exact = false): string {
  const parts: string[] = []
  let left = Math.abs(Math.round(seconds))
  for (const [unit, size] of [['d', 86400], ['h', 3600], ['m', 60]] as const) {
    if (left >= size) {
      parts.push(`${Math.floor(left / size)}${unit}`)
      left %= size
    }
  }
  if (parts.length === 0 || (exact && left > 0)) parts.push(`${left}s`)
  return parts.join(' ')
}

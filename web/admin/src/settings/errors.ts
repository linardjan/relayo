import { ApiError } from '../api/client'

/**
 * Текст ошибки с сервера (он на английском и понятен администратору) или общий.
 * У ошибок предметной области есть код — их текст показываем и при 502 («не удалось подключиться к …»);
 * у прочих 5xx (сбой сервиса, ответ прокси) текст служебный — показываем общий.
 */
export function errorText(error: unknown, fallback: string): string {
  if (!(error instanceof ApiError) || !error.message) return fallback
  return error.status < 500 || error.code ? error.message : fallback
}

#!/usr/bin/env node
// Запуск стенда разработки одной командой: Internal, Public и админка в одном окне.
// Вывод каждого процесса помечен префиксом; Ctrl+C останавливает всё.
// Инфраструктура (MS SQL, Redis, RabbitMQ, S3, Seq) должна уже работать — docker compose up -d или службы Windows.
//
//   node tools/dev.mjs              — собрать решение и запустить
//   node tools/dev.mjs --no-build   — без dotnet build (сборка уже свежая)
//   node tools/dev.mjs --whatsapp   — дополнительно шлюз WhatsApp :5400
//
// На Windows то же самое — dev.cmd в корне репозитория.

import { spawn, spawnSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const isWin = process.platform === 'win32';
const args = new Set(process.argv.slice(2));

for (const a of args) {
  if (!['--no-build', '--whatsapp'].includes(a)) {
    console.error(`Неизвестный параметр: ${a}\nДопустимо: --no-build, --whatsapp`);
    process.exit(2);
  }
}

// Подготовительный шаг: вывод сразу в консоль, при ошибке — выход.
function step(title, cmd, cmdArgs, cwd = root) {
  console.log(`\n=== ${title}`);
  // npm на Windows — это npm.cmd, без оболочки его не запустить
  const r = spawnSync(cmd, cmdArgs, { cwd, stdio: 'inherit', shell: isWin });
  if (r.status !== 0) {
    console.error(`\n${title}: ошибка (код ${r.status ?? r.signal})`);
    process.exit(1);
  }
}

const admin = path.join(root, 'web', 'admin');
const widget = path.join(root, 'web', 'widget');
const gateway = path.join(root, 'src', 'Relayo.WhatsApp');

if (!existsSync(path.join(root, '.env')))
  console.warn('Внимание: нет файла .env — скопируйте .env.example и заполните (см. README).');

if (!existsSync(path.join(admin, 'node_modules'))) step('Зависимости админки', 'npm', ['ci'], admin);
if (!existsSync(path.join(root, 'src', 'Relayo.Public', 'wwwroot', 'widget', 'core.js'))) {
  if (!existsSync(path.join(widget, 'node_modules'))) step('Зависимости виджета', 'npm', ['ci'], widget);
  step('Сборка виджета', 'npm', ['run', 'build'], widget);
}
if (args.has('--whatsapp') && !existsSync(path.join(gateway, 'node_modules')))
  step('Зависимости шлюза WhatsApp', 'npm', ['ci'], gateway);

// Одна сборка решения до запуска: два параллельных dotnet run собирали бы общие проекты одновременно
// и мешали друг другу (файлы в obj/ заняты другим процессом).
if (!args.has('--no-build')) step('dotnet build', 'dotnet', ['build', 'Relayo.slnx', '-nologo', '-v:q']);

const services = [
  { name: 'internal', color: 36, cmd: 'dotnet', args: ['run', '--no-build', '--project', 'src/Relayo.Internal'] },
  { name: 'public', color: 35, cmd: 'dotnet', args: ['run', '--no-build', '--project', 'src/Relayo.Public'] },
  // vite напрямую через node, а не npm run dev: на Windows npm.cmd по Ctrl+C спрашивает «Terminate batch job (Y/N)?»
  { name: 'admin', color: 33, cmd: process.execPath, args: [path.join('node_modules', 'vite', 'bin', 'vite.js')], cwd: admin },
];
if (args.has('--whatsapp'))
  services.push({ name: 'whatsapp', color: 32, cmd: 'npm', args: ['run', 'dev'], cwd: gateway, shell: isWin });

const width = Math.max(...services.map(s => s.name.length));
const useColor = process.stdout.isTTY && !process.env.NO_COLOR;
const prefix = s => {
  const label = `[${s.name.padEnd(width)}]`;
  return useColor ? `\x1b[${s.color}m${label}\x1b[0m ` : `${label} `;
};

// Построчный вывод с префиксом; неполная строка ждёт продолжения.
function pipe(stream, out, s) {
  let rest = '';
  stream.setEncoding('utf8');
  stream.on('data', chunk => {
    const lines = (rest + chunk).split(/\r?\n/);
    rest = lines.pop();
    for (const line of lines) out.write(prefix(s) + line + '\n');
  });
  stream.on('end', () => { if (rest) out.write(prefix(s) + rest + '\n'); });
}

let stopping = false;
let failed = false;
const running = new Set();

function kill(s, force) {
  if (s.proc.exitCode !== null || s.proc.signalCode !== null) return;
  try {
    if (isWin) {
      // /T — вместе с дочерними: dotnet run запускает сам сервис отдельным процессом
      spawnSync('taskkill', ['/pid', String(s.proc.pid), '/T', ...(force ? ['/F'] : [])], { stdio: 'ignore' });
    } else {
      // Отрицательный pid — вся группа процессов (dotnet run и сервис)
      process.kill(-s.proc.pid, force ? 'SIGKILL' : 'SIGINT');
    }
  } catch { /* уже завершился */ }
}

function stopAll(reason) {
  if (stopping) return;
  stopping = true;
  console.log(`\n=== Остановка (${reason})...`);
  for (const s of running) kill(s, false);
  // Кто не завершился за 10 с — принудительно
  setTimeout(() => { for (const s of running) kill(s, true); }, 10_000).unref();
}

for (const s of services) {
  s.proc = spawn(s.cmd, s.args, {
    cwd: s.cwd ?? root,
    // На Windows Ctrl+C и так получают все процессы консоли; на Mac/Linux — своя группа, сигнал рассылаем сами
    detached: !isWin,
    shell: s.shell ?? false,
    stdio: ['ignore', 'pipe', 'pipe'],
    env: { ...process.env, FORCE_COLOR: process.env.FORCE_COLOR ?? (useColor ? '1' : '0') },
  });
  running.add(s);
  pipe(s.proc.stdout, process.stdout, s);
  pipe(s.proc.stderr, process.stderr, s);
  s.proc.on('error', err => process.stderr.write(`${prefix(s)}не удалось запустить: ${err.message}\n`));
  s.proc.on('exit', (code, signal) => {
    running.delete(s);
    process.stdout.write(`${prefix(s)}завершился (${signal ?? `код ${code}`})\n`);
    // Один упал — останавливаем остальные, чтобы не работать с полустендом
    if (!stopping) {
      failed = true;
      stopAll(`${s.name} завершился`);
    }
    if (running.size === 0) process.exit(failed ? 1 : 0);
  });
}

console.log('\nАдминка: http://localhost:5173   Internal: http://localhost:5100   Public: http://localhost:5200');
console.log('Остановить всё: Ctrl+C\n');

process.on('SIGINT', () => stopAll('Ctrl+C'));
process.on('SIGTERM', () => stopAll('SIGTERM'));

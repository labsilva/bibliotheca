#!/usr/bin/env bash
set -euo pipefail

usage() {
  cat <<'HELP'
Usage: bash restore-database.sh [--compose FILE] [--backup-dir NAME]
                                [--list | --backup NAME [--yes]]

Run on the Docker host. Stop and restart the existing bibliotheca API container
while restoring a completed SQLite snapshot. Docker Compose and Node 24 in
Docker are required. The default Compose file is docker-compose.app.yml.
The default backup directory is backups inside the API data mount.
HELP
}

compose=docker-compose.app.yml
backup_dir=backups
backup=
list=false
yes=false
while (($#)); do
  case "$1" in
    --compose|--backup-dir|--backup)
      [[ $# -ge 2 && -n "$2" && "$2" != --* ]] || { usage >&2; exit 2; }
      case "$1" in
        --compose) compose=$2 ;;
        --backup-dir) backup_dir=$2 ;;
        --backup) backup=$2 ;;
      esac
      shift 2 ;;
    --list) list=true; shift ;;
    --yes) yes=true; shift ;;
    --help|-h) usage; exit 0 ;;
    *) usage >&2; exit 2 ;;
  esac
done
if [[ ! "$backup_dir" =~ ^[a-zA-Z0-9_-]+$ ]] ||
   { $list && [[ -n "$backup" || "$yes" == true ]]; } ||
   { ! $list && [[ ! "$backup" =~ ^bibliotheca-[0-9]{8}-[0-9]{9}-[a-f0-9]{32}\.sqlite$ ]]; }; then
  usage >&2
  exit 2
fi

container=$(docker compose -f "$compose" ps -q bibliotheca)
[[ "$container" =~ ^[a-f0-9]{12,64}$ ]] || { echo "Start one bibliotheca API container first." >&2; exit 1; }
mount=$(docker inspect --format '{{range .Mounts}}{{if eq .Destination "/app/data"}}{{if and (eq .Type "bind") .RW}}{{.Source}}{{end}}{{end}}{{end}}' "$container")
identity=$(docker inspect --format '{{.Config.User}}' "$container")
configured_database=$(docker inspect --format '{{range .Config.Env}}{{println .}}{{end}}' "$container" |
  grep '^ConnectionStrings__SQLiteDefault=' || true)
[[ "$configured_database" == 'ConnectionStrings__SQLiteDefault=Data Source=/app/data/Bibliotheca.db' ]] ||
  { echo "The API must use the standard /app/data/Bibliotheca.db SQLite connection." >&2; exit 1; }
health=$(docker inspect --format '{{if .State.Health}}{{.State.Health.Status}}{{end}}' "$container")
[[ -n "$mount" && "$mount" != *,* && "$identity" =~ ^[1-9][0-9]*:[0-9]+$ && -n "$health" ]] ||
  { echo "Expected the integrated API container with a writable data bind mount, numeric app user and health check." >&2; exit 1; }

recovery="restore-before-$(date -u +%Y%m%d-%H%M%S)-$$"
worker() {
  docker run --rm -i --network none --read-only --cap-drop ALL --security-opt no-new-privileges \
    --user "$identity" --mount "type=bind,src=$mount,dst=/data" node:24-alpine \
    node --disable-warning=ExperimentalWarning --input-type=module - "$1" "$backup_dir" "$backup" "$recovery" <<'JS'
import fs from 'node:fs'
import path from 'node:path'
import { DatabaseSync } from 'node:sqlite'

const [command, backupDir, backupName, recovery] = process.argv.slice(2)
const data = '/data'
const lock = path.join(data, '.restore-lock')
const saved = path.join(data, recovery)
const names = ['Bibliotheca.db', 'Bibliotheca.db-wal', 'Bibliotheca.db-shm', 'Bibliotheca.db-journal']
const database = path.join(data, names[0])
const backupFolder = path.join(data, backupDir)
const backup = path.join(backupFolder, backupName)
const marker = path.join(saved, 'replacement-started')

function regularFile(file) {
  const stat = fs.lstatSync(file)
  if (!stat.isFile()) throw new Error(`Expected a regular file at ${file}`)
  return stat
}

function validate(file) {
  regularFile(file)
  for (const suffix of ['-wal', '-shm', '-journal']) {
    if (fs.existsSync(file + suffix)) throw new Error('The snapshot has SQLite sidecars.')
  }
  const sqlite = new DatabaseSync(file, { readOnly: true })
  try {
    const results = sqlite.prepare('PRAGMA integrity_check').all()
    if (results.length !== 1 || results[0].integrity_check !== 'ok') throw new Error('SQLite integrity check failed.')
    const tables = sqlite.prepare("SELECT count(*) AS count FROM sqlite_schema WHERE type = 'table' AND name IN ('Books', '__EFMigrationsHistory')").get()
    if (tables.count !== 2) throw new Error('The snapshot is not a Bibliotheca database.')
  } finally { sqlite.close() }
}

function copy(source, destination) {
  const stat = regularFile(source)
  fs.copyFileSync(source, destination, fs.constants.COPYFILE_EXCL)
  fs.chmodSync(destination, stat.mode & 0o777)
}

function invalidateSessions(file) {
  const sqlite = new DatabaseSync(file)
  try {
    sqlite.exec(`BEGIN IMMEDIATE;
      UPDATE "OpenIddictTokens" SET "Status" = 'revoked';
      UPDATE "OpenIddictAuthorizations" SET "Status" = 'revoked';
      COMMIT;`)
  } finally { sqlite.close() }
}

function prepare() {
  const stat = regularFile(database)
  fs.mkdirSync(saved, { mode: 0o700 })
  const replacement = path.join(saved, 'replacement.sqlite')
  copy(backup, replacement)
  validate(replacement)
  invalidateSessions(replacement)
  fs.chmodSync(replacement, stat.mode & 0o777)
  for (const name of names) {
    const current = path.join(data, name)
    if (fs.existsSync(current)) copy(current, path.join(saved, name))
  }
  fs.writeFileSync(marker, '', { flag: 'wx' })
  for (const name of names.slice(1)) fs.rmSync(path.join(data, name), { force: true })
  fs.renameSync(replacement, database)
}

function rollback() {
  if (!fs.existsSync(marker)) return
  const staging = path.join(saved, 'rollback')
  fs.mkdirSync(staging, { mode: 0o700 })
  for (const name of names) {
    const original = path.join(saved, name)
    if (fs.existsSync(original)) copy(original, path.join(staging, name))
  }
  for (const name of names) {
    const staged = path.join(staging, name)
    const destination = path.join(data, name)
    if (fs.existsSync(staged)) fs.renameSync(staged, destination)
    else fs.rmSync(destination, { force: true })
  }
  fs.rmSync(marker)
  fs.rmdirSync(staging)
}

try {
  switch (command) {
    case 'list':
      if (!fs.existsSync(backupFolder)) break
      if (!fs.lstatSync(backupFolder).isDirectory()) throw new Error('Invalid backup directory.')
      for (const entry of fs.readdirSync(backupFolder, { withFileTypes: true })
        .sort((a, b) => b.name.localeCompare(a.name))) {
        if (entry.isFile() && /^bibliotheca-\d{8}-\d{9}-[a-f0-9]{32}\.sqlite$/.test(entry.name))
          console.log(entry.name)
      }
      break
    case 'acquire':
      if (!fs.lstatSync(backupFolder).isDirectory()) throw new Error('Invalid backup directory.')
      validate(backup)
      regularFile(database)
      fs.mkdirSync(lock, { mode: 0o700 })
      break
    case 'prepare': prepare(); break
    case 'rollback': rollback(); break
    case 'release': fs.rmdirSync(lock); break
    default: throw new Error('Unknown restore operation.')
  }
} catch (error) {
  console.error(error.message)
  process.exitCode = 1
}
JS
}

if $list; then
  worker list
  exit
fi
printf 'Restore %s to %s/Bibliotheca.db (API downtime required).\n' "$backup" "$mount"
if ! $yes; then
  [[ -t 0 ]] || { echo "Pass --yes to confirm a non-interactive restore." >&2; exit 2; }
  read -r -p 'Type RESTORE to continue: ' confirmation
  [[ "$confirmation" == RESTORE ]] || { echo "Restore cancelled."; exit 2; }
fi

start_and_wait() {
  docker start "$container" >/dev/null || return 1
  local deadline=$((SECONDS + 180)) state
  while ((SECONDS < deadline)); do
    state=$(docker inspect --format '{{.State.Status}} {{.State.Health.Status}}' "$container") || return 1
    case "$state" in
      'running healthy') return 0 ;;
      'running starting'|'running unhealthy'|'restarting '*) sleep 2 ;;
      *) return 1 ;;
    esac
  done
  return 1
}

needs_recovery=false
finish() {
  local result=$?
  trap - EXIT INT TERM
  if $needs_recovery; then
    echo "Restore interrupted or unsuccessful. Recovering the previous database." >&2
    if ! docker stop --time 60 "$container" >/dev/null || ! worker rollback || ! start_and_wait; then
      echo "Automatic recovery failed. Inspect $mount/$recovery and the API logs. Restore lock kept." >&2
      exit 1
    fi
    echo "Recovered the previous database and verified API health." >&2
  fi
  worker release || result=1
  exit "$result"
}

worker acquire
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
needs_recovery=true
docker stop --time 60 "$container" >/dev/null
worker prepare
start_and_wait
needs_recovery=false
printf 'Restored successfully. Previous database files are in %s/%s.\n' "$mount" "$recovery"

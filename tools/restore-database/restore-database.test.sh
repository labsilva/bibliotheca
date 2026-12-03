#!/usr/bin/env bash
set -euo pipefail

script=$(realpath "$(dirname "$0")/restore-database.sh")
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
export FIXTURE="$fixture"
export PATH="$fixture:$PATH"
mkdir "$fixture/backups"
backup=bibliotheca-20261202-120000000-0123456789abcdef0123456789abcdef.sqlite

cat > "$fixture/docker" <<'MOCK'
#!/usr/bin/env bash
set -euo pipefail
case "$1" in
  compose) echo 0123456789ab ;;
  inspect)
    case "$3" in
      *Mounts*) echo "$FIXTURE" ;;
      *Config.User*) echo '1654:1654' ;;
      *Config.Env*) echo 'ConnectionStrings__SQLiteDefault=Data Source=/app/data/Bibliotheca.db' ;;
      *State.Status*)
        if [[ -e "$FIXTURE/fail-start" ]]; then
          rm "$FIXTURE/fail-start"
          echo 'exited unhealthy'
        else
          echo 'running healthy'
        fi ;;
      *) echo healthy ;;
    esac ;;
  stop) echo stop >> "$FIXTURE/docker-events" ;;
  start) echo start >> "$FIXTURE/docker-events" ;;
  run)
    shift
    while [[ "$1" != node:24-alpine ]]; do shift; done
    shift 2
    sed "s@const data = '/data'@const data = '$FIXTURE'@" | node "$@" ;;
  *) exit 99 ;;
esac
MOCK
chmod +x "$fixture/docker"

node --disable-warning=ExperimentalWarning --input-type=module - "$backup" <<'JS'
import { DatabaseSync } from 'node:sqlite'
import path from 'node:path'
const root = process.env.FIXTURE
for (const [file, title] of [['Bibliotheca.db', 'original'], ['backups/' + process.argv[2], 'snapshot']]) {
  const db = new DatabaseSync(path.join(root, file))
  db.exec('CREATE TABLE Books (Title TEXT); CREATE TABLE __EFMigrationsHistory (MigrationId TEXT);')
  db.exec(`CREATE TABLE OpenIddictTokens (Status TEXT);
    CREATE TABLE OpenIddictAuthorizations (Status TEXT);
    INSERT INTO OpenIddictTokens VALUES ('valid');
    INSERT INTO OpenIddictAuthorizations VALUES ('valid');`)
  db.prepare('INSERT INTO Books VALUES (?)').run(title)
  db.close()
}
JS

read_title() {
  node --disable-warning=ExperimentalWarning --input-type=module - "$1" <<'JS'
import { DatabaseSync } from 'node:sqlite'
const db = new DatabaseSync(process.argv[2], { readOnly: true })
console.log(db.prepare('SELECT Title FROM Books').get().Title)
for (const table of ['OpenIddictTokens', 'OpenIddictAuthorizations']) {
  console.log(db.prepare(`SELECT Status FROM ${table}`).get().Status)
}
db.close()
JS
}

[[ $(bash "$script" --list) == "$backup" ]]
[[ ! -e "$fixture/docker-events" ]]

touch "$fixture/fail-start"
if bash "$script" --backup "$backup" --yes; then
  echo 'A failed start must fail the restore.' >&2
  exit 1
fi
[[ $(read_title "$fixture/Bibliotheca.db") == $'original\nvalid\nvalid' ]]
[[ ! -e "$fixture/.restore-lock" ]]
[[ $(cat "$fixture/docker-events") == $'stop\nstart\nstop\nstart' ]]

bash "$script" --backup "$backup" --yes
[[ $(read_title "$fixture/Bibliotheca.db") == $'snapshot\nrevoked\nrevoked' ]]
[[ ! -e "$fixture/.restore-lock" ]]

broken=bibliotheca-20261202-120000001-0123456789abcdef0123456789abcdef.sqlite
echo 'not a database' > "$fixture/backups/$broken"
rm "$fixture/docker-events"
if bash "$script" --backup "$broken" --yes; then
  echo 'A corrupt backup must fail validation.' >&2
  exit 1
fi
[[ ! -e "$fixture/docker-events" ]]
[[ $(read_title "$fixture/Bibliotheca.db") == $'snapshot\nrevoked\nrevoked' ]]
echo 'Restore, rollback and corrupt snapshot checks passed.'

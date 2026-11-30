#!/usr/bin/env bash
set -euo pipefail

image="${1:?Pass the locally built integrated image}"
deployment="$(mktemp -d)"
project="bibliotheca-test-${deployment##*.}"
project="${project,,}"
compose=(docker compose --project-name "$project" --project-directory "$deployment" -f "$deployment/docker-compose.app.yml")

cleanup() {
  if [[ -f "$deployment/docker-compose.app.yml" ]]; then
    "${compose[@]}" down --volumes --remove-orphans
  fi
  rm -rf -- "$deployment"
}
trap cleanup EXIT

uid="$(id -u)"
gid="$(id -g)"
[[ "$uid" != 0 && "$gid" != 0 ]]
test "$(docker image inspect --format '{{.Config.User}}' "$image")" = app

printf '%s\n' 'https://books.example.test' proxy host 127.0.0.1 '' '' |
  docker run --rm -i --user "$uid:$gid" --read-only --cap-drop ALL \
    --security-opt no-new-privileges:true \
    --mount "type=bind,source=$deployment,target=/deployment" "$image" setup "$image"
test "$(stat -c '%u:%g %a' "$deployment/appsettings.json")" = "$uid:$gid 600"
test "$(stat -c '%u:%g %a' "$deployment/secrets/oidc-signing-password")" = "$uid:$gid 600"

if ! "${compose[@]}" up -d --no-build --wait --wait-timeout 180; then
  "${compose[@]}" logs
  exit 1
fi

for service in bibliotheca web playwright browser-control browser-egress; do
  "${compose[@]}" exec -T "$service" sh -ec '
    test "$(id -u)" != 0
    test "$(id -g)" != 0
    awk "/^Uid:|^Gid:/ { for (i = 2; i <= NF; i++) if (\$i == 0) exit 1 } /^CapEff:/ { if (\$2 !~ /^0+$/) exit 1 }" /proc/1/status'
done

"${compose[@]}" exec -T bibliotheca sh -ec '
  test -w /app/data
  test -r /app/cert/signing.pfx
  test -r /run/secrets/oidc_signing_password
  curl --noproxy "*" -fsS http://browser-control:8080/health >/dev/null'
for service in web playwright browser-control browser-egress; do
  "${compose[@]}" exec -T "$service" sh -ec '
    test ! -e /app/data/Bibliotheca.db
    test ! -e /app/cert/signing.pfx
    test ! -e /run/secrets/oidc_signing_password'
done

"${compose[@]}" exec -T web sh -ec '
  curl --noproxy "*" -fsS -H "Host: books.example.test" -H "X-Forwarded-Proto: https" \
    http://127.0.0.1:8900/config.js | grep -q "https://books.example.test"
  curl --noproxy "*" -fsS -H "Host: books.example.test" -H "X-Forwarded-Proto: https" \
    http://127.0.0.1:8900/.well-known/openid-configuration | grep -q "https://books.example.test"
  status=$(curl --noproxy "*" -s -o /dev/null -w "%{http_code}" \
    -H "Host: books.example.test" -H "X-Forwarded-Proto: https" http://127.0.0.1:8900/api/health)
  test "$status" = 404'

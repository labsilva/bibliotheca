#!/bin/bash
set -Eeuo pipefail
if [[ "${1:-}" == setup ]]; then
  shift
  exec node /opt/bibliotheca/setup/setup.mjs --image "$@"
fi

echo 'Configuring Bibliotheca.'
node /opt/bibliotheca/app/configure.mjs
export Authentication__Issuer="${PUBLIC_URL%/}/"
export Authentication__FrontendOrigin="${PUBLIC_URL%/}"
nginx -t
# Refuse a combined deployment where Chromium can read backend secrets.
for path in /app/appsettings.json /app/cert /app/data /run/secrets/oidc_signing_password /run/secrets/oidc_encryption_password; do
  if runuser -u pwuser -- test -r "$path"; then
    echo "Unsafe permissions: browser user can read $path. See docs/deployment.md." >&2
    exit 1
  fi
done
pids=()
services_running() {
  local pid
  for pid in "${pids[@]}"; do
    kill -0 "$pid" 2>/dev/null || return 1
  done
}

stop() {
  trap - TERM INT EXIT
  for pid in "${pids[@]}"; do kill -TERM -- "-$pid" 2>/dev/null || true; done
  for attempt in {1..20}; do
    running=false
    for pid in "${pids[@]}"; do kill -0 -- "-$pid" 2>/dev/null && running=true; done
    if ! $running; then break; fi
    sleep 1
  done
  for pid in "${pids[@]}"; do kill -KILL -- "-$pid" 2>/dev/null || true; done
  for pid in "${pids[@]}"; do wait "$pid" 2>/dev/null || true; done
}
trap 'stop; exit 0' TERM INT
trap stop EXIT
echo 'Starting browser.'
setsid runuser -u pwuser -- env -i HOME=/home/pwuser PATH="$PATH" NODE_ENV=production PLAYWRIGHT_BROWSERS_PATH="${PLAYWRIGHT_BROWSERS_PATH:-/ms-playwright}" PLAYWRIGHT_HOST=127.0.0.1 xvfb-run -a --server-args='-screen 0 1280x800x24 -nolisten tcp' node /opt/bibliotheca-browser/server.mjs &
pids+=("$!")
ready=false
for attempt in {1..45}; do
  if curl --noproxy '*' --fail --silent --max-time 1 http://127.0.0.1:8080/health >/dev/null; then ready=true; break; fi
  services_running || { echo 'Browser exited during startup.' >&2; exit 1; }
  sleep 1
done
if ! $ready; then echo 'Playwright did not become ready within 45 seconds.' >&2; exit 1; fi
echo 'Initializing API and SQLite database.'
setsid runuser -u app -- /app/Bibliotheca.Backend &
pids+=("$!")
# Start the public listener once database readiness is available. Health probes
# during initialization never hit nginx with an unavailable Kestrel upstream.
host="${Authentication__FrontendOrigin#https://}"
deadline=$((SECONDS + 300))
until curl --noproxy '*' --fail --silent --max-time 3 -H "Host: $host" -H 'X-Forwarded-Proto: https' \
    http://127.0.0.1:5500/api/health >/dev/null; do
  if ! services_running; then
    echo 'API or browser exited during API initialization. Check the preceding service logs.' >&2
    exit 1
  fi
  if (( SECONDS >= deadline )); then
    echo 'API database readiness timed out after 300 seconds. Check the preceding API logs.' >&2
    exit 1
  fi
  sleep 1
done
setsid nginx -g 'daemon off;' &
pids+=("$!")
deadline=$((SECONDS + 30))
until /opt/bibliotheca/health.sh; do
  if ! services_running; then
    echo 'A service exited before Bibliotheca became ready. Check the preceding service logs.' >&2
    exit 1
  fi
  if (( SECONDS >= deadline )); then
    echo 'Integrated health check timed out. Check the preceding nginx, API and browser logs.' >&2
    exit 1
  fi
  sleep 1
done
echo 'Bibliotheca is ready.'
# Any exited service ends the container; Docker's restart policy restarts the whole app.
wait -n "${pids[@]}" || true
echo 'A Bibliotheca service exited. Check the preceding service logs.' >&2
exit 1

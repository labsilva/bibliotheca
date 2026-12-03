#!/usr/bin/env bash
set -Eeuo pipefail

if (( $# > 1 )) || [[ ${1:-} != "" && ${1:-} != --use-built-images ]]; then
    echo "Usage: $0 [--use-built-images]" >&2
    exit 2
fi

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
fixture="$(mktemp -d)"
combined="$fixture/combined"
split="$fixture/split"
app_image=bibliotheca-app:extractor-smoke
smoke_dll="$repo/tests/Bibliotheca.ContainerSmoke/bin/Release/net11.0/Bibliotheca.ContainerSmoke.dll"

app_compose() { docker compose --project-directory "$combined" -p extractor-smoke-app -f "$combined/docker-compose.app.yml" -f "$combined/smoke.yml" "$@"; }
api_compose() { docker compose --project-directory "$split" -p extractor-smoke-api -f "$split/docker-compose.yml" -f "$split/smoke.yml" "$@"; }

verify_scoped_proxy() {
    "$@" exec -T playwright node --input-type=module - <<'JS'
import assert from 'node:assert/strict'
import http from 'node:http'

const discovery = await fetch('http://127.0.0.1:8080/endpoint', { signal: AbortSignal.timeout(3000) })
assert.equal(discovery.status, 200)
const { extractorProxy } = await discovery.json()
assert.equal(extractorProxy, 'http://browser-egress:8083')
await new Promise((resolve, reject) => {
    http.request(extractorProxy, { method: 'CONNECT', path: 'forbidden.fixture.invalid:443' })
        .on('connect', (response, socket) => {
            socket.destroy()
            if (response.statusCode === 407) resolve()
            else reject(new Error(`Expected a scoped CONNECT challenge, received ${response.statusCode}`))
        })
        .on('error', reject)
        .setTimeout(3000, function () { this.destroy(new Error('Scoped proxy did not respond')) })
        .end()
})
JS
}

cleanup() {
    result=$?
    if (( result != 0 )); then
        if [[ -f "$combined/smoke.yml" ]]; then app_compose logs --tail=100 || true; fi
        if [[ -f "$split/smoke.yml" ]]; then api_compose logs --tail=100 || true; fi
    fi
    if [[ -f "$combined/smoke.yml" ]]; then app_compose down -v || true; fi
    if [[ -f "$split/smoke.yml" ]]; then api_compose down -v || true; fi
    sudo rm -rf -- "$fixture"
}
trap cleanup EXIT

cd "$repo"
dotnet build tests/Bibliotheca.ContainerSmoke/Bibliotheca.ContainerSmoke.csproj -c Release
if [[ ${1:-} == --use-built-images ]]; then
    docker image inspect "$app_image" \
        ghcr.io/labsilva/bibliotheca/bibliotheca-api:extractor-smoke \
        bibliotheca-playwright:extractor-smoke >/dev/null
else
    docker build -f docker/app/Dockerfile -t "$app_image" .
    docker build -f docker/api/Dockerfile -t ghcr.io/labsilva/bibliotheca/bibliotheca-api:extractor-smoke .
    docker build -t bibliotheca-playwright:extractor-smoke docker/playwright
fi

for directory in "$combined" "$split"; do
    mkdir -p "$directory"
    printf '%s\n' https://localhost:18443 direct 127.0.0.1 18080 18443 |
        docker run --rm -i --user "$(id -u):$(id -g)" --read-only --cap-drop ALL \
            --security-opt no-new-privileges:true \
            --mount "type=bind,source=$directory,target=/deployment" "$app_image" setup "$app_image"
done
cp "$repo/docker-compose.yml" "$split/"
mkdir -p "$split/docker/playwright"
cp "$split/seccomp.json" "$split/docker/playwright/seccomp.json"
sudo chown -R 1654:1654 "$split/"{data,temp,cert,secrets}
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj '/CN=localhost' \
    -addext 'subjectAltName=DNS:localhost' -keyout "$fixture/tls.key" -out "$fixture/tls.pem" 2>/dev/null
install -m 600 "$fixture/tls.key" "$combined/cert/tls/privkey.pem"
install -m 644 "$fixture/tls.pem" "$combined/cert/tls/fullchain.pem"

cat > "$combined/smoke.yml" <<YAML
services:
  bibliotheca:
    volumes:
      - "$smoke_dll:/app/Bibliotheca.ContainerSmoke.dll:ro"
YAML

export BIBLIOTHECA_IMAGE_TAG=extractor-smoke
export BIBLIOTHECA_PLAYWRIGHT_IMAGE=bibliotheca-playwright:extractor-smoke
sudo install -o 1654 -g 1654 -m 600 "$repo/docker/separate/appsettings.example.json" "$split/appsettings.json"
sudo python3 - "$split/appsettings.json" <<'PY'
import json
import sys
from pathlib import Path

path = Path(sys.argv[1])
config = json.loads(path.read_text())
config["AllowedHosts"] = "localhost"
config["Authentication"]["Issuer"] = "https://localhost/"
for key, secret in (("SigningCertificate", "signing"), ("EncryptionCertificate", "encryption")):
    certificate = config["Authentication"][key]
    del certificate["Password"]
    certificate["PasswordFile"] = f"/run/secrets/oidc_{secret}_password"
path.write_text(json.dumps(config))
PY
cat > "$split/smoke.yml" <<YAML
services:
  api:
    volumes:
      - "$smoke_dll:/app/Bibliotheca.ContainerSmoke.dll:ro"
      - ./secrets/oidc-signing-password:/run/secrets/oidc_signing_password:ro
      - ./secrets/oidc-encryption-password:/run/secrets/oidc_encryption_password:ro
YAML

app_compose up -d --no-build --pull never --wait --wait-timeout 180
verify_scoped_proxy app_compose
curl --fail --silent --show-error --cacert "$fixture/tls.pem" https://localhost:18443/.well-known/openid-configuration >/dev/null
app_compose exec -T bibliotheca dotnet exec --depsfile Bibliotheca.Backend.deps.json \
    --runtimeconfig Bibliotheca.Backend.runtimeconfig.json Bibliotheca.ContainerSmoke.dll
app_compose down -v

api_compose up -d --no-build --pull never --wait --wait-timeout 180 api
verify_scoped_proxy api_compose
api_compose exec -T api dotnet exec --depsfile Bibliotheca.Backend.deps.json \
    --runtimeconfig Bibliotheca.Backend.runtimeconfig.json Bibliotheca.ContainerSmoke.dll --split

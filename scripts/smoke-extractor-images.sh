#!/usr/bin/env bash
set -Eeuo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
fixture="$(mktemp -d)"
combined="$fixture/combined"
split="$fixture/split"
smoke_dll="$repo/tests/Bibliotheca.ContainerSmoke/bin/Release/net11.0/Bibliotheca.ContainerSmoke.dll"

app_compose() { docker compose --project-directory "$combined" -p extractor-smoke-app -f "$combined/docker-compose.app.yml" -f "$combined/smoke.yml" "$@"; }
api_compose() { docker compose --project-directory "$split" -p extractor-smoke-api -f "$split/docker-compose.yml" -f "$split/smoke.yml" "$@"; }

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
docker build -f docker/app/Dockerfile -t bibliotheca-app:extractor-smoke .
docker build -f docker/api/Dockerfile -t ghcr.io/labsilva/bibliotheca/bibliotheca-api:extractor-smoke .
docker build -t bibliotheca-playwright:extractor-smoke docker/playwright

for directory in "$combined" "$split"; do
    mkdir -p "$directory/docker/"{app,web,playwright}
    cp "$repo/setup.mjs" "$repo/docker-compose.app.yml" "$repo/docker-compose.yml" "$directory/"
    cp "$repo/docker/app/"{appsettings.example.json,env.example,configure.mjs} "$directory/docker/app/"
    cp "$repo/docker/web/runtime-config.mjs" "$directory/docker/web/"
    cp "$repo/docker/playwright/seccomp.json" "$directory/docker/playwright/"
    (
        cd "$directory"
        printf '%s\n' https://localhost:18443 direct 127.0.0.1 18080 18443 bibliotheca-app:extractor-smoke | node setup.mjs
        chmod 700 data temp secrets
        chmod 750 cert cert/tls
        chmod 600 appsettings.json cert/*.pfx secrets/oidc-*-password
        sudo chown -R 1654:1654 data temp cert appsettings.json secrets
    )
done
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj '/CN=localhost' \
    -addext 'subjectAltName=DNS:localhost' -keyout "$fixture/tls.key" -out "$fixture/tls.pem" 2>/dev/null
sudo install -o 1654 -g 1654 -m 640 "$fixture/tls.key" "$combined/cert/tls/privkey.pem"
sudo install -o 1654 -g 1654 -m 640 "$fixture/tls.pem" "$combined/cert/tls/fullchain.pem"

cat > "$combined/smoke.yml" <<YAML
services:
  app:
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

app_compose up -d --no-build --pull never --wait --wait-timeout 180 app
curl --fail --silent --show-error --cacert "$fixture/tls.pem" https://localhost:18443/.well-known/openid-configuration >/dev/null
app_compose exec -T -u app app dotnet exec --depsfile Bibliotheca.Backend.deps.json \
    --runtimeconfig Bibliotheca.Backend.runtimeconfig.json Bibliotheca.ContainerSmoke.dll
app_compose down -v

api_compose up -d --no-build --pull never --wait --wait-timeout 180 api
api_compose exec -T api dotnet exec --depsfile Bibliotheca.Backend.deps.json \
    --runtimeconfig Bibliotheca.Backend.runtimeconfig.json Bibliotheca.ContainerSmoke.dll --split

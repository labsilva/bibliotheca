ARG PLAYWRIGHT_VERSION=1.66.0
FROM --platform=$BUILDPLATFORM node:26.15.0-alpine AS frontend
WORKDIR /src
COPY src/Bibliotheca.Frontend/package*.json ./
RUN npm ci
COPY src/Bibliotheca.Frontend/ ./
RUN npm run build

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0.101 AS backend
ARG TARGETARCH
WORKDIR /src
COPY . .
RUN dotnet publish src/Bibliotheca.Backend/Bibliotheca.Backend.csproj -c Release -a $TARGETARCH --self-contained false -o /output

FROM mcr.microsoft.com/dotnet/aspnet:11.0.1 AS dotnet
FROM --platform=$BUILDPLATFORM node:26.15.0-alpine AS browser-packages
ARG PLAYWRIGHT_VERSION
WORKDIR /browser
RUN npm install --omit=dev --ignore-scripts --no-audit --no-fund playwright@${PLAYWRIGHT_VERSION}

FROM mcr.microsoft.com/playwright:v${PLAYWRIGHT_VERSION}-noble
# Use the signed upstream stable packages for the patched Nginx release on Noble.
RUN apt-get update \
    && apt-get upgrade -y \
    && apt-get install -y --no-install-recommends ca-certificates curl \
    && curl -fsSL https://nginx.org/keys/nginx_signing.key -o /usr/share/keyrings/nginx.asc \
    && echo '55385da31d198fa6a5012d40ae98ecb272a6c4e8fffffba94719ffd3e87de37a  /usr/share/keyrings/nginx.asc' | sha256sum -c - \
    && echo 'deb [signed-by=/usr/share/keyrings/nginx.asc] https://nginx.org/packages/ubuntu noble nginx' > /etc/apt/sources.list.d/nginx.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends nginx=1.30.9-1~noble tini openssl libatomic1 libicu74 libssl3t64 libstdc++6 zlib1g \
    && rm -rf /var/lib/apt/lists/* /etc/nginx/sites-enabled/default
# Copy the versioned .NET runtime instead of depending on a distribution package feed.
COPY --from=dotnet /usr/share/dotnet /usr/share/dotnet
ENV DOTNET_ROOT=/usr/share/dotnet PATH="/usr/share/dotnet:${PATH}" \
    ASPNETCORE_ENVIRONMENT=Production Deployment__Combined=true
WORKDIR /app
COPY --from=backend /output/ ./
COPY --from=frontend /src/dist/ /usr/share/nginx/html/
COPY --from=browser-packages /browser/node_modules /opt/bibliotheca-browser/node_modules
COPY docker/playwright/server.mjs /opt/bibliotheca-browser/server.mjs
COPY docker/playwright/egress.mjs docker/playwright/control.mjs /opt/bibliotheca-browser/
COPY docker/web/runtime-config.mjs /opt/bibliotheca/web/runtime-config.mjs
COPY docker/app/configure.mjs /opt/bibliotheca/app/configure.mjs
COPY docker-compose.app.yml /opt/bibliotheca/setup/
COPY tools/setup/setup.mjs tools/setup/releases.mjs /opt/bibliotheca/setup/tools/setup/
COPY docker/app/configure.mjs docker/app/env.example docker/app/appsettings.example.json /opt/bibliotheca/setup/docker/app/
COPY docker/web/runtime-config.mjs /opt/bibliotheca/setup/docker/web/
COPY docker/playwright/seccomp.json /opt/bibliotheca/setup/docker/playwright/
COPY docker/app/entrypoint.sh docker/app/health.sh docker/app/nginx.conf /opt/bibliotheca/
RUN sed -i 's/\r$//' /opt/bibliotheca/*.sh \
    && chmod +x /opt/bibliotheca/*.sh \
    && chmod 0755 /app/.playwright/node/linux-*/node
RUN groupadd --gid 1654 app && useradd --uid 1654 --gid app --no-create-home app
USER app
EXPOSE 8900 8901
ENTRYPOINT ["/usr/bin/tini", "--", "/opt/bibliotheca/entrypoint.sh"]
CMD ["web"]

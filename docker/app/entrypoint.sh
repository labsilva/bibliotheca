#!/bin/sh
set -eu
if [ "$(id -u)" -eq 0 ] || [ "$(id -g)" -eq 0 ]; then
  echo 'Bibliotheca requires a non-root UID and GID. See docs/deployment.md.' >&2
  exit 1
fi

case "${1:-}" in
  setup)
    shift
    exec node /opt/bibliotheca/setup/tools/setup/setup.mjs --image "$@"
    ;;
  api)
    export Authentication__Issuer="${PUBLIC_URL%/}/"
    export Authentication__FrontendOrigin="${PUBLIC_URL%/}"
    exec /app/Bibliotheca.Backend
    ;;
  web)
    umask 077
    node /opt/bibliotheca/app/configure.mjs
    exec nginx -c /opt/bibliotheca/nginx.conf -g 'daemon off;'
    ;;
  browser)
    exec xvfb-run -a --server-args='-screen 0 1280x800x24 -nolisten tcp' node /opt/bibliotheca-browser/server.mjs
    ;;
  browser-control)
    exec node /opt/bibliotheca-browser/control.mjs
    ;;
  browser-egress)
    exec node /opt/bibliotheca-browser/egress.mjs
    ;;
  *)
    echo 'Specify a Bibliotheca service role: api, web, browser, browser-control, browser-egress or setup.' >&2
    exit 2
    ;;
esac

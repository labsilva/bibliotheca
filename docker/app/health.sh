#!/bin/sh
set -eu
case "$1" in
  api)
    host="${PUBLIC_URL#https://}"
    curl --noproxy '*' --fail --silent --max-time 3 -H "Host: ${host%/}" -H 'X-Forwarded-Proto: https' http://127.0.0.1:5500/api/health >/dev/null
    ;;
  web)
    curl --noproxy '*' --fail --silent --max-time 3 http://127.0.0.1:8090/api/health >/dev/null
    ;;
  browser)
    curl --noproxy '*' --fail --silent --max-time 3 http://127.0.0.1:8080/health >/dev/null
    ;;
  *) exit 2 ;;
esac

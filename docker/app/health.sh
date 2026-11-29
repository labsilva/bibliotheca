#!/bin/sh
set -eu
curl --noproxy '*' --fail --silent --max-time 3 http://127.0.0.1:8080/health >/dev/null
curl --noproxy '*' --fail --silent --max-time 3 http://127.0.0.1:8090/api/health >/dev/null

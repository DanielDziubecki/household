#!/usr/bin/env bash
set +x
set -euo pipefail

base=${E2E_BASE_URL:-}
base=${base%/}
if [[ ! $base =~ ^https://[a-zA-Z0-9.-]+(:[0-9]+)?$ ]]; then
    printf '%s\n' 'Set E2E_BASE_URL to the public HTTPS address.' >&2
    exit 1
fi

get() {
    curl -q --silent --max-time 15 --output /dev/null --write-out "$1" "$base$2"
}

if ! status=$(get '%{http_code}' /health) || [[ $status != 200 ]]; then
    printf '%s\n' 'Smoke failed: /health did not return 200.' >&2
    exit 1
fi
if ! result=$(get '%{http_code} %{redirect_url}' /) || [[ $result != "302 $base/sign-in" ]]; then
    printf '%s\n' 'Smoke failed: anonymous Home did not redirect to /sign-in.' >&2
    exit 1
fi
printf '%s\n' 'Smoke passed: health and anonymous sign-in redirect.'

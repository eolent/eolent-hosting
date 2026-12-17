#!/bin/sh
# The start of the web image: checks the outside origins the screens may call from the browser, then starts Caddy with the image's own command.
# WEB_CONNECT_ORIGINS is a space-separated list of origins (https://maps.example.com https://files.example.com), empty by default. Each is added to connect-src of the
# Content-Security-Policy (Caddyfile). A screen calls an outside service from the browser only when it needs no secret and the server does not trust its answer (hub ADR 0022);
# everything else goes through an operation of the module, and its origin is not listed here. A wildcard, a path or anything that is not an origin stops the start.
set -eu
set -f
extra=""
for origin in ${WEB_CONNECT_ORIGINS:-}; do
  if ! printf '%s\n' "$origin" | grep -Eq '^https://[A-Za-z0-9.-]+(:[0-9]{1,5})?$|^http://localhost(:[0-9]{1,5})?$'; then
    echo "WEB_CONNECT_ORIGINS: \"$origin\" is not an origin. Write https://host or https://host:port (http://localhost for a test), without a wildcard or a path." >&2
    exit 1
  fi
  extra="$extra $origin"
done
# Always set here, so a value given from outside never reaches the policy unchecked.
export EOLENT_CONNECT_EXTRA="$extra"
exec caddy run --config /etc/caddy/Caddyfile --adapter caddyfile

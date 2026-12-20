#!/usr/bin/env bash
# What runs on this server and what is pending: `sudo eolent-hosting-status` (exit 0 when up to date, 1 when commits are pending or something failed).
set -uo pipefail
[ -f /etc/default/eolent-hosting-update ] && { set -a; . /etc/default/eolent-hosting-update; set +a; }
SRC=${SRC:-/srv/eolent-hosting/src}
CONSOLE_DIR=${CONSOLE_DIR:-/srv/eolent-hosting/console}
OPERATOR_DIR=${OPERATOR_DIR:-/opt/eolent-hosting/operator}
STATE=${STATE:-/var/lib/eolent-hosting-update}
BRANCH=${BRANCH:-main}
DEPLOY_KEY=${DEPLOY_KEY:-/etc/eolent-hosting/secrets/github-deploy-key}
KNOWN_HOSTS=${KNOWN_HOSTS:-/etc/eolent-hosting/github_known_hosts}
export GIT_SSH_COMMAND="ssh -i $DEPLOY_KEY -o IdentitiesOnly=yes -o UserKnownHostsFile=$KNOWN_HOSTS -o StrictHostKeyChecking=yes -o BatchMode=yes"
git=(git -c "safe.directory=$SRC" -C "$SRC")
line() { local sha=$2; if [ -n "$sha" ] && [ "$sha" != unknown ]; then printf '%-10s %s\n' "$1" "$("${git[@]}" log -1 --format='%h  %ad  %s' --date=short "$sha" 2>/dev/null || echo "${sha:0:7}")"; else printf '%-10s unknown\n' "$1"; fi; }

rc=0
if "${git[@]}" fetch -q origin "$BRANCH" 2>/dev/null; then latest=$("${git[@]}" rev-parse FETCH_HEAD); else latest=$("${git[@]}" rev-parse "origin/$BRANCH" 2>/dev/null || true); echo "(could not fetch: showing the last known $BRANCH)"; fi
# What the part was last BUILT from: the label of the running host image, and the VERSION file of the operator's build.
host=$(cd "$CONSOLE_DIR/deploy" 2>/dev/null && docker compose ps -q host 2>/dev/null)
built_console=""
if [ -n "$host" ]; then
  image=$(docker inspect -f '{{.Image}}' "$host" 2>/dev/null) && built_console=$(docker image inspect -f '{{ index .Config.Labels "org.opencontainers.image.revision" }}' "$image" 2>/dev/null)
fi
built_operator=$(cat "$OPERATOR_DIR/VERSION" 2>/dev/null || true)
# What the updater has deployed: a commit that changes nothing a part is built from moves this without a rebuild.
state_console=$(cat "$STATE/console" 2>/dev/null || true)
state_operator=$(cat "$STATE/operator" 2>/dev/null || true)
line "Console" "$built_console"
line "Operator" "$built_operator"
line "Latest" "$latest"
for part in Console:"$state_console":"$built_console" Operator:"$state_operator":"$built_operator"; do
  IFS=: read -r name state built <<<"$part"
  sha=${state:-$built}
  if [ -z "$sha" ] || [ "$sha" = unknown ]; then echo "$name: version unknown (not deployed by the updater yet)"; rc=1
  elif [ "$sha" != "$latest" ]; then
    echo "$name: $("${git[@]}" rev-list --count "$sha..$latest" 2>/dev/null || echo '?') commit(s) behind $BRANCH, since ${sha:0:7}:"
    "${git[@]}" log --format='  %h  %ad  %s' --date=short "$sha..$latest" 2>/dev/null | head -15; rc=1
  fi
done
if [ -s "$STATE/failed" ]; then echo "FAILED, not retried: $(cat "$STATE/failed" | cut -c1-7) (the next commit on $BRANCH is tried)"; rc=1; fi
[ $rc = 0 ] && echo "Up to date."
systemctl list-timers eolent-hosting-update.timer --no-pager 2>/dev/null | sed -n 2p
echo "Log: journalctl -u eolent-hosting-update -n 30"
exit $rc

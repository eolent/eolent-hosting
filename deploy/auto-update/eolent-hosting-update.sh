#!/usr/bin/env bash
# Deploys new commits of `main` to this server when the hosted applications are idle: run by eolent-hosting-update.timer every 5 minutes
# (DEPLOYMENT.md, "Automatic upgrades"). It updates the two things that run from this repository: the Console (docker compose in
# $CONSOLE_DIR/deploy) and the operator (a self-contained build in $OPERATOR_DIR, the systemd service eolent-operator).
#
# A new commit is deployed only when (1) no deployment or operator task of an application is waiting or running (asked of the Console's
# database) and (2) the containers of the hosted applications (Compose projects `eolent-<application>`) together use at most MAX_APP_CPU
# percent of one core. The server's own load does not count. Otherwise the run says why it waits and the next run tries again.
# A commit that changes nothing a part is built from (documentation only) restarts nothing; the state is moved on.
#
# State: $STATE/console and $STATE/operator hold the commit each part runs; $STATE/failed the last commit that failed (not tried again).
# `eolent-hosting-status` shows what runs and what is pending. The log is the journal: journalctl -u eolent-hosting-update.
set -euo pipefail
REPO=${REPO:-git@github.com:eolent/eolent-hosting.git}
SRC=${SRC:-/srv/eolent-hosting/src}
CONSOLE_DIR=${CONSOLE_DIR:-/srv/eolent-hosting/console}
OPERATOR_DIR=${OPERATOR_DIR:-/opt/eolent-hosting/operator}
OPERATOR_SERVICE=${OPERATOR_SERVICE:-eolent-operator}
STATE=${STATE:-/var/lib/eolent-hosting-update}
BRANCH=${BRANCH:-main}
MAX_APP_CPU=${MAX_APP_CPU:-2}        # percent of one core, all hosted applications together
BACKUP=${BACKUP:-1}
HEALTH_WAIT=${HEALTH_WAIT:-300}      # seconds
SDK_IMAGE=${SDK_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}
PROM_DIR=${PROM_DIR:-/var/lib/node_exporter/textfile_collector}   # the metrics file for the alerts (infra repo, alloy/alerts/hosting.yaml); skipped when the folder is missing
BACKUP_DB=${BACKUP_DB:-/var/backups/eolent-hosting/db}
BACKUP_KEYS=${BACKUP_KEYS:-/var/backups/eolent-hosting/keys}
DEPLOY_KEY=${DEPLOY_KEY:-/etc/eolent-hosting/secrets/github-deploy-key}
KNOWN_HOSTS=${KNOWN_HOSTS:-/etc/eolent-hosting/github_known_hosts}
export GIT_SSH_COMMAND="ssh -i $DEPLOY_KEY -o IdentitiesOnly=yes -o UserKnownHostsFile=$KNOWN_HOSTS -o StrictHostKeyChecking=yes -o BatchMode=yes"
git=(git -c "safe.directory=$SRC" -C "$SRC")
deploy_dir=$CONSOLE_DIR/deploy

mkdir -p "$STATE"
exec 9>"$STATE/lock"
flock -n 9 || { echo "Another update is running."; exit 0; }
tmp=$(mktemp -d)
# The metrics for the alerts, written at every exit (also after a failure): when the last fetch succeeded, whether a commit failed and was
# parked, and whether main is ahead of what runs. A run that dies half way leaves the old file: the "last check" then grows old and HostingUpdateStale fires.
write_metrics() {
  local latest console operator behind=0 failed=0
  [ -d "$PROM_DIR" ] || return 0
  latest=$(cat "$STATE/latest" 2>/dev/null || true); console=$(cat "$STATE/console" 2>/dev/null || true); operator=$(cat "$STATE/operator" 2>/dev/null || true)
  [ -z "$latest" ] || { [ "$latest" = "$console" ] && [ "$latest" = "$operator" ]; } || behind=1
  [ ! -s "$STATE/failed" ] || failed=1
  {
    echo "# TYPE eolent_update_last_check_timestamp_seconds gauge"
    echo "eolent_update_last_check_timestamp_seconds $(cat "$STATE/last_check" 2>/dev/null || echo 0)"
    echo "# TYPE eolent_update_failed gauge"
    echo "eolent_update_failed $failed"
    echo "# TYPE eolent_update_behind gauge"
    echo "eolent_update_behind $behind"
  } > "$PROM_DIR/.eolent_update.prom.tmp" && mv -f "$PROM_DIR/.eolent_update.prom.tmp" "$PROM_DIR/eolent_update.prom"
}
trap 'rm -rf "$tmp"; write_metrics || true' EXIT

"${git[@]}" fetch -q origin "$BRANCH" || { echo "Cannot fetch $BRANCH of $REPO (the deploy key?)."; exit 1; }
target=$("${git[@]}" rev-parse FETCH_HEAD)
echo "$target" > "$STATE/latest"; date +%s > "$STATE/last_check"
# The updater updates itself: when main has a newer copy of this script, it is installed and run instead (once: EOLENT_UPDATER_REEXEC).
if [ -z "${EOLENT_UPDATER_REEXEC:-}" ] && "${git[@]}" show "$target:deploy/auto-update/eolent-hosting-update.sh" > "$tmp/self" 2>/dev/null \
   && [ -s "$tmp/self" ] && ! cmp -s "$tmp/self" "$0"; then
  echo "Installing the newer updater from ${target:0:7}."
  install -m 0755 "$tmp/self" "${0}.new" && mv -f "${0}.new" "$0"
  "${git[@]}" show "$target:deploy/auto-update/eolent-hosting-status.sh" > "$tmp/status" 2>/dev/null && [ -s "$tmp/status" ] && install -m 0755 "$tmp/status" "$(dirname "$0")/eolent-hosting-status"
  exec 9>&-; EOLENT_UPDATER_REEXEC=1 exec "$0"
fi
cur_console=$(cat "$STATE/console" 2>/dev/null || true)
cur_operator=$(cat "$STATE/operator" 2>/dev/null || true)
[ "$target" != "$cur_console" ] || [ "$target" != "$cur_operator" ] || exit 0
[ "$target" != "$(cat "$STATE/failed" 2>/dev/null)" ] || exit 0

# --- are the hosted applications idle? ----------------------------------------------------------------------------------
app_containers=$(docker ps --format '{{.ID}} {{.Label "com.docker.compose.project"}}' 2>/dev/null | awk '$2 ~ /^eolent-/ { print $1 }')
cpu=0
if [ -n "$app_containers" ]; then
  # shellcheck disable=SC2086
  cpu=$(docker stats --no-stream --format '{{.CPUPerc}}' $app_containers | tr -d '%' | awk '{ s += $1 } END { printf "%.2f", s }')
fi
if ! awk -v c="$cpu" -v m="$MAX_APP_CPU" 'BEGIN { exit !(c <= m) }'; then
  echo "Waiting: the hosted applications use ${cpu}% of a core (over $MAX_APP_CPU%)."; exit 0
fi
# Deployments and operator tasks that are not finished (docs/erd/applications.md). A database that cannot be asked counts as not idle.
if ! busy=$(cd "$deploy_dir" && docker compose exec -T postgres psql -U app -d app -At -v ON_ERROR_STOP=1 -c \
  "SELECT (SELECT count(*) FROM applications_deployments WHERE \"State\" IN ('waiting','running')) + (SELECT count(*) FROM applications_tasks WHERE \"State\" IN ('queued','running'))" 2>&1); then
  echo "Waiting: the Console's database did not answer: $busy"; exit 0
fi
if [ "$busy" != "0" ]; then echo "Waiting: $busy deployment(s) or operator task(s) of applications are not finished."; exit 0; fi

# --- helpers ----------------------------------------------------------------------------------------------------------------
describe() { "${git[@]}" log -1 --format='%h %s' "$1" 2>/dev/null || echo "${1:0:7}"; }
# Does anything a part is built from differ between two commits? (An unknown old commit counts as yes.)
touches() { # old new path...
  local old=$1 new=$2; shift 2
  [ -n "$old" ] && "${git[@]}" cat-file -e "$old^{commit}" 2>/dev/null || return 0
  [ -n "$("${git[@]}" diff --name-only "$old" "$new" -- "$@")" ]
}
export_tree() { rm -rf "${2:?}"; mkdir -p "$2"; "${git[@]}" archive "$1" | tar -x -C "$2"; } # commit dir
sync_console() { # commit
  export_tree "$1" "$tmp/console"
  rsync -a --delete --exclude 'deploy/.env' --exclude 'deploy/compose.override.yaml' --exclude 'deploy/backups' --exclude 'deploy/key-backups' "$tmp/console/" "$CONSOLE_DIR/"
}
wait_healthy() {
  local host; host=$(cd "$deploy_dir" && docker compose ps -q host)
  [ -n "$host" ] || return 1
  for _ in $(seq 1 $((HEALTH_WAIT / 5))); do
    [ "$(docker inspect -f '{{.State.Health.Status}}' "$host" 2>/dev/null)" = healthy ] && return 0
    sleep 5
  done
  return 1
}
console_up() { # commit
  sync_console "$1"
  (cd "$deploy_dir" && SOURCE_REVISION=$1 docker compose up -d --build --quiet-pull) 2>&1 | tail -20
  wait_healthy
}
operator_build() { # commit -> $tmp/operator-out
  export_tree "$1" "$tmp/operator-src"; rm -rf "$tmp/operator-out"; mkdir -p "$tmp/operator-out"
  docker run --rm -v "$tmp/operator-src:/src:ro" -v "$tmp/operator-out:/out" -e "SOURCE_REVISION=$1" "$SDK_IMAGE" sh -c \
    'cp -r /src /build && cd /build && dotnet publish src/EolentHosting.Operator -c Release -r linux-x64 --self-contained -p:SourceRevisionId=$SOURCE_REVISION -o /out' 2>&1 | tail -5
  [ -x "$tmp/operator-out/EolentHosting.Operator" ]
  printf '%s\n' "$1" > "$tmp/operator-out/VERSION"
}
operator_swap() { # from-dir
  systemctl stop "$OPERATOR_SERVICE"
  rsync -a --delete "$1/" "$OPERATOR_DIR/"
  chmod 0755 "$OPERATOR_DIR/EolentHosting.Operator"
  systemctl start "$OPERATOR_SERVICE"
  sleep 5
  systemctl is-active --quiet "$OPERATOR_SERVICE"
}

# --- deploy ------------------------------------------------------------------------------------------------------------------
echo "Deploying $(describe "$target") (console ${cur_console:0:7}, operator ${cur_operator:0:7})."
fail() { echo "$target" > "$STATE/failed"; exit 1; }

console_changed=0; operator_changed=0
touches "$cur_console" "$target" src web Dockerfile deploy Directory.Build.props Directory.Packages.props global.json nuget.config && console_changed=1
touches "$cur_operator" "$target" src Directory.Build.props Directory.Packages.props global.json nuget.config && operator_changed=1

if [ $((console_changed + operator_changed)) -gt 0 ] && [ "$BACKUP" = "1" ]; then
  if ! (cd "$deploy_dir" && bash backup.sh --to "$BACKUP_DB" --keys-to "$BACKUP_KEYS" >/dev/null); then
    echo "The backup failed: nothing deployed (the next run tries again)."; exit 1
  fi
  echo "Backup taken."
fi

if [ $console_changed = 1 ]; then
  if console_up "$target"; then
    echo "Console runs ${target:0:7} and is healthy."
  else
    echo "The Console at ${target:0:7} did not become healthy."
    if [ -n "$cur_console" ] && "${git[@]}" cat-file -e "$cur_console^{commit}" 2>/dev/null; then
      echo "Going back to ${cur_console:0:7} (the code only: migrations only go forward and the data is not restored; see DEPLOYMENT.md, section 6)."
      if console_up "$cur_console"; then echo "The previous Console runs again."; else echo "THE PREVIOUS CONSOLE DID NOT BECOME HEALTHY EITHER: it needs a person (docker compose logs; restore.sh if a migration broke the data)."; fi
    fi
    fail
  fi
fi
echo "$target" > "$STATE/console"

if [ $operator_changed = 1 ]; then
  if operator_build "$target"; then
    rm -rf "$OPERATOR_DIR.prev"; cp -a "$OPERATOR_DIR" "$OPERATOR_DIR.prev"
    if operator_swap "$tmp/operator-out"; then
      echo "Operator runs ${target:0:7}."
    else
      echo "The operator at ${target:0:7} did not start; putting the previous build back."
      operator_swap "$OPERATOR_DIR.prev" || echo "THE PREVIOUS OPERATOR DID NOT START EITHER: it needs a person (journalctl -u $OPERATOR_SERVICE)."
      fail
    fi
  else
    echo "The operator at ${target:0:7} did not build; the running one is untouched."; fail
  fi
fi
echo "$target" > "$STATE/operator"; rm -f "$STATE/failed"
echo "Deployed $(describe "$target")."

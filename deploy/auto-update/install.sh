#!/usr/bin/env bash
# Installs the automatic upgrades on the hosting server (safe to run again): sudo bash install.sh [--no-run]
# It makes the read-only deploy key of this repository (the public half is printed: add it at GitHub, Settings, Deploy keys, without write access),
# clones the repository to $SRC, installs the updater, the status command and the timer, and runs the first update.
set -euo pipefail
[ "$(id -u)" = 0 ] || { echo "Run it as root: sudo bash $0"; exit 1; }
here=$(cd "$(dirname "$0")" && pwd)
settings=/etc/default/eolent-hosting-update
if [ ! -f "$settings" ]; then
  cat > "$settings" <<'S'
# Settings of eolent-hosting-update (see deploy/auto-update/eolent-hosting-update.sh for the list and the defaults).
#BRANCH=main
#MAX_APP_CPU=2
#BACKUP=1
S
fi
set -a; . "$settings"; set +a
SRC=${SRC:-/srv/eolent-hosting/src}
REPO=${REPO:-git@github.com:eolent/eolent-hosting.git}
DEPLOY_KEY=${DEPLOY_KEY:-/etc/eolent-hosting/secrets/github-deploy-key}
KNOWN_HOSTS=${KNOWN_HOSTS:-/etc/eolent-hosting/github_known_hosts}
BRANCH=${BRANCH:-main}

install -d -m 0700 /etc/eolent-hosting /etc/eolent-hosting/secrets
# GitHub's published SSH host key (https://docs.github.com/authentication/keeping-your-account-and-data-secure/githubs-ssh-key-fingerprints): pinned, not trusted on first use.
[ -f "$KNOWN_HOSTS" ] || echo 'github.com ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl' > "$KNOWN_HOSTS"
if [ ! -f "$DEPLOY_KEY" ]; then
  home=$(getent passwd "${SUDO_USER:-root}" | cut -d: -f6)
  if [ -f "$home/server-github-key" ]; then install -m 0600 "$home/server-github-key" "$DEPLOY_KEY"; install -m 0644 "$home/server-github-key.pub" "$DEPLOY_KEY.pub"; rm -f "$home/server-github-key" "$home/server-github-key.pub"
  else ssh-keygen -q -t ed25519 -N '' -C "eolent-hosting server (read-only)" -f "$DEPLOY_KEY"; fi
  echo "Deploy key made."
fi
echo "Public deploy key (read-only access to $REPO):"; cat "$DEPLOY_KEY.pub"

export GIT_SSH_COMMAND="ssh -i $DEPLOY_KEY -o IdentitiesOnly=yes -o UserKnownHostsFile=$KNOWN_HOSTS -o StrictHostKeyChecking=yes -o BatchMode=yes"
if [ ! -d "$SRC/.git" ]; then
  install -d -m 0755 "$(dirname "$SRC")"
  if ! git clone -q --branch "$BRANCH" "$REPO" "$SRC"; then
    echo; echo "The clone failed: add the public key above as a deploy key of $REPO at GitHub (Settings, Deploy keys; leave 'Allow write access' off), then run this again."; exit 1
  fi
  echo "Cloned to $SRC."
fi

install -m 0755 "$here/eolent-hosting-update.sh" /usr/local/bin/eolent-hosting-update
install -m 0755 "$here/eolent-hosting-status.sh" /usr/local/bin/eolent-hosting-status
install -m 0644 "$here/eolent-hosting-update.service" "$here/eolent-hosting-update.timer" /etc/systemd/system/
systemctl daemon-reload
systemctl enable --now eolent-hosting-update.timer
systemctl list-timers eolent-hosting-update.timer --no-pager | sed -n 1,2p

if [ "${1:-}" != "--no-run" ]; then
  echo; echo "=== the first update (it waits when the hosted applications are busy) ==="
  /usr/local/bin/eolent-hosting-update || echo "(the update did not finish: see the lines above; the timer tries again)"
  echo; echo "=== status ==="
  /usr/local/bin/eolent-hosting-status || true
fi

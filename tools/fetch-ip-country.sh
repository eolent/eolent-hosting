#!/bin/sh
# Downloads the current month's "IP to Country Lite" list of DB-IP.com (Creative Commons Attribution 4.0; no account needed)
# into the given directory as dbip-country-lite.csv.gz, replacing the file only when the download is complete.
# Run it monthly (the login page re-reads the file when it changes). Attribution to DB-IP.com is shown on the sign-up page.
set -eu
dir="${1:?usage: fetch-ip-country.sh <directory>}"
mkdir -p "$dir"
for month in "$(date -u +%Y-%m)" "$(date -u -d 'last month' +%Y-%m 2>/dev/null || date -u -v-1m +%Y-%m)"; do
  url="https://download.db-ip.com/free/dbip-country-lite-$month.csv.gz"
  if curl -fsSL --retry 3 -o "$dir/.dbip.tmp" "$url"; then
    gzip -t "$dir/.dbip.tmp"
    mv "$dir/.dbip.tmp" "$dir/dbip-country-lite.csv.gz"
    echo "fetched $month"
    exit 0
  fi
done
echo "could not download the list" >&2
exit 1

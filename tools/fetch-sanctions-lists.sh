#!/bin/sh
# Downloads the UK and the US (OFAC SDN) sanctions lists into the given directory, each replacing its file only when the download is complete.
# The EU consolidated list needs an EU Login for its download link and cannot be fetched here: put the file as eu.xml into the same directory
# (or set EU_LIST_URL to the person's own tokenised download link, which is not kept anywhere). Nothing is sent to any of the sites but the request.
set -eu
dir="${1:?usage: fetch-sanctions-lists.sh <directory>}"
mkdir -p "$dir"
get() { # url, file
  curl -fsSL --retry 3 -o "$dir/.tmp" "$1"
  [ -s "$dir/.tmp" ]
  mv "$dir/.tmp" "$dir/$2"
  echo "fetched $2"
}
get "https://sanctionslist.fcdo.gov.uk/docs/UK-Sanctions-List.xml" uk.xml
base="https://sanctionslistservice.ofac.treas.gov/api/PublicationPreview/exports"
get "$base/SDN.CSV" sdn.csv
get "$base/ALT.CSV" alt.csv
get "$base/ADD.CSV" add.csv
if [ -n "${EU_LIST_URL:-}" ]; then get "$EU_LIST_URL" eu.xml; fi
[ -s "$dir/eu.xml" ] || echo "eu.xml is missing: the EU list has to be supplied by hand (see docs/screening.md)" >&2

#!/usr/bin/env bash
# Vérifie des fichiers contre SHA256SUMS.txt avant de les envoyer.
#
# Usage :  tools/release/verify-sums.sh <SHA256SUMS.txt> <fichier...>
#
# Chaque fichier doit avoir EXACTEMENT une ligne « <64 hex>  <nom de base> » dans la liste,
# et son empreinte calculée doit être celle-là. Sinon code 1 : rien n'est envoyé. Marche
# sous Linux (sha256sum) et macOS (shasum).

set -euo pipefail

[ "$#" -ge 2 ] || { echo "Usage : $0 <SHA256SUMS.txt> <fichier...>" >&2; exit 64; }
sums="$1"
shift
[ -f "$sums" ] || { echo "::error::$sums introuvable : envoi refusé."; exit 1; }

hash_of() {
  if command -v sha256sum >/dev/null; then sha256sum "$1"; else shasum -a 256 "$1"; fi | cut -d' ' -f1
}

for file in "$@"; do
  name="$(basename "$file")"
  [ -f "$file" ] || { echo "::error::$file introuvable : envoi refusé."; exit 1; }
  expected="$(awk -v n="$name" '($2 == n || $2 == "*" n) && $1 ~ /^[0-9a-f]{64}$/ { print $1 }' "$sums")"
  count="$(grep -c . <<<"$expected" || true)"
  if [ "$count" -ne 1 ]; then
    echo "::error::$name : une seule ligne attendue dans $(basename "$sums"), $count trouvée(s). Envoi refusé."
    exit 1
  fi
  actual="$(hash_of "$file")"
  if [ "$actual" != "$expected" ]; then
    echo "::error::$name : empreinte $actual, attendue $expected ($(basename "$sums")). Envoi refusé."
    exit 1
  fi
  echo "$name : empreinte conforme à $(basename "$sums") ($actual)."
done

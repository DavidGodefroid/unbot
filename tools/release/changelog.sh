#!/usr/bin/env bash
# Journal des changements en Markdown, tiré des messages Conventional Commits.
#
# Usage :  tools/release/changelog.sh <référence> [titre]
#
# Couvre les commits de <référence> qui ne sont pas dans le tag vX.Y.Z précédent le plus
# grand (tout l'historique s'il n'y en a pas). Sans dépendance : git et bash.
# Classement : ruptures (« type! : » ou « BREAKING CHANGE: » dans le corps), nouveautés
# (feat), corrections (fix), performances (perf), autres types connus, puis les messages
# hors convention, listés tels quels pour ne rien perdre.
# Le texte des commits est neutralisé avant d'entrer dans le Markdown (release GitHub,
# résumé d'exécution) : « @ » suivi d'une espace de largeur nulle (aucune mention, donc
# aucune notification), « < » et « & » en entités HTML (aucune balise interprétée).

set -euo pipefail

if [ "$#" -lt 1 ] || [ "$#" -gt 2 ]; then
  echo "Usage : $0 <référence> [titre]" >&2
  exit 64
fi
to="$1"
title="${2:-$1}"
ROOT="${UNBOT_ROOT:-$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel)}"
git -C "$ROOT" rev-parse --verify --quiet "$to^{commit}" >/dev/null ||
  { echo "référence inconnue : $to" >&2; exit 1; }

# Tag vX.Y.Z le plus grand parmi les ancêtres stricts de <référence>.
previous=""
if git -C "$ROOT" rev-parse --verify --quiet "$to^{commit}^" >/dev/null; then
  previous="$(git -C "$ROOT" tag --merged "$to^{commit}^" --list 'v*' |
    grep -E '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' |
    sed 's/^v//' | sort -t. -k1,1n -k2,2n -k3,3n | tail -n 1 || true)"
fi
range="$to"
[ -z "$previous" ] || range="v$previous..$to"

declare -A section=()
order=(breaking feat fix perf other loose)
declare -A heading=(
  [breaking]="Ruptures" [feat]="Nouveautés" [fix]="Corrections" [perf]="Performances"
  [other]="Autres changements" [loose]="Hors convention"
)
TYPES='build|chore|ci|docs|feat|fix|perf|refactor|revert|style|test'
count=0

while IFS= read -r -d $'\x1e' record; do
  record="${record#$'\n'}"
  [ -n "$record" ] || continue
  sha="${record%%$'\x1f'*}"
  rest="${record#*$'\x1f'}"
  subject="$(sed -e 's/&/\&amp;/g' -e 's/</\&lt;/g' -e 's/@/@\&#8203;/g' <<<"${rest%%$'\x1f'*}")"
  body="${rest#*$'\x1f'}"
  count=$((count + 1))
  if [[ "$subject" =~ ^($TYPES)(\(([^\)]+)\))?(!)?:[[:space:]]+(.+)$ ]]; then
    type="${BASH_REMATCH[1]}" scope="${BASH_REMATCH[3]}" bang="${BASH_REMATCH[4]}"
    line="${BASH_REMATCH[5]}"
    [ -z "$scope" ] || line="**$scope** : $line"
    [ "$type" = feat ] || [ "$type" = fix ] || [ "$type" = perf ] || line="$type : $line"
    if [ -n "$bang" ] || grep -qE '^BREAKING[ -]CHANGE:' <<<"$body"; then
      key=breaking
    else
      case "$type" in feat | fix | perf) key="$type" ;; *) key=other ;; esac
    fi
  else
    key=loose line="$subject"
  fi
  section[$key]+="- $line (${sha:0:7})"$'\n'
done < <(git -C "$ROOT" log --no-merges --format='%H%x1f%s%x1f%b%x1e' "$range")

printf '## %s\n\n' "$title"
if [ -n "$previous" ]; then
  printf 'Depuis v%s : %d commit(s).\n' "$previous" "$count"
else
  printf 'Première version : %d commit(s).\n' "$count"
fi
for key in "${order[@]}"; do
  [ -n "${section[$key]:-}" ] || continue
  printf '\n### %s\n\n%s' "${heading[$key]}" "${section[$key]}"
done

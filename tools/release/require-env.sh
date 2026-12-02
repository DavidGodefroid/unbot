#!/usr/bin/env bash
# Vérifie que des secrets sont présents avant une étape qui en a besoin, et les masque.
#
# Usage :  tools/release/require-env.sh <étape> <NOM...>
#
# Pour chaque NOM, lit la variable d'environnement du même nom (passée par « env: » depuis
# un secret). Toute variable vide est listée par son NOM, jamais par sa valeur, puis le
# script s'arrête (code 1) avec un renvoi à docs/release.md. Sinon, chaque ligne non vide de
# chaque valeur est masquée par « ::add-mask:: » : GitHub masque déjà les secrets entiers,
# pas toujours leurs lignes une à une (clé .p8, JSON du compte de service).

set -euo pipefail

[ "$#" -ge 2 ] || { echo "Usage : $0 <étape> <NOM...>" >&2; exit 64; }
stage="$1"
shift

missing=()
for name in "$@"; do
  [[ "$name" =~ ^[A-Z][A-Z0-9_]*$ ]] || { echo "nom de variable refusé : $name" >&2; exit 64; }
  [ -n "${!name:-}" ] || missing+=("$name")
done

if [ "${#missing[@]}" -gt 0 ]; then
  echo "::error title=secrets manquants ($stage)::${missing[*]} : secret(s) absent(s) de l'environnement GitHub de ce job (« release » ou « store-upload » ; jamais au niveau du dépôt). Étape « $stage » arrêtée. Créer ces secrets en suivant docs/release.md, section « Secrets GitHub »."
  if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
    # shellcheck disable=SC2016 # accents graves Markdown, pas de substitution voulue
    printf '### ARRÊT (%s) : secrets manquants\n\n%s\n\nProcédure : `docs/release.md`, section « Secrets GitHub ».\n' \
      "$stage" "$(printf -- '- `%s`\n' "${missing[@]}")" >>"$GITHUB_STEP_SUMMARY"
  fi
  exit 1
fi

for name in "$@"; do
  while IFS= read -r line || [ -n "$line" ]; do
    line="${line%$'\r'}"
    # Les lignes de MOINS DE 8 CARACTÈRES ne sont PAS masquées une à une : masquer « { »
    # ou « } » rendrait les journaux illisibles. Conséquence : un fragment de secret de
    # moins de 8 caractères seul sur sa ligne pourrait apparaître si une commande
    # l'affichait isolé. La valeur entière reste masquée par GitHub ; ne jamais afficher
    # un secret, même en partie.
    if [ "${#line}" -ge 8 ]; then echo "::add-mask::$line"; fi
  done <<<"${!name}"
done
echo "$stage : $# secret(s) présent(s) : $*"

#!/usr/bin/env bash
# Fichiers .meta d'un paquet Unity local écrit hors de l'éditeur (core/).
#
# Unity exige un .meta par fichier et par dossier d'un paquet ; sans éditeur, personne ne
# les crée. Ce script crée ceux qui manquent, au format minimal déjà présent dans core/ :
# le GUID est le md5 du chemin relatif à la racine du dépôt, donc le même sur toutes les
# machines. Un .meta existant n'est jamais modifié : son GUID est peut-être déjà référencé.
#
# Usage :  tools/gen-meta.sh [--check] [dossier]      (dossier relatif à la racine, défaut : core)
#   --check  n'écrit rien ; code 1 si un .meta manque ou est orphelin (sans fichier ni dossier).
#
# Ignorés, comme par Unity : les noms qui commencent par un point ou finissent par « ~ »
# (Tests~, .build, .editorconfig), avec tout leur contenu.
# Variable d'environnement : UNBOT_ROOT, racine du dépôt (défaut : celle du script).

set -euo pipefail

check=0
if [ "${1:-}" = --check ]; then
  check=1
  shift
fi
[ "$#" -le 1 ] || { echo "Usage : tools/gen-meta.sh [--check] [dossier]" >&2; exit 64; }
package="${1:-core}"
package="${package%/}"

ROOT="${UNBOT_ROOT:-$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel)}"
cd "$ROOT"
[ -d "$package" ] || { echo "dossier absent : $ROOT/$package" >&2; exit 66; }

missing=0
orphans=0
created=0
while IFS= read -r -d '' path; do
  case "$path" in
    *.meta)
      if [ ! -e "${path%.meta}" ]; then
        echo "    .meta orphelin : $path" >&2
        orphans=$((orphans + 1))
      fi
      continue
      ;;
  esac
  [ -e "$path.meta" ] && continue
  if [ "$check" = 1 ]; then
    echo "    .meta manquant : $path.meta" >&2
    missing=$((missing + 1))
    continue
  fi
  guid="$(printf '%s' "$path" | md5sum | cut -c1-32)"
  {
    printf 'fileFormatVersion: 2\nguid: %s\n' "$guid"
    if [ -d "$path" ]; then printf 'folderAsset: yes\n'; fi
  } >"$path.meta"
  echo "créé : $path.meta"
  created=$((created + 1))
done < <(find "$package" -mindepth 1 \( -name '.*' -o -name '*~' \) -prune -o -print0 | sort -z)

if [ "$check" = 1 ]; then
  if [ "$missing" -gt 0 ] || [ "$orphans" -gt 0 ]; then
    echo "$package : $missing .meta manquant(s), $orphans orphelin(s)." >&2
    echo "Lance tools/gen-meta.sh $package pour créer les manquants ; supprime les orphelins à la main." >&2
    exit 1
  fi
  echo "    $package : chaque fichier et dossier a son .meta, aucun orphelin."
  exit 0
fi
echo "$package : $created .meta créé(s)."
if [ "$orphans" -gt 0 ]; then
  echo "$package : $orphans .meta orphelin(s), à supprimer à la main." >&2
  exit 1
fi

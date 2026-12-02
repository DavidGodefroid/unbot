#!/usr/bin/env bash
# Version et numéro de build d'une release, dérivés du tag et du numéro d'exécution.
#
# Usage :  tools/release/version.sh <ref_type> <ref_name> <numéro d'exécution>
#   ref_type, ref_name : ceux de GitHub (« tag v1.2.3 », « branch main »).
#
# Écrit sur la sortie standard, au format de $GITHUB_OUTPUT :
#   version=X.Y.Z   version affichée (CFBundleShortVersionString, versionName)
#   build=N         numéro de build (CFBundleVersion, versionCode) : le numéro d'exécution
#   tag=vX.Y.Z      vide hors tag (essai à blanc sur une branche)
#
# Refuse (code 1, message ::error::) :
# - un tag qui n'est pas exactement vX.Y.Z ;
# - un tag dont la version diffère de bundleVersion dans client/ProjectSettings ;
# - un tag qui n'est pas strictement plus grand que TOUS les autres tags vX.Y.Z du dépôt
#   (ancêtres ou non : le workflow extrait avec « fetch-depth: 0 », donc tous les tags) ;
# - un numéro de build qui n'est pas un entier entre 1 et 2100000000 (borne de Play).
# Hors tag, la version est celle du projet : rien à comparer.

set -euo pipefail

[ "$#" -eq 3 ] || { echo "Usage : $0 <ref_type> <ref_name> <numéro d'exécution>" >&2; exit 64; }
ref_type="$1" ref_name="$2" run_number="$3"
ROOT="${UNBOT_ROOT:-$(git -C "$(dirname "${BASH_SOURCE[0]}")" rev-parse --show-toplevel)}"
SETTINGS="$ROOT/client/ProjectSettings/ProjectSettings.asset"
SEMVER='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'

error() { echo "::error::$*" >&2; exit 1; }

if ! [[ "$run_number" =~ ^[1-9][0-9]{0,9}$ ]] || [ "$run_number" -gt 2100000000 ]; then
  error "numéro de build « $run_number » refusé : entier de 1 à 2100000000 attendu (versionCode de Play)."
fi

[ -f "$SETTINGS" ] || error "$SETTINGS introuvable : impossible de lire la version du projet."
project="$(sed -n 's/^[[:space:]]*bundleVersion:[[:space:]]*\([^[:space:]]*\)[[:space:]]*$/\1/p' "$SETTINGS")"
[[ "$project" =~ $SEMVER ]] ||
  error "bundleVersion « $project » de client/ProjectSettings/ProjectSettings.asset n'est pas X.Y.Z."

tag=""
if [ "$ref_type" = tag ]; then
  [[ "$ref_name" =~ ^v(.*)$ && "${BASH_REMATCH[1]}" =~ $SEMVER ]] ||
    error "tag « $ref_name » refusé : attendu vX.Y.Z (sans zéro en tête ni suffixe)."
  version="${ref_name#v}"
  [ "$version" = "$project" ] ||
    error "le tag $ref_name ne correspond pas à bundleVersion $project du projet : mettre à jour client/ProjectSettings/ProjectSettings.asset par une PR, puis poser le tag sur ce commit."
  git -C "$ROOT" rev-parse --verify --quiet "$ref_name^{commit}" >/dev/null ||
    error "tag $ref_name introuvable dans le dépôt local : extraire avec « fetch-depth: 0 »."
  # TOUS les tags vX.Y.Z du dépôt, ancêtres ou non : un tag posé sur un commit plus ancien
  # (retour en arrière) ou sur une autre branche ne doit pas passer sous un tag existant.
  previous="$(git -C "$ROOT" tag --list 'v*' |
    grep -E '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' |
    grep -vxF -- "$ref_name" | sed 's/^v//' | sort -t. -k1,1n -k2,2n -k3,3n | tail -n 1 || true)"
  if [ -n "$previous" ]; then
    highest="$(printf '%s\n%s\n' "$previous" "$version" | sort -t. -k1,1n -k2,2n -k3,3n | tail -n 1)"
    if [ "$highest" != "$version" ] || [ "$previous" = "$version" ]; then
      error "le tag $ref_name n'est pas plus grand que le plus grand tag du dépôt, v$previous."
    fi
  fi
  tag="$ref_name"
else
  version="$project"
fi

printf 'version=%s\nbuild=%s\ntag=%s\n' "$version" "$run_number" "$tag"

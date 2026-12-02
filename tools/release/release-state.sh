#!/usr/bin/env bash
# État de la release GitHub d'un tag : « none » (aucune) ou « draft » (un brouillon).
#
# Usage :  tools/release/release-state.sh <tag>
#   Lit toutes les pages de « gh api repos/$GITHUB_REPOSITORY/releases » (GH_TOKEN).
#   Les brouillons ne sont listés qu'aux jetons qui peuvent écrire (contents: write) ;
#   les releases publiées le sont à tous.
#
# Refuse (code 1) : une release PUBLIÉE de ce tag existe (rien ne doit plus être signé,
# joint ni envoyé pour elle) ; plusieurs releases portent ce tag (laquelle compléter ?).

set -euo pipefail

[ "$#" -eq 1 ] || { echo "Usage : $0 <tag>" >&2; exit 64; }
tag="$1"
: "${GITHUB_REPOSITORY:?GITHUB_REPOSITORY manquant}"

pages="$(gh api --paginate "repos/$GITHUB_REPOSITORY/releases")" ||
  { echo "::error::liste des releases illisible : arrêt."; exit 1; }
# --paginate écrit un tableau JSON par page : on les réunit.
read -r published drafts < <(jq -rs --arg tag "$tag" \
  '[.[][] | select(.tag_name == $tag)] | "\(map(select(.draft | not)) | length) \(map(select(.draft)) | length)"' \
  <<<"$pages")

if [ "$published" -gt 0 ]; then
  echo "::error::la release $tag est déjà PUBLIÉE : rien n'est modifié ni envoyé. Une nouvelle version demande un nouveau tag."
  exit 1
fi
if [ "$drafts" -gt 1 ]; then
  echo "::error::$drafts brouillons portent le tag $tag : en supprimer à la main pour n'en garder qu'un, puis relancer."
  exit 1
fi
if [ "$drafts" -eq 1 ]; then echo draft; else echo none; fi

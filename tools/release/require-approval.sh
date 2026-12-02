#!/usr/bin/env bash
# Refuse de continuer si un environnement GitHub n'impose pas une approbation humaine
# sûre. À appeler en PREMIÈRE étape de tout job qui lit un secret de signature ou d'envoi.
#
# Usage :  tools/release/require-approval.sh <environnement>
#   Lit l'environnement par « gh api » (GH_TOKEN, GITHUB_REPOSITORY ; le job doit avoir la
#   permission « actions: read »).
#
# Refuse (code 1, message ::error::) si l'environnement :
# - n'a pas de règle « required_reviewers » avec au moins un relecteur ;
# - laisse le demandeur approuver son propre déploiement (prevent_self_review absent ou faux) ;
# - laisse les administrateurs contourner l'approbation (can_admins_bypass absent ou vrai :
#   la valeur par défaut de GitHub est vrai) ;
# - accepte d'autres références que des tags (deployment_branch_policy nulle, « protected
#   branches », ou une règle de type « branch » ou qui ne commence pas par « v »).
# Forme des réponses : schémas « environment » et « deployment-branch-policy » de l'API REST
# (github/rest-api-description) ; can_admins_bypass n'y figure pas mais est renvoyé
# (google/go-github, champ CanAdminsBypass) : son absence vaut refus.

set -euo pipefail

[ "$#" -eq 1 ] || { echo "Usage : $0 <environnement>" >&2; exit 64; }
envname="$1"
[[ "$envname" =~ ^[a-z][a-z0-9-]*$ ]] || { echo "nom d'environnement refusé : $envname" >&2; exit 64; }
: "${GITHUB_REPOSITORY:?GITHUB_REPOSITORY manquant}"
procedure="docs/release.md, section « Environnements »"

refuse() {
  echo "::error title=approbation non garantie ($envname)::$* Rien n'est signé ni envoyé. Voir $procedure."
  if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
    printf '### ARRÊT : environnement « %s » mal protégé\n\n%s\n' "$envname" "$*" >>"$GITHUB_STEP_SUMMARY"
  fi
  exit 1
}

env_json="$(gh api "repos/$GITHUB_REPOSITORY/environments/$envname")" ||
  refuse "environnement illisible (absent, ou permission « actions: read » manquante)."

rule="$(jq -c '[.protection_rules[]? | select(.type == "required_reviewers")] | first // {}' <<<"$env_json")"
reviewers="$(jq '(.reviewers // []) | length' <<<"$rule")"
[ "$reviewers" -ge 1 ] || refuse "aucun relecteur requis (« Required reviewers »)."
[ "$(jq -r '.prevent_self_review' <<<"$rule")" = true ] ||
  refuse "« Prevent self-review » n'est pas coché : l'auteur du tag pourrait approuver seul."
[ "$(jq -r '.can_admins_bypass' <<<"$env_json")" = false ] ||
  refuse "les administrateurs peuvent contourner l'approbation (« Allow administrators to bypass »), ou le champ can_admins_bypass est absent."
[ "$(jq -r '.deployment_branch_policy.custom_branch_policies // false' <<<"$env_json")" = true ] ||
  refuse "l'environnement n'est pas limité à des règles nommées (« Selected branches and tags »)."

policies="$(gh api "repos/$GITHUB_REPOSITORY/environments/$envname/deployment-branch-policies")" ||
  refuse "règles de tags illisibles."
jq -e '(.branch_policies | length) >= 1 and all(.branch_policies[]; .type == "tag" and (.name | startswith("v")))' \
  <<<"$policies" >/dev/null ||
  refuse "l'environnement doit n'accepter que des tags « v* » (aucune règle de branche)."

names="$(jq -r '[.reviewers[] | .reviewer.login // .reviewer.slug] | join(", ")' <<<"$rule")"
msg="Environnement « $envname » : $reviewers relecteur(s) requis ($names), auto-approbation et contournement interdits, tags v* seulement."
echo "$msg"
if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then echo "- $msg" >>"$GITHUB_STEP_SUMMARY"; fi

#!/usr/bin/env bash
# Test des scripts de tools/release/ : faux dépôt dans un dossier temporaire, puis chaque
# succès et chaque refus attendus. Ne demande que git et bash, aucun réseau.
# Usage : tools/tests/release_test.sh

set -uo pipefail

RELEASE="$(cd "$(dirname "${BASH_SOURCE[0]}")/../release" && pwd)"
F="$(mktemp -d)"
trap 'rm -rf "$F"' EXIT
export UNBOT_ROOT="$F" GIT_CONFIG_GLOBAL=/dev/null
export GIT_AUTHOR_NAME=t GIT_AUTHOR_EMAIL=t@example.invalid
export GIT_COMMITTER_NAME=t GIT_COMMITTER_EMAIL=t@example.invalid
unset GITHUB_STEP_SUMMARY
cd /
failures=0

# expect <code attendu> <motif attendu en sortie> <motif interdit ou ""> <commande...>
expect() {
  local want="$1" pattern="$2" forbidden="$3" out rc=0
  shift 3
  out="$("$@" 2>&1)" || rc=$?
  if [ "$want" = "$rc" ] && grep -qE -- "$pattern" <<<"$out" &&
    { [ -z "$forbidden" ] || ! grep -qE -- "$forbidden" <<<"$out"; }; then
    printf 'ok    %-40s code %s\n' "$CASE" "$rc"
  else
    printf 'RATÉ  %-40s code %s, attendu %s avec /%s/ sans /%s/\n%s\n' \
      "$CASE" "$rc" "$want" "$pattern" "$forbidden" "$out"
    failures=$((failures + 1))
  fi
}
commit() { git -C "$F" commit -q --allow-empty -m "$1"; }
set_version() {
  mkdir -p "$F/client/ProjectSettings"
  printf 'PlayerSettings:\n  productName: Unbot\n  bundleVersion: %s\n  AndroidBundleVersionCode: 1\n' \
    "$1" >"$F/client/ProjectSettings/ProjectSettings.asset"
  git -C "$F" add -A && commit "chore: version $1"
}
version() { bash "$RELEASE/version.sh" "$@"; }
changelog() { bash "$RELEASE/changelog.sh" "$@"; }
require() { bash "$RELEASE/require-env.sh" "$@"; }

git init -q -b main "$F"
set_version 1.2.0

# --- version.sh
CASE="usage" expect 64 'Usage' "" version tag v1.2.0
CASE="branche : version du projet" expect 0 '^version=1\.2\.0$' "" version branch main 7
CASE="branche : build = exécution" expect 0 '^build=7$' "" version branch main 7
CASE="branche : pas de tag" expect 0 '^tag=$' "" version branch main 7
git -C "$F" tag v1.2.0
CASE="tag égal au projet" expect 0 '^tag=v1\.2\.0$' "" version tag v1.2.0 8
CASE="tag différent du projet" expect 1 'ne correspond pas à bundleVersion 1\.2\.0' "" version tag v1.3.0 8
for bad in v1.2 1.2.0 v1.2.0-rc1 v01.2.0 v1.2.0.1 'v1.2.0 '; do
  CASE="tag mal formé « $bad »" expect 1 'attendu vX\.Y\.Z' "" version tag "$bad" 8
done
for bad in 0 -1 abc 2100000001 07; do
  CASE="build refusé « $bad »" expect 1 'numéro de build' "" version branch main "$bad"
done
CASE="build maximal" expect 0 '^build=2100000000$' "" version branch main 2100000000
set_version 1.10.0
git -C "$F" tag v1.10.0
CASE="1.10.0 après 1.2.0 (tri numérique)" expect 0 '^version=1\.10\.0$' "" version tag v1.10.0 9
set_version 1.9.0
git -C "$F" tag v1.9.0
CASE="tag plus petit que le précédent" expect 1 'plus grand tag du dépôt, v1\.10\.0' "" \
  version tag v1.9.0 10
set_version 1.11.0
CASE="tag absent du dépôt local" expect 1 'introuvable' "" version tag v1.11.0 11
sed -i 's/bundleVersion: .*/bundleVersion: 1.11/' "$F/client/ProjectSettings/ProjectSettings.asset"
CASE="bundleVersion mal formée" expect 1 "n'est pas X\.Y\.Z" "" version branch main 11
rm "$F/client/ProjectSettings/ProjectSettings.asset"
CASE="ProjectSettings absent" expect 1 'introuvable' "" version branch main 11
git -C "$F" checkout -q -- .
# Retour en arrière : v2.0.0 posé, puis v1.9.9 sur un commit PLUS ANCIEN (non descendant).
set_version 1.9.9
old="$(git -C "$F" rev-parse HEAD)"
set_version 2.0.0
git -C "$F" tag v2.0.0
git -C "$F" tag v1.9.9 "$old"
git -C "$F" checkout -q "$old"
CASE="retour en arrière refusé" expect 1 'plus grand tag du dépôt, v2\.0\.0' "" version tag v1.9.9 12
git -C "$F" checkout -q main
CASE="plus grand tag accepté" expect 0 '^tag=v2\.0\.0$' "" version tag v2.0.0 13

# --- changelog.sh
G="$F/changelog"
git init -q -b main "$G"
export UNBOT_ROOT="$G"
git -C "$G" commit -q --allow-empty -m "feat(core): ancienne arme"
git -C "$G" tag v0.1.0
git -C "$G" commit -q --allow-empty -m "feat(server): nouvelle RPC"
git -C "$G" commit -q --allow-empty -m "fix: rechargement"
git -C "$G" commit -q --allow-empty -m "perf(core): grille plus rapide"
git -C "$G" commit -q --allow-empty -m "ci(tools)!: check.sh exige gitleaks"
git -C "$G" commit -q --allow-empty -m "refactor(client): découpe" -m "BREAKING CHANGE: Game.Net renommé"
git -C "$G" commit -q --allow-empty -m "docs: guide"
git -C "$G" commit -q --allow-empty -m "Mise à jour sans convention"
git -C "$G" commit -q --allow-empty -m "fix(net): <img src=x> & merci @octocat"
git -C "$G" tag v0.2.0
CASE="changelog : titre" expect 0 '^## v0\.2\.0$' "" changelog v0.2.0
CASE="changelog : depuis le tag précédent" expect 0 '^Depuis v0\.1\.0 : 8 commit' "ancienne arme" changelog v0.2.0
CASE="changelog : @ et < neutralisés" expect 0 '^- \*\*net\*\* : &lt;img src=x> &amp; merci @&#8203;octocat' \
  '@octocat|<img' changelog v0.2.0
CASE="changelog : nouveauté avec portée" expect 0 '^- \*\*server\*\* : nouvelle RPC \([0-9a-f]{7}\)$' "" changelog v0.2.0
CASE="changelog : correction" expect 0 '^### Corrections$' "" changelog v0.2.0
CASE="changelog : performance" expect 0 '^- \*\*core\*\* : grille plus rapide' "" changelog v0.2.0
CASE="changelog : rupture par « ! »" expect 0 '^- ci : \*\*tools\*\* : check.sh exige gitleaks' "" changelog v0.2.0
CASE="changelog : rupture par le corps" expect 0 '^- refactor : \*\*client\*\* : découpe' "" changelog v0.2.0
CASE="changelog : rupture en premier" expect 0 '^### Ruptures$' "" bash -c "bash '$RELEASE/changelog.sh' v0.2.0 | grep -m1 '^### '"
CASE="changelog : autres types" expect 0 '^- docs : guide' "" changelog v0.2.0
CASE="changelog : hors convention" expect 0 '^- Mise à jour sans convention' "" changelog v0.2.0
CASE="changelog : premier tag" expect 0 '^Première version : 1 commit' "nouvelle RPC" changelog v0.1.0 "v0.1.0"
CASE="changelog : référence inconnue" expect 1 'référence inconnue' "" changelog v9.9.9
export UNBOT_ROOT="$F"

# --- require-env.sh
CASE="secrets : usage" expect 64 'Usage' "" require seule
CASE="secrets : nom refusé" expect 64 'nom de variable refusé' "" require etape 'A;B'
CASE="secrets : manquants listés" expect 1 'secrets manquants \(signature\)::VIDE ABSENT' "valeur-secrete" \
  env PRESENT=valeur-secrete VIDE= bash "$RELEASE/require-env.sh" signature PRESENT VIDE ABSENT
CASE="secrets : renvoi à la procédure" expect 1 'docs/release\.md' "" \
  env VIDE= bash "$RELEASE/require-env.sh" signature VIDE
CASE="secrets : lignes masquées" expect 0 '^::add-mask::ligne-numero-deux$' '^::add-mask::\}$' \
  env CLE=$'{\nligne-numero-deux\r\n}' bash "$RELEASE/require-env.sh" envoi CLE
SUMMARY="$F/summary.md"
CASE="secrets : résumé de l'exécution" expect 1 'secrets manquants' "" \
  env GITHUB_STEP_SUMMARY="$SUMMARY" VIDE= bash "$RELEASE/require-env.sh" signature VIDE
CASE="secrets : résumé écrit" expect 0 '^- .VIDE.$' "" cat "$SUMMARY"

# --- require-approval.sh, release-state.sh : faux « gh » qui rend des réponses de l'API
# REST écrites dans $API (forme : schémas « environment », « deployment-branch-policy »,
# « release » de github/rest-api-description).
API="$F/api"
mkdir -p "$API" "$F/bin"
cat >"$F/bin/gh" <<'GH'
#!/usr/bin/env bash
[ "$1" = api ] || exit 2
shift
[ "$1" != --paginate ] || shift
f="$API/$(tr '/' '_' <<<"${1#repos/o/r/}").json"
[ -f "$f" ] || { echo "gh: Not Found (HTTP 404)" >&2; exit 1; }
cat "$f"
GH
chmod +x "$F/bin/gh"
export API PATH="$F/bin:$PATH" GITHUB_REPOSITORY=o/r
# environment <reviewers> <prevent_self_review> <can_admins_bypass> <custom_branch_policies>
# (« absent » retire le champ)
environment() {
  jq -n --argjson n "$1" --arg self "$2" --arg bypass "$3" --arg custom "$4" '
    def opt($v): if $v == "absent" then null else ($v | fromjson) end;
    {name: "release",
     protection_rules: [{type: "wait_timer", wait_timer: 0},
       ({type: "required_reviewers", prevent_self_review: opt($self),
         reviewers: [range($n) | {type: "User", reviewer: {login: "humain\(.)"}}]}
        | with_entries(select(.value != null)))],
     can_admins_bypass: opt($bypass),
     deployment_branch_policy: (if $custom == "null" then null
       else {protected_branches: ($custom != "true"), custom_branch_policies: ($custom == "true")} end)}
    | with_entries(select(.key != "can_admins_bypass" or .value != null))' >"$API/environments_release.json"
}
policies() { jq -n --argjson p "$1" '{total_count: ($p | length), branch_policies: $p}' \
  >"$API/environments_release_deployment-branch-policies.json"; }
approval() { bash "$RELEASE/require-approval.sh" "$@"; }
TAGS='[{"id": 1, "name": "v*", "type": "tag"}]'

CASE="approbation : usage" expect 64 'Usage' "" approval
CASE="approbation : nom refusé" expect 64 "nom d'environnement refusé" "" approval 'release;x'
CASE="approbation : environnement absent" expect 1 'environnement illisible' "" approval release
environment 1 true false true && policies "$TAGS"
CASE="approbation : environnement sûr" expect 0 '1 relecteur\(s\) requis \(humain0\)' "::error" approval release
environment 0 true false true
CASE="approbation : aucun relecteur" expect 1 'aucun relecteur requis' "" approval release
environment 1 false false true
CASE="approbation : auto-approbation" expect 1 'Prevent self-review' "" approval release
environment 1 absent false true
CASE="approbation : prevent_self_review absent" expect 1 'Prevent self-review' "" approval release
environment 1 true true true
CASE="approbation : contournement admin" expect 1 'contourner' "" approval release
environment 1 true absent true
CASE="approbation : can_admins_bypass absent" expect 1 'contourner' "" approval release
environment 1 true false null
CASE="approbation : toutes branches" expect 1 'Selected branches and tags' "" approval release
environment 1 true false false
CASE="approbation : branches protégées" expect 1 'Selected branches and tags' "" approval release
environment 1 true false true && policies '[]'
CASE="approbation : aucune règle de tag" expect 1 'tags « v\* »' "" approval release
policies '[{"id": 1, "name": "v*", "type": "tag"}, {"id": 2, "name": "main", "type": "branch"}]'
CASE="approbation : règle de branche" expect 1 'aucune règle de branche' "" approval release
rm "$API/environments_release_deployment-branch-policies.json"
CASE="approbation : règles illisibles" expect 1 'règles de tags illisibles' "" approval release

state() { bash "$RELEASE/release-state.sh" "$@"; }
releases() { printf '%s\n' "$@" >"$API/releases.json"; }
CASE="release : liste illisible" expect 1 'illisible' "" state v1.0.0
releases '[{"tag_name": "v0.9.0", "draft": false}]' '[]'
CASE="release : aucune" expect 0 '^none$' "" state v1.0.0
releases '[{"tag_name": "v0.9.0", "draft": false}]' '[{"tag_name": "v1.0.0", "draft": true}]'
CASE="release : brouillon (2e page)" expect 0 '^draft$' "" state v1.0.0
releases '[{"tag_name": "v1.0.0", "draft": true}, {"tag_name": "v1.0.0", "draft": true}]'
CASE="release : deux brouillons" expect 1 '2 brouillons portent le tag v1\.0\.0' "" state v1.0.0
releases '[{"tag_name": "v1.0.0", "draft": true}]' '[{"tag_name": "v1.0.0", "draft": false}]'
CASE="release : déjà publiée" expect 1 'déjà PUBLIÉE' "" state v1.0.0

# --- verify-sums.sh
sums() { bash "$RELEASE/verify-sums.sh" "$@"; }
S="$F/sums"
mkdir -p "$S"
printf 'aab' >"$S/Unbot.aab"
printf 'ipa' >"$S/Unbot.ipa"
(cd "$S" && sha256sum Unbot.aab Unbot.ipa >SHA256SUMS.txt)
CASE="empreintes : conformes" expect 0 'Unbot\.ipa : empreinte conforme' "" sums "$S/SHA256SUMS.txt" "$S/Unbot.aab" "$S/Unbot.ipa"
CASE="empreintes : liste absente" expect 1 'introuvable' "" sums "$S/absent.txt" "$S/Unbot.aab"
CASE="empreintes : fichier absent" expect 1 'introuvable' "" sums "$S/SHA256SUMS.txt" "$S/Autre.aab"
printf 'aab modifié' >"$S/Unbot.aab"
CASE="empreintes : fichier modifié" expect 1 'Unbot\.aab : empreinte .* attendue' "" sums "$S/SHA256SUMS.txt" "$S/Unbot.aab"
grep Unbot.ipa "$S/SHA256SUMS.txt" >"$S/ipa-only.txt"
CASE="empreintes : ligne absente" expect 1 '0 trouvée' "" sums "$S/ipa-only.txt" "$S/Unbot.aab"
cat "$S/SHA256SUMS.txt" "$S/SHA256SUMS.txt" >"$S/double.txt"
CASE="empreintes : ligne en double" expect 1 '2 trouvée' "" sums "$S/double.txt" "$S/Unbot.ipa"

echo
if [ "$failures" -eq 0 ]; then echo "release_test.sh : tout passe."; else echo "release_test.sh : $failures échec(s)."; fi
[ "$failures" -eq 0 ]

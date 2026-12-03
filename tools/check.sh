#!/usr/bin/env bash
# Vérification locale unique d'Unbot, lancée par les agents et par la CI.
#
# Usage :  tools/check.sh <core|server|proto|balance|client|ar|net|presentation|app|repo|squad|all>
#
# « squad » (banc d'escouade de M5, Docker requis, plusieurs minutes) n'est pas lancé par « all ».
#
# Variables d'environnement :
#   UNBOT_ROOT         racine à vérifier (défaut : racine du dépôt Git du script)
#   UNBOT_INTEGRATION  1 = lance aussi les tests Go marqués `integration` (Docker requis)
#   UNBOT_BASE_REF     référence Git de comparaison pour buf breaking (défaut : origin/main)
#   UNBOT_SQUAD_RUNS   zone squad : nombre de répétitions du banc (défaut : 1)
#
# Codes de sortie : 0 tout passe, 64 usage, 66 zone absente (dossier inexistant,
# server/ sans go.mod, ar sans client/Assets/Game/AR/Occupancy, net, presentation ou app sans
# leur dossier Core/ sous client/Assets/Game/), 127 outil manquant, autre valeur non nulle = vérification en échec.
#
# Aucun autre réglage ne vient de l'environnement : dotnet et gitleaks tournent dans un
# environnement réduit à une liste blanche (voir clean_env), car MSBuild lit toute variable
# comme une propriété (NoWarn, ExcludeByFile...) et gitleaks obéit à GITLEAKS_CONFIG.
#
# Les versions d'outils attendues sont figées dans docs/versions.md et installées par
# tools/cloud-setup.sh. Pour le build, tools/app-config.json fait foi (identifiant et
# versions minimales d'OS) ; docs/versions.md documente et justifie ces valeurs.

set -euo pipefail

ZONES=(core server proto balance client ar net presentation app repo)
AR_DIR=client/Assets/Game/AR
NET_DIR=client/Assets/Game/Net
PRESENTATION_DIR=client/Assets/Game/Presentation
APP_DIR=client/Assets/Game/App
CORE_MIN_COVERAGE=80
SERVER_MIN_COVERAGE=70
ASSET_EXTENSIONS='png|jpg|jpeg|tga|psd|tif|tiff|exr|hdr|gif|bmp|webp|svg|fbx|glb|gltf|obj|dae|blend|wav|ogg|mp3|aif|aiff|flac|ttf|otf|mp4|mov|webm'

SELF="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/$(basename "${BASH_SOURCE[0]}")"
TOOLS_DIR="$(dirname "$SELF")"
ROOT="${UNBOT_ROOT:-$(git -C "$TOOLS_DIR" rev-parse --show-toplevel)}"
ROOT="$(cd "$ROOT" && pwd)"
BASE_REF="${UNBOT_BASE_REF:-origin/main}"
EXTRA_PROPS=() # propriétés MSBuild supplémentaires de check_pure

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

step() { printf '\n==> %s\n' "$*"; }
note() { printf '    %s\n' "$*"; }
# die <code> <message> : le code de sortie est toujours un argument, jamais une variable.
die() {
  local code="$1"
  shift
  printf 'ÉCHEC : %s\n' "$*" >&2
  exit "$code"
}
fail() { die 1 "$@"; }

# clean_env <commande...> : lance la commande avec les seules variables d'environnement
# nécessaires (chemins, langue, dossiers temporaires, proxy et certificats, réglages
# d'installation de .NET et de NuGet). Tout le reste est retiré.
clean_env() {
  local name kept=()
  for name in $(compgen -e); do
    case "$name" in
      PATH | HOME | USER | LOGNAME | LANG | LC_* | TERM | TMPDIR | TMP | TEMP | \
        HTTP_PROXY | HTTPS_PROXY | NO_PROXY | ALL_PROXY | http_proxy | https_proxy | no_proxy | all_proxy | \
        SSL_CERT_FILE | SSL_CERT_DIR | DOTNET_* | NUGET_*) kept+=("$name=${!name}") ;;
    esac
  done
  env -i "${kept[@]}" "$@"
}

usage() {
  echo "Usage : tools/check.sh <$(IFS='|'; echo "${ZONES[*]}")|squad|all>" >&2
  exit 64
}

need() {
  local tool
  for tool in "$@"; do
    command -v "$tool" >/dev/null 2>&1 ||
      die 127 "outil manquant : $tool. Lance tools/cloud-setup.sh puis recommence."
  done
}

zone_dir() {
  case "$1" in
    repo) echo "$ROOT" ;;
    # Le cœur pur de Game.AR : la zone n'existe qu'avec la grille d'occupation.
    ar) echo "$ROOT/$AR_DIR/Occupancy" ;;
    # Le cœur pur de Game.Net : la zone n'existe qu'avec son dossier Core/.
    net) echo "$ROOT/$NET_DIR/Core" ;;
    # Idem pour Game.Presentation et Game.App : leur dossier Core/.
    presentation) echo "$ROOT/$PRESENTATION_DIR/Core" ;;
    app) echo "$ROOT/$APP_DIR/Core" ;;
    # Le banc d'escouade : la zone n'existe qu'avec ses tests.
    squad) echo "$ROOT/$NET_DIR/Tests/EditMode/Squad" ;;
    *) echo "$ROOT/$1" ;;
  esac
}

# Une zone est absente sans son dossier ; server/ l'est aussi tant qu'il n'a que des
# migrations, sans module Go.
zone_absent_reason() {
  if [ ! -d "$(zone_dir "$1")" ]; then
    echo "le dossier $(zone_dir "$1") n'existe pas"
  elif [ "$1" = server ] && [ ! -f "$ROOT/server/go.mod" ]; then
    echo "$ROOT/server/go.mod n'existe pas encore (migrations seules), rien à vérifier"
  fi
}

need_dir() {
  local reason
  reason="$(zone_absent_reason "$1")"
  [ -z "$reason" ] || die 66 "zone $1 absente : $reason."
}

check_core() {
  need_dir core
  need dotnet
  local sln="$ROOT/core/Game.Core.sln"
  [ -f "$sln" ] || fail "solution absente : $sln"

  # core/ est aussi un paquet Unity local : sans .meta, l'éditeur en invente à chaque import.
  step "core : un .meta par fichier et par dossier du paquet Unity"
  UNBOT_ROOT="$ROOT" bash "$TOOLS_DIR/gen-meta.sh" --check core
  step "core : restauration"
  clean_env dotnet restore "$sln" --nologo -v quiet
  step "core : dotnet format --verify-no-changes"
  clean_env dotnet format "$sln" --verify-no-changes --no-restore
  step "core : build sans avertissement"
  clean_env dotnet build "$sln" --nologo --no-restore --no-incremental -warnaserror -v quiet
  step "core : tests et couverture de lignes (seuil $CORE_MIN_COVERAGE %)"
  # L'exclusion de l'assembly de tests est fixée dans le csproj de tests (core/Tests~/).
  clean_env dotnet test "$sln" --nologo --no-build \
    /p:CollectCoverage=true /p:Threshold="$CORE_MIN_COVERAGE" /p:ThresholdType=line \
    /p:CoverletOutputFormat=json "/p:CoverletOutput=$TMP/coverage/"
  # Sans le paquet coverlet.msbuild, les propriétés ci-dessus sont ignorées en silence.
  compgen -G "$TMP/coverage/*.json" >/dev/null ||
    fail "aucun rapport de couverture produit : le projet de tests doit référencer coverlet.msbuild."
}

check_server() {
  need_dir server
  need go gofmt golangci-lint
  # La version de Go vient de la ligne « go » de go.mod, téléchargée par GOTOOLCHAIN=auto :
  # ne pas forcer GOTOOLCHAIN ici.
  cd "$ROOT/server"

  step "server : gofmt"
  local unformatted
  unformatted="$(gofmt -l .)"
  [ -z "$unformatted" ] || fail "fichiers à passer à gofmt :"$'\n'"$unformatted"
  # Code Go de proto/match.proto : il doit être celui que produit server/genproto.sh. Les
  # outils, aux versions figées (protoc 36.2, protoc-gen-go v1.36.12), sont pris dans le PATH
  # (PROTOC et PROTOC_GEN_GO de l'environnement sont ignorés). Sans eux, le contrôle est
  # sauté et le dit ; avec d'autres versions, genproto.sh échoue.
  if [ -x "$ROOT/server/genproto.sh" ]; then
    step "server : code généré à jour (server/genproto.sh --check)"
    if command -v protoc >/dev/null 2>&1 && command -v protoc-gen-go >/dev/null 2>&1; then
      env -u PROTOC -u PROTOC_GEN_GO "$ROOT/server/genproto.sh" --check ||
        fail "server/gen/matchpb ne correspond pas à proto/match.proto : lance server/genproto.sh."
      note "server/gen/matchpb correspond à proto/match.proto."
    else
      note "SAUTÉ : protoc ou protoc-gen-go absent du PATH ; server/genproto.sh --check non lancé."
    fi
  fi
  # vet et lint couvrent aussi les fichiers d'intégration : ils doivent toujours compiler.
  step "server : go vet"
  go vet -tags integration ./...
  step "server : golangci-lint"
  golangci-lint run --build-tags integration ./...

  local tags=()
  if [ "${UNBOT_INTEGRATION:-0}" = 1 ]; then
    need docker
    # La suite d'intégration dure près de 10 min, le délai par défaut de « go test ».
    tags=(-tags integration -timeout 20m)
    step "server : go test -race avec les tests d'intégration (seuil $SERVER_MIN_COVERAGE %)"
  else
    step "server : go test -race (seuil $SERVER_MIN_COVERAGE %)"
  fi
  # -count=1 : le cache de « go test » ne suit pas les fichiers lus hors du module
  # (../balance), un réglage modifié resterait vert.
  go test -count=1 -race "${tags[@]}" -coverprofile="$TMP/cover.out" ./...
  local total
  total="$(go tool cover -func="$TMP/cover.out" | awk '$1 == "total:" { sub("%", "", $NF); print $NF }')"
  [ -n "$total" ] || fail "couverture totale illisible."
  note "couverture totale : $total %"
  awk -v t="$total" -v min="$SERVER_MIN_COVERAGE" 'BEGIN { exit !(t + 0 >= min) }' ||
    fail "couverture $total % sous le seuil de $SERVER_MIN_COVERAGE %."
  if [ "${#tags[@]}" -eq 0 ]; then
    note "SAUTÉ : tests d'intégration (-tags integration). Ils exigent Docker ;"
    note "la CI les lance, ou en local : UNBOT_INTEGRATION=1 tools/check.sh server"
    note "La couverture ci-dessus ne compte donc que les tests unitaires : celle de la CI,"
    note "mesurée avec les tests d'intégration, fait foi."
  fi
}

check_proto() {
  need_dir proto
  need buf git
  [ -f "$ROOT/proto/buf.yaml" ] || fail "configuration absente : $ROOT/proto/buf.yaml"
  cd "$ROOT/proto"

  step "proto : buf lint"
  buf lint
  step "proto : buf breaking contre $BASE_REF"
  git -C "$ROOT" rev-parse --verify --quiet "$BASE_REF^{commit}" >/dev/null ||
    fail "référence $BASE_REF introuvable : lance « git fetch origin main » (ou règle UNBOT_BASE_REF)."
  if ! git -C "$ROOT" cat-file -e "$BASE_REF:proto" 2>/dev/null; then
    note "SAUTÉ : pas de référence, breaking sauté ($BASE_REF ne contient pas encore proto/)."
    return 0
  fi
  # Extraction par git archive : fonctionne aussi dans un worktree et un clone partiel.
  mkdir "$TMP/base"
  git -C "$ROOT" archive "$BASE_REF" proto | tar -x -C "$TMP/base"
  buf breaking --against "$TMP/base/proto"
}

check_balance() {
  need_dir balance
  need python3
  step "balance : validation JSON Schema (draft 2020-12)"
  python3 "$TOOLS_DIR/validate_balance.py" "$ROOT/balance"
}

check_client() {
  need_dir client
  step "client : vérifications statiques"
  local game=client/Assets/Game file rc bad=()
  if [ -d "$ROOT/$game" ]; then
    # Hors d'un dossier Editor/, UnityEditor casse les builds joueur. Seule tolérance : un
    # fichier qui porte une directive « #if UNITY_EDITOR » (contrôle par fichier, pas par ligne).
    # Chemins relatifs à la racine : un dossier Editor/ au-dessus du dépôt ne compte pas.
    cd "$ROOT"
    rc=0
    grep -rlZE --include='*.cs' '^[[:space:]]*using[[:space:]]+UnityEditor|UnityEditor\.' "$game" \
      >"$TMP/unityeditor" || rc=$?
    [ "$rc" -le 1 ] || fail "grep a échoué (code $rc) en parcourant $game."
    while IFS= read -r -d '' file; do
      # Tests/EditMode/ : assemblies de tests limitées à l'éditeur par leur asmdef.
      case "$file" in */Editor/* | */Tests/EditMode/*) continue ;; esac
      rc=0
      grep -qE '^[[:space:]]*#[[:space:]]*(if|elif)[[:space:]].*UNITY_EDITOR' "$file" || rc=$?
      [ "$rc" -le 1 ] || fail "grep a échoué (code $rc) sur $file."
      [ "$rc" -eq 0 ] || bad+=("$file")
    done <"$TMP/unityeditor"
    [ "${#bad[@]}" -eq 0 ] ||
      fail "UnityEditor référencé hors dossier Editor/ et sans #if UNITY_EDITOR :$(printf '\n    %s' "${bad[@]}")"
    note "aucune référence à UnityEditor hors Editor/."
  else
    note "client/Assets/Game absent : rien à vérifier statiquement."
  fi
  if [ -d "$ROOT/client/Assets" ]; then
    # Le paquet Nakama embarque le client d'analyse Satori : le projet ne l'instancie jamais
    # (aucun SDK d'analyse). Le mot seul suffit à refuser le fichier, commentaires compris.
    cd "$ROOT"
    rc=0
    grep -rliE --include='*.cs' --include='*.asmdef' --include='*.asmref' 'satori' client/Assets \
      >"$TMP/satori" || rc=$?
    [ "$rc" -le 1 ] || fail "grep a échoué (code $rc) en parcourant client/Assets."
    mapfile -t bad <"$TMP/satori"
    [ "${#bad[@]}" -eq 0 ] ||
      fail "référence à Satori (client d'analyse embarqué par le paquet Nakama) :$(printf '\n    %s' "${bad[@]}")"
    note "aucune référence à Satori dans client/Assets."
  fi
  note "NON VÉRIFIÉ ICI : compilation, tests EditMode/PlayMode et builds Unity."
  note "Ils ne passent que par la CI (.github/workflows/client.yml) ; dis-le dans ton compte rendu."
}

# Cœur pur de Game.AR (grille d'occupation, niveaux d'appareil, monde, suivi) et de Game.Net
# (RPC, file des résumés, session, cellule) : compilé et testé hors Unity par les projets de
# tools/<zone>-pure-tests/, qui lient les sources de client/.
# Convention par défaut (Directory.Build.props de ces dossiers) : tout sous-dossier de
# Game/AR/ ou de Game/Net/, sauf Tests/ et Editor/, et tout sous-dossier de Tests/EditMode/ est
# du C# pur, lié en entier.
# Game.Presentation et Game.App ont, eux, des dossiers de vues et d'assets au même niveau que
# leur cœur : la convention ne leur convient pas. Leurs zones passent la liste explicite des
# dossiers purs (Core) en arguments supplémentaires ; seuls ces dossiers, et le même dossier
# sous Tests/EditMode/, sont liés et examinés.
# check_pure <zone> <dossier de l'assembly> <nom de l'assembly> <propriété MSBuild des sorties> <non vérifié ici> [dossier pur...]
check_pure() {
  local zone="$1" base="$2" assembly="$3" out_property="$4" unverified="$5"
  shift 5
  local explicit=("$@")
  need_dir "$zone"
  need dotnet
  local project="$TOOLS_DIR/$zone-pure-tests/Tests/$assembly.Pure.Tests.csproj" tests dir name rc
  local pure=() tested=() untested=() scanned=() bad=()
  [ -f "$ROOT/core/Game.Core.csproj" ] || fail "projet absent : $ROOT/core/Game.Core.csproj"
  cd "$ROOT"
  for dir in "$base"/*/; do
    [ -d "$dir" ] || continue
    name="$(basename "$dir")"
    case "$name" in Tests | Editor) continue ;; esac
    if [ "${#explicit[@]}" -gt 0 ]; then
      case " ${explicit[*]} " in *" $name "*) ;; *) continue ;; esac
    fi
    pure+=("$name")
    scanned+=("$base/$name")
    [ -d "$base/Tests/EditMode/$name" ] || untested+=("$name")
  done
  for dir in "$base"/Tests/EditMode/*/; do
    [ -d "$dir" ] || continue
    name="$(basename "$dir")"
    if [ "${#explicit[@]}" -gt 0 ]; then
      case " ${explicit[*]} " in *" $name "*) ;; *) continue ;; esac
    fi
    tested+=("$name")
    scanned+=("${dir%/}")
  done

  step "$zone : aucun fichier Unity dans les dossiers purs (${pure[*]})"
  rc=0
  grep -rlE --include='*.cs' \
    '^[[:space:]]*using[[:space:]]+(static[[:space:]]+)?(UnityEngine|UnityEditor|Unity\.)|Unity(Engine|Editor)\.[A-Za-z_]' \
    "${scanned[@]}" >"$TMP/$zone-unity" || rc=$?
  [ "$rc" -le 1 ] || fail "grep a échoué (code $rc) en parcourant $base."
  mapfile -t bad <"$TMP/$zone-unity"
  [ "${#bad[@]}" -eq 0 ] ||
    fail "fichier dépendant de Unity dans un dossier pur de $assembly (sa place : la racine de $base ou de Tests/EditMode) :$(printf '\n    %s' "${bad[@]}")"

  # Sans fichier de test, « dotnet test » réussirait sans rien vérifier.
  tests=0
  for name in "${tested[@]}"; do
    tests=$((tests + $(find "$base/Tests/EditMode/$name" -name '*.cs' 2>/dev/null | wc -l)))
  done
  [ "$tests" -gt 0 ] || fail "aucun fichier de test dans les dossiers purs de $base/Tests/EditMode (${pure[*]})."
  [ "${#untested[@]}" -eq 0 ] ||
    note "NON TESTÉ : pas de dossier Tests/EditMode/ pour ${untested[*]}."

  step "$zone : build sans avertissement et tests NUnit hors Unity ($tests fichier(s) de test : ${tested[*]})"
  # UNBOT_ROOT : l'hôte de test démarre dans le dossier de sortie, d'où les tests qui lisent
  # balance/ (Presentation, App) ne la retrouveraient pas.
  clean_env env "UNBOT_ROOT=$ROOT" dotnet test "$project" --nologo "-p:UnbotRoot=$ROOT" "-p:$out_property=$TMP/$zone/" "${EXTRA_PROPS[@]}"
  note "NON VÉRIFIÉ ICI : $unverified (CI client.yml)."
}

check_ar() {
  check_pure ar "$AR_DIR" Game.AR UnbotArOut "compilation par Unity et adaptateurs AR Foundation"
}

check_presentation() {
  check_pure presentation "$PRESENTATION_DIR" Game.Presentation UnbotPresentationOut \
    "compilation par Unity et vues URP / UI Toolkit" Core
}

# Game.App référence le cœur pur de Game.Presentation (tools/presentation-pure-tests/Lib).
check_app() {
  # Ses sorties, comme celles de Game.App, vont dans le dossier temporaire et non dans tools/.
  EXTRA_PROPS=("-p:UnbotPresentationOut=$TMP/app-presentation/")
  check_pure app "$APP_DIR" Game.App UnbotAppOut \
    "compilation par Unity, AppBootstrap et BalanceSync" Core
  # Adaptateurs de l'escouade (App/Squad) entre Game.Net et Game.AR, testés hors Unity.
  [ -d "$APP_DIR/Squad" ] || return 0
  step "app : adaptateurs de l'escouade, tests hors Unity"
  clean_env env "UNBOT_ROOT=$ROOT" dotnet test "$TOOLS_DIR/app-squad-tests/Game.App.Squad.Tests.csproj" --nologo \
    "-p:UnbotRoot=$ROOT" "-p:UnbotAppSquadOut=$TMP/app-squad/" "-p:UnbotAppOut=$TMP/app-squad-app/" \
    "-p:UnbotNetOut=$TMP/app-squad-net/" "-p:UnbotArOut=$TMP/app-squad-ar/" \
    "-p:UnbotPresentationOut=$TMP/app-squad-presentation/" || fail "app : tests des adaptateurs de l'escouade"
  # Banc d'escouade du produit (zone squad) : compilé seulement ici, pour qu'il suive Game.App sans Docker.
  step "app : compilation du banc d'escouade du produit (exécuté par la zone squad)"
  clean_env dotnet build "$TOOLS_DIR/squad-sim/product/Game.App.SquadBench.csproj" --nologo \
    "-p:UnbotRoot=$ROOT" "-p:UnbotSquadBenchOut=$TMP/squad-bench/" "-p:UnbotAppOut=$TMP/squad-bench-app/" \
    "-p:UnbotNetOut=$TMP/squad-bench-net/" "-p:UnbotArOut=$TMP/squad-bench-ar/" \
    "-p:UnbotPresentationOut=$TMP/squad-bench-presentation/" || fail "app : compilation du banc d'escouade du produit"
}

# Les tests de bout en bout (Tests/EditMode/EndToEnd) sont liés mais ignorés sans UNBOT_E2E_URL,
# que clean_env ne transmet pas : cette zone n'appelle jamais de serveur.
check_net() {
  check_pure net "$NET_DIR" Game.Net UnbotNetOut \
    "compilation par Unity, adaptateur du SDK Nakama et tests de bout en bout contre un serveur"
}

# Banc d'escouade de M5 (issue #23) : quatre clients C# hors Unity contre un VRAI Nakama et le module
# Go, en conteneurs jetables. Deux bancs : celui du produit (tools/squad-sim/product, SquadSession et
# adaptateurs de Game.App, Game.Net et Game.Core réels) et l'ancien (Game.Net, simulation du banc) ;
# UNBOT_SQUAD_BENCH=product ou legacy n'en lance qu'un. Détail dans tools/squad-sim/run.sh.
check_squad() {
  need_dir squad
  need docker go dotnet
  local runs="${UNBOT_SQUAD_RUNS:-1}"
  case "$runs" in '' | *[!0-9]* | 0) die 64 "UNBOT_SQUAD_RUNS doit être un entier positif." ;; esac
  step "squad : banc d'escouade contre Nakama en conteneur, $runs répétition(s)"
  clean_env env "UNBOT_ROOT=$ROOT" bash "$TOOLS_DIR/squad-sim/run.sh" "$runs" ||
    fail "banc d'escouade en échec (voir la sortie ci-dessus)."
}

# Vrai si docs/assets-licenses.md cite le chemin exact de l'asset, ou un dossier qui le
# contient (chemin terminé par « / », strictement sous client/Assets/).
declare -A DIR_CITED=()
asset_cited() {
  local file="$1" licenses="$2" dir
  [ -f "$licenses" ] || return 1
  grep -qF -- "$file" "$licenses" && return 0
  dir="${file%/*}"
  while [ "$dir" != client/Assets ]; do
    if [ -z "${DIR_CITED[$dir]:-}" ]; then
      # Le « / » final doit clore le chemin cité : fin de ligne, espace ou ponctuation.
      if P="$dir/" awk '
        { s = $0
          while ((i = index(s, ENVIRON["P"])) > 0) {
            c = substr(s, i + length(ENVIRON["P"]), 1)
            if (c == "" || c ~ /[[:space:]`|)\]"\047,;:*<]/) { found = 1; exit }
            s = substr(s, i + 1)
          } }
        END { exit !found }' "$licenses"; then DIR_CITED[$dir]=oui; else DIR_CITED[$dir]=non; fi
    fi
    [ "${DIR_CITED[$dir]}" = oui ] && return 0
    dir="${dir%/*}"
  done
  return 1
}

check_repo() {
  need gitleaks git
  git -C "$ROOT" rev-parse --git-dir >/dev/null 2>&1 || fail "$ROOT n'est pas un dépôt Git."

  step "repo : gitleaks sur l'historique"
  clean_env gitleaks git --no-banner --redact "$ROOT"
  step "repo : gitleaks sur l'arbre de travail (fichiers suivis ou non ignorés)"
  # Arbre de liens : évite de fouiller .git, les dossiers de build et les fichiers ignorés.
  local file
  git -C "$ROOT" ls-files -z --cached --others --exclude-standard >"$TMP/files"
  mkdir -p "$TMP/tree"
  while IFS= read -r -d '' file; do
    [ -f "$ROOT/$file" ] || continue
    mkdir -p "$TMP/tree/$(dirname "$file")"
    ln -s "$ROOT/$file" "$TMP/tree/$file"
  done <"$TMP/files"
  (cd "$TMP/tree" && clean_env gitleaks dir --no-banner --redact --follow-symlinks .)

  step "repo : licences des assets"
  local assets="$ROOT/client/Assets" licenses="$ROOT/docs/assets-licenses.md" missing=0 count=0
  if [ ! -d "$assets" ]; then
    note "client/Assets absent : rien à vérifier."
    return 0
  fi
  find "$assets" -type f -regextype posix-extended -iregex ".*\.($ASSET_EXTENSIONS)" -print0 |
    sort -z >"$TMP/assets"
  while IFS= read -r -d '' file; do
    count=$((count + 1))
    if ! asset_cited "${file#"$ROOT/"}" "$licenses"; then
      echo "    sans licence consignée : ${file#"$ROOT/"}" >&2
      missing=$((missing + 1))
    fi
  done <"$TMP/assets"
  [ "$missing" -eq 0 ] ||
    fail "$missing asset(s) sans ligne citant leur chemin ou leur dossier dans docs/assets-licenses.md."
  note "$count asset(s), tous couverts par docs/assets-licenses.md."
}

check_all() {
  local zone rc passed=() failed=() absent=()
  for zone in "${ZONES[@]}"; do
    if [ -n "$(zone_absent_reason "$zone")" ]; then
      absent+=("$zone")
      continue
    fi
    # Un processus par zone : set -e y reste actif et un échec n'arrête pas les suivantes.
    rc=0
    UNBOT_ROOT="$ROOT" bash "$SELF" "$zone" || rc=$?
    if [ "$rc" -eq 0 ]; then passed+=("$zone"); else failed+=("$zone (code $rc)"); fi
  done
  step "Bilan"
  note "réussies : ${passed[*]:-aucune}"
  note "absentes (non vérifiées) : ${absent[*]:-aucune}"
  note "en échec : ${failed[*]:-aucune}"
  [ "${#failed[@]}" -eq 0 ] || fail "${#failed[@]} zone(s) en échec."
}

[ "$#" -eq 1 ] || usage
case "$1" in
  core | server | proto | balance | client | ar | net | presentation | app | repo | squad | all) "check_$1" ;;
  *) usage ;;
esac
printf '\nOK : %s\n' "$1"

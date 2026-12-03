#!/usr/bin/env bash
# Banc d'escouade de M5 (issue #23) : quatre clients C# hors Unity, construits sur Game.Core et
# Game.Net réels, jouent contre un VRAI Nakama 3.42.0 chargé du module Go de ce dépôt.
#
# Usage :  tools/squad-sim/run.sh [répétitions] [nom de test]
#   répétitions : défaut 1 ; nom de test : un seul scénario (par exemple TwoHostsLostInARow).
#
# Ce que fait le script, dans des conteneurs jetables préfixés « unbot-squadsim-<pid> » (Docker est
# partagé : rien d'autre n'est touché) :
#   1. PostgreSQL et Nakama aux images ET digests de server/docker-compose.yml ;
#   2. tables de Nakama (nakama migrate up), puis migrations du jeu (server/docker/migrate.sh) ;
#   3. module Go compilé dans nakama-pluginbuilder, dépendances lues dans le cache Go de la machine
#      (GOPROXY=off), comme server/internal/itest ;
#   4. Nakama avec les réglages de docker-compose.yml (nœud, durée des jetons, connexions) ;
#   5. autant de fois que demandé, les deux bancs, mêmes quatre scénarios, avec UNBOT_E2E_URL,
#      UNBOT_E2E_SERVER_KEY et UNBOT_SQUAD_PG (conteneur PostgreSQL, pour vérifier le règlement en base) :
#      - celui du produit, tools/squad-sim/product/ : quatre SquadSession de Game.App (joueur et hôte, avec
#        SquadHostSimulation de Game.Core) sur les adaptateurs du produit ; seuls la colocalisation, la
#        géométrie locale, la caméra et les entrées sont simulées ;
#      - l'historique, client/Assets/Game/Net/Tests/EditMode/Squad/ par tools/net-pure-tests/ : sa propre
#        simulation de l'hôte et ses propres joueurs, gardé tant que le premier n'a pas fait ses preuves.
#      UNBOT_SQUAD_BENCH=product ou legacy n'en lance qu'un.
# Les conteneurs, le réseau et le dossier temporaire sont supprimés à la sortie. UNBOT_ROOT : racine du
# dépôt à tester (défaut : celle du script). Une répétition des deux bancs dure environ 5 min.
#
# Codes de sortie : 0 toutes les répétitions passent, 64 usage, 127 outil manquant, autre valeur :
# nombre de répétitions en échec (ou échec de la mise en place).
set -euo pipefail

RUNS="${1:-1}"
ONLY="${2:-}"
BENCH="${UNBOT_SQUAD_BENCH:-both}"
case "$RUNS" in '' | *[!0-9]* | 0) echo "Usage : tools/squad-sim/run.sh [répétitions] [nom de test]" >&2; exit 64 ;; esac
case "$ONLY" in *[!A-Za-z]*) echo "nom de test invalide : $ONLY" >&2; exit 64 ;; esac
case "$BENCH" in product | legacy | both) ;; *) echo "UNBOT_SQUAD_BENCH invalide : $BENCH" >&2; exit 64 ;; esac
for tool in docker go dotnet; do
  command -v "$tool" >/dev/null 2>&1 || { echo "outil manquant : $tool" >&2; exit 127; }
done

ROOT="$(cd "${UNBOT_ROOT:-$(dirname "${BASH_SOURCE[0]}")/../..}" && pwd)" # UNBOT_ROOT : racine à tester
COMPOSE="$ROOT/server/docker-compose.yml"
PREFIX="unbot-squadsim-$$"
KEY="squadsim-server-key" # clé de ce serveur jetable seulement
TMP="$(mktemp -d)"
# shellcheck disable=SC2317 # appelée par trap
cleanup() {
  docker rm -f -v "$PREFIX-nakama" "$PREFIX-pg" >/dev/null 2>&1 || true
  docker network rm "$PREFIX" >/dev/null 2>&1 || true
  rm -rf "$TMP"
}
trap cleanup EXIT

# Valeur d'une ancre d'image (« x-nakama-image: &nakama-image <image> ») ou d'une variable
# « ${NOM:-valeur} » de docker-compose.yml : le banc tourne comme l'environnement local.
image() { sed -n "s/^x-$1-image: &$1-image //p" "$COMPOSE"; }
default() { sed -n "s/.*\${$1:-\([^}]*\)}.*/\1/p" "$COMPOSE" | head -n 1; }
PG_IMAGE="$(image postgres)"
NAKAMA_IMAGE="$(image nakama)"
BUILDER_IMAGE="$(sed -n 's/^ *image: \(heroiclabs\/nakama-pluginbuilder:.*\)$/\1/p' "$COMPOSE")"
NODE="$(sed -n 's/.*--name \([^ ]*\)$/\1/p' "$COMPOSE")"
if [ -z "$PG_IMAGE" ] || [ -z "$NAKAMA_IMAGE" ] || [ -z "$BUILDER_IMAGE" ] || [ -z "$NODE" ]; then
  echo "docker-compose.yml : image ou nom de nœud introuvable" >&2
  exit 1
fi

step() { printf '\n==> %s\n' "$*"; }
wait_for() { # wait_for <secondes> <commande...>
  local deadline=$((SECONDS + $1))
  shift
  until "$@" >/dev/null 2>&1; do
    [ "$SECONDS" -lt "$deadline" ] || { echo "délai dépassé : $*" >&2; return 1; }
    sleep 1
  done
}

step "PostgreSQL ($PG_IMAGE)"
docker network create "$PREFIX" >/dev/null
docker run -d --name "$PREFIX-pg" --network "$PREFIX" -e POSTGRES_PASSWORD=squadsim -e POSTGRES_DB=nakama \
  "$PG_IMAGE" -c "max_connections=$(default POSTGRES_MAX_CONNECTIONS)" >/dev/null
wait_for 60 docker exec "$PREFIX-pg" pg_isready -h 127.0.0.1 -U postgres -d nakama
DSN="postgres:squadsim@$PREFIX-pg:5432/nakama"

step "tables de Nakama, puis migrations du jeu"
docker run --rm --network "$PREFIX" --entrypoint /nakama/nakama "$NAKAMA_IMAGE" \
  migrate up --database.address "$DSN" >"$TMP/migrate.log" 2>&1 || { cat "$TMP/migrate.log"; exit 1; }
docker run --rm --network "$PREFIX" -e PGHOST="$PREFIX-pg" -e PGUSER=postgres -e PGPASSWORD=squadsim -e PGDATABASE=nakama \
  -v "$ROOT/server/migrations:/migrations:ro" -v "$ROOT/server/docker/migrate.sh:/usr/local/bin/unbot-migrate:ro" \
  --entrypoint /bin/sh "$PG_IMAGE" /usr/local/bin/unbot-migrate

step "module Go ($BUILDER_IMAGE)"
(cd "$ROOT/server" && go mod download)
mkdir -p "$TMP/modules"
docker run --rm -v "$ROOT/server:/backend:ro" -v "$(cd "$ROOT/server" && go env GOMODCACHE):/go/pkg/mod:ro" \
  -v "$TMP/modules:/out" -w /backend -e GOTOOLCHAIN=local -e GOPROXY=off -e GOFLAGS=-mod=readonly \
  "$BUILDER_IMAGE" build -trimpath -buildvcs=false -buildmode=plugin -o /out/unbot.so .

step "Nakama ($NAKAMA_IMAGE, nœud $NODE)"
docker run -d --name "$PREFIX-nakama" --network "$PREFIX" -p 127.0.0.1::7350 \
  -v "$TMP/modules:/nakama/data/modules:ro" -v "$ROOT/balance:/nakama/data/balance:ro" \
  -e UNBOT_BALANCE_DIR=/nakama/data/balance -e UNBOT_ENV=development -e UNBOT_THREAT_SALT=dev-only-threat-salt --entrypoint /nakama/nakama "$NAKAMA_IMAGE" \
  --name "$NODE" --database.address "$DSN" --runtime.path /nakama/data/modules --logger.level INFO \
  --socket.server_key "$KEY" \
  --database.max_open_conns "$(default NAKAMA_DB_MAX_OPEN_CONNS)" \
  --database.max_idle_conns "$(default NAKAMA_DB_MAX_IDLE_CONNS)" \
  --session.token_expiry_sec "$(default NAKAMA_SESSION_TOKEN_EXPIRY_SEC)" \
  --session.refresh_token_expiry_sec "$(default NAKAMA_REFRESH_TOKEN_EXPIRY_SEC)" \
  --shutdown_grace_sec "$(default NAKAMA_SHUTDOWN_GRACE_SEC)" >/dev/null
URL="http://$(docker port "$PREFIX-nakama" 7350/tcp | head -n 1)"
wait_for 60 curl -fsS "$URL/healthcheck" || { docker logs "$PREFIX-nakama" | tail -n 30; exit 1; }
echo "    $URL"

# bench <nom> <projet> <classe de tests> <propriétés MSBuild...> : une répétition d'un banc.
bench() {
  local name="$1" project="$2" tests="$3"
  shift 3
  step "banc $name, répétition $run/$RUNS"
  UNBOT_E2E_URL="$URL" UNBOT_E2E_SERVER_KEY="$KEY" UNBOT_SQUAD_PG="$PREFIX-pg" UNBOT_ROOT="$ROOT" \
    dotnet test "$project" --nologo "-p:UnbotRoot=$ROOT" "$@" --filter "FullyQualifiedName~$tests.$ONLY" \
    --logger "console;verbosity=normal"
}

failed=0
for run in $(seq 1 "$RUNS"); do
  ok=1
  if [ "$BENCH" != legacy ]; then
    bench "du produit" "$ROOT/tools/squad-sim/product/Game.App.SquadBench.csproj" Game.App.SquadBench.ProductEncounterTests \
      "-p:UnbotSquadBenchOut=$TMP/product/" "-p:UnbotAppOut=$TMP/app/" "-p:UnbotNetOut=$TMP/net/" \
      "-p:UnbotArOut=$TMP/ar/" "-p:UnbotPresentationOut=$TMP/presentation/" || ok=0
  fi
  if [ "$BENCH" != product ]; then
    bench historique "$ROOT/tools/net-pure-tests/Tests/Game.Net.Pure.Tests.csproj" Game.Net.Tests.Squad.SquadEncounterTests \
      "-p:UnbotNetOut=$TMP/build/" || ok=0
  fi
  if [ "$ok" = 0 ]; then
    failed=$((failed + 1))
    docker logs "$PREFIX-nakama" 2>&1 | grep -iE 'error|panic' | tail -n 20 || true
  fi
done
step "Bilan : $((RUNS - failed))/$RUNS répétitions réussies"
exit "$failed"

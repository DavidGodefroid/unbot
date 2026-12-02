#!/usr/bin/env bash
# Génère le code Go de proto/match.proto dans server/gen/matchpb/ (docs/spec.md, section 5).
#
# Usage :  server/genproto.sh          régénère
#          server/genproto.sh --check  échoue si le code commité n'est pas à jour
#
# Outils locaux, aux versions figées (docs/versions.md : protobuf v1.36.12) : protoc 36.2
# et protoc-gen-go v1.36.12, dans le PATH ou désignés par PROTOC et PROTOC_GEN_GO. Pas
# de plug-in distant. protoc-gen-go s'installe depuis le cache de modules :
#   GOBIN=<dossier> go install google.golang.org/protobuf/cmd/protoc-gen-go@v1.36.12
#
# Ce script ne génère que le Go du serveur. Le script commun Go + C# prévu dans proto/
# relève de l'orchestrateur.
set -euo pipefail

SERVER="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(dirname "$SERVER")"
PROTOC="${PROTOC:-protoc}"
PROTOC_GEN_GO="${PROTOC_GEN_GO:-$(command -v protoc-gen-go || true)}"
WANT_PROTOC="libprotoc 36.2"
WANT_GEN="protoc-gen-go v1.36.12"

[ -n "$PROTOC_GEN_GO" ] || { echo "protoc-gen-go introuvable" >&2; exit 127; }
[ "$("$PROTOC" --version)" = "$WANT_PROTOC" ] || { echo "protoc attendu : $WANT_PROTOC" >&2; exit 1; }
[ "$("$PROTOC_GEN_GO" --version)" = "$WANT_GEN" ] || { echo "plug-in attendu : $WANT_GEN" >&2; exit 1; }

OUT="$(mktemp -d)"
trap 'rm -rf "$OUT"' EXIT
"$PROTOC" --plugin=protoc-gen-go="$PROTOC_GEN_GO" -I "$ROOT/proto" \
  --go_out="$OUT" --go_opt=module=github.com/davidgodefroid/unbot/server match.proto

if [ "${1:-}" = --check ]; then
  diff "$OUT/gen/matchpb/match.pb.go" "$SERVER/gen/matchpb/match.pb.go" >/dev/null ||
    { echo "server/gen/matchpb n'est pas à jour : lancer server/genproto.sh" >&2; exit 1; }
  exit 0
fi
mkdir -p "$SERVER/gen/matchpb"
cp "$OUT/gen/matchpb/match.pb.go" "$SERVER/gen/matchpb/match.pb.go"

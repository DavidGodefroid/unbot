#!/usr/bin/env bash
# Installe les outils de vérification absents d'une machine neuve (session cloud
# Claude Code, VM de contributeur) : .NET SDK, buf, golangci-lint, gitleaks, git-lfs,
# ainsi que shellcheck et le module Python jsonschema (pour tools/check.sh balance).
#
# Idempotent : un outil déjà présent est laissé tel quel. Un échec d'installation
# n'arrête pas le script ; le bilan final liste ce qui manque et le code de sortie
# vaut le nombre d'outils manquants.
#
# Usage :  tools/cloud-setup.sh
# Réglages par variables d'environnement :
#   PREFIX          dossier d'installation (défaut : /usr/local en root, ~/.local sinon)
#   DOTNET_CHANNEL  canal du SDK .NET (défaut : 10.0)
#
# Les versions exactes sont figées dans docs/versions.md au jalon M0 ; ce script
# prend la dernière version stable tant que ce fichier n'existe pas.

set -uo pipefail

DOTNET_CHANNEL="${DOTNET_CHANNEL:-10.0}"
if [ "$(id -u)" -eq 0 ]; then
  PREFIX="${PREFIX:-/usr/local}"
else
  PREFIX="${PREFIX:-$HOME/.local}"
fi
BIN="$PREFIX/bin"
mkdir -p "$BIN"
ORIGINAL_PATH="$PATH"
export PATH="$BIN:$PATH"

case "$(uname -m)" in
  x86_64 | amd64) BUF_ARCH="x86_64" ;;
  aarch64 | arm64) BUF_ARCH="aarch64" ;;
  *) echo "architecture non gérée : $(uname -m)" >&2; exit 64 ;;
esac

log() { printf '\n==> %s\n' "$*"; }
have() { command -v "$1" >/dev/null 2>&1; }
fetch() { curl -fsSL --retry 3 --retry-delay 2 "$@"; }

have_jsonschema() { python3 -c 'from jsonschema import Draft202012Validator' >/dev/null 2>&1; }

# Installe des paquets apt. Échoue sans rien faire si l'on n'est pas root ou sans apt-get.
apt_install() {
  if [ "$(id -u)" -ne 0 ] || ! have apt-get; then
    echo "droits root et apt-get requis : apt-get install $*" >&2
    return 1
  fi
  apt-get update -qq
  DEBIAN_FRONTEND=noninteractive apt-get install -y -qq "$@"
}

install_dotnet_script() {
  local dir="$PREFIX/share/dotnet" script rc=0
  script="$(mktemp)"
  fetch https://dot.net/v1/dotnet-install.sh -o "$script" &&
    bash "$script" --channel "$DOTNET_CHANNEL" --install-dir "$dir" --no-path &&
    ln -sf "$dir/dotnet" "$BIN/dotnet" || rc=1
  rm -f "$script"
  return "$rc"
}

install_dotnet() {
  have dotnet && return 0
  log "Installation du SDK .NET $DOTNET_CHANNEL"
  install_dotnet_script && return 0
  # Certains proxys refusent l'hôte de téléchargement de Microsoft : repli sur le paquet
  # de la distribution (dotnet-sdk-10.0 existe sur Ubuntu 24.04).
  echo "script d'installation officiel en échec, repli sur apt (dotnet-sdk-$DOTNET_CHANNEL)" >&2
  apt_install "dotnet-sdk-$DOTNET_CHANNEL"
}

install_buf() {
  have buf && return 0
  log "Installation de buf"
  fetch "https://github.com/bufbuild/buf/releases/latest/download/buf-Linux-$BUF_ARCH" \
    -o "$BIN/buf" || return 1
  chmod +x "$BIN/buf"
}

install_golangci_lint() {
  have golangci-lint && return 0
  log "Installation de golangci-lint"
  fetch https://raw.githubusercontent.com/golangci/golangci-lint/HEAD/install.sh \
    | sh -s -- -b "$BIN" || return 1
}

install_gitleaks() {
  have gitleaks && return 0
  have go || { echo "go absent : gitleaks ne peut pas être compilé" >&2; return 1; }
  log "Installation de gitleaks"
  GOBIN="$BIN" GOTOOLCHAIN=auto GOFLAGS=-buildvcs=false \
    go install github.com/zricethezav/gitleaks/v8@latest || return 1
}

install_git_lfs() {
  have git-lfs && return 0
  log "Installation de git-lfs"
  apt_install git-lfs
}

install_shellcheck() {
  have shellcheck && return 0
  log "Installation de shellcheck"
  apt_install shellcheck
}

install_jsonschema() {
  have_jsonschema && return 0
  log "Installation du module Python jsonschema"
  apt_install python3-jsonschema && have_jsonschema && return 0
  # Le python3 du PATH n'est pas forcément celui de la distribution.
  python3 -m pip install --quiet 'jsonschema>=4'
}

install_dotnet
install_buf
install_golangci_lint
install_gitleaks
install_git_lfs
install_shellcheck
install_jsonschema

log "Bilan"
missing=0
report() {
  local name="$1"; shift
  if have "$name"; then
    printf '  ok       %-14s %s\n' "$name" "$("$@" 2>&1 | head -n 1)"
  else
    printf '  MANQUE   %s\n' "$name"
    missing=$((missing + 1))
  fi
}
report dotnet dotnet --version
report buf buf --version
report golangci-lint golangci-lint --version
report gitleaks gitleaks version
report git-lfs git-lfs version
report shellcheck shellcheck --version
if have_jsonschema; then
  printf '  ok       %-14s %s\n' jsonschema "$(python3 -c 'from importlib.metadata import version; print(version("jsonschema"))')"
else
  printf '  MANQUE   %s\n' "jsonschema (module Python)"
  missing=$((missing + 1))
fi
report go go version
report docker docker --version

# shellcheck disable=SC2016
case ":$ORIGINAL_PATH:" in *":$BIN:"*) ;; *)
  printf '\nSi un outil reste introuvable dans un nouveau shell : export PATH="%s:$PATH"\n' "$BIN" ;;
esac
exit "$missing"

#!/usr/bin/env bash
# Installe les outils de vérification absents d'une machine neuve (session cloud
# Claude Code, VM de contributeur) : .NET SDK, buf, golangci-lint, gitleaks, git-lfs,
# ainsi que shellcheck et le module Python jsonschema (pour tools/check.sh balance).
#
# Idempotent : un outil déjà présent à la bonne version est laissé tel quel ; buf,
# gitleaks et golangci-lint sont remplacés si leur version n'est pas celle figée ici.
# Un échec d'installation n'arrête pas le script ; le bilan final liste ce qui manque
# et le code de sortie vaut le nombre d'outils manquants.
#
# Usage :  tools/cloud-setup.sh
# Réglages par variables d'environnement :
#   PREFIX          dossier d'installation (défaut : /usr/local en root, ~/.local sinon)
#   DOTNET_CHANNEL  canal du SDK .NET (défaut : 10.0)
#
# Les versions ci-dessous recopient docs/versions.md (section Outils), qui fait foi :
# toute montée de version passe par une PR sur ce fichier, puis ici. golangci-lint est
# remplacé s'il est plus ancien que la version figée (il doit être construit avec un Go
# au moins aussi récent que celui du module server/). Go 1.27.3 n'est pas installé ici :
# la ligne « go 1.27.3 » de server/go.mod suffit à le faire télécharger par GOTOOLCHAIN=auto
# (une ligne « toolchain go1.27.3 » identique est refusée par Go).

set -uo pipefail

DOTNET_CHANNEL="${DOTNET_CHANNEL:-10.0}"
BUF_VERSION=1.75.0
GOLANGCI_LINT_VERSION=2.15.0
GITLEAKS_VERSION=8.30.1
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
  x86_64 | amd64) BUF_ARCH="x86_64" GO_ARCH="amd64" GITLEAKS_ARCH="x64" ;;
  aarch64 | arm64) BUF_ARCH="aarch64" GO_ARCH="arm64" GITLEAKS_ARCH="arm64" ;;
  *) echo "architecture non gérée : $(uname -m)" >&2; exit 64 ;;
esac

log() { printf '\n==> %s\n' "$*"; }
have() { command -v "$1" >/dev/null 2>&1; }
# Les téléchargements de releases GitHub répondent parfois 500 quelques secondes (observé en CI).
fetch() { curl -fsSL --retry 6 --retry-delay 5 --retry-max-time 120 "$@"; }

# fetch_verified <url de base> <fichier> <fichier de sommes> <dossier> : télécharge le
# fichier et sa liste de sommes SHA-256 dans le dossier, échoue si la somme ne correspond pas.
fetch_verified() {
  fetch "$1/$2" -o "$4/$2" && fetch "$1/$3" -o "$4/sums" &&
    (cd "$4" && grep " [*]\\?$2\$" sums | sha256sum -c --quiet -)
}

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

buf_version() { buf --version 2>/dev/null | head -n 1; }

install_buf() {
  if have buf; then
    [ "$(buf_version)" = "$BUF_VERSION" ] && return 0
    log "Remplacement de buf $(buf_version) par $BUF_VERSION"
  else
    log "Installation de buf $BUF_VERSION"
  fi
  local name="buf-Linux-$BUF_ARCH" dir rc=0
  dir="$(mktemp -d)"
  fetch_verified "https://github.com/bufbuild/buf/releases/download/v$BUF_VERSION" \
    "$name" sha256.txt "$dir" &&
    install -m 0755 "$dir/$name" "$BIN/buf" || rc=1
  rm -rf "$dir"
  [ "$rc" -eq 0 ] || return 1
  [ "$(buf_version)" = "$BUF_VERSION" ] || {
    echo "buf $(buf_version) reste devant $BIN dans le PATH" >&2
    return 1
  }
}

golangci_lint_version() { golangci-lint version --short 2>/dev/null | sed 's/^v//'; }

# Vrai si la version $1 est au moins la version $2.
version_at_least() { [ "$(printf '%s\n%s\n' "$1" "$2" | sort -V | head -n 1)" = "$2" ]; }

install_golangci_lint() {
  if have golangci-lint; then
    version_at_least "$(golangci_lint_version)" "$GOLANGCI_LINT_VERSION" && return 0
    log "Remplacement de golangci-lint $(golangci_lint_version) par $GOLANGCI_LINT_VERSION"
  else
    log "Installation de golangci-lint $GOLANGCI_LINT_VERSION"
  fi
  # Archive de la release, vérifiée par sa somme : le script install.sh officiel interroge
  # l'API GitHub, que certains proxys refusent.
  local name="golangci-lint-$GOLANGCI_LINT_VERSION-linux-$GO_ARCH" dir rc=0
  local url="https://github.com/golangci/golangci-lint/releases/download/v$GOLANGCI_LINT_VERSION"
  dir="$(mktemp -d)"
  fetch_verified "$url" "$name.tar.gz" "golangci-lint-$GOLANGCI_LINT_VERSION-checksums.txt" "$dir" &&
    tar -xzf "$dir/$name.tar.gz" -C "$dir" &&
    install -m 0755 "$dir/$name/golangci-lint" "$BIN/golangci-lint" || rc=1
  rm -rf "$dir"
  [ "$rc" -eq 0 ] || return 1
  # Une copie plus ancienne ailleurs dans le PATH garderait la main : le signaler.
  version_at_least "$(golangci_lint_version)" "$GOLANGCI_LINT_VERSION" || {
    echo "golangci-lint $(golangci_lint_version) reste devant $BIN dans le PATH" >&2
    return 1
  }
}

# Un gitleaks compilé par « go install » répond « version is set by build process » : il
# est remplacé, faute de pouvoir prouver sa version.
gitleaks_version() { gitleaks version 2>/dev/null | head -n 1 | sed 's/^v\([0-9]\)/\1/'; }

install_gitleaks() {
  if have gitleaks; then
    [ "$(gitleaks_version)" = "$GITLEAKS_VERSION" ] && return 0
    log "Remplacement de gitleaks « $(gitleaks_version) » par $GITLEAKS_VERSION"
  else
    log "Installation de gitleaks $GITLEAKS_VERSION"
  fi
  # Archive de la release, vérifiée par sa somme : son binaire porte sa version.
  local name="gitleaks_${GITLEAKS_VERSION}_linux_$GITLEAKS_ARCH.tar.gz" dir rc=0
  dir="$(mktemp -d)"
  fetch_verified "https://github.com/gitleaks/gitleaks/releases/download/v$GITLEAKS_VERSION" \
    "$name" "gitleaks_${GITLEAKS_VERSION}_checksums.txt" "$dir" &&
    tar -xzf "$dir/$name" -C "$dir" gitleaks &&
    install -m 0755 "$dir/gitleaks" "$BIN/gitleaks" || rc=1
  rm -rf "$dir"
  [ "$rc" -eq 0 ] || return 1
  [ "$(gitleaks_version)" = "$GITLEAKS_VERSION" ] || {
    echo "gitleaks « $(gitleaks_version) » reste devant $BIN dans le PATH" >&2
    return 1
  }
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
if have golangci-lint && ! version_at_least "$(golangci_lint_version)" "$GOLANGCI_LINT_VERSION"; then
  printf '  MANQUE   %s\n' "golangci-lint >= $GOLANGCI_LINT_VERSION"
  missing=$((missing + 1))
fi
report gitleaks gitleaks version
# Version exacte exigée : un outil présent à une autre version compte comme manquant.
exact() {
  have "$1" || return 0
  [ "$2" = "$3" ] && return 0
  printf '  MANQUE   %s\n' "$1 $3 (trouvé : $2)"
  missing=$((missing + 1))
}
exact buf "$(buf_version)" "$BUF_VERSION"
exact gitleaks "$(gitleaks_version)" "$GITLEAKS_VERSION"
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

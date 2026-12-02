#!/bin/sh
# Sauvegarde et restauration de la base PostgreSQL d'Unbot (tables de Nakama et du jeu).
# Lancé par le service « backup » de docker-compose.yml, dans l'image PostgreSQL figée
# (pg_dump et pg_restore de la même version que le serveur). Connexion par les variables
# de libpq : PGHOST, PGUSER, PGPASSWORD, PGDATABASE. Procédure : server/README.md.
#
#   backup.sh dump              une sauvegarde maintenant, vérifiée, puis rotation
#   backup.sh loop              une sauvegarde toutes les BACKUP_INTERVAL_S secondes
#   backup.sh list              sauvegardes présentes, de la plus ancienne à la plus récente
#   backup.sh restore <fichier|latest>
#                               remplace le contenu de la base par la sauvegarde, en une
#                               transaction : en cas d'échec, la base reste telle quelle.
#                               Refusée tant qu'une autre session du compte PGUSER est
#                               ouverte sur la base (Nakama, console, psql).
#
# Réglages : BACKUP_DIR (défaut /backups), BACKUP_KEEP (sauvegardes gardées, défaut 14),
# BACKUP_INTERVAL_S (défaut 86400, une par jour). Chaque sauvegarde a son empreinte
# SHA-256 à côté (<fichier>.sha256, au format de « sha256sum -c »).
set -eu

DIR="${BACKUP_DIR:-/backups}"
KEEP="${BACKUP_KEEP:-14}"
INTERVAL="${BACKUP_INTERVAL_S:-86400}"

log() { echo "backup : $*" >&2; }

# Réglages contrôlés avant toute action : une valeur invalide arrête le script tout de
# suite (code 2), sans sauvegarde. Avant, le contrôle venait après pg_dump, et le service
# « loop », relancé par Docker à chaque sortie, écrivait une sauvegarde par redémarrage.
positive() {
  case "$2" in '' | *[!0-9]* | 0*) log "$1 doit être un entier ≥ 1 (sans zéro en tête) : « $2 »" && exit 2 ;; esac
}
positive BACKUP_KEEP "$KEEP"
positive BACKUP_INTERVAL_S "$INTERVAL"

# Arrêt (docker stop, SIGTERM) : le processus en cours, pg_dump ou sleep, est arrêté et
# le fichier partiel effacé. pg_dump et sleep tournent en arrière-plan avec « wait » : un
# shell ne traite un signal qu'entre deux commandes au premier plan, et en PID 1 d'un
# conteneur, un signal sans gestionnaire est ignoré (Docker tue alors après 10 s).
child=""
part=""
stop() {
  [ -z "$child" ] || kill "$child" 2>/dev/null || true
  [ -z "$part" ] || rm -f "$part"
  log "arrêt demandé"
  exit 143
}
trap stop TERM INT

# Lance la commande en arrière-plan et rend son code.
run() {
  "$@" &
  child=$!
  status=0
  wait "$child" || status=$?
  child=""
  return "$status"
}

# Les noms portent l'heure UTC : l'ordre alphabétique est l'ordre chronologique.
list() {
  for path in "$DIR"/unbot-*Z.dump; do
    [ -f "$path" ] && basename "$path"
  done
  return 0
}

dump() {
  mkdir -p "$DIR"
  # Restes d'une sauvegarde tuée sans pouvoir nettoyer (SIGKILL, panne de la machine) :
  # un fichier partiel non modifié depuis une heure. Celui d'une sauvegarde lancée à la
  # main pendant la boucle grossit encore : il est gardé.
  find "$DIR" -maxdepth 1 -name '.unbot-*.dump.part' -mmin +60 -print -delete | while read -r old; do
    log "fichier partiel abandonné supprimé : $(basename "$old")"
  done
  name="unbot-$(date -u +%Y%m%dT%H%M%SZ).dump"
  part="$DIR/.$name.part"
  # Format custom (compressé, restauration sélective possible). Écrit à côté puis renommé :
  # une sauvegarde interrompue ne passe jamais pour complète. Codes testés explicitement :
  # « set -e » ne s'applique pas dans « dump || ... » (boucle).
  if ! run pg_dump --format=custom --no-owner --file="$part"; then
    rm -f "$part"
    part=""
    return 1
  fi
  # Relecture de la table des matières : un fichier tronqué ou illisible est refusé.
  if ! run pg_restore --list "$part" >/dev/null; then
    log "$name illisible par pg_restore --list : supprimée"
    rm -f "$part"
    part=""
    return 1
  fi
  sum="$(sha256sum "$part" | cut -d' ' -f1)"
  [ -n "$sum" ] || return 1
  printf '%s  %s\n' "$sum" "$name" >"$DIR/$name.sha256" || return 1
  mv "$part" "$DIR/$name" || return 1
  part=""
  log "$name ($(du -h "$DIR/$name" | cut -f1), sha256 $(cut -c1-12 "$DIR/$name.sha256"))"
  rotate
}

# Garde les KEEP sauvegardes les plus récentes, avec leurs empreintes.
rotate() {
  count="$(list | wc -l)"
  if [ "$count" -gt "$KEEP" ]; then
    list | head -n "$((count - KEEP))" | while read -r old; do
      rm -f "$DIR/$old" "$DIR/$old.sha256"
      log "rotation : $old supprimée"
    done
  fi
}

restore() {
  file="${1:-}"
  [ -n "$file" ] || { log "restore : nom de fichier ou « latest » attendu" && exit 2; }
  if [ "$file" = latest ]; then
    file="$(list | tail -n 1)"
    [ -n "$file" ] || { log "aucune sauvegarde dans $DIR" && exit 1; }
  fi
  case "$file" in /*) ;; *) file="$DIR/$file" ;; esac
  [ -f "$file" ] || { log "introuvable : $file" && exit 1; }
  if [ -f "$file.sha256" ]; then
    (cd "$(dirname "$file")" && sha256sum --check --quiet "$(basename "$file").sha256") ||
      { log "empreinte SHA-256 différente : $file refusée" && exit 1; }
  else
    log "pas d'empreinte $file.sha256 : contenu non vérifié"
  fi
  # Nakama garde des connexions ouvertes avec le compte de la base : restaurer sous lui
  # mêlerait ses écritures à la sauvegarde. Les autres comptes (supervision) sont ignorés.
  others="$(psql --no-psqlrc --tuples-only --no-align --command "SELECT count(*) FROM pg_stat_activity
    WHERE datname = current_database() AND usename = current_user AND pid <> pg_backend_pid()")"
  [ "$others" = 0 ] || {
    log "$others autre(s) session(s) de $PGUSER sur la base : arrêter Nakama (docker compose stop nakama), puis recommencer"
    exit 1
  }
  # --clean --if-exists : remplace les objets déjà créés par les migrations d'une base
  # neuve ; --single-transaction : tout ou rien.
  run pg_restore --clean --if-exists --no-owner --single-transaction --exit-on-error \
    --dbname="$PGDATABASE" "$file"
  log "restaurée : $(basename "$file")"
}

case "${1:-}" in
  dump) dump ;;
  list) list ;;
  restore) restore "${2:-}" ;;
  loop)
    while :; do
      # Une panne passagère de la base ne doit pas arrêter les sauvegardes suivantes.
      dump || log "échec de la sauvegarde, nouvel essai dans $INTERVAL s"
      run sleep "$INTERVAL" || true
    done
    ;;
  *)
    echo "usage : backup.sh dump | loop | list | restore <fichier|latest>" >&2
    exit 64
    ;;
esac

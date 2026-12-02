#!/bin/sh
# Sauvegarde et restauration de la base PostgreSQL d'Unbot (tables de Nakama et du jeu).
# Lancé par le service « backup » de docker-compose.yml, dans l'image PostgreSQL figée
# (pg_dump et pg_restore de la même version que le serveur). Connexion par les variables
# de libpq : PGHOST, PGUSER, PGPASSWORD, PGDATABASE. Procédure : server/README.md.
#
#   backup.sh dump              une sauvegarde maintenant, puis rotation
#   backup.sh loop              une sauvegarde toutes les BACKUP_INTERVAL_S secondes
#   backup.sh list              sauvegardes présentes, de la plus ancienne à la plus récente
#   backup.sh restore <fichier|latest>
#                               remplace le contenu de la base par la sauvegarde, en une
#                               transaction : en cas d'échec, la base reste telle quelle.
#                               Nakama doit être arrêté.
#
# Réglages : BACKUP_DIR (défaut /backups), BACKUP_KEEP (sauvegardes gardées, défaut 14),
# BACKUP_INTERVAL_S (défaut 86400, une par jour).
set -eu

DIR="${BACKUP_DIR:-/backups}"
KEEP="${BACKUP_KEEP:-14}"
INTERVAL="${BACKUP_INTERVAL_S:-86400}"

log() { echo "backup : $*" >&2; }

# Les noms portent l'heure UTC : l'ordre alphabétique est l'ordre chronologique.
list() {
  for path in "$DIR"/unbot-*Z.dump; do
    [ -f "$path" ] && basename "$path"
  done
  return 0
}

dump() {
  mkdir -p "$DIR"
  name="unbot-$(date -u +%Y%m%dT%H%M%SZ).dump"
  # Format custom (compressé, restauration sélective possible). Écrit à côté puis renommé :
  # une sauvegarde interrompue ne passe jamais pour complète. Codes testés explicitement :
  # « set -e » ne s'applique pas dans « dump || ... » (boucle).
  if ! pg_dump --format=custom --no-owner --file="$DIR/.$name.part"; then
    rm -f "$DIR/.$name.part"
    return 1
  fi
  mv "$DIR/.$name.part" "$DIR/$name" || return 1
  log "$name ($(du -h "$DIR/$name" | cut -f1))"
  rotate
}

# Garde les KEEP sauvegardes les plus récentes.
rotate() {
  case "$KEEP" in '' | *[!0-9]* | 0) log "BACKUP_KEEP doit être un entier ≥ 1 : $KEEP" && exit 2 ;; esac
  count="$(list | wc -l)"
  if [ "$count" -gt "$KEEP" ]; then
    list | head -n "$((count - KEEP))" | while read -r old; do
      rm -f "$DIR/$old"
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
  # --clean --if-exists : remplace les objets déjà créés par les migrations d'une base
  # neuve ; --single-transaction : tout ou rien.
  pg_restore --clean --if-exists --no-owner --single-transaction --exit-on-error \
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
      sleep "$INTERVAL"
    done
    ;;
  *)
    echo "usage : backup.sh dump | loop | list | restore <fichier|latest>" >&2
    exit 64
    ;;
esac

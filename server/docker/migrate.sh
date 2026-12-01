#!/bin/sh
# Applique les migrations du jeu (server/migrations/*.sql) dans l'ordre des noms de
# fichiers. Idempotent : chaque fichier appliqué est noté dans unbot_schema_migrations
# et n'est plus rejoué ; un fichier et sa note passent dans la même transaction.
# Les tables de Nakama, elles, sont gérées par « nakama migrate up ».
#
# Lancé par le service « migrations » de docker-compose.yml, dans l'image PostgreSQL.
# Connexion par les variables standard de libpq : PGHOST, PGUSER, PGPASSWORD, PGDATABASE.
set -eu

DIR="${MIGRATIONS_DIR:-/migrations}"
# Pas de NOTICE « already exists, skipping » à chaque relance.
export PGOPTIONS="${PGOPTIONS:-} -c client_min_messages=warning"

run_psql() { psql --no-psqlrc --quiet --set ON_ERROR_STOP=1 "$@"; }

run_psql --command "CREATE TABLE IF NOT EXISTS unbot_schema_migrations (
  name       TEXT PRIMARY KEY,
  applied_at TIMESTAMPTZ NOT NULL DEFAULT now()
)"

applied=0
skipped=0
# Le motif trie par ordre alphabétique : 0001_..., 0002_...
for file in "$DIR"/*.sql; do
  [ -f "$file" ] || continue
  name="$(basename "$file")"
  case "$name" in
    *[!A-Za-z0-9._-]*)
      echo "nom de migration refusé : $name" >&2
      exit 1
      ;;
  esac
  done_already="$(run_psql --tuples-only --no-align \
    --command "SELECT 1 FROM unbot_schema_migrations WHERE name = '$name'")"
  if [ "$done_already" = 1 ]; then
    skipped=$((skipped + 1))
    continue
  fi
  echo "migration : $name"
  run_psql --single-transaction --file "$file" \
    --command "INSERT INTO unbot_schema_migrations (name) VALUES ('$name')"
  applied=$((applied + 1))
done
echo "migrations : $applied appliquée(s), $skipped déjà en place."

#!/bin/sh
# Crée ou met à jour le rôle de supervision lu par postgres-exporter : connexion seule,
# membre de pg_monitor (statistiques en lecture), sans droit sur les tables du jeu.
# Idempotent : relancé à chaque « docker compose up », il remet aussi le mot de passe de
# l'environnement. Hors de server/migrations/ : c'est un compte d'exploitation, pas une
# partie du schéma, et son mot de passe vient de l'environnement.
#
# Lancé par le service « monitor-role » de docker-compose.yml, dans l'image PostgreSQL,
# avec le compte propriétaire de la base (variables de libpq). Réglages : MONITOR_USER,
# MONITOR_PASSWORD.
set -eu

: "${MONITOR_USER:?nom du rôle de supervision attendu}"
: "${MONITOR_PASSWORD:?mot de passe du rôle de supervision attendu}"
# Pas de NOTICE « already been granted » à chaque relance.
export PGOPTIONS="${PGOPTIONS:-} -c client_min_messages=warning"

# Variables psql lues dans l'environnement (\getenv, psql 15 et plus), citées par psql
# (:'v' littéral, :"v" identifiant) : aucune valeur n'est collée dans le SQL ni dans la
# ligne de commande.
psql --no-psqlrc --quiet --set ON_ERROR_STOP=1 <<'SQL'
\getenv user MONITOR_USER
\getenv password MONITOR_PASSWORD
SELECT format('CREATE ROLE %I LOGIN', :'user')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = :'user') \gexec
ALTER ROLE :"user" WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE PASSWORD :'password';
GRANT pg_monitor TO :"user";
SQL
echo "rôle de supervision : $MONITOR_USER (pg_monitor)"

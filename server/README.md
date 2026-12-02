# Serveur Unbot : exploitation

Module Go de Nakama, migrations SQL et environnement Docker Compose (`docs/spec.md`, section 6). Ce document couvre l'exploitation : démarrage, supervision, sauvegardes et test de charge. Les images sont figées par tag et par digest (`image: <nom>:<tag>@sha256:...`) dans `docker-compose.yml`, avec les valeurs de `docs/versions.md` : un tag republié sur le registre ne change pas ce qui tourne. Monter une version, c'est changer les deux fichiers ensemble.

## Démarrer

```sh
cd server
cp .env.example .env        # facultatif en local ; obligatoire et rempli hors local
docker compose --profile module run --rm module-build   # compile build/unbot.so
docker compose up -d --wait
curl http://127.0.0.1:7350/healthcheck                  # {}
```

Hors de la machine locale, chaque valeur `dev-only-...` de `.env.example` est remplacée par une valeur aléatoire fournie par l'environnement (fichier `.env` hors de Git ou variables du système). Aucun mot de passe n'est écrit ailleurs : `docker-compose.yml` ne lit que ces variables.

## Supervision

| Service | Adresse locale | Contenu |
|---|---|---|
| Prometheus | <http://127.0.0.1:9090> | Métriques de Nakama (`nakama:9100`, chemin `/`) et de PostgreSQL (`postgres-exporter:9187`, connecté avec le rôle `POSTGRES_EXPORTER_USER`) |
| Grafana | <http://127.0.0.1:3000> | Tableau « Unbot : exploitation », dossier Unbot ; compte `GRAFANA_ADMIN_USER` / `GRAFANA_ADMIN_PASSWORD` |

L'exportateur PostgreSQL ne se connecte pas avec le compte propriétaire de la base : le service `monitor-role` (`docker/monitor-role.sh`) crée à chaque démarrage, ou remet à jour, un rôle de connexion membre de `pg_monitor`, sans droit sur les tables (`SELECT` sur `users` refusé, essayé), avec le mot de passe `POSTGRES_EXPORTER_PASSWORD`. Ce rôle est un compte d'exploitation, pas une partie du schéma : il n'est pas dans `migrations/`.

Le tableau est provisionné depuis `docker/grafana/provisioning/dashboards/unbot.json` : pour le changer, on modifie ce fichier, pas l'interface. Il montre les requêtes par seconde et les latences p95 et p99 par appel, les erreurs vues par Nakama, les sessions temps réel et les matchs, le CPU et la mémoire de Nakama, son pool de connexions, puis les transactions, les connexions et la taille de la base.

Limites connues :

- Une erreur du contrat (`RATE_LIMITED`, `IMPLAUSIBLE`...) est une réponse HTTP 200 (`docs/rpc.md`) : Nakama la compte comme un succès. Seul le rapport du test de charge les compte. Les rendre visibles demanderait un compteur du module (`MetricsCounterAdd` de nakama-common), à décider par le lot `backend`.
- Le jeu solo n'ouvre pas de socket temps réel : ses joueurs n'apparaissent pas dans « sessions ». Le panneau « matchs » reste vide tant que le match d'escouade n'est pas déployé.
- Le CPU de PostgreSQL n'est pas dans Prometheus (l'exportateur ne le mesure pas) : `docker stats`, ou un exportateur de nœud sur la VM de staging, une fois l'hébergeur choisi.
- Les latences sont des centiles calculés par Nakama sur une fenêtre glissante, par nœud.

## Sauvegardes

`docker/backup.sh` tourne dans l'image PostgreSQL figée (même `pg_dump` que le serveur). Une sauvegarde est un fichier `unbot-AAAAMMJJTHHMMSSZ.dump` au format custom de `pg_dump`, écrit sous un nom temporaire (`.unbot-...dump.part`), relu par `pg_restore --list`, puis renommé : un fichier présent est complet et lisible. Son empreinte SHA-256 est écrite à côté (`unbot-...dump.sha256`, vérifiable par `sha256sum -c`) et contrôlée avant toute restauration.

```sh
docker compose --profile backup up -d backup   # une sauvegarde par jour (BACKUP_INTERVAL_S)
docker compose run --rm backup dump            # une sauvegarde maintenant
docker compose run --rm backup list            # de la plus ancienne à la plus récente
```

- Rotation : seules les `BACKUP_KEEP` dernières (14 par défaut) sont gardées, avec leurs empreintes, après chaque sauvegarde réussie.
- Réglages : `BACKUP_KEEP` et `BACKUP_INTERVAL_S` sont des entiers ≥ 1, contrôlés au lancement, avant toute sauvegarde. Une valeur invalide arrête le script (code 2) : le service reste en redémarrage (délai croissant de Docker) sans rien écrire, et `docker compose logs backup` dit quelle valeur corriger.
- Arrêt : `docker compose stop backup` arrête la sauvegarde en cours ou l'attente aussitôt (code 143), et efface le fichier partiel. Un fichier partiel laissé par un arrêt brutal (`SIGKILL`, panne) et intact depuis une heure est effacé à la sauvegarde suivante.
- Emplacement : le volume Docker `backups` par défaut. `BACKUP_DIR`, chemin absolu hors du dépôt, les met dans un dossier de la machine, à recopier hors de la VM : une sauvegarde sur le même disque que la base ne protège pas d'une perte du disque.
- Une sauvegarde contient les comptes et les identifiants d'appareil : même protection que la base, jamais dans Git.

### Restaurer

La restauration remplace tout le contenu de la base par la sauvegarde, en une seule transaction : si elle échoue, la base reste telle quelle. Nakama doit être arrêté : le script refuse (code 1) tant qu'une autre session du compte de la base (`POSTGRES_USER` : Nakama, sa console, un `psql`) est ouverte. Les sessions du rôle de supervision ne comptent pas. Une empreinte différente de celle du fichier est aussi un refus.

```sh
docker compose stop nakama
docker compose run --rm backup restore latest   # ou le nom d'un fichier de « list »
docker compose start nakama
```

Après la perte du volume de la base, `docker compose up -d --wait` recrée d'abord une base neuve (tables de Nakama et du jeu), puis on restaure comme ci-dessus : `pg_restore --clean --if-exists` remplace ces tables vides.

Essai réel du 2026-12-02 sur le Compose local : 12 comptes, 10 rencontres, 6 lignes de classement ; sauvegarde, compte créé après la sauvegarde, `docker compose down` et `docker volume rm` du volume de la base, redémarrage sur une base neuve (1 compte : l'utilisateur système de Nakama), restauration de la dernière sauvegarde. Après redémarrage de Nakama : 12 comptes, mêmes rencontres et classements, même profil (même `user_id`, 198 points d'expérience, 4 kills) pour le joueur témoin, et le compte créé après la sauvegarde absent (authentification sans création : 404). La rotation (`BACKUP_KEEP=2`, puis la boucle à 2 s avec `BACKUP_KEEP=3`), une sauvegarde sur base injoignable (code 1, aucun fichier laissé) et la restauration d'un fichier absent (code 1) ont aussi été observées.

Second essai réel du 2026-12-02 (projet Compose `agent24fix`), après ces corrections : service `loop` avec `BACKUP_KEEP=abc` pendant 45 s, 9 redémarrages, 9 messages d'erreur, **aucun fichier** (avant : 11 sauvegardes) ; `BACKUP_INTERVAL_S` à `0`, `-5` et `010` : code 2 sans sauvegarde ; `docker stop` pendant le `pg_dump` d'une base de 777 Mio : arrêt en 0,18 s, code 143, fichier partiel de 63 Mio effacé, aucune session `pg_dump` restante ; `docker stop` pendant l'attente : 0,13 s, code 143 ; un fichier partiel vieux de deux heures effacé, un récent gardé ; restauration refusée Nakama démarré (« 4 autre(s) session(s) », code 1), refusée sur empreinte altérée (code 1), puis réussie Nakama arrêté : le compte témoin existe, celui créé après la sauvegarde est absent (404).

## Test de charge

Générateur de joueurs simulés : `loadtest/`, procédure et mesures dans `loadtest/README.md`.

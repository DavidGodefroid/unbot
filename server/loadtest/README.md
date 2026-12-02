# Test de charge

Cible de la v1 (`docs/spec.md`, section 6, « Exploitation ») : 1 000 joueurs simultanés sur une VM de 4 vCPU, vérifiés par des joueurs simulés en Go. Critère de sortie de M6 : « 1 000 joueurs simulés tenus ».

## Choix

- **Paquet du module `server/`**, pas un module Go séparé : `tools/check.sh server` le vérifie comme le reste (gofmt, golangci-lint, `go test -race`, couverture), il relit `balance/` avec le code même du serveur (`internal/balance`), et ses tests passent chaque résumé de combat inventé dans `CheckPlausibility`, la fonction que le serveur applique. Il n'entre pas dans le greffon : seul le paquet racine de `server/` y est compilé.
- **Aucune bibliothèque cliente** : Nakama n'a pas de client Go officiel (`docs/versions.md`, point 9). Le jeu solo ne parle à Nakama que par HTTP (authentification et RPC, comme le SDK Unity), ce que fait `nakama.go` avec la bibliothèque standard.
- **Escouade, plus tard** : un joueur simulé est un `Player` dont le parcours est dans `Run`. Un parcours d'escouade y ajoutera un socket temps réel (messages `rtapi` de nakama-common, bibliothèque WebSocket à choisir) une fois le match d'escouade fusionné ; rien ici n'en dépend.

## Ce que fait un joueur simulé

Comme un vrai joueur en solo, au rythme du jeu :

1. authentification par identifiant d'appareil (compte créé au premier appel), `rpc_get_profile` une seule fois, comme l'appli à son démarrage (`AppBootstrap`), puis `rpc_enter_cell` dans une cellule tirée dans une zone de 37 cellules H3 ;
2. puis, en boucle : `rpc_request_encounter` (surface jouable de 8 à 148 m², niveau d'appareil A, B ou C) ; le combat, qui n'est qu'une attente de sa durée ; `rpc_complete_encounter` avec un résumé plausible ; `rpc_get_leaderboard` un groupe sur trois ; la pause entre deux groupes ; et, une fois sur dix, un changement de cellule.

Le réseau se comporte comme celui du client (`RpcBackend`, `NakamaRpcTransport`, SDK Nakama .NET 3.23.0) :

- la session est rafraîchie quand elle expire dans moins de 5 minutes (`AutoRefreshSession` du SDK), par la route de rafraîchissement de Nakama 3.42.0 (`POST /v2/account/session/refresh`, clé serveur, corps `{"token": <jeton de rafraîchissement>}`, lue dans `apigrpc.proto` au tag `v3.42.0`) ; si le jeton de rafraîchissement est refusé, le joueur se réauthentifie par son appareil. Un HTTP 401 sur un RPC renouvelle la session et refait l'appel une fois. Opération `session_refresh` dans le rapport ;
- une panne (réseau, délai, HTTP 5xx) d'un RPC idempotent (tous ceux du jeu solo) est retentée une fois après 300 ms. Chaque tentative est comptée dans le rapport : un appel rattrapé reste un échec du serveur ;
- sans rencontre du serveur (panne, erreur du contrat autre que `RATE_LIMITED`, rencontre vide), le vrai client joue un groupe généré localement, sans crédit, puis redemande : le joueur attend un combat (de la taille du dernier groupe reçu) et la pause entre deux groupes ;
- un résumé resté sans réponse est renvoyé tel quel si le serveur redélivre sa rencontre (ADR 0005), sans rejouer le combat. Le rapport ne compte une rencontre « délivrée » qu'une fois, à son premier envoi ; les redélivrances sont comptées à part.

Le combat dure de 8 à 15 s par robot, 30 s au moins, et toujours assez pour tirer ses balles à la cadence du pistolet. Le joueur tire 1,5 à 3 fois le minimum de balles, meurt dans 8 % des groupes (`-death-rate`) avant d'avoir tout détruit, et envoie son résumé après avoir attendu la durée du combat (le serveur refuse une durée supérieure au temps écoulé). La pause entre deux groupes, la vie des robots et du joueur, les dégâts et la cadence du pistolet, et la limite de demandes par heure viennent de `balance/`.

Un cycle dure environ 75 s en moyenne pour environ 2,4 appels (demande, résumé, un tiers de classement, un dixième de changement de cellule) : un joueur fait environ 0,03 appel par seconde, et 1 000 joueurs une trentaine par seconde. Au-delà de 30 rencontres dans l'heure, le serveur répond `RATE_LIMITED` (contrat) : le joueur attend deux minutes (la part d'une heure d'une demande). Ce code n'est pas compté comme un échec.

Les mesures ci-dessous datent d'avant ces corrections : le joueur relisait son profil après chaque groupe (à 1 000 joueurs, 10,4 des 35,5 appels par seconde étaient des `rpc_get_profile`, qu'un vrai client ne fait pas), se taisait deux minutes après toute panne au lieu de jouer un groupe local, ne retentait rien et ne rafraîchissait pas sa session (aucune n'a expiré : une heure de jeton pour dix minutes de test). Elles surestiment donc le nombre d’appels d’environ 40 %. Elles sont à refaire avec le générateur corrigé au test de staging.

## Lancer

Contre le Compose local, module compris :

```sh
cd server
docker compose --profile module run --rm module-build
docker compose up -d --wait
go run ./loadtest/cmd/loadtest -players 1000 -ramp 2m -duration 8m \
  -containers nakama=unbot-nakama-1,postgres=unbot-postgres-1 -out /tmp/charge-1000
```

`go run ./loadtest/cmd/loadtest -h` liste les options. Les principales : `-url` (Nakama, défaut `http://127.0.0.1:7350`), `-players`, `-ramp` (arrivée des joueurs, régulière), `-duration` (mesure après la montée), `-containers` (conteneurs relevés par `docker stats`), `-out` (préfixe des rapports `.md` et `.json`), `-seed`. La clé serveur vient de `NAKAMA_SERVER_KEY` (défaut : celle du développement local). Le rapport est aussi écrit sur la sortie standard.

Le rapport donne, par opération : appels, débit, latences p50, p95, p99 et maximale, et codes (`OK`, codes du contrat, `HTTP_<statut>`, `TRANSPORT` pour une absence de réponse). Puis les rencontres délivrées, créditées et rejetées, le CPU et la mémoire des conteneurs, la charge de la machine de test et ce que le générateur a lui-même consommé.

Code de sortie : 0 si la charge est tenue, 1 sinon, 2 pour une erreur d'usage. La charge est **tenue** quand tous les joueurs se sont connectés, qu'aucun résumé honnête n'a été rejeté, que moins de 0,1 % des appels ont échoué (`-max-fail-rate`), et que chaque opération a un p95 sous 200 ms (`-max-p95`) et un p99 sous 1 s (`-max-p99`). Ces seuils sont des valeurs de départ, mesurées au serveur : la spec ne fixe que la latence réseau jouable (200 ms, section 5).

Chaque test crée ses propres comptes (`loadtest-<graine>-<heure>-<n>`), qui restent en base : sur staging, tester sur une base jetable ou restaurer une sauvegarde ensuite (`server/README.md`).

En CI, le workflow manuel `loadtest` (Actions, « Run workflow ») lance un petit test (100 joueurs par défaut) sur le runner et publie le rapport en artefact. Serveur et générateur s'y partagent 4 vCPU : c'est un contrôle de non-régression, pas une mesure de capacité.

## Mesures

### 2026-12-02, Compose local

Machine de test : conteneur Linux de 4 vCPU et 15 Gio, **partagé** avec d'autres travaux (compilations, tests d'intégration d'autres branches) pendant toutes les mesures : sa charge sur 1 min a dépassé ses 4 cœurs à chaque palier. Serveur (Compose de `main` + ce lot, module compilé dans `nakama-pluginbuilder:3.42.0`) et générateur sur la même machine, par la boucle locale : les latences ne comptent aucun réseau. Base non vidée entre les paliers (près de 16 000 comptes et 76 000 rencontres à la fin). Les rapports complets ont été collés dans la PR de ce document.

| Joueurs | Montée + mesure | Appels/s | Échecs / appels | Rencontres créditées | p95 le plus haut, ms | p99 le plus haut, ms | CPU Nakama moy./max, % d'un cœur | CPU PostgreSQL moy./max | Mémoire max Nakama / PostgreSQL, Mio | Charge machine max (1 min) | Verdict |
|---:|---|---:|---:|---:|---|---|---|---|---|---:|---|
| 100 | 1 + 4 min | 4,3 | 0 / 1 292 | 277 | 65 (complete_encounter) | 104 (complete_encounter) | 3 / 8 | 4 / 9 | 116 / 228 | 21,7 | tenue |
| 300 | 1 + 5 min | 12,2 | 0 / 4 393 | 959 | 37 (complete_encounter) | 121 (complete_encounter) | 5 / 10 | 5 / 12 | 59 / 230 | 10,8 | tenue |
| **1 000** | 2 + 8 min | 35,5 | 0 / 21 328 | 5 224 | 35 (complete_encounter) | 241 (authenticate) | 10 / 23 | 8 / 16 | 67 / 242 | 19,1 | **tenue** |
| 3 000 | 3 + 5 min | 103,1 | 0 / 49 479 | 11 350 | 35 (complete_encounter) | 98 (complete_encounter) | 26 / 41 | 19 / 46 | 90 / 224 | 9,9 (relevée à part) | tenue |
| 10 000 | 5 + 5 min | 293,8 | 2 661 / 176 313 | 40 720 | 6 554 (get_leaderboard) | 9 204 (get_leaderboard) | 45 / 88 | 46 / 86 | 2 334 / 358 | 53,4 | **non tenue** |

Ce que la machine a tenu : **1 000 joueurs simulés au rythme du jeu, sans aucun échec**, avec au plus 23 % d'un cœur pour Nakama et 16 % pour PostgreSQL ; 3 000 joueurs aussi. Aucun résumé honnête rejeté à aucun palier. Le générateur n'a jamais pris plus de 0,1 cœur : il n'a limité aucune mesure.

Ce qui a limité la mesure : à 10 000 joueurs (environ 300 appels par seconde), la machine de test était saturée (charge jusqu'à 53 pour 4 cœurs, dont une part hors du test) et les appels ont fait la queue jusqu'aux délais de Nakama : 745 réponses HTTP 500 sur `rpc_request_encounter` et `rpc_complete_encounter` (« context deadline exceeded » dans le journal de Nakama, écritures de classement et de stockage), 1 916 coupures à 10 s (`TRANSPORT`), et 2,3 Gio de mémoire pour Nakama. Après le test, les projections différées du module étaient toutes rattrapées (`derived_pending` vide). Ce palier ne dit pas où est la limite d'une VM de 4 vCPU dédiée : il situe celle de cette machine partagée entre 3 000 et 10 000 joueurs.

Une première série, plus tôt, a donné les mêmes résultats à 100, 1 000 et 3 000 joueurs, mais un palier de 300 joueurs **non tenu** (p95 de 551 ms et p99 de 1,8 s sur `authenticate`, p95 de 441 ms sur `rpc_get_profile`, aucun échec) : il coïncidait avec des opérations Docker lourdes sur la même machine (création et destruction de volumes, initialisation d'une seconde base, restauration). Refait sans elles, ci-dessus : tenu. Les rapports de cette série ne relevaient pas encore la charge de la machine.

Rapport complet du palier de 1 000 joueurs :

| Opération | Appels | Par s | p50 ms | p95 ms | p99 ms | max ms | Codes |
|---|---:|---:|---:|---:|---:|---:|---|
| `authenticate` | 1000 | 1.67 | 3.9 | 25.5 | 240.5 | 650.2 | OK 1000 |
| `rpc_complete_encounter` | 5224 | 8.71 | 10.8 | 35.0 | 82.3 | 1035.1 | OK 5224 |
| `rpc_enter_cell` | 1581 | 2.63 | 1.5 | 4.5 | 14.0 | 62.5 | OK 1581 |
| `rpc_get_leaderboard` | 1352 | 2.25 | 3.1 | 7.7 | 20.4 | 35.6 | OK 1352 |
| `rpc_get_profile` | 6224 | 10.37 | 2.6 | 10.5 | 36.0 | 885.3 | OK 6224 |
| `rpc_request_encounter` | 5947 | 9.91 | 4.0 | 15.4 | 46.7 | 341.4 | OK 5947 |

Non mesuré ici : la tenue sur une VM de 4 vCPU dédiée, avec un vrai réseau, et un générateur sur une autre machine (procédure ci-dessous) ; les sockets temps réel et les matchs d'escouade.

## Procédure de staging

À refaire quand l'hébergeur sera choisi (décision humaine en attente, `docs/spec.md`, section 11). Le test local ci-dessus fait tourner serveur et générateur sur la même machine, partagée : il ne remplace pas celui-ci.

1. Une VM de 4 vCPU porte le Compose (Nakama, PostgreSQL, Prometheus, Grafana) avec un `.env` de staging (`server/README.md`), une base neuve ou restaurée d'une sauvegarde, et le module compilé du commit à tester. La sauvegarde quotidienne y est active comme en production (`docker compose --profile backup up -d backup`, `BACKUP_DIR` hors du disque de la base si possible) : le test mesure aussi le coût d'un `pg_dump` pendant la charge. Juste avant le test, une sauvegarde à la main (`docker compose run --rm backup dump`) sert de point de retour.
2. Le générateur tourne sur **une autre machine**, proche du serveur, pour ne pas lui prendre de CPU : `NAKAMA_SERVER_KEY=<clé de staging> go run ./loadtest/cmd/loadtest -url https://<hôte> -players 1000 -ramp 2m -duration 15m -out charge-staging`. Sans `-containers` : le CPU et la mémoire se lisent dans Grafana (tableau « Unbot : exploitation ») pendant la même période, et sur la VM avec `docker stats`.
3. Monter par paliers : 100, 300, 1 000, puis au-delà (2 000, 3 000) pour connaître la marge. Noter pour chaque palier le rapport, le CPU de Nakama et de PostgreSQL, les connexions à la base et la charge de la machine du générateur (elle ne doit pas dépasser son nombre de cœurs).
4. Un palier est tenu si le rapport le dit et si le tableau ne montre ni attente du pool de connexions, ni interblocage, ni erreur de Nakama. Consigner les rapports dans la PR qui ferme le critère de M6.
5. Restaurer la base d'avant le test (Nakama arrêté : `docker compose stop nakama`, `docker compose run --rm backup restore <fichier>`, `docker compose start nakama`), ou la détruire.

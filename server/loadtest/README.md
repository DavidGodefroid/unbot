# Test de charge

Cible de la v1 (`docs/spec.md`, section 6, « Exploitation ») : 1 000 joueurs simultanés sur une VM de 4 vCPU, vérifiés par des joueurs simulés en Go. Critère de sortie de M6 : « 1 000 joueurs simulés tenus ».

## Choix

- **Paquet du module `server/`**, pas un module Go séparé : `tools/check.sh server` le vérifie comme le reste (gofmt, golangci-lint, `go test -race`, couverture), il relit `balance/` avec le code même du serveur (`internal/balance`), et ses tests passent chaque résumé de combat inventé dans `CheckPlausibility`, la fonction que le serveur applique. Il n'entre pas dans le greffon : seul le paquet racine de `server/` y est compilé.
- **Aucune bibliothèque cliente** : Nakama n'a pas de client Go officiel (`docs/versions.md`, point 9). Le jeu solo ne parle à Nakama que par HTTP (authentification et RPC, comme le SDK Unity), ce que fait `nakama.go` avec la bibliothèque standard.
- **Escouade, plus tard** : un joueur simulé est un `Player` dont le parcours est dans `Run`. Un parcours d'escouade y ajoutera un socket temps réel (messages `rtapi` de nakama-common, bibliothèque WebSocket à choisir) une fois le match d'escouade fusionné ; rien ici n'en dépend.

## Ce que fait un joueur simulé

Comme un vrai joueur en solo, au rythme du jeu :

1. authentification par identifiant d'appareil (compte créé au premier appel), `rpc_get_profile`, `rpc_enter_cell` dans une cellule tirée dans une zone de 37 cellules H3 ;
2. puis, en boucle : `rpc_request_encounter` (surface jouable de 8 à 148 m², niveau d'appareil A, B ou C) ; le combat, qui n'est qu'une attente de sa durée ; `rpc_complete_encounter` avec un résumé plausible ; `rpc_get_profile` (écran de fin de groupe) ; `rpc_get_leaderboard` un groupe sur trois ; la pause entre deux groupes ; et, une fois sur dix, un changement de cellule.

Le combat dure de 8 à 15 s par robot, 30 s au moins, et toujours assez pour tirer ses balles à la cadence du pistolet. Le joueur tire 1,5 à 3 fois le minimum de balles, meurt dans 8 % des groupes (`-death-rate`) avant d'avoir tout détruit, et envoie son résumé après avoir attendu la durée du combat (le serveur refuse une durée supérieure au temps écoulé). La pause entre deux groupes, la vie des robots et du joueur, les dégâts et la cadence du pistolet, et la limite de demandes par heure viennent de `balance/`.

Un cycle dure environ 75 s en moyenne : un joueur fait environ 0,04 appel par seconde (150 par heure), et 1 000 joueurs une quarantaine par seconde. Au-delà de 30 rencontres dans l'heure, le serveur répond `RATE_LIMITED` (contrat) : le joueur attend deux minutes. Ce code n'est pas compté comme un échec.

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

MESURES

## Procédure de staging

À refaire quand l'hébergeur sera choisi (décision humaine en attente, `docs/spec.md`, section 11). Le test local ci-dessus fait tourner serveur et générateur sur la même machine, partagée : il ne remplace pas celui-ci.

1. Une VM de 4 vCPU porte le Compose (Nakama, PostgreSQL, Prometheus, Grafana) avec un `.env` de staging (`server/README.md`), une base neuve ou restaurée d'une sauvegarde, et le module compilé du commit à tester.
2. Le générateur tourne sur **une autre machine**, proche du serveur, pour ne pas lui prendre de CPU : `NAKAMA_SERVER_KEY=<clé de staging> go run ./loadtest/cmd/loadtest -url https://<hôte> -players 1000 -ramp 2m -duration 15m -out charge-staging`. Sans `-containers` : le CPU et la mémoire se lisent dans Grafana (tableau « Unbot : exploitation ») pendant la même période, et sur la VM avec `docker stats`.
3. Monter par paliers : 100, 300, 1 000, puis au-delà (2 000, 3 000) pour connaître la marge. Noter pour chaque palier le rapport, le CPU de Nakama et de PostgreSQL, les connexions à la base et la charge de la machine du générateur (elle ne doit pas dépasser son nombre de cœurs).
4. Un palier est tenu si le rapport le dit et si le tableau ne montre ni attente du pool de connexions, ni interblocage, ni erreur de Nakama. Consigner les rapports dans la PR qui ferme le critère de M6.
5. Restaurer la base d'avant le test, ou la détruire.

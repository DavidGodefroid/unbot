# Contribuer à Unbot

Merci de votre intérêt. La référence est [`docs/spec.md`](docs/spec.md), sections 8 et 9 ; en cas de divergence, la spec l'emporte. Pour vous repérer dans le code, lisez d'abord [`docs/architecture.md`](docs/architecture.md). L'avancement est tenu dans [`docs/status.md`](docs/status.md).

En participant, vous acceptez le [code de conduite](CODE_OF_CONDUCT.md).

## Installer les outils

Sur Linux, `tools/cloud-setup.sh` installe ce qui manque, aux versions figées dans [`docs/versions.md`](docs/versions.md) : SDK .NET 10, buf, golangci-lint, gitleaks, git-lfs, shellcheck et le module Python `jsonschema`. Le script est idempotent et liste en fin d'exécution ce qui manque encore.

```sh
tools/cloud-setup.sh
```

À prévoir en plus :

- **Go**, n'importe quelle version récente : la ligne `go 1.27.3` de `server/go.mod` fait télécharger la bonne version automatiquement.
- **Python 3**, pour `tools/check.sh balance`.
- **Docker**, pour les tests d'intégration du serveur et pour lancer Nakama en local avec le module du jeu (`cd server && docker compose --profile module up -d --wait` ; sans `--profile module`, Nakama démarre sans aucun RPC du jeu, voir l'en-tête de `server/docker-compose.yml`).
- **Unity 6000.3.29f1**, seulement pour ouvrir `client/` (voir plus bas).

## Vérifier un changement : `tools/check.sh`

Une seule commande par zone, la même que lance la CI. Elle doit passer avant d'ouvrir une PR.

```sh
tools/check.sh <zone>      # une zone
tools/check.sh all         # toutes les zones présentes
```

| Zone | Ce qui est vérifié | Unity requis |
|---|---|---|
| `core` | `.meta` du paquet, `dotnet format`, build sans avertissement, tests xUnit, 80 % de lignes couvertes | Non |
| `server` | `gofmt`, `go vet`, `golangci-lint`, `go test -race`, 70 % de couverture. Avec `UNBOT_INTEGRATION=1` : tests d'intégration contre Nakama et PostgreSQL en conteneur (Docker) | Non |
| `proto` | `buf lint`, `buf breaking` contre `origin/main` (faire `git fetch origin main` avant) | Non |
| `balance` | Chaque fichier de `balance/` contre son schéma JSON | Non |
| `ar`, `net`, `presentation`, `app` | Le cœur pur de chaque assembly Unity (sans `UnityEngine`) compilé et testé avec NUnit hors Unity | Non |
| `client` | Vérifications statiques : `UnityEditor` hors dossier `Editor/` ; aucun fichier `.cs`, `.asmdef` ou `.asmref` de `client/Assets/` ne contient le mot « satori » (le client d'analyse du paquet Nakama reste dans les paquets) | Non, mais la compilation et les tests Unity n'y sont pas |
| `repo` | `gitleaks` sur l'historique et l'arbre de travail, licence consignée pour chaque asset | Non |

Ce qui ne se vérifie qu'avec Unity : la compilation des adaptateurs AR Foundation, des vues et du transport Nakama, les tests EditMode et PlayMode (XR Simulation), les builds Android et iOS. La CI (`.github/workflows/client.yml`) les lancera quand une licence Unity sera fournie en secret GitHub ; sans elle, ces jobs sont ignorés, pas en échec. Dites-le dans votre PR si vous n'avez pas pu les lancer.

## Ouvrir le projet Unity

Unity est un moteur propriétaire : il faut sa propre licence pour ouvrir `client/`. `core/` et `server/` n'en ont pas besoin. Les étapes (modules Android et iOS, Xcode, configuration du projet, scène `Main` en XR Simulation) sont dans [`client/README.md`](client/README.md). Le projet a été écrit sans éditeur : la section « Première ouverture » liste ce qu'il faut vérifier et commiter la première fois.

Personne ne déclare vérifié un comportement sur appareil sans rapport humain dans [`docs/device-tests/`](docs/device-tests/README.md).

## Flux Git

- Développement sur tronc : `main` est toujours vert et livrable. Fusion par squash.
- Une branche courte par changement, nommée `<zone>/<issue>-<sujet>`, par exemple `core/12-dispersion-armes`. Un lot trop gros se découpe en branches empilées `<branche>`, `<branche>-2`, etc., chaque PR ayant pour base la précédente.
- Toute modification passe par une PR vers `main` qui référence son issue (`Closes #N` ou `Refs #N`). Le modèle de description est dans `.github/pull_request_template.md`.
- Commits au format [Conventional Commits](https://www.conventionalcommits.org/fr/v1.0.0/) : `feat(core): …`, `fix(server): …`, `docs(privacy): …`, `test(net): …`.
- **Une PR change un seul dossier de premier niveau** (`core/`, `server/`, `client/`, `proto/`, `docs/`…), sauf les PR d'intégration de l'orchestrateur.
- **Une PR fait moins de 400 lignes modifiées**, hors code généré.
- On ne fusionne jamais sa propre PR. Les relecteurs par dossier sont dans `.github/CODEOWNERS`.

## Périmètres

Le travail est découpé par zone ; une PR reste dans la sienne. Le tableau complet des rôles est dans [`CLAUDE.md`](CLAUDE.md), « Périmètres d'écriture ». En résumé : la simulation, l'IA, les armes et le score dans `core/` ; l'AR, le réseau, la présentation et la composition dans leurs dossiers de `client/Assets/Game/` ; le serveur dans `server/` ; la CI et les scripts dans `.github/` et `tools/` ; la documentation dans `docs/`, `README.md` et ce fichier. `CLAUDE.md`, `docs/spec.md`, `docs/status.md` et les contrats ne sont modifiés que par l'orchestrateur.

## Écrire un changement

1. Lisez les sections de la spec qui concernent votre changement.
2. Écrivez d'abord les tests des critères d'acceptation, puis le code.
3. Lancez `tools/check.sh <zone>` : il doit passer.
4. Décrivez dans la PR les commandes lancées et leur résultat, et ce qui n'a pas été vérifié.

Règles de conduite technique :

- Ne jamais désactiver, ignorer ou affaiblir un test pour rendre la CI verte.
- Ne jamais déclarer vérifié un comportement qui n'a pas été observé.
- Ne jamais supposer une API : lire la documentation de la version figée dans `docs/versions.md` avant d'utiliser AR Foundation, Nakama ou H3.
- Les dépendances vont toujours vers `Game.Core`, jamais l'inverse.
- Aucune valeur d'équilibrage en dur : tout vient de `balance/*.json`.

## Contrats et ADR

Certains fichiers fixent les interfaces entre les zones et ne changent pas dans une PR ordinaire :

- `core/Runtime/Contracts/` : interfaces de `Game.Core` et leurs types ;
- `proto/` : messages de match ;
- `balance/schema/` : schémas JSON des fichiers de réglage ;
- `docs/rpc.md` : signatures et erreurs des RPC ;
- `server/migrations/` déjà fusionnées : jamais réécrites, seulement complétées.

**Un contrat ne change que par une ADR**, et tout écart avec la spec aussi. Copier [`docs/adr/0000-modele.md`](docs/adr/0000-modele.md) vers le numéro suivant, remplir contexte, décision, conséquences et statut (`Proposée`), et ouvrir une PR qui ne contient que l'ADR. L'orchestrateur l'accepte ou la refuse, puis modifie lui-même la spec et les contrats. Dans un contrat, on peut ajouter des champs, pas en retirer ni en renommer. Détails : [`docs/adr/README.md`](docs/adr/README.md). Si un contrat vous bloque, signalez-le dans l'issue ou la PR ; ne le contournez pas.

## Proposer un asset

- Aucun asset payant ou non redistribuable. Licences acceptées : CC0, CC BY, OFL, MIT, Apache-2.0 ou équivalent, vérifiées à la source, asset par asset.
- Ajoutez dans la même PR une ligne au registre de [`docs/assets-licenses.md`](docs/assets-licenses.md) : nom, chemin (fichier, ou dossier terminé par `/`), auteur, source, identifiant SPDX, date de vérification. `tools/check.sh repo` échoue sinon.
- Si la licence impose une mention (CC BY, OFL), elle devra aussi apparaître dans l'appli. Aucun écran de licences ou de crédits n'existe encore : signalez-le dans la PR.
- Les robots ne ressemblent jamais à des humains. Direction artistique : [`docs/art-direction.md`](docs/art-direction.md).

## Secrets

- Aucune clé d'API, aucun certificat, aucun mot de passe, aucun fichier `.env` dans Git, ni dans l'historique. Les valeurs `dev-only-…` de `server/docker-compose.yml` sont publiques et réservées au développement local.
- La licence Unity et les certificats de signature sont des secrets GitHub, jamais des fichiers du dépôt.
- Si un secret a été poussé par erreur, considérez-le comme compromis : révoquez-le et prévenez le mainteneur par le canal décrit dans [`SECURITY.md`](SECURITY.md). Ne réécrivez pas l'historique vous-même.

## Vie privée

- Aucune image caméra enregistrée ou transmise ; la position ne quitte le téléphone que sous forme de cellule H3 de résolution 9.
- Aucun SDK publicitaire ou d'analyse. Aucun service tiers ajouté sans décision du mainteneur.
- Une donnée nouvelle envoyée au serveur ou conservée change la politique de confidentialité ([`docs/privacy.md`](docs/privacy.md), [`docs/privacy.en.md`](docs/privacy.en.md)) et les réponses des stores ([`docs/store/`](docs/store/README.md)) : signalez-le dans la PR pour qu'elles soient mises à jour.

## Validation d'une PR

Une PR est fusionnée par l'orchestrateur quand les sept points sont vrais (section 9 de la spec) :

1. `tools/check.sh` passe en local sur la zone touchée.
2. La CI est verte.
3. Des tests couvrent chaque critère d'acceptation, et les seuils de couverture tiennent.
4. Un relecteur au contexte neuf a relu le diff contre la spec et ses remarques bloquantes sont traitées.
5. Aucun fichier n'est modifié hors du périmètre annoncé, aucun contrat n'a changé sans ADR.
6. L'orchestrateur a relancé lui-même les critères d'acceptation.
7. [`docs/status.md`](docs/status.md) est à jour.

## Signaler un bug ou une faille

- Bug ou proposition : ouvrez une issue.
- Faille de sécurité : pas d'issue publique, suivez [`SECURITY.md`](SECURITY.md).

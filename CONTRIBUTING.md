# Contribuer à Unbot

Merci de votre intérêt. Le projet est au jalon M0 : une partie de l'outillage décrit ici est encore **prévue** et signalée comme telle. La référence est [`docs/spec.md`](docs/spec.md), sections 8 et 9 ; en cas de divergence, la spec l'emporte.

En participant, vous acceptez le [code de conduite](CODE_OF_CONDUCT.md).

## Avant de commencer

- Lisez les sections de la spec qui concernent votre changement.
- `core/` et `server/` se vérifient sans Unity. `tools/cloud-setup.sh` installe les outils nécessaires sur une machine Linux.
- `client/` demande l'éditeur Unity et votre propre licence Unity.
- Toute contribution est publiée sous les licences du projet : Apache-2.0 pour le code, CC BY 4.0 pour les assets originaux (valeurs par défaut, à confirmer par le mainteneur).

## Flux Git

- Développement sur tronc : `main` est toujours vert et livrable.
- Une branche courte par changement, nommée `<zone>/<issue>-<sujet>`, par exemple `core/12-dispersion-armes`.
- Toute modification passe par une PR vers `main` qui référence son issue (`Closes #N`).
- Fusion par squash. Seul l'orchestrateur fusionne dans `main` (section 9 de la spec) ; on ne fusionne jamais sa propre PR.
- Commits au format [Conventional Commits](https://www.conventionalcommits.org/fr/v1.0.0/) : `feat(core): …`, `fix(server): …`, `docs: …`.
- **Une PR change un seul dossier de premier niveau** (`core/`, `server/`, `client/`, `proto/`, `docs/`…), sauf les PR d'intégration de l'orchestrateur.
- **Une PR fait moins de 400 lignes modifiées**, hors code généré. Un lot plus gros se découpe en plusieurs PR.
- Un fichier `CODEOWNERS` par dossier est prévu.

## Écrire un changement

1. Écrivez d'abord les tests des critères d'acceptation, puis le code.
2. Lancez `tools/check.sh <zone>` (prévu au jalon M0) : il doit passer avant d'ouvrir la PR.
3. Décrivez dans la PR ce qui a été vérifié et ce qui ne l'a pas été.

Règles de conduite technique :

- Ne jamais désactiver, ignorer ou affaiblir un test pour rendre la CI verte.
- Ne jamais déclarer vérifié un comportement qui n'a pas été observé, ni un comportement sur appareil sans rapport humain (voir [`docs/device-tests/`](docs/device-tests/README.md)).
- Ne jamais supposer une API : lire la documentation de la version figée dans `docs/versions.md` (prévu) avant d'utiliser AR Foundation, Nakama ou H3.
- Les dépendances vont toujours vers `Game.Core`, jamais l'inverse.
- Aucune valeur d'équilibrage en dur : tout vient de `balance/*.json`.

## Seuils de qualité

| Zone | Outils | Seuil |
|---|---|---|
| `core/` | `dotnet format`, analyseurs .NET, nullable activé, xUnit | 80 % de couverture de lignes, zéro avertissement |
| `server/` | `gofmt`, `golangci-lint`, `go test -race`, tests d'intégration contre Nakama en conteneur | 70 % de couverture |
| `proto/` | `buf lint`, `buf breaking` contre `main` | Aucune rupture sans changement de version majeure |
| `client/` | Unity Test Framework en EditMode et PlayMode avec XR Simulation | Tous les tests verts, builds Android et iOS réussis |
| Tout le repo | `gitleaks`, vérification des licences d'assets | Aucun secret, aucun asset sans licence consignée |

La CI (workflows prévus dans `.github/workflows/`) appliquera ces seuils à chaque PR. Sans licence Unity ni certificats, les jobs Unity d'un fork seront ignorés, pas en échec.

## Secrets

- Aucune clé d'API, aucun certificat, aucun mot de passe, aucun fichier `.env` dans Git, ni dans l'historique. Seul un `.env.example` sans valeur réelle est admis.
- La licence Unity et les certificats de signature seront des secrets GitHub, jamais des fichiers du dépôt.
- Une vérification `gitleaks` de tout le dépôt est prévue dans la CI et dans `tools/check.sh` ; elle n'est pas encore en place. Si un secret a été poussé par erreur, considérez-le comme compromis : révoquez-le et prévenez le mainteneur par le canal privé décrit dans [`SECURITY.md`](SECURITY.md). Ne réécrivez pas l'historique vous-même.

## Assets

- Aucun asset payant ou non redistribuable dans le dépôt.
- **Aucun asset sans ligne** dans [`docs/assets-licenses.md`](docs/assets-licenses.md) : la ligne est ajoutée dans la même série de changements que l'asset.
- Les modèles de départ sont des formes simples ou des assets CC0, licence vérifiée un par un.
- Les robots ne ressemblent jamais à des humains. La direction artistique est décrite dans [`docs/art-direction.md`](docs/art-direction.md).

## Vie privée

- Aucune image caméra enregistrée ou transmise.
- Aucun SDK publicitaire ou d'analyse.
- Aucun service tiers ajouté sans décision du mainteneur.

## Contrats

Certains fichiers fixent les interfaces entre les zones et ne se modifient pas dans une PR ordinaire :

- `core/Runtime/Contracts/` : interfaces de `Game.Core` et leurs types ;
- `proto/` : messages de match ;
- `balance/schema/` : schémas JSON des fichiers de réglage ;
- `docs/rpc.md` : signatures et erreurs des RPC ;
- `server/migrations/` déjà fusionnées : jamais réécrites, seulement complétées.

Ces chemins sont prévus et seront créés par l'orchestrateur.

**Un contrat ne change que par une ADR** dans [`docs/adr/`](docs/adr/README.md), validée par l'orchestrateur. On peut y ajouter des champs, pas en retirer ni en renommer. Si un contrat vous bloque, signalez-le dans l'issue ou la PR ; ne le contournez pas. Il en va de même pour tout écart avec la spec.

## Validation d'une PR

Une PR est fusionnée par l'orchestrateur quand les sept points sont vrais (section 9 de la spec) :

1. `tools/check.sh` passe en local : format, lint, tests de la zone touchée.
2. La CI est verte.
3. Des tests couvrent chaque critère d'acceptation, et les seuils de couverture ci-dessus tiennent.
4. Un relecteur au contexte neuf a relu le diff contre la spec et ses remarques bloquantes sont traitées.
5. Aucun fichier n'est modifié hors du périmètre annoncé, aucun contrat n'a changé sans ADR.
6. L'orchestrateur a relancé lui-même les critères d'acceptation. Il ne se fie pas au compte rendu de l'auteur.
7. [`docs/status.md`](docs/status.md) est à jour.

`tools/check.sh` et la CI sont prévus au jalon M0 ; les points 1 et 2 s'appliqueront dès qu'ils existeront.

## Signaler un bug ou une faille

- Bug ou proposition : ouvrez une issue.
- Faille de sécurité : pas d'issue publique, suivez [`SECURITY.md`](SECURITY.md).

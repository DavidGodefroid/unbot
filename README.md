# Unbot

Unbot est un shooter en réalité augmentée pour iOS et Android. Le joueur ouvre l'appli n'importe où, des robots armés apparaissent dans son environnement réel, il vise en orientant le téléphone et se met à couvert derrière de vrais objets.

> **État : en développement, jalon M0 (fondations).** Rien n'est encore jouable. Ce dépôt contient pour l'instant la spécification, les règles de travail et les outils d'amorçage. L'avancement réel est tenu dans [`docs/status.md`](docs/status.md).

La source de vérité du projet est la spécification technique : [`docs/spec.md`](docs/spec.md).

## Piliers

- **Le téléphone est l'arme.** La visée vient de la pose 6DoF du téléphone, le tir d'un appui à l'écran.
- **La couverture est réelle.** Un mur, une voiture ou un passant bloquent les tirs des robots, dans les deux sens.
- **Monde permanent.** Pas de menu de partie : il y a toujours des robots autour du joueur.
- **Solo ou escouade.** Deux joueurs au même endroit ont chacun leurs robots, sauf s'ils forment une escouade.
- **Rien ne sort du téléphone.** Aucune image caméra n'est enregistrée ni envoyée.

La v1 visée comprend le solo en monde permanent, la coopération en escouade de 2 à 4 joueurs colocalisés, quatre types de robots et trois armes. Le PvP, la monétisation et les ennemis d'apparence humaine sont hors périmètre (section 1 de la spec).

## Arborescence

Structure cible du dépôt : celle de la section 8 de la spec, complétée par `docs/status.md` et `docs/art-direction.md`. La plupart de ces dossiers sont **prévus** et seront créés au fil des jalons. Existent aujourd'hui : `.gitignore`, `CLAUDE.md`, les fichiers communautaires de la racine, une partie de `docs/` (`spec.md`, `status.md`, `adr/`, `device-tests/`, `assets-licenses.md`, `art-direction.md`) et, dans `tools/`, `cloud-setup.sh` et `orchestrator-prompt.txt`.

```
/
├── CLAUDE.md            règles pour les agents
├── README.md  LICENSE  CONTRIBUTING.md  CODE_OF_CONDUCT.md  SECURITY.md
├── docs/                spec.md, status.md, adr/, versions.md, privacy.md,
│                        device-tests/, assets-licenses.md, art-direction.md
├── core/                Game.Core : paquet UPM + csproj, et Game.Core.Tests (xUnit)
├── client/              projet Unity : Assets/Game/{AR,Net,Presentation,App}
├── proto/               fichiers .proto et script de génération Go + C#
├── balance/             réglages JSON lus par core/ et server/
├── server/              module Go Nakama, migrations/, loadtest/, docker-compose.yml
├── tools/               scripts de build et de vérification
└── .github/workflows/   core.yml, server.yml, proto.yml, client.yml, release.yml
```

`core/` sera à la fois un paquet Unity sans référence au moteur et un projet .NET classique : les dépendances iront toujours vers `Game.Core`, jamais l'inverse.

## Vérifier sans Unity

`core/` et `server/` sont conçus pour se compiler et se tester sans Unity.

1. Installer les outils de vérification (.NET SDK, buf, golangci-lint, gitleaks, git-lfs) sur une machine Linux neuve :

   ```sh
   tools/cloud-setup.sh
   ```

   Ce script existe déjà. Il est idempotent et liste en fin d'exécution ce qui manque.

2. Lancer les vérifications d'une zone (format, lint, tests, couverture) :

   ```sh
   tools/check.sh core
   tools/check.sh server
   ```

   `tools/check.sh` est **prévu** au jalon M0 et n'est pas encore dans le dépôt. Il sera la commande unique à faire passer avant d'ouvrir une PR.

Les seuils de qualité par zone sont décrits dans [`CONTRIBUTING.md`](CONTRIBUTING.md).

## Unity

Unity est un moteur propriétaire. Il n'est requis que pour ouvrir et construire `client/` : chaque contributeur a alors besoin de sa propre licence Unity. `core/` et `server/` n'en ont pas besoin. Les versions figées des outils seront consignées dans `docs/versions.md` (prévu au jalon M0).

## Vie privée et sécurité

Les images caméra et la profondeur seront traitées sur l'appareil, sans enregistrement ni transmission. Le projet n'embarquera aucun SDK publicitaire ni d'analyse tiers en v1. La politique de confidentialité sera rédigée dans `docs/privacy.md` (prévu). Pour signaler une faille, voir [`SECURITY.md`](SECURITY.md).

## Licence

- **Code** : [Apache License 2.0](LICENSE).
- **Assets originaux** (modèles, sons, images créés pour le projet) : [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/deed.fr).
- **Assets tiers** : chacun garde sa licence, consignée dans [`docs/assets-licenses.md`](docs/assets-licenses.md).

Ces licences sont les valeurs par défaut de la spécification (annexe F). Elles restent **à confirmer par le mainteneur** avant toute publication.

## Contribuer

- [`CONTRIBUTING.md`](CONTRIBUTING.md) : flux Git, seuils de qualité, règles sur les secrets et les assets.
- [`CODE_OF_CONDUCT.md`](CODE_OF_CONDUCT.md) : code de conduite.
- [`docs/adr/`](docs/adr/README.md) : décisions d'architecture.
- [`docs/art-direction.md`](docs/art-direction.md) : direction artistique.
- [`docs/device-tests/`](docs/device-tests/README.md) : tests sur appareil réel.

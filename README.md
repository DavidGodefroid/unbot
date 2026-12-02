# Unbot

Unbot est un shooter en réalité augmentée pour iOS et Android. Le joueur ouvre l'appli n'importe où, des robots armés apparaissent dans son environnement réel, il vise en orientant le téléphone et se met à couvert derrière de vrais objets.

Nom provisoire, à confirmer par le mainteneur (recherche d'antériorité de marque en attente).

La source de vérité du projet est la spécification technique : [`docs/spec.md`](docs/spec.md). L'avancement réel est tenu dans [`docs/status.md`](docs/status.md).

## État

**En développement. Rien n'est encore jouable sur un téléphone : aucun build n'a été produit.**

| Partie | État |
|---|---|
| Cœur de simulation (`core/`) | Tourne et est testé hors Unity : un joueur simulé termine des rencontres, même graine et mêmes entrées donnent le même résultat (jalon M1 tenu). |
| Serveur (`server/`) | Tourne dans Nakama en conteneur : comptes, cellules, rencontres, vraisemblance, classements, export et suppression des données, testés contre Nakama et PostgreSQL (partie serveur du jalon M4). |
| Client Unity (`client/`) | **Écrit sans éditeur, jamais compilé ni exécuté.** Sa logique pure (grille d'occupation, réseau, HUD, enchaînement des écrans) est testée hors Unity ; tout ce qui touche Unity attend une licence Unity en CI ou une première ouverture dans l'éditeur. |
| Escouade | En cours : match autoritaire, transport et colocalisation pas encore sur `main`. |
| Tests sur appareil | Aucun. Check-lists prêtes dans [`docs/device-tests/`](docs/device-tests/README.md). |
| Stores, confidentialité | Brouillons à valider : [`docs/privacy.md`](docs/privacy.md), [`docs/store/`](docs/store/README.md), [`docs/release-checklist.md`](docs/release-checklist.md). |

## Piliers

- **Le téléphone est l'arme.** La visée vient de la pose 6DoF du téléphone, le tir d'un appui à l'écran.
- **La couverture est réelle.** Un mur, une voiture ou un passant bloquent les tirs des robots, dans les deux sens.
- **Monde permanent.** Pas de menu de partie : il y a toujours des robots autour du joueur.
- **Solo ou escouade.** Deux joueurs au même endroit ont chacun leurs robots, sauf s'ils forment une escouade.
- **Rien ne sort du téléphone.** Aucune image caméra n'est enregistrée ni envoyée.

La v1 visée comprend le solo en monde permanent, la coopération en escouade de 2 à 4 joueurs colocalisés, quatre types de robots et trois armes. Le PvP, la monétisation et les ennemis d'apparence humaine sont hors périmètre (section 1 de la spec).

## Arborescence

```
/
├── CLAUDE.md            règles pour les agents
├── README.md  LICENSE  CONTRIBUTING.md  CODE_OF_CONDUCT.md  SECURITY.md
├── docs/                spec, état, architecture, ADR, versions, confidentialité,
│                        fiches des stores, tests sur appareil, licences des assets
├── core/                Game.Core : paquet Unity + projet .NET, tests xUnit dans Tests~/
├── client/              projet Unity : Assets/Game/{AR,Net,Presentation,App}
├── proto/               messages de match (match.proto)
├── balance/             réglages JSON lus par core/ et server/, schémas dans schema/
├── server/              module Go Nakama, migrations/, docker-compose.yml
├── tools/               check.sh, installation des outils, tests hors Unity du client
└── .github/workflows/   core, server, proto, client, release, repo, tools
```

Prévus et absents : `server/loadtest/` (test de charge de M6) et le script de génération Go et C# de `proto/`. Le fonctionnement d'ensemble est décrit dans [`docs/architecture.md`](docs/architecture.md).

## Vérifier sans Unity

`core/`, `server/`, `proto/`, `balance/` et la logique pure du client se vérifient sans Unity :

```sh
tools/cloud-setup.sh        # installe les outils manquants (Linux)
tools/check.sh core         # ou server, proto, balance, ar, net, presentation, app, client, repo, all
```

Détails, prérequis (Go, Docker) et ce que vérifie chaque zone : [`CONTRIBUTING.md`](CONTRIBUTING.md).

Pour lancer le serveur en local : `cd server && docker compose --profile module up -d --wait` (Nakama, PostgreSQL, Prometheus, Grafana ; voir l'en-tête de `server/docker-compose.yml`).

## Unity

Unity est un moteur propriétaire. Il n'est requis que pour ouvrir et construire `client/` : chaque contributeur a alors besoin de sa propre licence Unity. Version figée : 6000.3.29f1 ([`docs/versions.md`](docs/versions.md)). Ouverture et première configuration : [`client/README.md`](client/README.md).

## Vie privée et sécurité

Les images caméra et la profondeur sont traitées sur l'appareil, sans enregistrement ni transmission. Seule une cellule H3 de résolution 9 peut quitter le téléphone, jamais des coordonnées. Aucun SDK publicitaire ; le code n'appelle aucun outil d'analyse, mais le projet embarque le client Satori (paquet Nakama) et le module Unity Analytics, en attente d'une décision humaine ([`docs/release-checklist.md`](docs/release-checklist.md)). Politique de confidentialité (brouillon) : [`docs/privacy.md`](docs/privacy.md), [`docs/privacy.en.md`](docs/privacy.en.md). Pour signaler une faille, voir [`SECURITY.md`](SECURITY.md).

## Licence

- **Code** : [Apache License 2.0](LICENSE).
- **Assets originaux** (modèles, sons, images créés pour le projet) : [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/deed.fr).
- **Assets tiers** : chacun garde sa licence, consignée dans [`docs/assets-licenses.md`](docs/assets-licenses.md).

Ces licences sont les valeurs par défaut de la spécification (annexe F). Elles restent **à confirmer par le mainteneur** avant toute publication.

## Documentation

- [`CONTRIBUTING.md`](CONTRIBUTING.md) : outils, vérifications, flux Git, contrats, assets.
- [`docs/architecture.md`](docs/architecture.md) : assemblies, serveur, flux d'une rencontre.
- [`CODE_OF_CONDUCT.md`](CODE_OF_CONDUCT.md) : code de conduite.
- [`docs/adr/`](docs/adr/README.md) : décisions d'architecture.
- [`docs/art-direction.md`](docs/art-direction.md) : direction artistique.
- [`docs/device-tests/`](docs/device-tests/README.md) : tests sur appareil réel.
- [`docs/release-checklist.md`](docs/release-checklist.md) : garde-fous de la section 7 avant la sortie.

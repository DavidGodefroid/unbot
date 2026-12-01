# État du projet

Tenu par l'orchestrateur. Dernière mise à jour : 2026-12-01.

## Jalons

| Jalon | État | Critère automatique | Test humain |
|---|---|---|---|
| M0 Fondations | En cours | — | En attente |
| M1 Cœur de combat | Non démarré | — | Aucun |
| M2 AR solo, prototype | Non démarré | — | En attente |
| M3 Solo complet | Non démarré | — | En attente |
| M4 Monde permanent | Non démarré | — | En attente |
| M5 Escouade | Non démarré | — | En attente |
| M6 Bêta | Non démarré | — | En attente |

## Lots

Les numéros renvoient aux issues GitHub. Les 26 lots de l'annexe G sont les issues #1 à #26, étiquetées par jalon (`M0` à `M6`) et par zone (`area:*`).

| Jalon | Lot | Issue | État |
|---|---|---|---|
| M0 | Amorçage : `docs/spec.md`, `CLAUDE.md`, `docs/status.md` | — | Fait |
| M0 | Relais cloud : `tools/cloud-setup.sh`, `tools/orchestrator-prompt.txt` | — | Fait |
| M0 | Labels et issues de l'annexe G | — | Fait |
| M0 | Contrats | #2 | Fait (PR #28), relus par un `reviewer` |
| M0 | Structure : fichiers communautaires | #1 | Fait (PR #27) |
| M0 | Structure : `tools/check.sh`, `tools/tests/`, `cloud-setup.sh` figé | #1 | Fait (PR #30, #31). Relu : deux contournements par variable d'environnement trouvés et corrigés |
| M0 | `docs/versions.md` | #3 | Fait (PR #29). Recoupé par l'orchestrateur sur les registres, pas par un `reviewer` séparé |
| M0 | Workflows CI, Docker Compose | #3 | Agent en cours (`devops/3-compose`, `devops/3-ci`) |
| M0 | Projet Unity vide | #4 | Fusionné (PR #36), **écrit sans éditeur, jamais ouvert ni compilé**. Relu contre les sources des paquets figés. Voir `client/README.md`, « Première ouverture » |
| M1 | Chargement de `balance/` | #8 | Fait (PR #33, #35) : 159 tests, les 251 valeurs mutées une à une sont détectées |
| M1 | `FakeWorldGeometry`, hasard, horloge, A* | #9, #7 | Fait (PR #34, #37 à #40) |
| M1 | Armes et tir | #5 | Agent en cours (`core/5-armes`) |
| M1 | Vie, série, score, progression | #6 | Agent en cours (`core/6-vie-score`) |
| M1 | Directeur d'apparition, objets | #8 | Agent en cours (`core/8-directeur`) |
| M1 | Machine à états des robots, jetons | #7 | Agent en cours (`core/7-robots`) |
| M1 | Boucle de simulation, joueur simulé, reproductibilité | #9 | À lancer après les quatre lots ci-dessus |
| M2 | Grille d'occupation | #10 | Agent en cours (`client/10-grille`) |
| M4 | Module Go, profil, cellules, menace | #17 | Agent en cours (`server/17-module`), lancé en avance : ne dépend que des contrats |

Aucune CI n'existe encore : jusqu'à la fusion des workflows, le point 2 de la validation (« la CI est verte ») est remplacé par `tools/check.sh` relancé par l'orchestrateur sur `main` fusionné avec la branche. Les piles de PR sont fusionnées en un seul squash depuis leur sommet ; les PR inférieures sont fermées avec un renvoi.

Les lots non listés ici ne sont pas démarrés : voir leurs issues.

### Dérogations accordées

- Taille supérieure à 400 lignes : contrats (#28), fichiers communautaires (#27), chargement de `balance/` (#35), `check.sh` (#30), A* (#40), projet Unity (#36). Lots de fondation difficiles à couper sans casser leurs tests.
- #36 touche `client/` et ajoute des `.meta` dans `core/` (GUID stables du paquet local).

### Vérifications faites sur les contrats (2026-12-01, session cloud)

- `core/` : `dotnet format --verify-no-changes`, build sans avertissement, 11 tests xUnit verts, couverture de lignes 100 % (propriétés automatiques exclues).
- `proto/` : `buf lint` passe. `buf breaking` sans objet : pas encore de proto sur `main`.
- `balance/` : les sept fichiers valident leur schéma (draft 2020-12) ; quatre fichiers falsifiés sont rejetés.
- `server/migrations/0001_init.sql` : appliquée deux fois de suite sur PostgreSQL 16 en conteneur, sans erreur.
- Non vérifié : compilation de `core/` par Unity (asmdef, `csc.rsp`), faute d'éditeur et de CI Unity.

## En attente d'une action humaine

| Besoin | Bloque | Valeur appliquée en attendant |
|---|---|---|
| Accès de la session cloud aux hôtes de documentation Unity (`docs.unity3d.com`, `packages.unity.com`, `unity.com`) et changeset de l'éditeur 6000.3.29f1 | Lecture de la doc AR Foundation figée par les agents | Doc lue au tag 6.3.5 sur des miroirs GitHub, voir `docs/versions.md` |
| Activer « Private vulnerability reporting » et fournir une adresse de contact (`SECURITY.md`, `CODE_OF_CONDUCT.md`) | Rien | Aucun canal de signalement privé opérationnel |
| Première ouverture de `client/` dans Unity 6000.3.29f1 et rapport (compilation, `ProjectSetup.Apply`, `packages-lock.json`) : 15 étapes dans `client/README.md` | Tout le code client, écrit sans compilation | Relecture contre les sources des paquets |
| Textes d'usage caméra et localisation (stores), aujourd'hui en brouillon anglais | Publication | Brouillon |
| Licence Unity pour la CI (secrets GitHub) | Tests et builds Unity en CI | Code client écrit et relu sans compilation |
| Comptes Apple Developer et Google Play Console, certificats | Builds installables, tests sur téléphone | Les lots continuent |
| Téléphones de test, un par niveau A, B, C | Fermeture de M0, M2, M3, M4, M5, M6 | Check-lists préparées dans `docs/device-tests/` |
| Recherche d'antériorité de marque pour « Unbot » | Publication | Nom Unbot, identifiant `dev.unbot.app` |
| Confirmation de la licence | Publication | Apache-2.0 (code), CC BY 4.0 (assets) |
| Hébergeur de staging et de production | Test de charge M6 | Docker Compose en local |
| Direction artistique des robots | Rien | Annexe C |
| Relecture juridique de la politique de confidentialité | Publication sur les stores | Brouillon |

## Environnement de l'orchestrateur

L'orchestration tourne en session cloud Claude Code, relancée avec `claude --cloud "$(cat tools/orchestrator-prompt.txt)"`. `tools/cloud-setup.sh` installe `dotnet`, `buf`, `golangci-lint`, `gitleaks` et `git-lfs` ; vérifié le 2026-12-01 dans un conteneur Ubuntu 24.04 neuf (.NET 10.0.404, buf 1.75.0, golangci-lint 2.15.0, gitleaks 8.30.1, git-lfs 3.4.1). Unity ne se vérifie que par la CI.

Constaté le 2026-12-01 en session cloud : `https://dot.net/v1/dotnet-install.sh` redirige vers un hôte refusé par le proxy, donc `cloud-setup.sh` laisse `dotnet` manquant. Contournement : `apt-get install -y dotnet-sdk-10.0` (10.0.115). Correction du script confiée au lot `tools/check.sh`. Docker fonctionne après un `dockerd` lancé à la main.

## Décisions prises

- ADR 0001, contrats initiaux : `docs/adr/0001-contrats-initiaux.md`. Trois valeurs d'équilibrage que la spec ne chiffre pas y sont posées par défaut.

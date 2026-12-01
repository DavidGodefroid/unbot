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
| M0 | Structure : `tools/check.sh` | #1 | PR #30 et #31 ouvertes, retouches demandées (relancé par l'orchestrateur : core, proto, balance, repo passent) |
| M0 | `docs/versions.md` | #3 | Fait (PR #29). Relu par l'orchestrateur avec recoupement sur les registres, pas par un `reviewer` séparé |
| M0 | Workflows CI, Docker Compose | #3 | À lancer après la fusion de `check.sh` |
| M0 | Projet Unity vide | #4 | Agent en cours (`client/4-projet-unity`), écrit sans éditeur |
| M1 | Chargement de `balance/` | #8 | Agent en cours (`core/8-balance-config`) |
| M1 | `FakeWorldGeometry`, hasard, horloge, A* | #9, #7 | Agent en cours (`core/9-fake-geometry`, `core/7-pathfinder`) |
| M1 | Armes ; vie et score ; machine à états ; directeur | #5, #6, #7, #8 | À lancer après les deux lots ci-dessus |
| M2 | Grille d'occupation | #10 | À lancer après le projet Unity |

Les lots non listés ici ne sont pas démarrés : voir leurs issues.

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

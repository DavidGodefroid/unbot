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
| M0 | Contrats | #2 | PR ouverte (`contracts/2-contrats-initiaux`) |
| M0 | Structure : fichiers communautaires | #1 | PR #27 ouverte, à valider |
| M0 | Structure : `tools/check.sh` | #1 | Agent en cours (`devops/1-check-sh`) |
| M0 | `docs/versions.md` | #3 | Agent en cours (`docs/3-versions`) |
| M0 | Workflows CI, Docker Compose | #3 | À lancer après `check.sh` et `versions.md` |
| M0 | Projet Unity vide | #4 | À lancer après `versions.md` |

Les lots M1 à M6 non listés ici ne sont pas démarrés : voir leurs issues.

### Vérifications faites sur les contrats (2026-12-01, session cloud)

- `core/` : `dotnet format --verify-no-changes`, build sans avertissement, 11 tests xUnit verts, couverture de lignes 100 % (propriétés automatiques exclues).
- `proto/` : `buf lint` passe. `buf breaking` sans objet : pas encore de proto sur `main`.
- `balance/` : les sept fichiers valident leur schéma (draft 2020-12) ; quatre fichiers falsifiés sont rejetés.
- `server/migrations/0001_init.sql` : appliquée deux fois de suite sur PostgreSQL 16 en conteneur, sans erreur.
- Non vérifié : compilation de `core/` par Unity (asmdef, `csc.rsp`), faute d'éditeur et de CI Unity.

## En attente d'une action humaine

| Besoin | Bloque | Valeur appliquée en attendant |
|---|---|---|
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

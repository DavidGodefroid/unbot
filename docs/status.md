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

| Jalon | Lot | Issue | État |
|---|---|---|---|
| M0 | Amorçage : `docs/spec.md`, `CLAUDE.md`, `docs/status.md` | — | Fait |

Les autres lots sont suivis dans les issues GitHub, étiquetées par jalon et par zone.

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

Absents de la machine locale, sans droits d'installation système : `dotnet`, `buf`, `git-lfs`, `golangci-lint`, `gitleaks`, éditeur Unity. `tools/check.sh` les exécute dans des conteneurs Docker. Unity ne se vérifie que par la CI.

## Décisions prises

Aucune ADR pour l'instant.

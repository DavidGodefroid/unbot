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

| M0 | Relais cloud : `tools/cloud-setup.sh`, `tools/orchestrator-prompt.txt` | — | Fait |

Prochaine étape : labels et issues de l'annexe G, puis contrats. Aucune issue n'existe encore.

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

L'orchestration tourne en session cloud Claude Code, relancée avec `claude --cloud "$(cat tools/orchestrator-prompt.txt)"`. `tools/cloud-setup.sh` installe `dotnet`, `buf`, `golangci-lint`, `gitleaks` et `git-lfs` ; vérifié le 2026-12-01 dans un conteneur Ubuntu 24.04 neuf (.NET 10.0.404, buf 1.75.0, golangci-lint 2.15.0, gitleaks 8.30.1, git-lfs 3.4.1). Unity ne se vérifie que par la CI.

## Décisions prises

Aucune ADR pour l'instant.

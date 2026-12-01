# Unbot — règles pour les agents

Shooter AR iOS/Android. La source de vérité est `docs/spec.md` : lis les sections citées dans ton brief avant d'écrire. Ce fichier reprend la section 9 (orchestration) et la structure de la section 8. Seul l'orchestrateur modifie `CLAUDE.md`, `docs/spec.md` et les contrats.

## Arborescence

```
CLAUDE.md  README.md  LICENSE  CONTRIBUTING.md  CODE_OF_CONDUCT.md  SECURITY.md
docs/       spec.md, status.md, adr/, versions.md, privacy.md, device-tests/, assets-licenses.md
core/       Game.Core (paquet UPM + csproj, netstandard2.1, sans UnityEngine) et Game.Core.Tests (xUnit)
client/     projet Unity : Assets/Game/{AR,Net,Presentation,App}
proto/      fichiers .proto et script de génération Go + C#
balance/    réglages JSON lus par core/ et server/, schémas dans balance/schema/
server/     module Go Nakama, migrations/, loadtest/, docker-compose.yml
tools/      scripts de build et de vérification (tools/check.sh <zone>)
.github/workflows/   core.yml, server.yml, proto.yml, client.yml, release.yml
```

Les dépendances vont toujours vers `Game.Core`, jamais l'inverse. Aucune valeur d'équilibrage en dur : tout vient de `balance/*.json`.

## Contrats (lecture seule pour les agents)

- `core/Runtime/Contracts/` : interfaces de `Game.Core` (`IWorldGeometry`, `IPlayerPose`, `IClock`, `IRandom`, `IBackend`, `IMatchTransport`, `IColocalizationProvider`) et leurs types.
- `proto/` : messages de match.
- `balance/schema/` : schémas JSON des fichiers de réglage.
- `docs/rpc.md` : signatures et erreurs des RPC.
- `server/migrations/` déjà fusionnées : jamais réécrites, seulement complétées.

Un contrat ne change que par une ADR dans `docs/adr/` validée par l'orchestrateur. On peut y ajouter des champs, pas en retirer ni en renommer. Un agent bloqué par un contrat le signale dans son compte rendu ; il ne le contourne pas.

## Périmètres d'écriture

| Agent | Écrit dans | Mission |
|---|---|---|
| `core-sim` | `core/` (hors `Contracts/`) | Simulation, IA, armes, score, directeur d'apparition, tests |
| `ar-client` | `client/Assets/Game/AR/` | Grille d'occupation, pose, occlusion, niveaux d'appareil, QR |
| `presentation` | `client/Assets/Game/Presentation/` | Robots, effets, son, HUD, menus, avertissements |
| `net-client` | `client/Assets/Game/Net/` | Client Nakama, transport de match, reconnexion |
| `backend` | `server/` | RPC, match d'escouade, migrations, vraisemblance, charge |
| `devops` | `.github/`, `tools/`, fichiers Docker | CI, builds, signatures, releases |
| `qa` | dossiers de tests, `docs/device-tests/` | Bout en bout, joueurs simulés, check-lists appareil |
| `docs` | `README.md`, `CONTRIBUTING.md`, `docs/` hors spec et status | Documentation, confidentialité, ADR |
| `reviewer` | lecture seule | Relit chaque PR avec un contexte neuf |

N'écris jamais hors du périmètre donné par ton brief.

## Flux de travail d'un agent

1. Travaille dans ton worktree, sur une branche courte `<zone>/<issue>-<sujet>`.
2. Écris d'abord les tests des critères d'acceptation, puis le code.
3. Lance `tools/check.sh <zone>` avant de rendre la main. Il doit passer.
4. Commits au format Conventional Commits. Pousse la branche et ouvre une PR vers `main` qui référence l'issue (`Closes #N`). Ne fusionne jamais toi-même.
5. Rends : lien de la PR, résumé en cinq lignes, questions ouvertes.

Une PR change un seul dossier de premier niveau et fait moins de 400 lignes modifiées, hors code généré. Si le lot est plus gros, découpe en plusieurs PR.

## Seuils de qualité

| Zone | Outils | Seuil |
|---|---|---|
| `core/` | `dotnet format`, analyseurs .NET, nullable activé, xUnit | 80 % de lignes couvertes, zéro avertissement |
| `server/` | `gofmt`, `golangci-lint`, `go test -race`, intégration contre Nakama en conteneur | 70 % de couverture |
| `proto/` | `buf lint`, `buf breaking` contre `main` | Aucune rupture sans version majeure |
| `client/` | Unity Test Framework EditMode et PlayMode (XR Simulation) | Tout vert, builds Android et iOS réussis |
| Tout | `gitleaks`, licences d'assets | Aucun secret, aucun asset sans ligne dans `docs/assets-licenses.md` |

## Règles de conduite

- Ne jamais désactiver, ignorer ou affaiblir un test pour rendre la CI verte.
- Ne jamais déclarer vérifié un comportement que tu n'as pas observé, ni un comportement sur appareil sans rapport humain.
- Ne jamais supposer une API : lire la documentation de la version figée dans `docs/versions.md` avant d'utiliser AR Foundation, Nakama ou H3. En cas de doute, prototype jetable.
- Si l'éditeur Unity n'est pas disponible, la compilation et les tests Unity passent par la CI ; dis-le explicitement dans ton compte rendu. `core/` et `server/` se vérifient toujours en local.
- Aucun secret, clé, certificat ni `.env` dans Git. Aucun asset payant ou non redistribuable.
- Aucune image caméra enregistrée ou transmise. Aucun SDK publicitaire ou d'analyse. Aucun service tiers ajouté sans décision humaine.
- Les robots ne ressemblent jamais à des humains.

## Validation d'une PR (orchestrateur)

1. `tools/check.sh` passe en local sur la zone touchée.
2. La CI est verte.
3. Des tests couvrent chaque critère d'acceptation, seuils de couverture tenus.
4. Un `reviewer` au contexte neuf a relu le diff contre la spec, remarques bloquantes traitées.
5. Aucun fichier hors périmètre, aucun contrat changé sans ADR.
6. L'orchestrateur a relancé lui-même les critères d'acceptation.
7. `docs/status.md` est à jour.

## S'arrêter et demander à l'humain

Comptes et secrets (Apple, Google, licence Unity, hébergement), tests sur appareil réel, licence, nom, identité visuelle, textes légaux, toute dépense ou service tiers, tout écart avec un pilier de la section 1, toute opération irréversible (publication store, réécriture d'historique, suppression de données). Une demande en attente ne bloque que les lots qui en dépendent : elle est notée dans `docs/status.md`, la valeur par défaut de l'annexe F s'applique, le reste continue.

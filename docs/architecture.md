# Architecture d'Unbot

Vue d'ensemble pour un nouveau contributeur. La référence reste [`spec.md`](spec.md), sections 4 à 6 et annexe D ; les écarts acceptés sont dans [`adr/`](adr/README.md). Ce document décrit ce qui est sur `main`, et signale ce qui n'y est pas encore.

## Principe

Toute la règle du jeu vit dans `Game.Core`, qui ne connaît ni Unity ni l'AR. Les assemblies Unity l'alimentent en géométrie, en pose et en réseau, puis affichent son état. **Les dépendances vont toujours vers `Game.Core`, jamais l'inverse.** Côté serveur, un module Go chargé par Nakama recalcule tout ce qui compte (score, expérience, vraisemblance) avec les mêmes réglages et les mêmes formules.

```
                 balance/*.json  (réglages, lus des deux côtés)
                   │                          │
   client/ (Unity) ▼                          ▼  server/ (Go, Nakama)
 ┌───────────────────────────────┐      ┌───────────────────────────────┐
 │ Game.App   composition        │      │ module      branchement Nakama│
 │  ├─ Game.AR            ──┐    │ RPC  │ profile, cell, encounter,     │
 │  ├─ Game.Net  ──JSON/HTTP┼────┼─────►│ leaderboard, rpc              │
 │  └─ Game.Presentation    │    │      │ spawn, score, progression,    │
 │            tous ▼        │    │      │ threat, pcg (portages de Core)│
 │         Game.Core ◄──────┘    │      └──────────────┬────────────────┘
 │  (simulation 30 Hz, contrats) │                     ▼
 └───────────────────────────────┘          PostgreSQL (server/migrations/)
```

## Client : assemblies

| Assembly | Dossier | Référence | Contenu |
|---|---|---|---|
| `Game.Core` | `core/Runtime/` | rien (`noEngineReferences`) | Simulation à pas fixe de 30 Hz : robots et IA, armes, vie, série et score, directeur d'apparition et objets, pauses de sécurité, contrats |
| `Game.AR` | `client/Assets/Game/AR/` | `Game.Core`, AR Foundation, Input System | Grille d'occupation (`Occupancy/`), niveau d'appareil (`Tiers/`), sol, navigation et requêtes (`World/`), vitesse et lumière (`Tracking/`), rig AR |
| `Game.Net` | `client/Assets/Game/Net/` | `Game.Core`, SDK Nakama | `IBackend` sur les RPC (`Core/RpcBackend.cs`), session et identifiant d'appareil (`Core/Session/`), cellule H3 (`Core/Cells/`), mode hors connexion |
| `Game.Presentation` | `client/Assets/Game/Presentation/` | `Game.Core` | HUD, textes français et anglais, indicateurs directionnels, modèles d'affichage des robots (`Core/`) ; vues UI Toolkit et formes simples |
| `Game.App` | `client/Assets/Game/App/` | toutes les précédentes | Scène `Main`, `AppBootstrap` (point de composition), `Core/AppFlow.cs` (Démarrage, Avertissement, Permissions, Jeu), `Core/GameSession.cs` ; `Editor/ProjectSetup.cs` règle le projet |

`Game.AR`, `Game.Net` et `Game.Presentation` ne se référencent pas entre elles. `core/` est à la fois un paquet Unity local (`dev.unbot.core`, `file:../../core` dans `client/Packages/manifest.json`) et un projet .NET `netstandard2.1` (`core/Game.Core.csproj`) : les mêmes sources servent aux deux.

### Ce qui se teste sans Unity

| Code | Tests | Commande |
|---|---|---|
| `Game.Core` | xUnit, `core/Tests~/` (le `~` cache le dossier à Unity) | `tools/check.sh core` |
| Cœur pur de `Game.AR` (tout sauf la racine de `AR/`) | NUnit, `client/Assets/Game/AR/Tests/EditMode/`, compilés par `tools/ar-pure-tests/` | `tools/check.sh ar` |
| `Game.Net/Core/` | Idem, `tools/net-pure-tests/` | `tools/check.sh net` |
| `Game.Presentation/Core/` | Idem, `tools/presentation-pure-tests/` | `tools/check.sh presentation` |
| `Game.App/Core/` | Idem, `tools/app-pure-tests/` | `tools/check.sh app` |

Le reste (adaptateurs AR Foundation, vues, `AppBootstrap`, transport Nakama) n'a **jamais été compilé** : il attend une licence Unity en CI ou une première ouverture dans l'éditeur (`client/README.md`).

## Serveur

Un module Go (`server/main.go`, `server/internal/`) chargé par Nakama 3.42.0, avec PostgreSQL. `server/docker-compose.yml` lance l'ensemble en local avec Prometheus et Grafana.

| Paquet | Rôle |
|---|---|
| `module` | Seule couche qui connaît Nakama : enregistre les RPC, protège le stockage du profil, efface les données à la suppression d'un compte, lance les tâches périodiques |
| `rpc` | Enveloppe commune : `api_version`, codes d'erreur de `docs/rpc.md` |
| `profile`, `cell`, `encounter`, `leaderboard` | Un service par famille de RPC ; `encounter` règle les rencontres en une transaction SQL (ADR 0005), exporte et efface les données d'un joueur |
| `spawn`, `score`, `progression`, `threat`, `pcg` | Portages en Go des règles de `Game.Core` : composition d'un groupe, score de série, niveaux, menace, générateur pseudo-aléatoire |
| `balance` | Chargement de `balance/` (dossier donné par `UNBOT_BALANCE_DIR`) |
| `itest` | Harnais des tests d'intégration contre Nakama et PostgreSQL en conteneur |

Tables du jeu : `server/migrations/` (`encounters`, `cell_state`, `plausibility_flags`, `player_state`, `derived_pending`). Le profil et les classements Nakama sont des projections recalculées depuis ces tables.

## Où sont les contrats

Ils ne changent que par une ADR (`CLAUDE.md`, « Contrats ») :

- `core/Runtime/Contracts/` : `IWorldGeometry`, `IPlayerPose` (`Geometry.cs`), `IClock`, `IRandom`, `IColocalizationProvider` (`Services.cs`), `IBackend` (`Backend.cs`), `IMatchTransport` (`Match.cs`) ;
- `proto/match.proto` : messages de match ;
- `balance/schema/` : schémas des réglages ;
- `docs/rpc.md` : RPC et erreurs ;
- `server/migrations/` déjà fusionnées.

## Flux d'une rencontre solo

1. **Démarrage** (`AppFlow`) : avertissement de sécurité si la version acceptée diffère de celle de l'appli, explication puis demande de la caméra. Rien d'AR ni de réseau ne démarre avant ce consentement (`AppRuntime`).
2. **Monde et backend** : `AppBootstrap` crée le rig AR, puis le backend : `RpcBackend` si un `NakamaConfig` est fourni, sinon le backend de test de M2. `GameSession` assemble la simulation.
3. **Cellule** : si une cellule H3 est connue, `rpc_enter_cell` donne la menace de la période. Aujourd'hui la cellule est toujours vide (localisation pas encore lue) : l'appel est sauté et le serveur applique la menace par défaut.
4. **Demande** : `rpc_request_encounter` avec la surface jouable et le niveau d'appareil. Le serveur limite le nombre de demandes, redélivre la rencontre en cours s'il y en a une, sinon compose un groupe et rend graine, robots et objets.
5. **Combat** : la simulation tourne sur le téléphone à 30 Hz, avec la géométrie mesurée par `Game.AR` (`IWorldGeometry`, `IPlayerPose`).
6. **Fin du groupe** : `rpc_complete_encounter` envoie le résumé. Le serveur vérifie la vraisemblance, recalcule score et expérience, puis met à jour classements et profil. Le client attend la réponse avant de demander le groupe suivant ; sans réseau, le résumé attend en mémoire.
7. **Hors connexion** : sans serveur, `Game.Core` génère ses groupes localement, sans score ni progression.

Tâches serveur périodiques (`server/internal/module/module.go`) : expiration des rencontres abandonnées et effacement des cellules après 24 h (toutes les 10 min), purge de `cell_state` après 7 jours (une fois par jour), rattrapage des projections, nettoyage des joueurs sans compte.

## Flux d'un match d'escouade

**Pas encore sur `main`** : match autoritaire (#20), transport (#21) et colocalisation (#22) sont en cours (`docs/status.md`). Ce qui suit résume la spec (section 5, annexe D) :

1. L'hôte appelle `rpc_create_squad`, reçoit un identifiant de match et un jeton d'entrée valable 2 minutes, et les affiche en code QR.
2. Chaque joueur lit le code, appelle `rpc_join_squad` puis rejoint le match par le socket Nakama. La pose du code QR dans son repère donne la transformation vers le repère de l'hôte.
3. Le match Nakama (15 Hz) tient la vie, les kills, le score et le butin. Le téléphone de l'hôte déplace les robots dans sa grille ; chaque téléphone décide si un tir qui le vise est bloqué par son décor. Messages : `proto/match.proto`.
4. Si l'hôte part, le serveur désigne le membre le plus ancien, qui reprend depuis le dernier instantané.

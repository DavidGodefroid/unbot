# ADR 0014 — Escouade côté client : unité du lacet, menace de l'hôte, reprise des robots

- Statut : acceptée
- Date : 2026-12-03
- Décidée par : l'orchestrateur
- Modifie : `proto/match.proto` (commentaire de `RobotPose.yaw`, ajout de `WaveState.threat_level`), `core/Runtime/Contracts/Match.cs`

## Contexte

Le banc de quatre clients simulés (issue #23, PR #471 à #478) fait jouer des clients hors Unity sur le transport et le serveur réels. Il a montré :

1. Le contrat C# dit que `RobotPose.yaw` est en radians ; le serveur le lit et l'écrit en degrés. À chaque migration d'hôte, la reprise des robots tournait donc de façon aberrante (jusqu'à 3,1 rad d'écart).
2. L'hôte simule les robots, et leurs jetons d'attaque dépendent du niveau de menace (annexe B). Le serveur tire la composition avec ce niveau, mais ne le transmet pas : l'hôte ne le connaît pas.
3. `RobotSystem` de `Game.Core` ne sait pas reprendre un robot à partir d'un instantané : après une migration, chaque robot rejoue son arrivée et perd son état, sa visée et sa cible.
4. Rien dans `Game.App` ne fait encore simuler les robots par l'hôte, ne les affiche chez les autres, ni ne reprend la simulation après une migration ; le banc l'a écrit en code de test.

## Décision

1. **Lacet.** `RobotPose.yaw` est en radians, autour de Y, comme le dit le contrat C#. Le serveur se corrige ; les formes compactes restent en centièmes de degré (ADR 0010).
2. **Menace.** `WaveState` reçoit `uint32 threat_level = 7` : le niveau, de 1 à 5, avec lequel le serveur a tiré la composition du groupe. L'hôte s'en sert pour régler les jetons d'attaque.
3. **Reprise des robots.** `Game.Core` reçoit une reprise d'un robot depuis une pose d'instantané (position, lacet, état, cible, progression de visée), sans rejouer l'arrivée. C'est un ajout public à `Game.Core`, pas un changement de contrat.
4. **Simulation de l'hôte.** La partie pure de la simulation d'escouade (robots pilotés par l'état du match, cibles par siège, reprise après migration) va dans `core/Runtime/Simulation/` ; le branchement sur le transport, l'affichage chez les non-hôtes et l'écran Escouade vont dans `Game.App` et `Game.Presentation`. Le banc de #23 en est la référence de comportement.

## Conséquences

- Le serveur (#20) corrige l'unité du lacet et remplit `threat_level`.
- `Game.Net` expose le drapeau « connecté » de `SquadRoster` et garde `InCover` dans la conversion de repère.
- Un lot d'intégration de l'escouade (core, app, présentation) suit, avec l'écran Escouade et le lien profond de l'ADR 0011.

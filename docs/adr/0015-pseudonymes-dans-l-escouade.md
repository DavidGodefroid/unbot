# ADR 0015 — Pseudonymes dans l'escouade, code d'entrée après une arrivée, QR du nouvel hôte

- Statut : acceptée
- Date : 2026-12-03
- Décidée par : l'orchestrateur
- Modifie : `proto/match.proto` (ajout à `SeatAssignment`), `core/Runtime/Contracts/Match.cs`, ADR 0011 points 2 et 6

## Contexte

L'écran Escouade (issue #22, PR #505 à #517) ne connaît que les identifiants des joueurs : il affiche « Joueur 2 ». L'annexe C prévoit une liste des membres. L'API standard de Nakama qui rendrait les pseudonymes est fermée (ADR 0013). Par ailleurs, le jeton d'entrée étant à usage unique (ADR 0011), l'entrant ne peut pas régénérer le code que l'hôte affiche après son arrivée, et un nouvel hôte après une migration n'affiche aucun code.

## Décision

1. `SeatAssignment` reçoit `string display_name = 4` : le pseudonyme du compte, tel que le serveur l'a filtré (ADR 0013), vide s'il n'en a pas. Le serveur le remplit dans chaque `SquadRoster`. Aucun autre champ du compte n'est transmis.
2. Après chaque entrée, l'hôte affiche le code de resynchronisation (ADR 0011 point 6), que l'entrant sait régénérer pour s'aligner ; un bouton « Code pour le joueur suivant » ramène le code d'entrée avec un nouveau jeton.
3. Après une migration, le nouvel hôte peut afficher les codes d'entrée et de resynchronisation : il obtient un jeton par `rpc_create_squad` (ADR 0008 point 8) et la pose de son écran sert de référence. Le repère d'escouade ne change pas : c'est celui que tous les membres partagent déjà.

## Conséquences

- Le serveur (#20) remplit `display_name` ; le client l'affiche dans la liste des membres.
- Un pseudonyme est visible des membres de l'escouade : `docs/privacy.md` le dit.

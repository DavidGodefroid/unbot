# ADR 0009 — Connexion après le consentement, volume de tous les tirs

- Statut : acceptée
- Date : 2026-12-03
- Décidée par : l'orchestrateur
- Modifie : `docs/spec.md` section 4, « États de l'application » (ordre des états 1 et 2) ; précise la section 7 (« le volume des tirs est réduit »)

## Contexte

La section 4 place « Démarrage et connexion » avant « Avertissement de sécurité et permissions ». La boucle de M2 et les écrans de M3 (issue #14) font l'inverse : aucun appel réseau avant que le joueur ait accepté l'avertissement et répondu aux permissions. La relecture de #14 a jugé cette raison fondée, mais rappelé qu'un écart à la spec passe par une ADR, et qu'aucun test ne garantissait l'ordre.

La section 7 dit que « sur haut-parleur, le volume des tirs est réduit par défaut ». Le lot #14 ne réduisait que les tirs du joueur. L'intention de la section 7 est de ne pas inquiéter l'entourage : un tir de robot s'entend autant qu'un tir du joueur.

## Décision

1. **Ordre des états.** 1. Démarrage ; 2. Avertissement de sécurité et permissions ; 3. Connexion (ou hors connexion) ; 4. Scan ; 5. Combat ; 6. À terre ou Récupération. Aucun appel réseau, y compris l'authentification par appareil, n'a lieu avant la fin de l'état 2. Un test compte les appels du backend et vérifie qu'il n'y en a aucun avant le consentement.
2. **Réglages hors session.** Réglages, Compte (lier, exporter, supprimer) et Confidentialité restent accessibles depuis le Démarrage et depuis l'écran « caméra refusée », sans session de jeu. La suppression et l'export demandent une connexion, établie à ce moment-là seulement, après consentement à l'avertissement.
3. **Volume.** Sur haut-parleur, la réduction par défaut s'applique à tous les tirs, du joueur comme des robots. Volume plein avec des écouteurs.

## Conséquences

- La section 4 de la spec sera mise à jour par l'orchestrateur avec cet ordre.
- Le lot #14 ajoute le test du point 1, l'accès du point 2 et la réduction du point 3.
- La caméra et la session AR peuvent tourner derrière l'écran de connexion ; aucune image n'est enregistrée ni transmise.

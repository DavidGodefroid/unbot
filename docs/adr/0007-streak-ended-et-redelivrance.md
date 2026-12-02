# ADR 0007 — `streak_ended` s'applique aussi à une rencontre redélivrée

- Statut : acceptée
- Date : 2026-12-03
- Décidée par : l'orchestrateur
- Modifie : l'ADR 0006, point 1 ; `docs/rpc.md`, champ `streak_ended`

## Contexte

L'ADR 0006 fait déclarer par le client une mort survenue hors connexion, par le champ `streak_ended` de `rpc_request_encounter`. Elle le rendait sans effet quand le serveur redélivre une rencontre en cours. Une relecture a montré, par simulation et contre le vrai serveur, deux cas où un client non modifié gonfle quand même la série et le meilleur score enregistrés :

1. **Réponse perdue.** Le serveur ouvre une rencontre X, la réponse se perd, le client joue un groupe local et y meurt. Au retour, sa demande porte `streak_ended`, le serveur redélivre X sans appliquer le champ, et le client, qui ne connaissait pas X, croit la déclaration acquise. X est créditée dans l'ancienne série, qui continue. Observé dans 120 parties simulées sur 120.
2. **Réponse tardive.** La réponse arrive après le délai de garde du client, qui a joué en local et est mort entre-temps. Jouer X crédite l'ancienne série, que le serveur clôt ensuite en meilleur score. Observé dans 120 parties sur 120.

## Décision

1. **Côté serveur**, `streak_ended: true` termine la série dans la transaction de la demande, qu'une rencontre en cours soit redélivrée ou qu'une nouvelle soit créée. Une rencontre redélivrée garde ses champs (identifiant, graine, composition, vague) mais est créditée dans la nouvelle série.
2. **Côté client**, la déclaration est acquise dès qu'une demande qui portait le champ reçoit une rencontre, nouvelle ou redélivrée. Le client ne se fie plus à la mémoire des identifiants.
3. **Côté client**, une rencontre reçue en réponse à une demande envoyée AVANT une mort non déclarée n'est pas jouée : le client redemande en portant le champ, et le serveur redélivre la même rencontre après avoir terminé la série.
4. Après l'acquittement, le client cesse de n'accepter que des corrections de série à la baisse.

## Conséquences

- Les deux cas ci-dessus ne gonflent plus la série ni le meilleur score.
- La limite assumée de l'ADR 0005 reste : un client modifié peut ne pas déclarer sa mort.

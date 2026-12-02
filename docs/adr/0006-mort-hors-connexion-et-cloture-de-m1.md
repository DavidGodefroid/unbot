# ADR 0006 — Mort hors connexion, et règles fixées à la clôture de M1

- Statut : acceptée
- Date : 2026-12-02
- Décidée par : l'orchestrateur

## Contexte

Hors connexion, le jeu continue avec des groupes générés sur le téléphone, sans score ni progression (section 5). Une mort dans un de ces groupes n'atteint jamais le serveur : aucun résumé n'est envoyé. Au retour en ligne, le client réconciliait sa série avec celle du serveur, restée ouverte, et le joueur retrouvait son score de série et son multiplicateur d'avant sa mort. Constaté par simulation : 185 points de série affichés et enregistrés pour 10 points marqués depuis la mort. La section 2 dit pourtant : « Mort en solo : la série retombe à zéro ».

## Décision

1. **Ajout au contrat.** `rpc_request_encounter` accepte `streak_ended` (booléen, facultatif). Le client l'envoie à vrai quand le joueur est mort depuis sa dernière rencontre réglée par le serveur sans que celui-ci l'ait appris. Le serveur termine alors la série avant de délivrer la rencontre. Côté C#, `EncounterRequest.StreakEnded`.
2. **Côté client**, après une mort dans un groupe local, la série locale repart de zéro et ne reprend jamais la part de série serveur antérieure à cette mort ; le drapeau reste levé jusqu'à ce qu'une demande aboutie l'ait transmis.
3. Comme `died`, ce champ est déclaratif : un client modifié peut ne pas l'envoyer. C'est la limite déjà assumée par l'ADR 0005 ; la correction vise le client non modifié, qui ne doit pas tricher par accident.

## Règles fixées à la clôture de M1, là où la spec est muette

- **Score affiché et score enregistré.** Hors connexion, le score de série et le multiplicateur sont calculés et affichés pour la partie en cours, mais rien n'est enregistré : meilleur score, expérience et niveau ne bougent pas.
- **Résumé toujours remis.** Le résumé d'une rencontre délivrée par le serveur est toujours remis au backend, même si la connexion est tombée entre-temps ; `Game.Net` le garde et le rejoue. La prédiction locale reste « non confirmée » jusqu'à la récompense suivante.
- **Serveur muet.** Un appel au backend sans réponse après 10 s de jeu est traité comme une indisponibilité : le groupe est généré localement. Aucune exception du backend ne sort de la boucle.
- **Espace insuffisant.** Quand aucun robot d'un groupe ne trouve de point d'apparition, la rencontre délivrée est gardée et le placement retenté toutes les 2 s, avec un message unique « espace insuffisant, déplacez-vous ». Le client ne redemande pas de rencontre au serveur.
- **Couverture.** Un point de couverture n'est retenu que si un pas de côté praticable y donne une ligne de tir (complète la règle 5 de l'ADR 0003). Si le contournement ne trouve aucun point, le robot gagne la case la plus proche d'où sa cible est visible. Aucun robot vivant ne reste plus de 12 s sans ligne de tir et sans bouger.
- **Robot volant.** Sa position est le centre de son corps ; son canon et son point faible y sont.

## Limite de demandes par heure : décision laissée à l'humain

La section 6 limite à 30 demandes de rencontre par heure et par compte. La section 2 fait arriver un groupe 20 à 40 s après la destruction du précédent. Un joueur simulé honnête fait 52 à 68 demandes par heure dans une rue, 96 à 105 dans un salon, 107 à 114 dans un couloir (deux mesures indépendantes). Avec la limite à 30, il reçoit `RATE_LIMITED` après 16 à 27 minutes et joue ensuite sans score. La valeur (`max_requests_per_hour` dans `balance/progression.json`) reste celle de la spec tant que l'humain ne l'a pas changée.

## Conséquences

- `Game.Net` sérialise `streak_ended` ; le serveur l'applique dans la transaction de la demande ; la boucle de simulation le lève et le baisse.
- Les réponses du backend sont validées avant usage : une rencontre mal formée est traitée comme une erreur, et les récompenses sont appliquées dans l'ordre de leurs rencontres.

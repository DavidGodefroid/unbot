# ADR 0012 — Datation des échantillons de colocalisation dans l'horloge du match

- Statut : acceptée
- Date : 2026-12-03
- Décidée par : l'orchestrateur
- Modifie : `proto/match.proto` (ajout à `ColocSample`), ADR 0011 point 4

## Contexte

L'ADR 0011 apparie une observation du nouveau joueur à un échantillon de l'hôte daté à moins de 150 ms. `ColocSample.server_time_ms` est rempli par le serveur au pas qui relaie le message. La relecture du transport (pile #362 à #398) a montré que cette date porte toujours dans le même sens la latence de l'hôte vers le serveur, l'attente du pas (0 à 67 ms) et le délai de capture de l'hôte, et que le nouveau joueur la convertit avec la latence minimale du serveur vers lui : en 4G, l'écart atteint 80 à 220 ms.

## Décision

1. `ColocSample` reçoit `double match_time_s = 7` : l'instant de la capture, exprimé dans l'horloge du match (pas du match autoritaire divisé par 15, ADR 0010 point 7), estimé par l'émetteur lui-même.
2. Chaque client estime l'horloge du match à partir des `ServerFrame` reçues (`tick` à 15 Hz), avec le même filtre du minimum que pour l'horloge des émetteurs. L'hôte date chaque échantillon à l'instant de la capture de l'image AR, pas à l'envoi. Le nouveau joueur date ses observations de la même façon. Les latences minimales du serveur vers chacun se compensent en grande partie.
3. Le serveur recopie `match_time_s` sans le modifier. `server_time_ms` reste au contrat ; le serveur continue de le remplir, avec l'heure de réception du message (`GetReceiveTime`) plutôt que l'heure du pas, et il ne sert plus à l'appariement.
4. L'appariement de l'ADR 0011 point 4 se fait sur `match_time_s`, à 150 ms près.

## Conséquences

- Le transport client (#21) expose l'horloge du match ; la colocalisation (#22) date ses observations et ses échantillons avec elle.
- Le serveur (#20) recopie `match_time_s` et date `server_time_ms` à la réception.
- L'erreur résiduelle est l'écart entre les latences minimales du serveur vers l'hôte et vers le nouveau joueur, plus la gigue du filtre : à mesurer au test sur deux téléphones.

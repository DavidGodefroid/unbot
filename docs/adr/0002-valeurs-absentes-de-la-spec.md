# ADR 0002 — Valeurs que la spec ne chiffre pas, ajoutées à `balance/`

- Statut : acceptée
- Date : 2026-12-01
- Décidée par : l'orchestrateur

## Contexte

Les lots M1 ont rencontré trois valeurs dont la simulation a besoin et que ni la spec ni `balance/` ne donnent. Les agents les ont laissées en paramètre plutôt que de les écrire en dur. Un contrat n'accepte que des ajouts : ce sont trois ajouts.

## Décision

| Fichier | Clé | Valeur par défaut | Raison |
|---|---|---|---|
| `player.json` | `revive.health` | 50 | Vie rendue au joueur relevé. 50 est le plafond de la régénération : un joueur relevé repart au niveau qu'il aurait atteint à couvert |
| `pickups.json` | `placement.retry_s` | 1,0 | Quand aucun point n'est valide pour poser un objet, la recherche est relancée après ce délai et non à chaque pas de 30 Hz |
| `weapons.json` | `max_shot_distance_m` | 200 | Portée du rayon de tir. Au-delà de 160 m, même le fusil de précision est à 50 % de ses dégâts ; la grille d'occupation ne couvre de toute façon que 15 m |

Ces valeurs sont des réglages : l'humain peut les changer dans `balance/` sans nouvelle ADR.

## Autres règles fixées pendant M1 là où la spec est muette

Elles sont documentées avec le code et reprises par le serveur :

- Série, score, expérience, régénération, relève, pause : `core/Runtime/Player/README.md`.
- Budget d'apparition calculé en arithmétique décimale exacte, puis arrondi à l'entier inférieur. Un calcul en virgule flottante donne 62 au lieu de 63 dans deux cas.
- En escouade, le niveau de l'hôte sert au budget et aux types de robots autorisés.
- Un point d'apparition est relié à la zone du joueur, à 12 m au plus (portée d'engagement), et « hors de vue » veut dire que ni le canon ni le sommet du corps du robot n'ont de ligne dégagée vers un joueur.
- Une trousse ou une caisse de munitions n'est ramassée que par un joueur à qui elle sert.

## Points laissés ouverts

- En extérieur, les objets apparaissent à 15–50 m du joueur (section 2), alors que la grille d'occupation couvre 15 m (section 4). Le lot « sol et navigation » (#11) devra dire comment un point de sol est validé au-delà de la grille ; d'ici là, la distance retombe vers 15 m.
- Dans une petite pièce, les règles de placement laissent peu de places : le salon de test (21,5 m²) reçoit 2 robots sur un groupe prévu de 4 à 6. À juger au test sur appareil de M2.

## Conséquences

- `core/Runtime/Balance` expose `PlayerConfig.ReviveHealth`, `PickupsConfig.PlacementRetrySeconds`, `WeaponsConfig.MaxShotDistanceMeters`.
- Le raccord dans la boucle de simulation (issue #9) les passe aux composants qui les attendaient en paramètre.

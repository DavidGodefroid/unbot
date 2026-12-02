# ADR 0003 — Interprétations de l'annexe B et de l'annexe E

- Statut : acceptée
- Date : 2026-12-01
- Décidée par : l'orchestrateur

## Contexte

Les lots « machine à états des robots » (#7) et « grille d'occupation » (#10) ont rencontré des passages de la spec qui se contredisent ou ne tranchent pas. Les relectures indépendantes ont testé chaque lecture par simulation. Cette ADR fixe celles qui sont retenues ; aucune ne change un contrat.

## IA des robots (annexe A, annexe B, section 11)

1. **Interruption.** L'annexe A dit « interrompu 0,5 s et recommence sa visée », l'annexe B « rend son jeton et passe en Repositionnement ». L'annexe B, plus détaillée, prime : le robot rend son jeton, reste immobile 0,5 s, prend un nouveau poste, puis vise de nouveau depuis zéro quand il retrouve un jeton.
2. **Distance minimale de combat.** Elle sert à choisir les postes et les couvertures. Elle n'interdit pas le tir et un robot au sol ne recule pas : un joueur qui colle un Soldat ne le désarme pas.
3. **But du déplacement.** Un robot au sol marche vers la case marchable la plus proche d'où sa cible est à distance de combat, pas vers la case du joueur. « Sans chemin possible » ne s'applique que si aucune de ces cases n'est atteignable. Sans cette règle, se pencher au-dessus d'un capot ou d'une table figeait les robots.
4. **Engagement à 12 m.** La distance est vérifiée à chaque entrée en Visée, à chaque pas de Visée et pendant une rafale ; si la cible sort de portée, la visée est abandonnée comme une ligne coupée.
5. **Couverture.** Un point de couverture n'est retenu que s'il est à 2 m au moins du dernier poste de tir et si la cible y reste à distance de combat après le pas de côté de 0,6 m. Le pas de côté ne traverse jamais une case non marchable.
6. **Éclaireur.** Il contourne les obstacles en vol : changement de hauteur dans son intervalle, chemin calculé dans sa tranche de vol, et contournement par le côté le plus court après 6 s sans ligne, comme les robots au sol. Sa pause entre deux tirs se passe en orbite.
7. **Tireur d'élite.** Il rejoint la plus grande distance atteignable (une case en deçà de 12 m) avant son premier tir.
8. **Sans joueur debout,** les robots s'arrêtent et rendent leur jeton.
9. **Jetons.** Attribués au robot qui attend depuis le plus longtemps, puis au plus petit identifiant.

Les cadences de calcul (`RobotSystemOptions` : intervalle de replanification, nombre de recherches A* par pas, nombre de candidats) sont des réglages techniques, hors de `balance/`.

## Grille d'occupation (annexe E, étapes 5 et 6)

10. **Comptage à la lettre.** +1 par mesure retenue sur le voxel touché, −1 par rayon sur chaque voxel traversé. Les incréments et décréments d'une image sont cumulés par voxel puis appliqués ensemble, bornés à [0, 8], pour que le résultat ne dépende pas de l'ordre des échantillons. Une première version limitait un voxel à ±1 par image : un passant qui approche ne coupait alors la ligne que 2 images sur 46 à 15 Hz, contre 46 sur 47 avec le comptage à la lettre.
11. **Limite connue.** Un mur vu sous une incidence de 65° à 75° n'est plein qu'à 40 % : les rayons qui vont plus loin le long du mur vident ses voxels. Un mur déjà construit de face reste plein. À juger au test sur appareil de M2.
12. **Images de profondeur dédoublonnées** par l'horodatage de l'image de profondeur, l'événement d'occlusion d'AR Foundation 6.3.5 n'en portant pas.
13. **Hors du thread principal** par une tâche .NET pour l'instant. La spec demande un job Burst : il est reporté au lot de performance de M3, le budget de 4 ms n'étant pas tenu avec marge sur poste de travail (médiane 4 ms dans le pire cas mesuré).

## Conséquences

- Le serveur de match (M5) reprendra les règles 1 à 9 telles quelles pour les contrôles qu'il fait.
- Les points 11 et 13 sont des risques ouverts, suivis dans `docs/status.md`.

## Amendement du 2026-12-03 : job Burst reporté après la mesure sur appareil

Le lot de performance de M3 (#16) a mesuré hors Unity, sur poste de travail, l'intégration d'une image de profondeur aux niveaux A et B : 1,6 à 2,2 ms en médiane. Avec un facteur estimé de 2 à 6 vers un téléphone milieu de gamme, le budget de 4 ms par image peut être tenu ou dépassé. Un job Burst ne se compile ni ne se mesure ici (pas d'éditeur ni de licence Unity en CI) : l'écrire maintenant serait réécrire à l'aveugle la règle `SurfaceAware` de l'ADR 0004.

Décision :

1. La tâche .NET hors du thread principal reste en place.
2. Un repli est prêt : intégrer une image de profondeur sur deux, réglage technique de `OccupancySettings`, désactivé par défaut.
3. Règle de décision, appliquée au test sur appareil de M3 (`docs/device-tests/M3.md`) : si le marqueur `Unbot.AR.Integrate` dépasse 4 ms en médiane sur l'appareil de niveau B de référence, on active le repli et on ouvre un lot `ar-client` « job Burst », qui commence par un prototype jetable mesuré sur appareil.

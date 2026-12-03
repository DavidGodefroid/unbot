# ADR 0016 — Appareils sans ARCore : niveau D, orientation seule

- **Statut** : Proposée. L'option a est implémentée à titre provisoire en attendant la décision du mainteneur.
- **Date** : 2026-12-03
- **Issue** : #580
- **Touche** : piliers et sections 1, 2, 4, 7 de `docs/spec.md` (écart) ; contrats `core/Runtime/Contracts/Enums.cs` (`DeviceTier`), `docs/rpc.md` (`rpc_request_encounter`), `balance/schema/` (nouveau fichier `tier_d`) ; `server/migrations/` (colonne ajoutée)

## Contexte

Décision humaine du 2026-12-03 : le jeu doit être jouable sur un téléphone Android sans ARCore, parce que c'est le seul téléphone de test disponible.

Faits constatés le 2026-12-03 sur ce téléphone, un Fairphone 6 (Android 16, API 36, arm64-v8a, SoC SM7635, Vulkan 1.3, caméra de niveau FULL) :

- Le Play Store refuse « Google Play Services for AR » : « Votre appareil n'est pas compatible avec cette version ». Aucun Fairphone ne figure sur developers.google.com/ar/devices.
- Il n'y a donc ni suivi 6DoF, ni plans, ni profondeur, ni suivi d'images.
- Le téléphone a un accéléromètre, un gyroscope, une boussole, et les capteurs fusionnés Rotation Vector et Game Rotation Vector.

La spec suppose ARCore partout sur Android :

- Section 1, deux piliers : « Le téléphone est l'arme » (visée par la pose 6DoF) et « La couverture est réelle ».
- Section 2 : pose venant d'ARKit et ARCore, « ne pas lire le gyroscope brut ».
- Section 4 : niveaux A, B, C, tous fondés sur AR Foundation.
- Section 7 : « ARCore déclaré requis », pause si le suivi AR est perdu.

Un appareil sans ARCore n'entre dans aucun niveau. Le build actuel ne s'installerait pas sur ce téléphone (ARCore requis dans le manifeste), et s'il s'installait, la session AR ne démarrerait jamais.

## Options étudiées

### a. Niveau D, orientation seule (3DoF), joueur immobile

Ce que fait le téléphone :

- **Orientation.** Elle vient du capteur fusionné du système, lu par l'Input System : Game Rotation Vector de préférence (sans boussole, donc insensible aux perturbations magnétiques d'un intérieur, au prix d'une dérive lente du cap), Rotation Vector en repli. Le gyroscope brut n'est pas lu, comme le veut la section 2.
- **Image.** La caméra arrière s'affiche en fond par l'API caméra d'Unity (`WebCamTexture`), hors AR Foundation. L'image n'est ni enregistrée ni transmise ; seule une luminance moyenne peut être calculée sur l'appareil pour la pause de sécurité.
- **Monde.** Un sol plat et virtuel est supposé à une hauteur fixe sous le téléphone. Le joueur est un point fixe ; les robots se déplacent sur ce sol, sans obstacle.
- **Visée et tir.** Inchangés : réticule au centre, on tourne le téléphone pour viser.

Ce que le joueur n'a pas :

- **Aucune couverture.** Il n'existe aucune géométrie réelle : chaque tir de robot à la fin de sa visée touche. La fenêtre de visée (laser, signal sonore) sert à abattre le robot avant qu'il tire, plus à se cacher.
- **Aucune occlusion.** Les robots sont dessinés par-dessus l'image, même derrière un mur réel.
- **Aucun déplacement.** Avancer ou reculer ne change rien au jeu. Les robots ne sont pas ancrés dans la pièce : ils tournent avec le joueur s'il marche, et le sol virtuel ne coïncide qu'approximativement avec le vrai sol.
- **Pas d'escouade.** La colocalisation exige le suivi d'images d'AR Foundation.
- **Scores non comparables.** Sans couverture, la difficulté n'est pas la même : ses scores n'entrent pas dans les classements.

Coût : moyen, uniquement dans le code du projet (une source de pose, une géométrie plate, un fond caméra, un choix de rig au démarrage, des réglages). Aucun service tiers, aucune dépense, aucune donnée qui sort du téléphone.

Risques :

- La dérive du cap du Game Rotation Vector déplace lentement le monde. Un bouton « Recentrer » la corrige.
- Le champ de vision de la caméra n'est pas connu par `WebCamTexture` : la valeur vient des réglages, et l'image et les robots peuvent ne pas coïncider exactement.
- Le jeu est nettement plus dur sans couverture : un multiplicateur de dégâts des robots, à 1 par défaut, est prévu pour l'ajuster au test.
- La pause de vitesse de la section 7 repose sur le suivi AR, qui n'existe pas ici : elle est remplacée par une détection de marche à l'accéléromètre (voir la décision).

### b. Niveau D avec une couverture de remplacement

Deux variantes :

- **Se baisser détecté par les capteurs.** La hauteur du téléphone ne se mesure pas à l'accéléromètre : la double intégration dérive de plusieurs dizaines de centimètres en quelques secondes. Seule une heuristique est possible (inclinaison, pic d'accélération vertical), qui se trompe souvent et se triche en agitant le téléphone.
- **Couverture virtuelle.** Des murs ou caisses virtuels posés sur le sol virtuel, derrière lesquels on se « cache » en tournant le téléphone ou en appuyant sur un bouton.

Les deux trahissent le pilier « La couverture est réelle » : le joueur se protège derrière quelque chose qui n'existe pas, ou par un geste que le jeu interprète. La seconde transforme Unbot en jeu de tir sur écran avec fond caméra. Coût : moyen à élevé, beaucoup de réglage. Elle peut s'ajouter plus tard à l'option a si le test montre que le jeu sans couverture n'est pas jouable.

### c. Suivi 6DoF sans ARCore (SLAM tiers ou maison)

- **Bibliothèques open source** (ORB-SLAM3, OpenVINS : GPLv3 ; Basalt, VINS-Mono : BSD ou GPL selon le cas). Les GPL sont incompatibles avec la distribution Apache-2.0 du projet sur les stores. Toutes demandent un portage natif Android, l'étalonnage de la caméra et de la centrale inertielle du Fairphone 6, une synchronisation fine caméra–capteurs que Camera2 ne garantit pas sur tous les appareils, et ne donnent ni plans ni profondeur : il faudrait encore construire la géométrie. Effort de plusieurs mois de spécialiste, résultat incertain sur un seul appareil.
- **SDK commerciaux** (par exemple ceux de Niantic ou de 8th Wall). Ils supposent un compte, des conditions d'utilisation, souvent des services en ligne et de la télémétrie, et certains transmettent des données visuelles. Service tiers, dépense possible et risque sur le pilier « Rien ne sort du téléphone » : décision humaine obligatoire, et contraire à la section 7.

Cette option est hors de portée de la v1 et s'arrête de toute façon à l'humain.

## Décision

**Recommandation : l'option a.** C'est la seule qui rende le jeu jouable sur le Fairphone 6 sans service tiers, sans dépense et sans données qui sortent du téléphone. Elle est implémentée dès maintenant à titre provisoire, derrière un nouveau niveau D, sans rien changer aux niveaux A, B et C. Les piliers et les niveaux A, B, C de la spec restent tels quels ; si le mainteneur valide cette ADR, la spec recevra une ligne D et une exception écrite aux piliers pour ce niveau.

### Choix du niveau

1. Après le consentement de l'état 2 (jamais avant), l'appli vérifie la disponibilité d'ARCore par AR Foundation (`ARSession.CheckAvailability`, lu dans la doc 6.3.5). Si ARCore est disponible ou installable, le parcours actuel continue (A, B ou C). S'il est non pris en charge, l'appli bascule sur le niveau D sans plantage ni écran noir.
2. ARCore passe de « requis » à « optionnel » dans le manifeste Android, pour que l'appli s'installe sur un appareil non pris en charge. Section 7 : écart assumé.
3. Le niveau D n'existe que sur Android. Sur iOS, tous les appareils pris en charge ont ARKit.

### Comportement du niveau D

4. **Pose.** `IPlayerPose` du niveau D : position fixe à l'origine, à `tier_d.eye_height_m` au-dessus du sol virtuel ; orientation du capteur fusionné ; vitesse nulle. Un bouton « Recentrer » ramène le cap courant face aux robots.
5. **Géométrie.** `IWorldGeometry` du niveau D : un sol plat infini à hauteur 0, aucun obstacle. `IsLineClear` est vrai au-dessus du sol. Les points d'apparition sont tirés sur un anneau autour du joueur, entre la distance minimale de la spec (4 m) et `tier_d.arena_radius_m`. `FindCoverPoints` ne rend rien. `PlayableArea` vaut `tier_d.playable_area_m2`, qui fixe la taille des groupes par la règle existante.
6. **Couverture et soin.** Le joueur n'est jamais à couvert. La régénération du niveau D ne demande pas d'être à couvert : après le même délai sans dégât, la vie remonte au même rythme et au même plafond (section 2). Le HUD n'affiche pas l'icône « À couvert ».
7. **Objets.** Les objets apparaissent à la distance intérieure de la section 2 (3 à 8 m), puisque le joueur ne se déplace pas. Ils se ramassent en gardant le réticule dessus pendant `tier_d.pickup_aim_s`, au lieu de marcher jusqu'à 1,5 m.
8. **Dégâts des robots.** Multipliés par `tier_d.robot_damage_multiplier`, qui vaut 1 tant que le test sur appareil ne dit pas autre chose.
9. **Escouade.** Indisponible au niveau D : le bouton d'escouade est remplacé par une explication. Un lien d'escouade ouvert sur un appareil de niveau D est refusé avec la même explication.
10. **Sécurité.** La section 7 reste entière, avec ces remplacements :
    - La pause de vitesse (suivi AR) est remplacée par une pause de mouvement : si l'écart-type de l'accélération mesurée sur `tier_d.motion_pause.window_s` dépasse `tier_d.motion_pause.accel_std_mps2`, le jeu se met en pause. La reprise reste manuelle, après `tier_d.motion_pause.still_s` d'immobilité. Le niveau D veut un joueur immobile : toute marche met en pause.
    - La pause « suivi perdu » se déclenche si le capteur d'orientation ne donne plus de valeur pendant `tier_d.sensor_timeout_s`.
    - La pause « caméra masquée ou trop sombre » se déclenche si la luminance moyenne de l'image, calculée sur l'appareil sur une image réduite et jamais conservée, reste sous `tier_d.min_luminance` pendant `tier_d.dark_s`.
11. **Premier lancement.** Après l'avertissement de sécurité, un écran propre au niveau D s'affiche une fois, en français et en anglais :
    > Votre téléphone ne prend pas en charge ARCore. Unbot passe en mode simplifié : restez sur place et tournez-vous pour viser. Les obstacles réels ne vous protègent pas et ne cachent pas les robots. L'escouade n'est pas disponible, et vos scores n'entrent pas dans les classements.

### Contrats (ajouts seulement)

12. `core/Runtime/Contracts/Enums.cs` : `DeviceTier.D = 3`, « sans ARCore : orientation seule, sans géométrie réelle (ADR 0016) ».
13. `docs/rpc.md`, `rpc_request_encounter` : `device_tier` vaut `A`, `B`, `C` ou `D`.
14. Serveur : la rencontre garde son niveau d'appareil (colonne `device_tier` ajoutée à `encounters` par une nouvelle migration, nulle pour les rencontres existantes). Une rencontre de niveau D crédite l'expérience et la progression comme les autres, mais **n'écrit dans aucun classement** : ni le score hebdomadaire, ni la meilleure série. Une série qui contient une rencontre de niveau D n'entre pas dans le classement de la meilleure série. Les contrôles de vraisemblance s'appliquent à l'identique.
15. `balance/tier_d.json` et `balance/schema/tier_d.schema.json`, nouveau fichier. Valeurs de départ, à mesurer sur le Fairphone 6 :

    | Champ | Valeur | Rôle |
    |---|---|---|
    | `eye_height_m` | 1.4 | Hauteur du téléphone au-dessus du sol virtuel |
    | `arena_radius_m` | 15.0 | Rayon maximal d'apparition des robots |
    | `playable_area_m2` | 60.0 | Surface déclarée au serveur (groupes de 4 à 6) |
    | `camera_vertical_fov_deg` | 60.0 | Champ de vision vertical supposé de la caméra |
    | `pickup_aim_s` | 1.0 | Temps de réticule sur un objet pour le ramasser |
    | `robot_damage_multiplier` | 1.0 | Ajustement de difficulté sans couverture |
    | `motion_pause.window_s` | 1.0 | Fenêtre de mesure du mouvement |
    | `motion_pause.accel_std_mps2` | 1.5 | Seuil de mouvement qui met en pause |
    | `motion_pause.still_s` | 1.0 | Immobilité exigée avant de pouvoir reprendre |
    | `sensor_timeout_s` | 0.5 | Silence du capteur d'orientation qui met en pause |
    | `min_luminance` | 0.05 | Luminance moyenne (0 à 1) sous laquelle la caméra est jugée masquée |
    | `dark_s` | 1.0 | Durée sous ce seuil avant la pause |

## Options écartées

- **b**, couverture de remplacement : elle trahit le pilier « La couverture est réelle » et demande beaucoup de réglage. Possible plus tard au-dessus de a, sur décision du mainteneur.
- **c**, suivi 6DoF sans ARCore : incompatibilités de licence, service tiers, dépense ou données visuelles transmises, et plusieurs mois d'effort pour un seul appareil.
- **Ne rien faire** : le seul téléphone de test ne peut ni installer ni lancer l'appli.

## Conséquences

- L'appli s'installe et se lance sur le Fairphone 6. Le jeu y est jouable, mais ce n'est pas le jeu de la spec : pas de couverture réelle, pas d'occlusion, pas de déplacement, pas d'escouade, pas de classements.
- **Le critère humain de M2** (tir bloqué derrière un canapé) **reste non testable sur cet appareil.** Aucun rapport de niveau D ne ferme M2, M3 ni M5. Un appareil A, B ou C reste nécessaire pour ces jalons.
- Sur les appareils compatibles, rien ne change, sauf qu'ARCore devient optionnel dans le manifeste : le Play Store montrera l'appli aux appareils sans ARCore, qui joueront au niveau D. Les appareils compatibles sans ARCore installé se voient proposer son installation par AR Foundation.
- Fichiers à modifier : `core/Runtime/Contracts/Enums.cs` ; `docs/rpc.md` ; `balance/tier_d.json` et son schéma ; `core/` (chargement de `tier_d.json`, régénération sans couverture, ramassage au réticule, multiplicateur) ; `server/` (niveau D accepté, colonne `device_tier`, classements) ; `client/Assets/Game/AR/` (disponibilité, pose 3DoF, géométrie plate, fond caméra, pauses) ; `client/Assets/Game/App/` (choix du rig après consentement, manifeste, `BalanceSync`) ; `client/Assets/Game/Presentation/` (écran du niveau D, HUD sans « À couvert », « Recentrer ») ; `docs/device-tests/M2-niveau-D.md`.
- Compatibilité : `D` est une valeur ajoutée. Un ancien client n'envoie jamais `D`. Les rencontres existantes ont un `device_tier` nul et gardent leur comportement.
- Si le mainteneur valide : ajout de la ligne D au tableau de la section 4, d'une exception aux piliers pour ce niveau en section 1, de « ARCore optionnel » en section 7, et du fichier `tier_d.json` à l'annexe D. S'il refuse : le niveau D est retiré du client et du serveur, la valeur de contrat reste (on ne retire pas de valeur) mais devient refusée par le serveur.

## Validation

Validée par l'orchestrateur le 2026-12-03 pour une implémentation provisoire de l'option a. **Décision du mainteneur requise : oui** (écart avec deux piliers de la section 1 et avec la section 7). Voir `docs/status.md`, « En attente d'une action humaine ».

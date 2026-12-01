# Client Unity

Projet Unity 6000.3.29f1 du jeu : AR Foundation 6.3.5 (ARKit et ARCore), URP, IL2CPP. Les versions sont figées dans [`docs/versions.md`](../docs/versions.md).

> **État : écrit à la main, jamais ouvert dans l'éditeur.** Ce projet a été créé sans éditeur Unity et sans CI Unity. Rien n'a été compilé, importé ni exécuté. La section [Première ouverture](#première-ouverture) liste ce qu'il faut vérifier et commiter avant de s'appuyer dessus.

## Ouvrir le projet

1. Installer Unity `6000.3.29f1` avec les modules **Android Build Support** (SDK, NDK, OpenJDK) et **iOS Build Support**. Xcode 26.0 ou plus pour iOS.
2. Ouvrir le dossier `client/` dans Unity Hub. La première ouverture télécharge les paquets, dont VContainer et UniTask par URL Git (il faut `git` dans le `PATH`).
3. Lancer **Unbot > Appliquer la configuration du projet**, ou en ligne de commande :

   ```sh
   Unity -batchmode -quit -projectPath client -executeMethod Game.App.Editor.ProjectSetup.Apply
   ```

4. Ouvrir `Assets/Game/App/Scenes/Main.unity` et passer en mode Play : XR Simulation fournit une caméra AR simulée.

## Contenu

| Chemin | Rôle |
|---|---|
| `Packages/manifest.json` | Paquets. `dev.unbot.core` pointe sur `../../core` : `Game.Core` est le même code que celui testé par `dotnet test`. |
| `ProjectSettings/` | Seuls les fichiers indispensables sont écrits ; Unity crée les autres avec leurs valeurs par défaut. |
| `Assets/Game/AR/` | `Game.AR` : adaptateurs AR Foundation. `ArRig.Create()` construit la session, l'origine XR (avec `ARPlaneManager` et `ArWorld`) et la caméra (avec `AROcclusionManager`). Grille d'occupation dans `Occupancy/`, niveau d'appareil dans `Tiers/`, sol, navigation et requêtes dans `World/`, vitesse et lumière dans `Tracking/` : voir [Grille d'occupation](#grille-doccupation) et [Monde réel](#monde-réel--sol-navigation-requêtes). |
| `Assets/Game/Net/` | `Game.Net` : client Nakama (vide, le SDK arrive avec le lot `net-client`). |
| `Assets/Game/Presentation/` | `Game.Presentation` : robots, effets, HUD (vide). |
| `Assets/Game/App/` | `Game.App` : scène `Main`, `AppBootstrap`, et `Editor/ProjectSetup.cs`. |
| `Assets/Game/*/Tests/{EditMode,PlayMode}/` | Une assembly de tests par assembly et par mode. |

Dépendances entre assemblies (spec, section 4) : `Game.AR`, `Game.Net` et `Game.Presentation` référencent `Game.Core` et ne se référencent pas entre elles ; `Game.App` référence tout.

### La scène Main

La scène ne contient qu'un objet `App` portant `AppBootstrap`. Les objets AR (`AR Session`, `XR Origin` > `Camera Offset` > `Main Camera`) sont créés par code dans `ArRig.Create()`, qui pose aussi `ArWorld` sur l'origine XR : la grille d'occupation tourne dès que la scène démarre, sans changement dans `Game.App`. Ils suivent la hiérarchie décrite par la documentation d'AR Foundation 6.3.5. Raison : une scène YAML écrite à la main devrait reproduire les champs sérialisés de six composants de paquets sans pouvoir les valider ; le code passe par leur API publique, relue dans les sources au tag. La caméra n'a pas d'`AudioListener` : il viendra avec le son, dans `Game.Presentation`.

### Grille d'occupation

La caméra créée par `ArRig.Create()` porte un `AROcclusionManager` : il demande la profondeur d'environnement, qui sert à l'occlusion au rendu et à la grille d'occupation (spec, section 4 et annexe E). Sur un appareil sans profondeur, il ne fait rien.

| Chemin | Rôle | État |
|---|---|---|
| `Assets/Game/AR/Occupancy/` | `OccupancyGrid` (écriture), `OccupancySnapshot` (lecture : `Raycast`, `IsLineClear`, `IsOccupied`, voxels pleins d'une tranche de hauteur), `DepthFrame` (image de profondeur neutre), `OccupancySettings`, `DepthSourceSettings`, `DepthFrameGate` | C# pur, sans `UnityEngine` ni AR Foundation. Compilé et testé hors Unity, pas encore par Unity. |
| `Assets/Game/AR/Tiers/` | `DeviceTierRules` : niveau A, B ou C d'après les capacités rapportées | Idem. |
| `Assets/Game/AR/DepthFrameSource.cs` | Lit la profondeur brute et sa confiance, les réduit à 80 × 60 | Écrit sans éditeur, non compilé. |
| `Assets/Game/AR/OccupancyGridRunner.cs` | `Tick()` par image : lecture sur le thread principal, intégration dans un `Task`, publication de l'instantané | Écrit sans éditeur, non compilé. Possédé par `ArWorld`, qui appelle `Tick()` à chaque image et `Dispose()` à sa destruction. |
| `Assets/Game/AR/DeviceTierDetector.cs` | Interroge les sous-systèmes pour `DeviceTierRules` | Écrit sans éditeur, non compilé. |

Les tests de `Assets/Game/AR/Tests/EditMode/Occupancy/`, `Tiers/`, `World/` et `Tracking/` n'utilisent que NUnit et `System.Numerics` : ils tournent dans le Test Runner de Unity et sous `dotnet test`, à partir du projet `tools/ar-pure-tests/` qui lie ces fichiers (`tools/check.sh ar`). Tant que ce projet ne liste pas `World/` et `Tracking/`, leurs tests se lancent avec le même projet complété de ces deux dossiers.

La grille est dans le repère de la session AR. Le décalage vers le repère du jeu (y = 0 au sol détecté) et l'implémentation de `IWorldGeometry` sont décrits dans [Monde réel](#monde-réel--sol-navigation-requêtes).

Aucune image couleur n'est lue. La profondeur et sa confiance sont traitées sur l'appareil, dans deux tableaux réutilisés d'une image à l'autre ; rien n'est enregistré ni transmis.

#### Hypothèses à confirmer sur appareil

Aucune n'a été observée. Les valeurs réglables sont dans `DepthSourceSettings`, `WorldSettings` et `PoseSettings`.

- **Format de la profondeur.** ARKit : `DepthFloat32`, en mètres. ARCore : `DepthUint16`, en millimètres. Lu dans les sources des deux plug-ins au tag 6.3.5.
- **Format de la confiance.** `OneComponent8` sur les deux plateformes. ARKit : 0, 1 ou 2. ARCore : de 0 à 255, donnée pour la profondeur brute. La coupure ARCore en trois niveaux (moyenne à partir de 85, haute à partir de 170) n'est fixée par aucune spec.
- **Orientation en portrait.** L'image du capteur doit tourner d'un quart de tour horaire pour être droite à l'écran (la droite de l'image est le bas de l'écran), sur ARKit comme sur ARCore.
- **Ordre des lignes.** La ligne 0 de l'image CPU est le haut de l'image.
- **Image de référence des paramètres intrinsèques.** `ARCameraManager.TryGetIntrinsics` décrit l'image de la caméra ; on suppose que l'image de profondeur couvre le même champ, à une mise à l'échelle près. Sur ARCore, l'image de profondeur peut ne pas avoir le même rapport largeur sur hauteur que l'image caméra : à vérifier en premier.
- **Pose.** La pose associée à une image de profondeur est celle de la caméra au moment de la lecture, pas celle de la prise de vue.
- **Horodatage.** Une image de profondeur n'est intégrée qu'une fois, d'après `XRCpuImage.timestamp`. Si un appareil rendait un horodatage constant, la grille ne recevrait plus rien après la première image.
- **Niveau d'appareil.** ARKit ne rapporte la profondeur d'environnement que sur LiDAR ; ARCore ne connaît la prise en charge qu'une fois la session démarrée, donc le détecteur peut répondre C puis B.
- **Repère.** Le repère de la session est supposé confondu avec le repère du monde Unity : l'origine XR reste à l'identité. La profondeur, les plans et la pose en dépendent.
- **Plans.** Seuls les plans `HorizontalUp` suivis, non absorbés par un autre et munis d'un contour sont gardés ; leur hauteur est celle de leur transformation. À vérifier : que les morceaux d'un même sol soient à 5 cm près les uns des autres, et que le contour ne couvre pas l'emprise des gros meubles.
- **Occlusion du rendu.** `AROcclusionManager` et `ARCameraBackground` sur la caméra, profondeur d'environnement en mode `Fastest`, sans `ARShaderOcclusion` (documentation 6.3.5 : réservé aux casques). À constater : un objet virtuel placé derrière un mur est masqué, sur ARKit comme sur ARCore avec Vulkan.
- **Suivi.** `IsTracking` est vrai quand `ARSession.state` vaut `SessionTracking` ; un suivi limité le rend faux, donc met le jeu en pause. À juger : un suivi limité bref ne doit pas hacher la partie.
- **Lumière.** `averageBrightness` sous 0,12 rend la lumière insuffisante, au-dessus de 0,18 suffisante ; sans estimation, suffisante. Seuils posés sans mesure. ARKit donne des lumens, qu'AR Foundation convertit.
- **Vitesse.** Moyenne sur 0,25 s, remise à zéro après un trou de 0,5 s ou un saut de plus de 15 m/s (relocalisation).
- **Sol sans plan.** Le repli sur les voxels n'a été essayé que sur des scans synthétiques.
- **Temps d'intégration.** Budget de la spec : 4 ms hors du thread principal. Mesuré sur un serveur x86, pas sur téléphone ; le pire cas mesuré (mur à 7,5 m) est déjà autour de 4 ms. La spec prévoit un job Burst : à faire si la mesure sur appareil dépasse le budget.

### Monde réel : sol, navigation, requêtes

`ArWorld` (sur l'origine XR) donne à la simulation `IWorldGeometry` et `IPlayerPose`, dans le repère du jeu : mêmes axes que la session AR, y = 0 au sol détecté. `FloorFrame` est la seule classe qui fait ce décalage ; `ArWorld.Frame` le donne à l'affichage, pour placer dans la scène Unity (repère de la session) ce que la simulation exprime dans le repère du jeu.

| Chemin | Rôle | État |
|---|---|---|
| `Assets/Game/AR/World/` | `FloorEstimate`, `FloorFrame`, `NavigationGrid`, `PlayableZone`, `PointFinder`, `ArWorldGeometry : IWorldGeometry`, `WorldSettings`, `HorizontalPlane` (plan neutre) | C# pur. Compilé et testé hors Unity, pas encore par Unity. |
| `Assets/Game/AR/Tracking/` | `VelocityEstimator` (vitesse moyennée sur 0,25 s), `LightGate` (deux seuils de luminosité), `PoseSettings` | Idem. |
| `Assets/Game/AR/PlaneSource.cs` | `ARPlaneManager` vers des plans neutres : plans horizontaux tournés vers le haut, avec leur contour | Écrit sans éditeur, non compilé. |
| `Assets/Game/AR/ArPlayerPose.cs` | `IPlayerPose` : caméra dans le repère du jeu, vitesse, suivi, lumière | Écrit sans éditeur, non compilé. |
| `Assets/Game/AR/ArWorld.cs` | `MonoBehaviour` racine : pose, publication de la grille, reconstruction de la navigation dans un `Task`, au plus toutes les 0,25 s | Écrit sans éditeur, non compilé. |

Règles appliquées, toutes réglables dans `WorldSettings` :

- **Sol.** Les plans de même hauteur à 5 cm près forment un niveau ; le niveau de plus grande aire situé au moins 30 cm sous la caméra est le sol. Sans plan, la couche de voxels pleins la plus peuplée sous la caméra (à moins de 4 m à l'horizontale, 1 m² au moins) sert de sol, à un demi-voxel près. Le repère ne bouge que si l'estimation change de plus de 2 cm.
- **Case sur le sol détecté.** Case entièrement couverte par un plan à la hauteur du sol, ou case sans obstacle où la profondeur a mesuré un voxel à la hauteur du sol.
- **Case libre.** Sur le sol détecté et sans voxel plein entre 0,2 et 1,8 m au-dessus.
- **Zone du joueur.** Cases libres reliées par leurs côtés à la case sous la caméra. Si cette case est bloquée (téléphone au-dessus d'une table, contre un mur), la zone part de la case libre la plus proche à moins de 60 cm.
- **Points d'apparition et de couverture.** Même sémantique et même ordre que `FakeWorldGeometry` ; les points de couverture sont en plus limités à la zone du joueur.
- **Reconstruction.** Trois temps, comme la grille d'occupation : `PrepareBuild` (thread du jeu), `BuildBack` (tâche), `Swap` (thread du jeu). La grille d'occupation n'est pas publiée pendant `BuildBack`, qui lit son instantané.

#### Écarts mesurés avec FakeWorldGeometry

Les tests `Conformance*` scannent les trois pièces de `Game.Core` par des images de profondeur synthétiques, puis comparent les réponses. Chaque pièce est testée telle quelle (« alignée » : toutes ses faces tombent sur des limites de voxel, le pire cas d'une grille) et décalée de 3 et 7 cm, avec le sol de la session à -1,33 m. Valeurs mesurées hors Unity, alignée puis décalée :

| Mesure | Salon | Couloir | Rue |
|---|---|---|---|
| Cases praticables en accord | 88,9 % / 97,9 % | 94,5 % / 98,0 % | 98,3 % / 98,9 % |
| Surface jouable, AR / référence | 0,85 / 1,04 | 0,90 / 1,05 | 0,98 / 1,01 |
| Rayons de même issue (touché ou manqué) | 99,9 % / 99,3 % | 99,9 % / 76,7 % | 98,3 % / 98,7 % |
| Impacts à moins d'un voxel d'une vraie surface | 100 % / 100 % | 100 % / 100 % | 100 % / 100 % |
| Lignes de vue en accord | 97,0 % / 96,0 % | 98,2 % / 96,6 % | 97,3 % / 97,8 % |
| Lignes dégagées à tort | 0,05 % / 0,45 % | 0 % / 0 % | 0,10 % / 0,15 % |
| Points d'apparition valides selon la référence | 29 sur 29 / 43 sur 44 | 20 sur 20 / 22 sur 24 | 256 sur 256 / 256 sur 256 |

Trois causes expliquent les écarts :

1. **Face posée sur une limite de voxel** (pose alignée). Le bruit d'arrondi remplit aussi le voxel voisin : la case au contact d'un obstacle est bloquée. D'où la surface jouable plus petite dans le salon et le couloir alignés. Aucune case praticable n'est perdue ailleurs qu'au contact d'un obstacle.
2. **Obstacle qui mord de moins d'un voxel, vu en incidence rasante** (limite de l'annexe E, ADR 0003, point 11). Dans le couloir décalé, le mur de gauche n'occupe que 3 cm de ses voxels : les vues le long du couloir le vident par endroits et 23 % des rayons le traversent. La navigation y résiste, parce qu'un seul voxel plein sur la hauteur de la tranche bloque la case ; les rayons et les lignes de vue, non.
3. **Intérieur jamais vu.** Les cases à l'intérieur d'un meuble plus haut que le regard (la bibliothèque) restent « libres » quand un plan couvre leur emprise, mais hors de la zone du joueur : ni surface jouable, ni apparition, ni couverture. Le scan de test lève le téléphone à 2 m pour voir le toit des voitures.

Autres écarts connus avec `FakeWorldGeometry` : le sol mesuré est fait de voxels pleins, donc `IsOccupied` est vrai dans les 10 cm au-dessus du sol et une ligne qui rase le sol peut être coupée ; `Raycast` remplace un impact sur un voxel du sol par le point exact à y = 0.

Durées indicatives sur la rue de test (serveur x86, .NET 10, code optimisé ; pas un téléphone) : reconstruction de la navigation 1,2 ms ; `FindSpawnPoints` (256 points à 12 m, hors de vue d'abord) 2 ms, presque tout en lignes de vue ; 10 000 `IsWalkable` 0,07 ms ; 1 000 `IsLineClear` 0,6 ms.

#### Sol au-delà de la grille (proposition pour l'ADR 0002)

En extérieur, les objets apparaissent à 15–50 m du joueur alors que la grille d'occupation s'arrête à 15 m. Règle proposée, derrière `WorldSettings.PlaneFloorBeyondGrid` (désactivé tant qu'une ADR ne l'a pas actée) : au-delà de 15 m et jusqu'à `PlaneFloorMaxDistance` (50 m), une case entièrement couverte par un plan horizontal à la hauteur du sol est un sol détecté, tant qu'aucun voxel connu ne l'occupe.

Limites :

- Aucun obstacle n'est connu là-bas : un objet peut être posé dans un poteau, ou sous une voiture garée sur l'emprise du plan.
- La zone du joueur s'étend à travers ces cases sans savoir si le passage existe.
- La profondeur ne porte qu'à 8 m : la même réserve vaut déjà entre 8 et 15 m, pour les endroits dont le joueur ne s'est pas approché.
- Le plan doit être à la hauteur du sol à 5 cm près : un trottoir en pente ou une marche sortent de la règle.

### Ce que fait ProjectSetup

`Game.App.Editor.ProjectSetup.Apply` est idempotent et applique ce qui ne s'écrit pas raisonnablement à la main :

- réglages joueur : nom, identifiant `dev.unbot.app`, portrait, IL2CPP, ARM64, Android API 29, Vulkan puis OpenGLES3, iOS 16.0, textes d'usage de la caméra et de la localisation (brouillon en anglais, à valider par l'humain, version française à ajouter) ;
- assets URP dans `Assets/Game/App/Rendering/` avec `ARBackgroundRendererFeature` et `ARCommandBufferSupportRendererFeature` (exigé par ARCore sous Vulkan), assignés comme pipeline par défaut. Les features sont ajoutées par la liste publique `rendererFeatures` ; la table interne `m_RendererFeatureMap` du renderer, sans API publique, n'est pas renseignée ;
- loaders XR : ARCore (Android), ARKit (iOS), XR Simulation (éditeur), dans `Assets/XR/` ;
- scène `Main` dans les scènes du build.

Les réglages joueur sont aussi dans `ProjectSettings/ProjectSettings.asset`, pour deux valeurs sans API publique : `activeInputHandler` (Input System seul) et `androidUseLowAccuracyLocation` (localisation approximative).

L'identifiant d'application est une constante de `ProjectSetup.cs` et une ligne de `ProjectSettings.asset`. L'annexe F de la spec le place dans `tools/app-config.json`, qui n'existe pas encore.

## Première ouverture

À faire une fois, par quelqu'un qui a l'éditeur, puis à commiter dans une PR `client/`.

1. **Résolution des paquets.** Vérifier que l'éditeur résout `manifest.json` sans erreur. `com.unity.test-framework` (1.4.6) n'a pas pu être vérifié dans le registre Unity ; l'éditeur peut imposer une autre version. `com.unity.inputsystem` est en 1.19.0, la version de repli de `docs/versions.md` (celle du projet d'exemples officiel), parce que la 1.20.1 n'a été vue que sur un miroir : la monter si le registre la propose. `com.unity.xr.management`, Burst et Collections ne sont pas listés : XR Management arrive par dépendance d'AR Foundation (4.4.0 au minimum, `ProjectSetup` s'en sert), Burst et Collections seront ajoutés avec le lot qui les utilise.
2. **`Packages/packages-lock.json`.** Le commiter, et recopier les versions résolues dans `docs/versions.md` (lignes « celle que résout l'éditeur »). Vérifier au passage qu'il n'existe pas d'AR Foundation 6.3.6 ou plus.
3. **Compilation.** Aucune erreur ni avertissement dans la console pour les assemblies `Game.*`.
4. **`ProjectSetup.Apply`.** Le lancer, vérifier qu'il se termine sans exception, puis commiter ce qu'il crée : `Assets/XR/`, `Assets/Game/App/Rendering/`, et les fichiers de `ProjectSettings/` modifiés ou créés.
5. **Fichiers `.meta`.** Ils ne contiennent que le GUID ; Unity les complète. Commiter leur version complétée, dans `client/Assets/` et dans `core/`. Vérifier que les GUID n'ont pas changé (`git diff` ne doit montrer que des lignes ajoutées).
6. **`ProjectSettings.asset`.** Le fichier écrit à la main ne liste que quelques champs. Après réécriture par l'éditeur, vérifier dans **Player Settings** : nom Unbot, identifiant `dev.unbot.app` sur iOS et Android, orientation Portrait seule, IL2CPP, ARM64 seul, API minimale 29, Graphics APIs Vulkan puis OpenGLES3 sans « Auto », iOS 16.0, **Active Input Handling** = Input System Package, **Low Accuracy Location** coché, et les deux textes d'usage (brouillon en anglais, à valider par l'humain, version française à ajouter).
7. **Project Validation** (Project Settings > XR Plug-in Management > Project Validation), onglets Android et iOS : aucune erreur. Noter le minimum Android affiché et le reporter dans `docs/versions.md`. Lu dans les sources d'ARCore 6.3.5 : API 29 avec Vulkan et ARCore requis, API 25 avec OpenGLES3.
8. **ARCore et ARKit requis.** Project Settings > XR Plug-in Management > ARCore : **Requirement** = Required (valeur par défaut dans les sources). Idem pour ARKit.
9. **URP.** Sur `UnbotRenderer` : les deux Renderer Features sont présentes et sans avertissement de référence manquante, **Depth Priming Mode** = Disabled, **Post Process Data** renseigné (`PostProcessData` du paquet URP). Project Settings > Graphics : `UnbotPipeline` est le pipeline par défaut.
10. **Scène.** `Main.unity` s'ouvre sans composant manquant sur `App`. En mode Play avec XR Simulation, l'environnement simulé s'affiche et la caméra suit les déplacements. XR Simulation a besoin d'un environnement : si l'éditeur propose d'importer ceux d'AR Foundation, ne pas les commiter sans ligne dans `docs/assets-licenses.md`.
11. **Tests.** Test Runner : EditMode et PlayMode verts.
12. **Minimums réels.** Minimum iOS accepté par Unity 6000.3 et par Xcode, minimum Android : s'ils dépassent iOS 16 ou API 29, mettre à jour `docs/versions.md`.
13. **Analyse Unity.** AR Foundation et ARCore déclarent le module `com.unity.modules.unityanalytics` : constater sa présence dans `packages-lock.json`, vérifier que Unity Analytics et tout service Unity sont désactivés (Project Settings > Services, aucun projet lié) et qu'aucune donnée n'est envoyée. La spec interdit tout SDK d'analyse : si le module ne peut pas être neutralisé, le signaler à l'humain.
14. **Builds.** Build Android (IL2CPP, ARM64) et iOS. Dans l'`AndroidManifest.xml` fusionné : seules `CAMERA` et, quand le jeu lira la position, `ACCESS_COARSE_LOCATION` parmi les permissions dangereuses ; `com.google.ar.core` requis. Dans l'`Info.plist` : `NSCameraUsageDescription` et `NSLocationWhenInUseUsageDescription`.
15. **Appareil.** L'image de la caméra s'affiche sur un iPhone et un téléphone Android : à constater par un humain, puis à consigner dans `docs/device-tests/`.
16. **Monde réel.** En mode Play avec XR Simulation, vérifier que des plans sont détectés, que `ArWorld.Frame.HasFloor` passe à vrai et que `ArWorld.Geometry.PlayableArea` devient positive. Le critère de M2 « un robot derrière un mur n'est pas visible » reste à écrire comme test de rendu : il faut un environnement XR Simulation avec un mur (voir `ArWorldPlayModeTests`).
17. **Profondeur.** Vérifier une à une les [hypothèses à confirmer sur appareil](#hypothèses-à-confirmer-sur-appareil) de la grille d'occupation, sur un appareil de niveau A et un de niveau B, et consigner le résultat dans `docs/device-tests/`.

## Règles

- Aucune image caméra enregistrée ni transmise. Aucun SDK publicitaire ou d'analyse. Aucun service tiers sans décision humaine.
- Aucune valeur d'équilibrage en dur : tout vient de `balance/*.json`.
- Pas de binaire dans ce dossier pour l'instant, donc pas de Git LFS configuré. Il le sera avec les premiers modèles, textures ou sons.

# Client Unity

Projet Unity 6000.3.29f1 du jeu : AR Foundation 6.3.5 (ARKit et ARCore), URP, IL2CPP. Les versions sont figées dans [`docs/versions.md`](../docs/versions.md).

> **État : écrit à la main, jamais ouvert dans l'éditeur.** Ce projet a été créé sans éditeur Unity et sans CI Unity. Rien n'a été compilé, importé ni exécuté. La section [Première ouverture](#première-ouverture) liste ce qu'il faut vérifier et commiter avant de s'appuyer dessus.

## Ouvrir le projet

1. Installer Unity `6000.3.29f1` avec les modules **Android Build Support** (SDK, NDK, OpenJDK) et **iOS Build Support**. Xcode 26.0 ou plus pour iOS.
2. Ouvrir le dossier `client/` dans Unity Hub. La première ouverture télécharge les paquets, dont VContainer, UniTask et le SDK Nakama par URL Git (il faut `git` dans le `PATH`).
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
| `Assets/Game/Net/` | `Game.Net` : client Nakama, `IBackend` sur les RPC, transport de match : voir [Game.Net](#gamenet). |
| `Assets/Game/Presentation/` | `Game.Presentation` : HUD, flèches, modèles d'affichage des robots, entrées ; vues UI Toolkit et formes simples : voir [Boucle de jeu M2](#boucle-de-jeu-m2). |
| `Assets/Game/App/` | `Game.App` : scène `Main`, `AppBootstrap` (point de composition), `ArWorldSource`, `Core/` (`AppFlow`, `AppRuntime`, `GameSession`, `M2TestBackend`), `Editor/ProjectSetup.cs` et `Editor/BalanceSync.cs`. |
| `Assets/Game/*/Tests/{EditMode,PlayMode}/` | Une assembly de tests par assembly et par mode. |

Dépendances entre assemblies (spec, section 4) : `Game.AR`, `Game.Net` et `Game.Presentation` référencent `Game.Core` et ne se référencent pas entre elles ; `Game.App` référence tout.

### La scène Main

La scène ne contient qu'un objet `App` portant `AppBootstrap`. Les objets AR (`AR Session`, `XR Origin` > `Camera Offset` > `Main Camera`) sont créés par code dans `ArRig.Create()`, qui pose aussi `ArWorld` sur l'origine XR : la grille d'occupation tourne dès que le rig existe. `AppRuntime` ne crée le rig (par `AppBootstrap.StartWorld`) qu'après le consentement, avertissement accepté et caméra accordée (voir [Boucle de jeu M2](#boucle-de-jeu-m2)) : avant, ni session AR ni grille. Les objets AR suivent la hiérarchie décrite par la documentation d'AR Foundation 6.3.5. Raison : une scène YAML écrite à la main devrait reproduire les champs sérialisés de six composants de paquets sans pouvoir les valider ; le code passe par leur API publique, relue dans les sources au tag. La caméra n'a pas d'`AudioListener` : il viendra avec le son, dans `Game.Presentation`.

### Grille d'occupation

La caméra créée par `ArRig.Create()` porte un `AROcclusionManager` : il demande la profondeur d'environnement, qui sert à l'occlusion au rendu et à la grille d'occupation (spec, section 4 et annexe E). Sur un appareil sans profondeur, il ne fait rien.

| Chemin | Rôle | État |
|---|---|---|
| `Assets/Game/AR/Occupancy/` | `OccupancyGrid` (écriture), `OccupancySnapshot` (lecture : `Raycast`, `IsLineClear`, `IsOccupied`, voxels pleins d'une tranche de hauteur), `DepthFrame` (image de profondeur neutre), `OccupancySettings`, `DepthSourceSettings`, `DepthFrameGate` | C# pur, sans `UnityEngine` ni AR Foundation. Compilé et testé hors Unity, pas encore par Unity. |
| `Assets/Game/AR/Tiers/` | `DeviceTierRules` : niveau A, B ou C d'après les capacités rapportées ; `TierTracker` : niveau suivi au fil des images ; `PlaneVoxelizer`, `PlaneVolumes`, `PlaneOcclusionMesh`, `VerticalPlane` : géométrie et occlusion du [niveau C](#niveau-c-sans-profondeur) | Idem. |
| `Assets/Game/AR/DepthFrameSource.cs` | Lit la profondeur brute et sa confiance, les réduit à 80 × 60 | Écrit sans éditeur, non compilé. |
| `Assets/Game/AR/OccupancyGridRunner.cs` | `Tick()` par image : lecture sur le thread principal, intégration dans un `Task`, publication de l'instantané ; après un échec d'intégration, un journal par cause entre deux succès (`RetryBackoff`) et la grille de travail repart de l'instantané (`OccupancyGrid.ResetToSnapshot`) : jamais de compteurs à moitié modifiés publiés | Écrit sans éditeur, non compilé. Possédé par `ArWorld`, qui appelle `Tick()` à chaque image et `Dispose()` à sa destruction. |
| `Assets/Game/AR/DeviceTierDetector.cs` | Interroge les sous-systèmes pour `DeviceTierRules` | Écrit sans éditeur, non compilé. |

Les tests de `Assets/Game/AR/Tests/EditMode/Occupancy/`, `Tiers/`, `World/` et `Tracking/` n'utilisent que NUnit et `System.Numerics` : ils tournent dans le Test Runner de Unity et sous `dotnet test`, à partir du projet `tools/ar-pure-tests/` qui lie ces fichiers (`tools/check.sh ar`). Ce projet lie tout sous-dossier de `Assets/Game/AR/` et de `Tests/EditMode/` : un nouveau dossier pur est pris sans toucher au projet.

#### Règle d'intégration

L'annexe E ajoute 1 au voxel touché par chaque mesure et retire 1 à chaque voxel traversé par son rayon. Lue à la lettre, cette règle vide les murs vus en incidence rasante : un voxel dont le mur n'occupe que quelques centimètres est traversé, dans sa partie libre, par tous les rayons qui touchent le mur plus loin. Dans le couloir de test décalé, 58 % des rayons tirés vers le mur de gauche le traversaient. `OccupancySettings.Rule` choisit entre trois règles :

| Règle | Ce qu'elle fait | Mur de gauche du couloir décalé traversé |
|---|---|---|
| `Literal` | Annexe E à la lettre. | 57,9 % des rayons |
| `HitProtects` | Un voxel qui reçoit une mesure dans l'image n'est pas vidé par les rayons de cette image. | 17,1 % |
| `SurfaceAware` (défaut, ADR 0004) | `HitProtects`, plus deux corrections tirées de l'orientation de la surface, estimée sur les mesures voisines : le rayon s'arrête à un voxel au moins du plan de la surface touchée (et à 15 cm au moins le long du rayon), et la mesure est enfoncée de 2 cm (`HitInset`) dans cette surface avant de choisir son voxel. Un pixel mixte (mesure isolée entre deux sauts de profondeur, au bord d'un objet) ne touche aucun voxel ; son rayon vide ce qu'il traverse. Le bruit qui tombe dans le voxel libre devant une surface est compté dans le voxel de la surface quand celui-ci reçoit nettement plus de mesures. | 0 % |

Pourquoi les deux corrections. La marge comptée depuis le plan arrête un rayon rasant bien avant sa mesure (à un voxel divisé par le cosinus de l'incidence) : il ne vide plus les voxels du mur qu'il longe, même ceux qu'aucune mesure de l'image ne touche. De face, rien ne change. Sans l'enfoncement, cette protection épaissirait d'un voxel toute face posée sur une limite de voxel (le couloir aligné tombait à 64 % de sa surface jouable, sans aucun point d'apparition) ; avec lui, la mesure tombe dans le voxel du mur et non dans le voxel libre devant.

Ce que la règle ne change pas, mesuré sur cinq phases de départ : un passant qui approche de face coupe la ligne 82,6 % des images à 15 Hz (82,1 % à la lettre), 98,5 % à 30 Hz, 99,4 % à 60 Hz ; une fois parti, la ligne se dégage en 2, 3 et 6 images. Un passant latéral coupe la ligne 27 images sur 27 quand il est dessus (26 à la lettre) et la laisse coupée à tort 4,3 % du reste du temps à 15 Hz (3,2 % à la lettre) : son bord arrière tient une image de plus. Le temps d'intégration ne bouge pas (2,3 à 3,2 ms selon les passes pour les trois règles, mur à 7,5 m plus sol, serveur x86).

Limites connues de la règle par défaut :

- **Bruit plus grand que l'enfoncement.** Bruit uniforme de ± 1 cm : le couloir aligné garde 99,6 % de sa surface jouable et ses 21 points d'apparition. Bruit gaussien (`ConformanceNoiseTests`, dix décalages du couloir), au pire décalage, surface jouable et points d'apparition : σ = 0,5 cm, 1,00 et 20 ; σ = 1 cm, 0,90 et 11 (0,73 et 0 avant les corrections de ce lot) ; σ = 2 cm, 0,83 et 5 au pire de cinq graines du bruit (0,84 et 5 sur la seule graine d'origine). Le pire cas est un mur posé sur une limite de voxel : la queue du bruit remplit par endroits le voxel libre devant lui. Enfoncer davantage la mesure (3 ou 4 cm) améliore ce cas mais en dégrade d'autres (fantômes, passants, murs rasants). `HitInset` est à régler au-dessus du bruit mesuré sur appareil.
- **Orientation estimée sur deux voisins.** Les voisins sont pris à 5 cm au moins du point. Un bruit de profondeur de plusieurs centimètres entre échantillons voisins fausse l'orientation : la marge d'arrêt s'allonge au hasard et la grille se vide moins vite au loin. Non mesuré : les essais ne dépassent pas ± 2 cm.
- **Mur vu de très loin en biais.** Au-delà de 65° d'incidence à 4 m, une caméra immobile ne mesure qu'un voxel sur deux le long du mur : il est plein à 56 % (40 % à la lettre). Les voxels mesurés ne sont plus vidés ; les autres se remplissent quand la caméra bouge.
- **Passant lointain à 15 Hz.** Au-delà de 4 m environ, un voxel reçoit moins de trois mesures par image : un passant qui approche ne coupe la ligne qu'une fois plus près (72 % des images dans la pire phase). Vrai pour les trois règles.
- **Obstacle retiré.** Une caisse de 60 cm retirée devant une caméra immobile est vidée en 3 images à 3 m et en 6 images à 5 m, à la lettre comme avec la règle par défaut (`RemovedCrateIsEmptiedWithinAFewImages` ; d'autres scènes ont donné 6 images à 3 m). Avec une marge de 15 cm comptée depuis le plan, la règle par défaut ne vidait jamais, à 5 m, le voxel du bas de la caisse (10 à 20 cm du sol) : d'où la marge d'un voxel.
- **Trajet de scan.** Avec un second motif de scan (pas de 1,1 m, 10 caps, 4 inclinaisons), 1,93 % des rayons traversent encore un mur du couloir décalé (0 % avec le motif habituel, 3,16 % avant les corrections de ce lot) : le dernier mètre du mur, vu de près au début du scan, est vidé ensuite par les rayons qui le longent pour toucher le coin du mur du fond.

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
- **Niveau d'appareil.** ARKit ne rapporte la profondeur d'environnement que sur LiDAR ; ARCore ne connaît la prise en charge qu'une fois la session démarrée, donc le détecteur peut répondre C puis B. `TierTracker` attend une réponse au plus 5 s, comptées depuis le démarrage de la session AR (`ARSession.state` à `SessionInitializing` ou `SessionTracking`, valeur posée sans mesure), puis retient C ; la session de jeu ne démarre qu'une fois le niveau connu (`ArWorldSource.IsReady`). Pendant une partie, hors scan, le niveau est figé (`TierTracker.Held`, tenu par `GameSession`) : une réponse tardive (C puis B) ne vide pas la grille sous les robots et ne s'applique qu'au scan suivant. Le niveau envoyé au serveur reste celui du démarrage de la session de jeu.
- **Repère.** Le repère de la session est supposé confondu avec le repère du monde Unity : l'origine XR reste à l'identité. La profondeur, les plans et la pose en dépendent.
- **Plans.** Seuls les plans `HorizontalUp` suivis, non absorbés par un autre et munis d'un contour sont gardés ; leur hauteur est celle de leur transformation. À vérifier : que les morceaux d'un même sol soient à 5 cm près les uns des autres, et que le contour ne couvre pas l'emprise des gros meubles.
- **Occlusion du rendu.** `AROcclusionManager` et `ARCameraBackground` sur la caméra, profondeur d'environnement en mode `Fastest`, sans `ARShaderOcclusion` (documentation 6.3.5 : réservé aux casques). À constater : un objet virtuel placé derrière un mur est masqué, sur ARKit comme sur ARCore avec Vulkan.
- **Suivi.** `IsTracking` est vrai quand `ARSession.state` vaut `SessionTracking` ; un suivi limité le rend faux, donc met le jeu en pause. À juger : un suivi limité bref ne doit pas hacher la partie.
- **Lumière.** `averageBrightness` sous 0,12 rend la lumière insuffisante, au-dessus de 0,18 suffisante ; sans estimation, suffisante. Seuils posés sans mesure. ARKit donne des lumens, qu'AR Foundation convertit.
- **Vitesse.** Chaque pose est datée par l'horodatage de l'image caméra AR (`ARCameraFrameEventArgs.timestampNs`) ; une pose dont l'horodatage n'a pas changé est ignorée (`VelocityEstimator.AddFrame`). Rendu à 60 Hz, poses à 30 Hz, 5 % d'images caméra perdues (`VelocityFrameTimeTests`) : pause 3 s après le passage du seuil, à une image près, de 15,5 à 300 km/h ; datées par le rendu, les mêmes poses donnaient 0 km/h et aucune pause de 50 à 300 km/h. À constater : `timestampNs` est rempli sur les deux plateformes, et la transformation de la caméra change à la même image que l'horodatage (sinon la vitesse est faussée d'une image) ; sans horodatage, la pose est datée par le rendu comme avant. Moyenne sur 0,25 s, remise à zéro après un trou de 0,5 s. Un pas de plus de 15 m/s est mis en attente : confirmé par le pas suivant, c'est un déplacement rapide soutenu, rendu tel quel (voiture, train : la pause à 15 km/h doit se déclencher) ; sinon c'est un saut du suivi, écarté. Comportement du suivi à haute vitesse à constater : en voiture ou en train, le suivi peut se perdre (pause aussi) ou se relocaliser par sauts répétés plutôt que suivre le déplacement.
- **Sol sans plan.** Le repli sur les voxels n'a été essayé que sur des scans synthétiques.
- **Temps d'intégration.** Budget de la spec : 4 ms hors du thread principal. Mesuré sur un serveur x86, pas sur téléphone ; le pire cas mesuré (mur à 7,5 m) est déjà entre 2,3 et 3,2 ms au mieux, autour de 4 ms en médiane. La spec prévoit un job Burst : à faire si la mesure sur appareil dépasse le budget.
- **Bruit de profondeur.** La [règle d'intégration](#règle-dintégration) par défaut suppose un bruit sous 2 cm entre échantillons voisins. Au-delà d'un centimètre d'écart type, un mur posé sur une limite de voxel s'épaissit d'un voxel par endroits (couloir à 90 % de sa surface jouable à σ = 1 cm, 83 % à σ = 2 cm, au pire décalage et au pire de cinq graines). À mesurer sur un mur plan, de face et en biais, sur un appareil de niveau A et un de niveau B ; puis à constater : un mur longé dans un couloir reste plein, et le couloir reste praticable sur toute sa largeur.
- **Pixels mixtes et confiance.** Au bord d'un objet, le capteur rend des profondeurs intermédiaires entre l'objet et le fond. Le filtre de `SurfaceAware` ne reconnaît qu'une mesure isolée entre deux sauts ; des pixels mixtes de même profondeur sur plusieurs pixels voisins ressemblent à un objet mince. Fantômes (voxels pleins dans le vide derrière les bords d'objet), `SurfaceAware` rapporté à la lecture littérale : sur la scène de `OccupancyMixedPixelTests`, 30 après 120 images contre 40 ; mais sur le banc de la seconde relecture (boîtes, poteau, plateau, deux décalages, 30 à 120 images), 1,3 à 2,3 fois plus avec des pixels mixtes d'un pixel, et 2,9 à 4,5 fois plus avec une profondeur lissée sur trois pixels aux bords (aucun fantôme pour aucune règle avec une profondeur nette). Ces deux derniers chiffres contredisent l'amendement de l'ADR 0004 (« autant ou moins » avec des pixels mixtes d'un pixel), signalé à l'orchestrateur. À vérifier sur appareil : combien de pixels mixtes passent le seuil de confiance (`MinConfidence`), et s'il faut le relever.
- **Profondeur lissée (ADR 0004, risques ajoutés).** `AROcclusionManager` 6.3.5 demande par défaut le lissage temporel de la profondeur (`environmentDepthTemporalSmoothingRequested`, vrai par défaut dans les sources ; `environmentDepthTemporalSmoothingEnabled` dit s'il est appliqué) ; le rig ne le change pas. Un lissage sur trois pixels aux bords d'objet multiplie les fantômes de `SurfaceAware` (ci-dessus). À mesurer sur appareil, lissage activé puis désactivé : fantômes derrière une chaise et un poteau, murs pleins et couloir praticable.
- **Navigation (ADR 0004, risques ajoutés).** Une case est bloquée dès qu'un voxel plein mord sur la tranche de 0,2 à 1,8 m. Banc de `ConformanceNavigationTests` (objet de 13 à 30 cm posé au sol, dix phases) : aucun objet de plus de 20 cm laissé praticable (19 sur 100 de 21 à 26 cm avec l'ancienne règle du centre du voxel) ; 37 objets de 13 à 20 cm sur 80 bloquent leur case à tort (6 avant). À constater : un robot contourne une boîte de 25 cm, et des seuils de porte, plinthes ou tapis épais ne coupent pas la zone de jeu.
- **Seuils de `SurfaceAware`.** `SameSurfaceTolerance` (3 cm), `JumpRatio` (2), `MinJumpInVoxels` (1), `NoisyHitRatio` (4) dans `OccupancySettings`, et `SustainedTolerance` (0,5) dans `PoseSettings` : valeurs du banc synthétique, à ajuster au test sur appareil.
- **Plans qui débordent.** Un plan de sol qui déborde derrière un mur rend des cases « sur le sol » derrière lui. `Raycast` ne remplace plus par y = 0 un voxel d'obstacle traversé, mais les points d'apparition au-delà de la grille (`PlaneFloorBeyondGrid`) et la zone jouable restent sensibles à ce débordement. À constater dans une pièce : le contour des plans ne dépasse pas les murs.

### Monde réel : sol, navigation, requêtes

`ArWorld` (sur l'origine XR) donne à la simulation `IWorldGeometry` et `IPlayerPose`, dans le repère du jeu : mêmes axes que la session AR, y = 0 au sol détecté. `FloorFrame` est la seule classe qui fait ce décalage ; `ArWorld.Frame` le donne à l'affichage, pour placer dans la scène Unity (repère de la session) ce que la simulation exprime dans le repère du jeu.

| Chemin | Rôle | État |
|---|---|---|
| `Assets/Game/AR/World/` | `FloorEstimate`, `FloorFrame`, `NavigationGrid`, `PlayableZone`, `PointFinder`, `ArWorldGeometry : IWorldGeometry`, `WorldSettings`, `HorizontalPlane` (plan neutre) | C# pur. Compilé et testé hors Unity, pas encore par Unity. |
| `Assets/Game/AR/Tracking/` | `VelocityEstimator` (vitesse moyennée sur 0,25 s, poses datées par l'image caméra), `LightGate` (deux seuils de luminosité), `PoseSettings` | Idem. |
| `Assets/Game/AR/PlaneSource.cs` | `ARPlaneManager` vers des plans neutres : plans horizontaux tournés vers le haut, avec leur contour | Écrit sans éditeur, non compilé. |
| `Assets/Game/AR/ArPlayerPose.cs` | `IPlayerPose` : caméra dans le repère du jeu, vitesse (poses datées par `timestampNs`), suivi, lumière | Écrit sans éditeur, non compilé. |
| `Assets/Game/AR/ArWorld.cs` | `MonoBehaviour` racine : pose, publication de la grille, reconstruction de la navigation dans un `Task`, au plus toutes les 0,25 s ; après un échec, délai doublé à chaque échec jusqu'à 8 s, un journal par cause (`RetryBackoff`) ; après un succès, la suivante peut repartir 0,25 s après le lancement de celle-ci | Écrit sans éditeur, non compilé. |

Règles appliquées, toutes réglables dans `WorldSettings` :

- **Sol.** Les plans de même hauteur à 5 cm près forment un niveau ; le niveau de plus grande aire situé au moins 30 cm sous la caméra est le sol. Sans plan, la couche de voxels pleins la plus peuplée sous la caméra (à moins de 4 m à l'horizontale, 1 m² au moins) sert de sol, à un demi-voxel près. Le repère ne bouge que si l'estimation change de plus de 2 cm.
- **Case sur le sol détecté.** Case entièrement couverte par un plan à la hauteur du sol, ou case sans obstacle où la profondeur a mesuré un voxel à la hauteur du sol.
- **Case libre.** Sur le sol détecté et sans voxel plein qui mord sur la tranche de 0,2 à 1,8 m au-dessus (annexe E, ADR 0004 amendée). La hauteur d'un objet n'est connue qu'au voxel près : un objet de 10 cm au plus ne bloque jamais sa case, un objet de plus de 20 cm la bloque toujours ; entre les deux, cela dépend de la position du sol dans ses voxels (la référence coupe à 20 cm). L'erreur est toujours du côté prudent : un robot ne traverse jamais un objet de plus de 20 cm.
- **Zone du joueur.** Cases libres reliées par leurs côtés à la case sous la caméra. Si cette case est bloquée (téléphone au-dessus d'une table, contre un mur), la zone part de la case libre la plus proche à moins de 60 cm.
- **Points d'apparition et de couverture.** Même sémantique et même ordre que `FakeWorldGeometry` ; les points de couverture sont en plus limités à la zone du joueur.
- **Reconstruction.** Trois temps, comme la grille d'occupation : `PrepareBuild` (thread du jeu), `BuildBack` (tâche), `Swap` (thread du jeu), ou `CancelBuild` après un échec. Un appel hors de cet ordre, ou un `Rebuild` pendant une construction en cours, lève `InvalidOperationException`. La grille d'occupation n'est pas publiée pendant `BuildBack`, qui lit son instantané ; une intégration en échec est jetée (`DiscardPending`) au lieu d'être publiée à moitié.

#### Écarts mesurés avec FakeWorldGeometry

Les tests `Conformance*` scannent les trois pièces de `Game.Core` par des images de profondeur synthétiques, puis comparent les réponses. Chaque pièce est testée telle quelle (« alignée » : toutes ses faces tombent sur des limites de voxel, le pire cas d'une grille) et décalée de 3 et 7 cm, avec le sol de la session à -1,33 m. Valeurs mesurées hors Unity avec la règle d'intégration par défaut, alignée puis décalée :

| Mesure | Salon | Couloir | Rue |
|---|---|---|---|
| Cases praticables en accord | 99,9 % / 99,3 % | 100 % / 100 % | 99,8 % / 100 % |
| Surface jouable, AR / référence | 1,00 / 1,01 | 1,00 / 1,00 | 0,99 / 1,00 |
| Rayons de même issue (touché ou manqué) | 100 % / 99,8 % | 100 % / 99,9 % | 99,2 % / 99,1 % |
| Impacts à moins d'un voxel d'une vraie surface | 100 % / 100 % | 100 % / 100 % | 100 % / 100 % |
| Lignes de vue en accord | 99,1 % / 95,6 % | 100 % / 95,1 % | 99,8 % / 97,9 % |
| Lignes dégagées à tort | 0 % / 0,20 % | 0 % / 0 % | 0 % / 0 % |
| Points d'apparition valides selon la référence | 48 sur 48 / 36 sur 36 | 21 sur 21 / 20 sur 20 | 256 sur 256 / 256 sur 256 |

Avec la lecture littérale de l'annexe E (`IntegrationRule.Literal`), les mêmes mesures donnaient 76,7 % de rayons de même issue dans le couloir décalé, 0,45 % de lignes dégagées à tort dans le salon décalé, et une surface jouable de 0,85 et 0,90 fois la référence dans le salon et le couloir alignés.

Deux causes expliquent les écarts qui restent :

1. **Voxel plein qui dépasse de la face réelle.** Un voxel est plein dès qu'une surface y est mesurée : en pose décalée, il dépasse de la face jusqu'à 7 cm. Les lignes de vue qui frôlent un mur ou un meuble de plus près sont coupées alors que la référence les laisse passer. Presque tout le désaccord des lignes de vue est de ce côté, sûr pour la couverture : dans le salon décalé, 4,25 % de lignes coupées à tort pour 0,25 % de lignes dégagées à tort.
2. **Face jamais vue ou trop peu mesurée.** Une face qu'aucune position du scan ne voit reste « libre ». Le scan de test du salon s'arrête dans le coin derrière la bibliothèque, seul endroit d'où se voit sa face arrière : sans cet arrêt, un point d'apparition était accepté à 30 cm de cette face. Dans la rue, les lignes dégagées à tort passent par le flanc d'une voiture côté bord de la chaussée, jamais vu, ou par son dessus vu de loin. Le scan de test lève le téléphone à 2 m pour voir le toit des voitures.

Autres écarts connus avec `FakeWorldGeometry` : le sol mesuré est fait de voxels pleins, donc `IsOccupied` est vrai dans les 10 cm au-dessus du sol et une ligne qui rase le sol peut être coupée ; `Raycast` remplace un impact sur un voxel du sol nu (couche du sol, rien de plein juste au-dessus, case sans obstacle) par le point exact à y = 0, mais s'arrête au premier voxel d'obstacle : il ne rend jamais un point derrière le pied d'un mur ou d'un muret.

Durées indicatives sur la rue de test (serveur x86, .NET 10, code optimisé ; pas un téléphone), selon les passes : reconstruction de la navigation 1,1 à 2,2 ms ; `FindSpawnPoints` (256 points à 12 m, hors de vue d'abord) 1,9 à 3,3 ms, presque tout en lignes de vue ; 10 000 `IsWalkable` 0,07 à 0,09 ms ; 1 000 `IsLineClear` 0,6 ms. `FindCoverPoints` n'alloue plus rien après son premier appel.

#### Sol au-delà de la grille (proposition pour l'ADR 0002)

En extérieur, les objets apparaissent à 15–50 m du joueur alors que la grille d'occupation s'arrête à 15 m. Règle proposée, derrière `WorldSettings.PlaneFloorBeyondGrid` (désactivé tant qu'une ADR ne l'a pas actée) : au-delà de 15 m et jusqu'à `PlaneFloorMaxDistance` (50 m), une case entièrement couverte par un plan horizontal à la hauteur du sol est un sol détecté, tant qu'aucun voxel connu ne l'occupe.

Limites :

- Aucun obstacle n'est connu là-bas : un objet peut être posé dans un poteau, ou sous une voiture garée sur l'emprise du plan.
- La zone du joueur s'étend à travers ces cases sans savoir si le passage existe.
- La profondeur ne porte qu'à 8 m : la même réserve vaut déjà entre 8 et 15 m, pour les endroits dont le joueur ne s'est pas approché.
- Le plan doit être à la hauteur du sol à 5 cm près : un trottoir en pente ou une marche sortent de la règle.

### Niveau C, sans profondeur

Appareils sans profondeur d'environnement (spec, section 4 ; annexe E, « Niveau C »). La grille d'occupation ne vient plus de la profondeur mais des plans détectés ; toutes les règles qui lisent la géométrie (couverture par `IsLineClear`, tirs par `Raycast`, navigation, surface jouable, points d'apparition et de couverture) passent par la même `ArWorldGeometry` qu'aux niveaux A et B.

| Chemin | Rôle | État |
|---|---|---|
| `Assets/Game/AR/Tiers/PlaneVoxelizer.cs` | Plan vertical : plein sur toute sa surface, sur 10 cm derrière sa face vue (dalle enfoncée de 2 cm, comme `HitInset`). Plan horizontal tourné vers le haut à plus de 0,3 m du sol (sol de `FloorEstimate.TryFromPlanes`) : volume plein jusqu'au sol. Rien au-delà de 15 m. Sans sol connu, seuls les plans verticaux comptent. Parcours des indices de voxels colonne par colonne, un centre par voxel, aucune allocation ; `Visited` compte les opérations | C# pur, testé hors Unity. |
| `Assets/Game/AR/Tiers/PlaneVolumes.cs`, `Occupancy/OccupancyGrid.Planes.cs` | Grille tenue plan par plan : seuls les plans nouveaux ou changés (nouveau tableau de sommets dans `PlaneSource`) sont voxélisés, seuls leurs voxels écrits (`SetFull`, nombre de plans par voxel), seuls leurs blocs publiés. `ReplaceAll` ne sert plus qu'à vider la grille au changement de source | Idem. |
| `Assets/Game/AR/Tiers/PlaneOcclusionMesh.cs` | Maillage d'occlusion : les mêmes volumes, en prismes (contour du mur sur 10 cm, contour de la table jusqu'au sol), reconstruit quand les plans changent, vide hors niveau C | Idem. |
| `Assets/Game/AR/Tiers/TierTracker.cs` | Niveau inconnu tant qu'aucune réponse n'est venue, C 5 s après le démarrage de la session AR sans réponse, une réponse plus tardive l'emporte (C puis B sur ARCore), sauf niveau figé pendant la partie | Idem. |
| `PlaneSource.cs`, `OccupancyGridRunner.cs`, `ArWorld.cs`, `ArRig.cs` | Plans horizontaux toujours, verticaux au niveau C seulement ; au niveau C, le runner ne lit plus la profondeur et met la grille à jour depuis des copies des plans, dans sa tâche ; changer de source repart d'une grille vide. Au niveau C, segmentation des personnes demandée (`Fastest`), occlusion `PreferHumanOcclusion`, fond caméra avant les opaques | Écrit sans éditeur, non compilé. |
| `PlaneOccluder.cs`, `Resources/PlaneOcclusion.shader` | Occlusion du rendu au niveau C : le maillage dessiné dans la profondeur seule (`ColorMask 0`, `ZWrite On`, file `Geometry-1`, passes `UniversalForward` et `DepthOnly`, syntaxe lue dans les sources d'URP 17.3.0), avant les robots | Écrit sans éditeur, shader compilé seulement par la CI Unity. |

Ce que mesurent les tests sur scènes synthétiques (`TierComparisonTests` : un salon avec murs, bibliothèque, canapé, table, un passant et une caisse de 30 cm ; A = profondeur à 8 m, B = profondeur coupée à 5 m, C = plans) :

- Murs et grands meubles (bibliothèque, table, accroupi derrière elle) couvrent aux trois niveaux, comme la référence. Les lignes dégagées le restent.
- Un passant ne couvre qu'avec la profondeur : au niveau C, la ligne qui le traverse est dégagée et le tir du joueur le traverse jusqu'au mur du fond. Une caisse de 30 cm ne bloque la marche qu'avec la profondeur.
- Surface jouable du niveau C entre 0,95 et 1,15 fois la référence ; ses points d'apparition sont sur des cases libres, sauf sur les objets qu'il ne voit pas (caisse, passant).
- Un mur à 7 m jamais approché : connu de A (8 lignes sur 10 au moins coupées) et de C, inconnu de B.

Hypothèses du banc, à remplacer par des mesures : portée de 5 m pour B ; une face n'est « détectée » que si ses deux côtés font 50 cm au moins, un passant jamais. À constater sur appareil de niveau C : quels murs et meubles deviennent des plans, et en combien de temps. Le message au joueur sur les limites du niveau C est décrit avec l'application.

Plans qui débordent : la détection prolonge parfois un plan au-delà de l'objet réel (un mur continué devant une porte ouverte, une table étendue au-dessus d'un fauteuil voisin). Le volume suit le contour tel quel : il couvre à tort (ligne de tir coupée, case de navigation bloquée) et masque à tort un robot qui passe dans la porte. Rien ne le corrige ici : aucune mesure ne dit où le plan ment. Un contour concave est en plus rempli jusqu'à son enveloppe verticale (grille) ou en éventail (maillage). À constater sur appareil.

Occlusion du rendu au niveau C : `PlaneOccluder` masque les robots derrière les volumes des plans (annexe E). Hors de ces volumes, rien ne masque un robot sans profondeur ; la segmentation des personnes d'ARKit masque les passants (si `ARCameraBackground` l'applique sans profondeur d'environnement : non vérifié). Non compilé, non observé : ordre de rendu réel (fond, occlusion, robots), effet de la prépasse de profondeur d'URP.

Coût du niveau C, salle de 15 × 15 m (`PlaneVolumesTests.Room` : quatre murs de 2,5 m, six cloisons obliques, sol, huit tables, un lit ; 40 020 voxels pleins), mesuré hors Unity par le banc de [`tools/perf/`](../tools/perf/README.md) le 2 décembre 2026, médiane du meilleur de trois passages (maximum du pire passage pris seul entre parenthèses) : calcul complet, au changement de source seulement, 0,83 ms (5,4 ms), plus 0,08 ms de publication sur le thread principal ; deux plans changés 0,06 ms (0,14 ms) ; le mur de 15 m changé 0,07 ms (0,10 ms). Avant le lot qui a introduit `PlaneVolumes`, le recalcul complet à chaque changement coûtait 127 ms (184 ms au maximum), mesure de ce lot-là. Le travail est étalé en tâches de `OccupancyGridRunner.PlanesOperationBudget` opérations, retrait des anciens volumes compris ; la 9ᵉ tâche incomplète de suite va au bout sans budget (3 ms dans cette salle, 10 à 11 ms à l'extérieur, pire cas où tous les plans changent à chaque tâche). Les tests bornent le nombre d'opérations (`Visited`, celui d'une seule table et des volumes retirés quand elle seule change, aucune allocation au second passage) et comparent la grille au calcul complet voxel par voxel, pas le temps. À mesurer sur appareil ([`docs/device-tests/M3.md`](../docs/device-tests/M3.md), étape 7).

### Game.Net

`Game.Net` implémente `IBackend` de `Game.Core` sur les RPC de [`docs/rpc.md`](../docs/rpc.md). Comme pour `Game.AR`, les sous-dossiers sont du C# pur, compilé et testé hors Unity ; le code qui dépend de Unity ou du SDK Nakama reste à la racine du dossier.

| Chemin | Rôle | État |
|---|---|---|
| `Assets/Game/Net/Core/Json/` | Lecteur et écrivain JSON stricts, sans dépendance. Un nombre garde son texte : `seed` est lue en entier de 64 bits exact | C# pur, testé hors Unity. |
| `Assets/Game/Net/Core/Rpc/` | `RpcCodec` (les sept RPC, dans les deux sens), `RpcErrors`, `ApiVersion`, `IRpcTransport` | Idem. |
| `Assets/Game/Net/Core/RpcBackend*.cs`, `PendingCompletions.cs` | `IBackend` : délai de garde par tentative, rejeu des RPC idempotents, ré-authentification, état en ligne, refus définitif sur version majeure différente, file des résumés non réglés | Idem, et joué contre un vrai serveur (tests de `EndToEnd/`, voir plus bas). |
| `Assets/Game/Net/Core/OfflineBackend.cs` | Mode hors connexion choisi par le joueur : aucun appel | Idem. |
| `Assets/Game/Net/Core/Cells/` | `ICellIndexer` (position vers cellule H3 de résolution 9) ; `H3CellIndexer`, compilé seulement avec le symbole `UNBOT_H3` ; `NoCellIndexer`, le repli toujours compilé ; `CellIndexers.Create` choisit | Testé hors Unity contre 409 vecteurs de h3-go v4.6.0, aucun écart. DLL absentes du dépôt. |
| `Assets/Game/Net/Tests/H3Vectors~/` | Programme Go qui régénère `H3Vectors.g.cs` (h3-go v4.6.0, graine fixe) ; dossier ignoré par Unity | Relancé : redonne le fichier commité, octet pour octet. |
| `Assets/Game/Net/Core/Session/` | `DeviceIdentity` (UUID aléatoire gardé sur l'appareil), `SessionVault` (jetons de session), `NakamaEndpoint` (`localhost`, ou `NAKAMA_HOST`), `NakamaReleaseCheck` (règle des builds de release) | C# pur, testé hors Unity. |
| `Assets/Game/Net/NakamaRpcTransport*.cs` | Transport sur le SDK Nakama : session par identifiant d'appareil, RPC, liaison Apple et Google (sans import d'adresse), suppression du compte, lecture du compte | Écrit sans éditeur, non compilé par Unity. Compilé et joué hors Unity contre le client .NET Nakama 3.23.0, avec l'adaptateur HTTP .NET à la place de `UnityWebRequestAdapter`. |
| `Assets/Game/Net/NakamaConfig.cs` | Asset d'adresse du serveur, `PlayerPrefsStore` | Écrit sans éditeur, non compilé. |
| `Assets/Game/Net/Editor/NetBuildCheck.cs` | Fait échouer un build de release si un asset `NakamaConfig` ne passe pas `NakamaReleaseCheck` | Écrit sans éditeur, non compilé, jamais exécuté. |
| `Assets/Game/Net/Core/Match/` | Transport de match d'escouade (issue #21) : codec Protobuf écrit à la main (`ProtoWire`, `MatchCodec`), socket temps réel Protobuf (`RealtimeEnvelope`, `RealtimeConnection`, `ProtobufMatchSocket` sur `ClientWebSocket`), `MatchTransport` (`IMatchTransport` sur `IMatchSocket`), `MatchClock` (ADR 0012), formes compactes et variations (`Compact`), `RemoteClock`, `PoseTrack`, interpolateurs et `RemoteEntities`, repère d'escouade (`SquadTransform`, `ISquadFrame`), colocalisation (`ColocChannel`), `MatchErrorCode` | C# pur, testé hors Unity ; le socket est aussi joué contre un vrai Nakama 3.42.0. Voir [Transport de match](#transport-de-match). |
| `Assets/Game/Net/NakamaMatchSocket.cs` | `IMatchSocket` sur le socket temps réel du SDK Nakama, en JSON : repli de `ProtobufMatchSocket` | Écrit sans éditeur, non compilé par Unity. Compilé hors Unity, sans avertissement, contre le paquet NuGet `NakamaClient` 3.23.0 (prototype jetable, non commité). |
| `Assets/Game/Net/Tests/MatchVectors~/`, `RealtimeVectors~/` | `gen.sh` : octets de référence de chaque message de match et des enveloppes `rtapi.Envelope` (nakama-common v1.49.0, téléchargé au tag), produits par `buf convert` (implémentation Go de Protobuf) | Relancés : redonnent `MatchVectors.g.cs` et `RealtimeVectors.g.cs`. |

Branchement attendu dans `Game.App` (pas encore fait) : `new RpcBackend(NakamaRpcTransport.Create(config.ToEndpoint(), new PlayerPrefsStore()))`, créé sur le thread principal ; pour la cellule, `CellIndexers.Create(Debug.LogWarning)`. Les appels s'exécutent sur le pool de threads et les événements (`OnlineChanged`, `CompletionSettled`, `CompletionAbandoned`) sont levés depuis un thread quelconque, jamais sous verrou : un gestionnaire peut rappeler le backend, mais doit revenir lui-même sur le thread principal avant de toucher à Unity. `IsOnline` est faux tant que le serveur n'a pas répondu : appeler `GetProfileAsync` au démarrage (écran Démarrage, 5 s) puis de temps en temps pour revenir en ligne. Ne jamais bloquer le thread principal sur une tâche de ce client. Si le joueur choisit le mode hors connexion : `new OfflineBackend()`.

À savoir :

- **Rejeu.** Tous les RPC sont rejoués une fois après un échec réseau, sauf `rpc_create_squad` et `rpc_join_squad`. Les appels passent un par un : la complétion d'une rencontre est répondue avant la demande de la suivante. Un jeton d'annulation déjà annulé n'atteint pas le transport.
- **File des résumés.** La boucle de simulation doit remettre à `CompleteEncounterAsync` le résumé de chaque rencontre créditée, que `IsOnline` soit vrai ou non : c'est ce client qui le garde. Cette correction de `GameSimulation` est portée par un autre lot, dans `core/` ; tant qu'elle n'est pas fusionnée, une rencontre finie alors que `IsOnline` est faux n'arrive pas jusqu'ici. Un résumé ne quitte la file que sur une réponse du contrat : succès, `ALREADY_COMPLETED`, `EXPIRED`, `NOT_FOUND`, `IMPLAUSIBLE` ou `INVALID_ARGUMENT`. Sans réseau, session refusée, refus d'un intermédiaire (4xx d'un proxy) ou corps illisible : il est gardé en mémoire (8 au plus) et rejoué avant l'appel suivant ; après une réponse hors contrat, le rejeu attend 2 s, puis le double à chaque essai, 60 s au plus. Son sort arrive par l'événement `CompletionSettled`. Si la file est pleine, le plus ancien est abandonné et annoncé par `CompletionAbandoned` (identifiant de la rencontre, motif `QueueFull`) : le serveur ne l'a jamais reçu, la rencontre arrivera à échéance. Rien n'est écrit sur disque : la file est perdue si l'appli est fermée.
- **ADR 0005.** Le rejeu d'une complétion qui rend la sortie d'origine est un succès normal, avec sa récompense. `ALREADY_COMPLETED` reste le repli : en réponse à un rejeu, il signifie « déjà réglée, récompense inconnue » (`RpcBackend.SettledWithoutReward`) ; relire le profil. Si une demande de rencontre rend une rencontre dont le résumé est encore en file, elle n'est pas rendue à l'appelant : le résumé est rejoué tout de suite, puis la demande refaite ; s'il ne peut pas être réglé, l'appel rend l'erreur du rejeu.
- **Session.** Après un 401, le client se ré-authentifie une fois. Si la session reste refusée, l'appel rend `Unauthenticated`, `IsOnline` passe à faux et un résumé en cours reste en file. Le serveur de développement émet des jetons de session de 60 s (défaut de Nakama) : le SDK rafraîchit donc la session avant chaque RPC. La durée se règle côté serveur (`session.token_expiry_sec`), pas dans le client. Les deux jetons sont gardés sous une seule clé (`SessionVault`) : une écriture, donc un `PlayerPrefs.Save()`, par rafraîchissement.
- **Stockage en clair.** Les jetons de session et l'identifiant d'appareil sont dans `PlayerPrefs`, en clair. Le passage au Keychain (iOS) et au Keystore (Android) est une décision ultérieure.
- **Serveur de développement.** `localhost:7350` et la clé `dev-only-server-key` de `server/docker-compose.yml`, publique par nature. Aucune autre clé n'entre dans le dépôt. Un build de release est refusé par `NetBuildCheck` si un asset `NakamaConfig` a un hôte vide, un schéma autre que `https` (sauf vers `localhost` ou `127.0.0.1`) ou la clé de développement.
- **Vie privée.** Les coordonnées ne quittent pas l'appareil : `ICellIndexer` rend l'index, seul transmis. Rien n'est journalisé par ce dossier, sauf un message, une fois, quand H3 est absent ; il ne contient aucune coordonnée.
- **Liaison Apple et Google sans adresse (#272).** Les surcharges du SDK 3.23.0 sans paramètre `importEmail` le mettent à `true`, et Nakama 3.42.0 enregistre alors l'adresse électronique du compte. Tout appel `LinkAppleAsync`, `LinkGoogleAsync`, `AuthenticateAppleAsync` ou `AuthenticateGoogleAsync` du jeu passe donc `importEmail: false` (requête `import_email=false`). `Tests/EditMode/Core/ProviderEmailImportTests.cs` le vérifie sur les sources de `Assets/Game/` : c'est un test de source, l'adaptateur ne se compilant pas hors Unity. Reste côté serveur : à la liaison ou à l'authentification Google, Nakama 3.42.0 recopie le nom et la photo du compte Google dans `display_name` et `avatar_url` quand ces champs sont vides, quel que soit `importEmail` ; un client modifié peut aussi omettre le paramètre. Les deux relèvent de `server/`.
- **Satori.** Le paquet `com.heroiclabs.nakama-unity` embarque aussi le client de Satori, le service d'analyse de Heroic Labs. Ce projet ne l'instancie jamais et `tools/check.sh client` refuse toute mention de Satori dans `Assets/`. Garder ou retirer ce code du build (il viole au moins l'esprit de la règle « aucun SDK d'analyse ») : décision humaine en attente.
- **Export des données.** L'API client de Nakama ne sait rendre que le compte (`ReadAccountAsync`) ; l'export complet passe par le RPC serveur `rpc_export_data` (`docs/rpc.md`), appelé par `CallAsync` depuis `App/AccountServices.cs`.

#### Transport de match

**Serveur requis.** Ce client ne parle qu'au serveur de match de l'ADR 0010 et de son amendement (sièges seuls dans les événements, `SquadRoster`, `ServerFrame` à chaque pas, variations), fusionné dans `main` par #421 : avec un serveur plus ancien, les événements arrivent sans identifiants de joueur et l'hôte reste inconnu. Tout ce qui est dit « observé » ci-dessous l'a été contre `heroiclabs/nakama:3.42.0` et le module Go de `main` (commit `c64ad4a`, nœud `u1`).

Branchement dans `Game.App` (`App/Squad/SquadRuntime.cs`, voir [Escouade](#escouade-m5-issue-22), non compilé) : `new MatchTransport(new ProtobufMatchSocket(ProtobufMatchSocket.Connector(adresseApi, annulation => jetonValide(annulation))), clock)`, où `adresseApi` est l'adresse `http` ou `https` du serveur (port de l'API) et le second argument rend le jeton d'une session valide (rafraîchie par le SDK au besoin) à chaque connexion ou reconnexion ; puis `JoinAsync(matchId, créateurDuMatch, annulation)` avec le `match_id` de `rpc_create_squad` ou `rpc_join_squad`. À chaque pas de simulation, dans cet ordre : `Send` de la pose (et des robots pour l'hôte), puis `Update()` (qui envoie et lève `HostChanged`), puis vider `TryReceive` et passer chaque message à `RemoteEntities.Receive(message, maintenant)` et, pendant la colocalisation, à `ColocChannel.Receive`. En repli, `NakamaMatchSocket` (JSON du SDK) s'utilise de la même façon, mais il coûte plus du double du budget (ADR 0010).

- **Socket (ADR 0010, point 1).** `ProtobufMatchSocket` ouvre `ClientWebSocket` sur `/ws?format=protobuf&status=false`, jeton dans `Authorization: Bearer`, une connexion neuve à chaque `ConnectAsync`. Il code et lit lui-même les seules enveloppes `rtapi.Envelope` utiles (`cid`, `error`, `match`, `match_data`, `match_data_send`, `match_join`, `match_leave`, `match_presence_event`), octet pour octet comme Go. `RealtimeConnection` : un seul écrivain (file et tâche d'écriture), réassemblage des trames fragmentées, message texte jeté, plus de 64 Kio refusé, `Closed` levé une fois ; une exception d'un abonné est attrapée et comptée (`HandlerErrors`), la lecture continue. `match_join` et `match_leave` attendent leur réponse par `cid` (10 s) ; un refus lève `RealtimeErrorException` (5 entrée refusée, 4 match introuvable). Le match attendu est fixé AVANT l'envoi de `match_join` : Nakama envoie `SquadRoster` puis `WaveState` avant la réponse (ordre observé `MatchData:19 MatchData:9 Match(cid) MatchPresenceEvent MatchData:17`), et ces messages sont gardés. Les états partent avec `reliable` à faux. Observé (tests `EndToEnd/`, lancés avec `UNBOT_E2E_URL`) : connexion, jeton refusé, entrée, refus 5 et 4, présences, `ServerFrame` reçue et décodée, hôte connu après l'entrée et après une reprise, `WaveState` d'entrée reçu, `ColocSample` relayé avec son `match_time_s`, sortie, erreur 3 sans `cid` sur un identifiant invalide (la session reste ouverte), fermeture et nouvelle connexion. Non observés : `wss`, IL2CPP (iOS, Android), réponse aux pings du serveur.
- **Codec.** Pas de code C# généré ni de `Google.Protobuf` dans le client : `MatchCodec` (deux fichiers partiels) est le seul endroit qui connaît les numéros de champ du match. Octets identiques à ceux de Go (tests contre `MatchVectors.g.cs`), y compris les champs `optional` présents à zéro, `assist_seats` en forme compacte et les chaînes vides d'un champ répété. Un message inconnu ou mal formé (code hors contrat, octets tronqués, UTF-8 invalide, numéro de champ au-delà de 2^29 − 1, réel non fini) est compté (`RejectedMessages`) et jeté sans exception. Comme en Go : un champ inconnu est ignoré, groupes compris ; un sous-message présent deux fois est fusionné ; une valeur d'énumération inconnue est gardée brute, à repérer par `Enum.IsDefined`. Comparaison différentielle jetable avec Go (`proto.Unmarshal`) sur 44 400 messages mutés : mêmes acceptations, mêmes valeurs. Les enveloppes `rtapi` sont plus permissives que Go par construction (champs non lus sautés sans contrôle) : voir `RealtimeEnvelope.Read.cs`. `MatchErrors.CodeOf(erreur)` rend le `MatchErrorCode` d'un `MatchError` (`Unknown` pour un code ajouté plus tard).
- **Envoi (ADR 0010).** `Send` ne fait que garder la pose et les robots ; `Update`, à la fin du pas, les envoie ensemble dans un `ClientFrame` (code 20), au plus à 10 Hz, le plus récent remplaçant celui qui attend, quel que soit l'ordre des appels. Pose compacte (`position_cm`, `yaw_cdeg`, `pitch_cdeg` ; `position` et `rotation` vides, roulis perdu, siège jamais envoyé). Robots : tous en poses absolues toutes les 5 s, à chaque connexion (entrée et reprise) et à la prise d'hôte ; entre-temps, un robot changé part en `RobotDelta` depuis sa dernière pose envoyée sur la connexion, un robot jamais envoyé en pose absolue. Les événements partent tout de suite ; `shot_seq` est renuméroté à partir de 1 à chaque connexion.
- **Réception (ADR 0010).** Le transport remet chaque `ServerFrame` en poses absolues avant la file de `TryReceive` : `RobotDelta` et `PlayerDelta` s'appliquent à la dernière pose reçue de ce robot ou de ce siège sur la connexion, bases remises à zéro AVANT chaque entrée ou essai de reprise ; une variation sans base est comptée (`UnresolvedDeltas`) et jetée. Les événements groupés (`FireIntents`, `RobotsDamaged`, `Kills`, `Scores`, `Downed`) restent dans la trame, leurs identifiants de joueur remplis depuis les sièges (un siège inconnu du roster reste sans identifiant, jamais une chaîne vide dans `AssistUserIds`). `SquadRoster` (code 19) donne les sièges (`UserOfSeat`, `SeatOf`, `LocalSeat`, et `SeatOfUser` par défaut) et l'hôte ; `HostMigration.new_host_seat` désigne le nouvel hôte. Son drapeau `connected` est exposé siège par siège (ADR 0014) : `IsSeatConnected(siège)` et `SeatConnectionChanged(siège, connecté)`, levé par `Update` sur le thread de la simulation à chaque drapeau qui change entre deux rosters (un siège qui quitte le roster devient non connecté). C'est lui, et non les présences (`MemberUserIds`), qui dit si un coéquipier peut être visé. `WaveState.threat_level` (ADR 0014) est lu et écrit.
- **Fin de groupe.** Le serveur diffuse `WaveState` (`Intermission`) pendant le pas où le dernier robot est détruit, puis la `ServerFrame` de ce pas avec le dernier `KillConfirmed`. Le transport retient ce `WaveState` jusqu'à la trame suivante, livrée d'abord, ou un pas du match (1/15 s) au plus : le consommateur voit le dernier kill avant la fin du groupe. Les autres messages gardent l'ordre d'arrivée.
- **Hôte.** `HostChanged(hôte, local)` est levé par `Update`, sur le thread de la simulation, une fois par changement : l'intégration prend ou rend alors la simulation des robots ; `RemoteEntities` remet l'horloge des robots à zéro. L'hôte vient de `SquadRoster` ; le créateur ne se tient pour l'hôte que si aucun roster ne l'a désigné avant la réponse à `match_join`. Avant chaque essai de reprise, l'hôte devient inconnu (`HostChanged("", false)`), puis le roster que le serveur envoie d'abord à l'entrant le redonne.
- **Interpolation.** `RemoteEntities.Receive` passe robots et coéquipiers à `RobotInterpolator` et `TeammateInterpolator`, puis `Sample` et `TrySample` au rendu. Rendu avec 150 ms de retard (section 5) sur l'horloge de l'émetteur estimée par `RemoteClock` (minimum glissant de local moins distant sur 4 s). `tick` compte les pas de simulation de l'émetteur, 30 par seconde (ADR 0010, point 7). Interpolation linéaire et sphérique, prolongation à vitesse constante pendant 100 ms au plus (ADR 0010, point 8), puis gel.
- **Repère.** Les vues interpolées sont dans le repère de l'escouade ; les convertir au rendu avec `SquadFrames.ToLocal(vue, repère.LocalToSquad.Inverse())`, et les envois avec `SquadFrames.ToSquad` (une pose de coéquipier reçue revient au repère local par `SquadFrames.ToLocal`). Chaque conversion recopie tous les champs du message (`InCover`, `Seat`, `TargetSeat`, `ThreatLevel`…, vérifié par réflexion) ; la pose compacte (`PositionCm`, `YawCdeg`) est transformée comme la pose flottante. `ISquadFrame` sera fourni par la colocalisation QR (#22) ; d'ici là `IdentitySquadFrame` (hôte, solo) ou `FixedSquadFrame`. `SquadFrameColocalization` en fait un `IColocalizationProvider`.
- **Horloge du match et colocalisation (ADR 0011, 0012).** `MatchTransport.MatchClock` estime l'heure du match (`tick` / 15) à partir des `ServerFrame` reçues (minimum glissant sur 4 s) ; `MatchTimeSeconds` la donne maintenant. `new ColocChannel(transport, clock, transport.MatchClock)` : l'hôte publie la pose du code, `qr_side_m` et l'instant de capture de l'image AR qu'il fournit (`SendHostSample(…, instantDeCapture)`, au plus 10 par seconde), envoyé en `match_time_s` ; le nouveau joueur prend le dernier échantillon avec cet instant converti en heure locale (`TryTakeHostSample`) et date ses propres observations par `MatchClock.ToMatchSeconds`. Les latences minimales du serveur vers chacun restent dans l'écart (tests : moins de 15 ms avec la même latence et une gigue de 120 ms, leur différence sinon) ; à mesurer sur deux téléphones. Le code Go généré de `main` ne connaît pas encore `match_time_s` : le serveur le relaie comme champ inconnu (observé), en attendant sa régénération. `Game.Net` ne dépend pas de `Game.AR` : `Game.App` fera l'`IColocalizationLink` de `Game.AR.Coloc` sur ce canal.
- **Coupure.** Moins de 30 s : nouvel essai à 1, 2 puis 4 s sur le même match ; à la reprise, `Reconnected`. Au-delà : `MatchEnded(ReconnectionTimedOut)`, état Disconnected, retour au solo. Une fermeture du socket pendant l'entrée ou un essai fait échouer l'essai ; un essai qui réussit trop tard quitte aussitôt le match.
- **Threads.** `Send`, `Update` et `TryReceive` sur le thread de la simulation, comme `HostChanged` et `SeatConnectionChanged` ; `Reconnected` et `MatchEnded` peuvent venir d'un autre thread.
- **Budget (ADR 0010, point 10).** Seul ce qui est mesuré contre le serveur est dit tenu.
  - Mesuré contre Nakama par la pile complète du client (`EndToEnd/MatchBudgetTests`, charge utile WebSocket comptée sous le socket) : 4 joueurs qui bougent, envois décalés de 23 ms, 12 robots composés et placés par le serveur dont 6 mobiles, SANS événements, 20 s, quatre mesures : reçu non-hôte 16,4 à 16,5 kbit/s (15 trames/s), envoyé hôte 12,1, envoyé non-hôte 5,6. C'est la charge de base, pas le critère.
  - Le critère à deux profils d'événements est mesuré par le test du serveur (`server/internal/itest/squad_bandwidth_test.go`, clients Go) : 18,0 kbit/s reçus en profil soutenu selon la PR #421 (non relancé ici).
  - `NetworkBudgetEstimateTests` est une ESTIMATION SANS SERVEUR, sur des trames fabriquées par le test (reçu non-hôte 17,4 et 19,0 kbit/s, envoyé hôte 13,5 et 18,6, envoyé non-hôte 6,0 et 9,7) : elle ne prouve pas le budget.

Ce qui manque au contrat :

- `MatchErrorMessage.Code` est une chaîne : `MatchErrorCode` de Game.Net porte les codes de `docs/rpc.md`.
- Les positions compactes arrondissent au centimètre : l'exigence de 1 mm de l'annexe G ne tient que pour la conversion de repère (testée), pas de bout en bout.
- `WaveState` ne porte pas le numéro de pas du match : l'ordre « fin de groupe après le dernier kill » est rétabli par une attente d'un pas au plus, pas par une date.

#### H3 : ce qu'il reste à déposer

`H3CellIndexer` s'appuie sur `pocketken.H3` 4.5.0.1 (`docs/versions.md`). Les DLL ne sont pas dans le dépôt : leur compatibilité IL2CPP n'a pas pu être vérifiée ici. En attendant, `CellIndexers.Create` rend `NoCellIndexer` : la cellule est vide, le client l'omet et le serveur applique la menace 2, comme quand la localisation est refusée. Pour activer H3, déposer dans `Assets/Plugins/H3/` les assemblies `netstandard2.1` des paquets NuGet, ajouter leurs lignes dans `docs/assets-licenses.md` et définir le symbole `UNBOT_H3` (Player Settings > Scripting Define Symbols, iOS et Android) :

| Fichier | Paquet | Licence | SHA-256 |
|---|---|---|---|
| `pocketken.H3.dll` | `pocketken.H3` 4.5.0.1, `lib/netstandard2.1/` | Apache-2.0 | `ebb543fc0f28b22e03c006b697953b861d7542bf7f9f8fae70de49d5318f4e66` |
| `NetTopologySuite.dll` | `NetTopologySuite` 2.6.0, `lib/netstandard2.1/` | BSD-3-Clause | `98fa6bae8b75b5f9445236679883fa27750d990aec11e985b85b57a30c37a858` |

Puis vérifier un build IL2CPP iOS et Android avec stripping, et relancer `CellIndexerTests` dans le Test Runner. En cas d'échec, le repli de `docs/versions.md` s'applique : porter la seule conversion derrière `ICellIndexer`.

#### Tester Game.Net hors Unity

Les tests de `Assets/Game/Net/Tests/EditMode/*/` n'utilisent que NUnit et `Game.Core` : ils tournent dans le Test Runner et, sans éditeur, par `tools/check.sh net` (projets de `tools/net-pure-tests/`, qui lient ces fichiers ; job `check.sh net` de la CI). Seul le projet de tests y définit `UNBOT_H3` et référence `pocketken.H3`.

Ceux de `EndToEnd/` appellent un vrai serveur. Ils sont ignorés sans la variable `UNBOT_E2E_URL`, donc toujours par `tools/check.sh net`, qui ne la transmet pas. Ils lisent `balance/` : les lancer depuis le dépôt, ou définir `UNBOT_ROOT`. Le serveur doit être le module de `main` (ADR 0010 et son amendement, #421) : les tests du transport de match échouent contre un serveur plus ancien.

```sh
cd server && docker compose --profile module up -d --wait && cd ..
UNBOT_E2E_URL=http://127.0.0.1:7350 dotnet test tools/net-pure-tests/Tests/Game.Net.Pure.Tests.csproj   # parties jouées en temps réel, environ 2 min
cd server && docker compose down -v
```

Régénérer les vecteurs H3 (Go, version de `docs/versions.md`) : `cd client/Assets/Game/Net/Tests/H3Vectors~ && go run . > ../EditMode/Cells/H3Vectors.g.cs`.

### Boucle de jeu M2

Le build de test de M2 : scan, un Soldat en formes simples, tir du joueur, règle de couverture, HUD brut. La logique est dans du C# pur testé hors Unity ; les vues sont minces.

| Chemin | Rôle | État |
|---|---|---|
| `Assets/Game/Presentation/Core/` | `HudModel`, `TextTable` (clés fr/en), `ThreatIndicators` et `ScreenProjection` (flèches), `RobotViewModel` (pose, animation, laser, interpolation), `FixedStepClock`, `InputMapper`, `PresentationSettings` | C# pur, compilé et testé hors Unity contre la vraie simulation et les vrais `balance/*.json`. Pas encore par Unity. |
| `Assets/Game/App/Core/` | `AppFlow` (Démarrage → Avertissement → Permissions → Jeu), `AppRuntime` (rien ne démarre avant le consentement), `GameSession` (composition de la simulation et des modèles, pause et reprise), `M2TestBackend` (un Soldat par groupe), `IArWorldSource`, `IGameEventListener` | Idem, avec le test de bout en bout du critère M2 (salon de test, un Soldat, bibliothèque) et celui du backend de test (un Soldat à chaque groupe). |
| `Assets/Game/Presentation/*.cs` | `RobotView`, `WorldViews` (robots et objets), `SceneShapes`, `PresentationAssets`, `HudView` (UI Toolkit par code), `InputView` | Écrit sans éditeur, **jamais compilé ni exécuté**. |
| `Assets/Game/Presentation/Materials/`, `Resources/PresentationAssets.asset` | Matériaux URP Lit (métal, lumière émissive) et Unlit (laser), en YAML, et l'asset qui les référence | Écrits à la main sur le modèle de `Lit.mat` d'URP (branche `6000.3/staging` de Unity-Technologies/Graphics), **jamais importés par Unity**. |
| `Assets/Game/App/AppBootstrap.cs`, `UnityAppServices.cs`, `ArWorldSource.cs` | Composition, permission caméra et réglages de l'application, `PlayerPrefs`, lecture de `balance/` ; adaptateur de `Game.AR.ArWorld` | Idem. `ArWorldSource.cs` ne compile qu'avec la pile #11 fusionnée. |
| `Assets/Game/App/Editor/BalanceSync.cs` | Copie les sept fichiers de `../balance/` vers `Assets/Game/App/Generated/Resources/Balance/` à l'ouverture, avant chaque build, et par **Unbot > Synchroniser balance/** ; un message par fichier absent | Idem. `Generated/` et son `.meta` sont ignorés par `client/.gitignore` : `balance/` reste la seule source. |

Règles tenues par le code :

- **Rien avant le consentement.** `AppFlow` ne donne un `Consent` qu'une fois l'avertissement accepté (version de l'application mémorisée : il revient après chaque mise à jour) et la caméra accordée. `AppRuntime` ne crée qu'à ce moment le rig AR, donc la session AR (sur Android, `ARCoreSessionSubsystem` demanderait sinon la caméra lui-même, par-dessus l'avertissement), et le backend : aucune authentification ni aucun appel réseau avant. Entre le consentement et le monde prêt : écran de scan et sa consigne. Caméra refusée : écran bloquant ; **Ouvrir les réglages** lance sur Android l'intent `android.settings.APPLICATION_DETAILS_SETTINGS` (non confirmé sur appareil ; en cas d'échec, l'erreur est journalisée et le texte de l'écran guide le joueur), sur iOS `app-settings:`. Demande système fermée sans réponse : retour à l'explication.
- **Backend du build de test.** `M2TestBackend` par défaut : chaque groupe est UN Soldat, sans objet ; aucun réseau, aucun score (« score non enregistré »). Avec un asset `NakamaConfig` dans un dossier `Resources/`, `RpcBackend` à la place, sauf si le symbole `UNBOT_M2_TEST` est défini (Player Settings > Scripting Define Symbols), qui force le mode test M2.
- **Pause.** Le bouton du haut met en pause ou reprend ; **Reprendre** sur l'écran de pause reprend en un appui, pause du joueur comme pause de sécurité (dont la cause doit avoir cessé).
- **Pas de localisation en M2.** La cellule est vide, le serveur applique la menace par défaut (2). `CellIndexers.Create` sera branché avec M4.
- **Pas de VContainer.** Une scène, une poignée d'objets construits dans `AppBootstrap` : un conteneur n'apporterait rien ici.
- **Pas à pas.** `GameSession.Tick` compte les pas de 1/30 s dus par la même règle qu'`Advance` et exécute chacun, pour que l'affichage interpole entre les deux derniers pas (rendu à 60 Hz). Les fronts d'entrée vont au premier pas seulement.
- **Occlusion et matériaux.** Sur téléphone, `ARCameraBackground` applique l'occlusion d'`AROcclusionManager` (documentation d'AR Foundation 6.3.5, « Configure occlusion »). Les robots doivent être **opaques et écrire la profondeur**. Hors éditeur, URP ne fournit pas de matériau par défaut et `Shader.Find` peut rendre `null` : les formes prennent les matériaux de `Presentation/Materials/` (Lit et Unlit par GUID, `_Surface` = 0, `_ZWrite` = 1, file 2000, `_EMISSION` pour la lumière), embarqués par `Resources/PresentationAssets.asset`. Asset absent : un message d'erreur, robots magenta, aucune exception.
- **Silhouette.** Remplacée en M3 par les quatre modèles générés : voir [Robots (M3)](#robots-m3).
- **Son et haptique.** Routage pur par `FeedbackRouter` (M3, voir [Écrans et HUD](#écrans-et-hud-m3)) ; sons des robots synthétisés (lot #13, [Robots (M3)](#robots-m3)), joués par `SynthFeedbackOutput` que `Game.App` branche, comme ceux du joueur (`PlayerSounds` : trois armes, rechargement, impact sur le décor, dégâts, soin, ramassage, niveau, relève).

Tester le cœur pur hors Unity : un projet .NET calqué sur `tools/net-pure-tests/` lie `Presentation/Core` et `Presentation/Tests/EditMode/Core`, un autre `App/Core` et `App/Tests/EditMode/Core` (zones `tools/check.sh presentation` et `app`, apportées par devops). Les tests retrouvent `balance/` depuis le chemin de leur propre source : ni `UNBOT_ROOT` ni dossier de lancement à fournir quand ils tournent depuis le dépôt.

#### Obtenir le build de test de M2

Dans l'ordre, avec l'éditeur 6000.3.29f1 :

**Ordre de fusion** : la pile #11 (`ArWorld`, sommet `client/11-monde-23b`) AVANT la pile #12. `ArWorldSource.cs` et `AppBootstrap` utilisent `ArWorld` et `ArRig.World` : sans la pile #11, `Game.App` ne compile pas. Aucun symbole ni aucune modification de code n'est à faire à la main.

1. Faire la [Première ouverture](#première-ouverture) ci-dessous.
2. Corriger les erreurs de compilation des fichiers marqués « non compilé » (vues, `AppBootstrap`, `UnityAppServices`, `ArWorldSource`, `PresentationAssets`, `BalanceSync`). Vérifier que les trois matériaux de `Presentation/Materials/` s'ouvrent avec le shader URP Lit ou Unlit (pas magenta) et que `PresentationAssets` les référence.
3. Lancer **Unbot > Synchroniser balance/** et vérifier que `Assets/Game/App/Generated/Resources/Balance/` contient les sept fichiers JSON. En CI, lancer `-executeMethod Game.App.Editor.BalanceSync.SyncOrFail` avant les tests : sans ces copies, `AppBootstrap` journalise « Réglage absent du build » et le test PlayMode de la scène échoue.
4. Créer un asset **Panel Settings** (Create > UI Toolkit > Panel Settings Asset) nommé `HudPanelSettings` dans un dossier `Resources/` de `Assets/Game/App/`, avec le thème par défaut que l'éditeur propose : sans thème, les textes du HUD risquent de ne pas s'afficher. Échelle conseillée : *Scale With Screen Size*, 1080 × 1920, *Match* 0,5.
5. Ne PAS ajouter d'asset `NakamaConfig` pour le test humain de M2 : sans lui, `M2TestBackend` donne un Soldat à chaque groupe (« score non enregistré »). Avec lui, définir `UNBOT_M2_TEST` pour garder le mode test.
6. Lancer les tests EditMode et PlayMode, puis Play avec XR Simulation.
7. Build Android (ARCore) et iOS (ARKit), installer sur un téléphone.

#### Ce qu'il faut observer sur appareil

Rien de ce qui suit n'a été observé. À noter dans `docs/device-tests/` :

1. Premier lancement : avertissement (quatre règles), puis explication de la caméra, puis demande système, et **aucune demande de caméra ni image avant d'avoir accepté l'avertissement**. Refus : écran bloquant ; **Ouvrir les réglages** ouvre la page de l'application. Second lancement : directement le jeu.
2. Scan : le pourcentage monte en balayant le sol ; le combat commence après 4 m² et 3 s ; conseil après 15 s si le sol n'est pas trouvé.
3. Un Soldat, et un seul à chaque groupe, tombe du haut et grandit : engin sombre à chenilles, bandeau capteur et cœur orange, **aucune silhouette humaine** (ni tête, ni bras).
4. Il vise : laser jaune du canon vers le téléphone ; flèche rouge au bord de l'écran s'il est hors champ.
5. **Critère M2** : accroupi ou caché derrière un canapé ou une voiture pendant la visée, le tir est bloqué, l'icône « À couvert » est visible et la vie ne baisse pas. À découvert, la vie baisse et une flèche blanche montre le tireur.
6. Le Soldat est masqué par les meubles réels placés devant lui (occlusion, appareils de niveau A ou B).
7. Tir : le bouton côté pouce tire, le réticule s'ouvre, les munitions baissent, le rechargement s'affiche ; un tir à travers un meuble ne touche pas ; à découvert, le Soldat est détruit (rétrécit et disparaît), le score s'affiche.
8. Pause (bouton du haut) : tout s'arrête ; **Reprendre** en un appui. Marcher vite ou masquer la caméra : pause de sécurité avec sa raison ; une fois la cause disparue et le joueur arrêté depuis 1 s, **Reprendre** en un appui.
9. Fluidité : 60 images/s visées, aucun à-coup des robots.

### Écrans et HUD (M3)

Tous les écrans de l'annexe C, le HUD de combat complet, les traductions et le routage du son et de l'haptique (issue #14). Même découpage que M2 : la logique dans du C# pur testé hors Unity (`tools/check.sh presentation` et `app`), des vues minces **écrites sans éditeur, jamais compilées ni exécutées**.

| Chemin | Rôle |
|---|---|
| `Presentation/Core/TextKey.cs`, `FrenchTexts.cs`, `EnglishTexts.cs`, `TextTable.cs` | Clés et tables par langue ; français si la langue du système est le français, **quel que soit le pays** (fr-FR, fr-CA, fr-BE…), sinon l'anglais, ou langue imposée par les réglages. Les tests lisent les sources de `Presentation/` et `App/` (vues comprises) : une clé utilisée et non déclarée, une clé orpheline, une clé absente d'une langue font échouer ; `HardcodedTextTests` refuse tout littéral contenant une lettre dans les vues (liste blanche justifiée), et les aides des vues lèvent une exception sur une clé inconnue (`TextTable.Require`). |
| `Presentation/Core/CombatHud.cs`, `StreakFeed.cs` | Sélecteur des trois armes (débloquée, prêtée, verrouillée avec son niveau), zoom, marqueurs d'objets avec leur distance, vague, robots restants, entracte ; messages brefs (niveau, déblocage, objet ramassé), meilleurs kills de la série et record pour l'écran de fin de série : « Nouveau record ! » seulement quand le serveur a accepté le résumé qui porte la mort, « à confirmer » avant, retiré sur un refus. Les messages brefs passent par une file. Rien de ce qui tourne par image n'alloue (`PerFrameAllocationTests`, et `Is.Not.AllocatingGCMemory()` dans Unity). |
| `Presentation/Core/ScreenNavigator.cs` et écrans | Navigation (chaque écran a un parent fixe), `SettingsScreen`, `ZoneInfo`, `Credits`, `ProfileScreen`, `LeaderboardScreen`, `ConnectionScreen` (écran Démarrage), `AccountScreen`. |
| `Presentation/Core/PlayerSettings.cs`, `FeedbackRouter.cs` | Réglages du joueur gardés sur l'appareil ; événement de jeu → son et haptique (sons du lot #13) ; sur haut-parleur, tous les tirs (joueur et robots) réduits (ADR 0009) ; son de visée coupé quand le robot est détruit, à la pause et à la mort. |
| `App/Core/AppScreens.cs`, `AppRuntime`, `DeferredAccountService` | ADR 0009 : aucun appel réseau avant l'avertissement et les permissions (test qui compte les appels) ; Réglages, Compte, Confidentialité et Licences atteignables sans session, dès l'avertissement, les autres menus en pause seulement ; le compte ne se connecte qu'à l'export ou la suppression, avertissement accepté ; après la suppression, tout s'arrête jusqu'à « Recommencer ». |
| `Presentation/HudView.Combat.cs`, `MenuView.cs`, `App/AccountServices.cs`, `App/AppBootstrap.cs` | Vues UI Toolkit par code et composition. Non compilées. |

Choix à valider par l'humain :

- **Pas d'écran d'accueil ni de carte.** Le monde est permanent, sans menu de partie, et la carte du monde est hors v1 (section 1). L'« accueil » est l'écran Démarrage (logo, connexion, offre du hors connexion) ; les menus (Profil, Classements, Zone, Escouade, Réglages) s'ouvrent depuis la pause ; « Zone » montre la menace de la cellule, sans carte.
- **Connexion après l'avertissement** : ordre de l'ADR 0009 (Démarrage, avertissement et permissions, connexion).
- **Boutons du HUD.** Armes et rechargement sont des `Button` à action ; tir et zoom des éléments simples, car le `Clickable` d'un `Button` arrête l'appui avant tout rappel `PointerDownEvent` (`InputView`). Le zoom est une bascule (une main).
- **Export.** Le fichier écrit dans `persistentDataPath` est inaccessible au joueur : son contenu s'affiche dans l'écran Compte, avec **Copier les données** (`GUIUtility.systemCopyBuffer`). La feuille de partage du système n'existe pas en standard dans Unity 6000.3 : il faudrait un greffon natif (décision humaine).
- **Écouteurs.** `FeedbackRouter.Headphones` reste faux (tirs réduits) : Unity n'expose pas la sortie audio. Android : `AudioManager.getDevices` par `AndroidJavaObject` ; iOS : `AVAudioSession.currentRoute`, greffon natif (décision humaine).
- **Mise à jour.** « Version périmée » propose **Mettre à jour** vers `StoreLinks` (`ConnectionScreen.cs`) : URL vides à compléter quand les fiches existeront ; le bouton est inactif d'ici là.
- **Escouade** : voir [Escouade (M5, issue #22)](#escouade-m5-issue-22).
- **Liaison Apple et Google** : « pas encore disponible ». Le transport sait lier un jeton, mais Sign in with Apple et Google Sign-In sont des services tiers à décider.
- **Textes juridiques** : l'avertissement et la confidentialité sont des brouillons, marqués « BROUILLON » à l'écran et dans `FrenchTexts.cs`.
- **Valeurs d'interface** (`PresentationSettings`) : tirs à 50 % du volume sur haut-parleur, messages brefs de 2,5 s, offre du hors connexion après 5 s (annexe C).

À vérifier dans l'éditeur, puis sur appareil (rien n'a été observé) :

1. Compilation de `HudView.Combat.cs`, `MenuView.cs`, `InputView.cs`, `AccountServices.cs` et `AppBootstrap.cs`, sans avertissement.
2. Premier lancement avec un `NakamaConfig` : avertissement (marqué brouillon), caméra, puis « Connexion au serveur… » ; serveur arrêté : après 5 s, **Jouer hors connexion** et **Réessayer**. Aucune requête réseau avant la fin des permissions (proxy ou journal du serveur). **Réglages** s'ouvre depuis l'avertissement, les permissions, la caméra refusée et la connexion.
3. Combat : les trois cases d'armes **répondent au toucher** (verrouillée avec son niveau, prêtée après une caisse), **Recharger** aussi, le bouton **Zoom** avec le fusil de précision seulement, qui bascule le zoom d'une touche, les marqueurs « Soin · 6 m » qui suivent l'objet ou restent au bord de l'écran, la vague et les robots restants, le compte à rebours de l'entracte, les messages brefs.
4. Mort : compte à rebours, score de la série, meilleurs kills, « Record à confirmer » puis « Nouveau record ! » à la réponse du serveur ; serveur coupé à la mort : reste « à confirmer ».
5. Pause : boutons des cinq menus ; chaque écran s'ouvre et **Retour** ramène ; **Reprendre** ferme tout.
6. Réglages : le volume, les vibrations, la langue (les textes changent aussitôt), la main (gaucher : tir, rechargement, armes et munitions passent à gauche). Les réglages survivent à un redémarrage.
7. Compte : l'export affiche les données et **Copier les données** les met dans le presse-papiers ; **Supprimer mon compte** ouvre la confirmation, **Supprimer définitivement** supprime le compte, arrête le jeu et n'affiche plus que **Recommencer avec un nouveau compte**, qui relance l'application.
8. Le texte reste lisible (taille, contraste blanc sur fond sombre) sur un petit écran ; la police Inter n'est pas encore là.

### Sécurité des joueurs (M3, issue #15)

Ce que la section 7 demande au client, où c'est fait et quel test le tient. La logique est en C# pur (`tools/check.sh presentation` et `app`) ; les vues (`HudView.cs`, `AppBootstrap.cs`) sont **écrites sans éditeur, non compilées**.

| Exigence (section 7) | Où | Tests |
|---|---|---|
| Avertissement au premier lancement et après chaque mise à jour, quatre règles | `Presentation/Core/SafetyWarning.cs` (texte de l'écran, ordre de la section 7, mention « BROUILLON »), `App/Core/AppFlow.cs` (version de l'application ET version du contenu, l'empreinte `SafetyWarning.ContentHash()` des textes, mémorisées : un texte modifié remontre l'écran sans version à tenir à la main) | `SafetyWarningTests` (règles, ordre, brouillon, empreinte des textes), `AppFlowTests` |
| Pause au-dessus de 15 km/h pendant 3 s, reprise manuelle | Détection : `Game.Core` (`SafetyMonitor`). Client : « Reprendre » permis seulement après 1 s continue sous le seuil (`HudModel.ResumeSettleSeconds`, constante technique), quelle que soit la raison de la pause (une perte de suivi brève en roulant ne lève plus la garde), consigne « Arrêtez-vous pour reprendre » (`HudModel.CanResume`, `ResumeHintKey`) ; le temps compte aussi pendant la pause du joueur ; un appui fait trop tôt n'est pas gardé (`GameSession.Resume`). `Game.Core` garde la raison « vitesse » tant que le joueur roule (PR `core/` séparée) | `SafetyPauseTests`, `HudStateTests` (21,6 km/h et suivi coupé 0,5 s ; 15 ± 0,3 km/h sans clignotement) |
| Pause si le suivi AR est perdu ou si la lumière manque | `ArPlayerPose` (`ARSession.state`, `LightGate`), `HudModel` | `SafetyPauseTests` (entrée, appui ignoré, aucune reprise d'elle-même, un appui pour sortir) |
| Aucune reprise involontaire | Le bouton pause ne lève jamais une pause de sécurité (`GameSession.TogglePause`) ; l'arrière-plan (`OnApplicationPause`) met en pause du joueur (`GameSession.Suspend`) | `SafetyPauseTests` |
| Rappel de pause après 30 min de jeu | Émis par `Game.Core`, affiché 8 s par `HudModel` | `SafetyPauseTests.The_break_reminder_is_shown_after_thirty_minutes_of_play` |
| Volume des tirs réduit sur haut-parleur | `FeedbackRouter` (ADR 0009), facteur de `balance/safety.json` | `FeedbackRouterTests` |
| Niveau C : message au premier lancement | `App/Core/TierNotice.cs` : sur l'écran de scan de la première session de niveau C, retenu comme lu au début du combat, sur une plaque ; il dit que seuls murs et grands meubles protègent et cachent les robots | `TierNoticeTests` |

Hors de ce lot : sortir de la zone jouable n'est pas une pause de la spec ; les objets à 50 m au plus sur le sol détecté relèvent de `Game.Core` et de `ArWorldGeometry`.

### Accessibilité (M3, issue #15)

Chaque exigence de la section 7 (et de l'annexe C pour la main dominante), où elle est tenue, et le test qui la porte. Vues non compilées : la taille réelle des textes et des boutons reste à constater sur appareil.

| Exigence | Où | Tests |
|---|---|---|
| Chaque signal sonore de visée doublé d'un indicateur visuel directionnel au bord de l'écran | `ThreatIndicators` : flèche rouge hors du cadre, marque rouge plus petite (`AimingInView`) au bord, du côté du robot, quand il est dans le cadre ; indépendant du volume ; contour noir opaque et liseré blanc (`HudPalette.ArrowOutline`, `AimArrowInnerOutline`), force lue à la taille, pas à la transparence | `AimIndicatorTests` (pour chaque son de visée, un indicateur du même robot, du bon côté, au bord ; aussi son coupé), `ThreatIndicatorsTests` |
| Jouable à une main | Commandes en bas côté pouce, zoom en bascule d'un appui (`InputMapper`), aucun geste à deux doigts | `InputTests` (zoom en bascule) ; placement : vue, non vérifié |
| Gaucher (annexe C) | `PlayerSettings.Hand`, `HudView.SetControlsOnLeft` | `PlayerSettingsTests`, `InfoScreensTests` |
| Retour haptique sur les tirs et les dégâts ; vibrations désactivables | `FeedbackRouter` (léger au tir, fort au dégât, double à la mort), `PlayerSettings.Haptics` | `FeedbackRouterTests` |
| Laser et barre de vie lisibles pour les daltoniens | `HudPalette` : contrastes de luminance vérifiés en vision normale, protanopie, deutéranopie, tritanopie (Machado 2009). Deux couleurs corrigées : barre de vie (2,88:1 avec son rail pour un deutéranope) et flèche rouge (2,99:1 avec la blanche). Fonds testés : blanc, gris clair, gris moyen, noir, métal des robots ; les flèches ont un contour (la rouge seule faisait 1,04:1 sur le gris moyen), le laser un halo sombre trois fois plus large (`HudPalette.LaserHalo`, le jaune seul faisait 1,3 à 1,5:1 sur fond clair) | `ColorVisionTests` (et laser identique à `RobotLaser.mat`, comparé en nombres) |
| Contraste des textes | Fond des panneaux à 85 % (55 % donnait 2,1:1 sur un mur blanc), plaques sombres sous les textes posés sur la caméra, libellé sombre sur le bouton de tir orange | `ColorVisionTests` (4,5:1 au moins, mélange en RGB linéaire, pire cas) |
| Taille du texte | `PlayerSettings.TextScale` (100, 125, 150 %), Réglages, appliquée à tous les textes des vues | `TextScaleTests` |
| Textes en français et en anglais | `TextTable`, `FrenchTexts`, `EnglishTexts` | `TextTableTests`, `HardcodedTextTests` |

### Robots (M3)

Les quatre robots de la section 2, leurs animations, leurs effets et leurs sons (issue #13). **Aucun asset binaire** : maillages, animations et sons sont calculés par du C# pur dans `Presentation/Core/Robots/` et `Presentation/Core/Audio/`, testé hors Unity (`tools/check.sh presentation`) ; les vues Unity ne font que recopier le résultat et sont **écrites sans éditeur, jamais compilées par Unity** (compilées seulement contre des bouchons de `UnityEngine` dans un prototype jetable).

| Chemin | Rôle |
|---|---|
| `Core/Robots/MeshBuilder.cs`, `RobotModel.cs`, `RobotModels.cs` | Pavés, prismes et gemmes à normales plates, faces avant dans l'ordre de Unity (testé triangle par triangle) ; un modèle par type en segments rigides (corps, pattes, rotors, canon, caisson), toutes cotes tirées de `balance/robots.json`. |
| `Core/Robots/Silhouette.cs` | Filet contre un buste humain, géométrie seule (voir plus bas). |
| `Core/Robots/RobotAnimator*.cs`, `Debris.cs` | Animation choisie par l'état de l'annexe B : largage (chute de 1,5 m au moins, posé à `arrival.invulnerable_s`, l'instant où `Game.Core` le rend touchable, puis tassement sur les genoux, yeux qui s'allument), marche à quatre pattes par paires diagonales ou trépied, chenille, vol stationnaire incliné selon la vitesse, mise à couvert à l'arrêt seulement (les pattes plient au genou, pieds au sol, corps et point faible immobiles), visée (yeux qui pulsent de plus en plus vite), recul à chaque balle de la rafale, éclat d'impact, destruction en éclats déterministes dont aucun sommet ne passe sous le sol. |
| `Core/Robots/RobotEffects.cs` | Laser qui s'épaissit avec la visée, éclair de bouche au bout du canon (plus gros pour un tir plus lourd), impact (plus gros, orange et plus long sur le point faible), souffle et seize éclats. |
| `Core/Audio/PlayerSounds.cs` | Sons du joueur synthétisés : trois tirs distincts entre eux et de ceux des robots, rechargement en deux temps, impact sourd sur le décor, coup grave des dégâts, arpèges du soin et du niveau, blip du ramassage, montée de la relève. Ils passent avant les sons des robots dans `VoicePool`. |
| `Core/Audio/SoundBuffer.cs`, `RobotSounds.cs` | Sons synthétisés : tir par type, visée qui monte sur le temps de visée du type, atterrissage, pas mécaniques (aucun pour l'Éclaireur), explosion sur la durée de l'état Détruit, impact sur blindage et sur point faible. Déterministes, crête fixe sous 1, aucun écrêtage. |
| `Core/FeedbackRouter.cs` | Chaque retour de robot porte son type ; `IsShot` est la seule règle des tirs réduits sur haut-parleur, au facteur `speaker_volume_factor` de `balance/safety.json`, testée pour les trois armes du joueur et les quatre robots (ADR 0009). |
| `RobotMeshes.cs`, `RobotView.cs`, `WorldViews.cs`, `SynthFeedbackOutput.cs` | Vues : un `Mesh` par segment et par type (trois sous-maillages : métal, blindage, lumière), intensité de la lumière par `MaterialPropertyBlock`, effets en gemmes et pavés, clips créés par `AudioClip.Create` pendant le scan (`PrepareNext`, un par image), un seul clip pour l'atterrissage, l'explosion et les impacts, voix attribuées par `VoicePool` (libre d'abord ; un pas ne coupe jamais un autre son). |

Silhouettes, lisibles à 10 m (test : 40 px au moins sur un écran de 1080 px couvrant 50°, hypothèse à vérifier) :

- **Éclaireur** : drone plat, gemme du point faible qui flotte au-dessus d'un anneau octogonal, quatre bras qui montent vers quatre rotors, barre de capteur devant, canon court sur console.
- **Soldat** : marcheur à quatre pattes d'insecte (genou plus haut que la hanche), mât central, cage à quatre montants d'angle autour du point faible, fusil sous la cage.
- **Brute** : engin sur une seule chenille large, caisson bas, baie du point faible ouverte entre quatre montants minces sous le toit, fusil à deux canons, cheminées.
- **Tireur d'élite** : trépied haut et grêle à genoux, canon très long, tête de capteurs de 52 cm (plateau, deux boîtiers suspendus, parabole couchée, lunette, antenne) sur laquelle repose la gemme : plus large qu'une épaule humaine, rien d'un visage.

**Jamais humain : la revue humaine fait foi.** La règle de la section 7 repose sur la revue, par un humain, des captures de chaque robot (liste plus bas). `Silhouette` n'est qu'un **filet** contre les régressions grossières : il ne lit que les boîtes englobantes des volumes, pas les rôles que le générateur leur donne, et cherche un buste humain sous 24 lacets autour du centre de masse : un tronc plus haut que large, une tête posée dessus à ses proportions (jugée par rapport au tronc, pas aux bras), et deux bras, chaînes de volumes distinctes partant des deux côtés du tronc à hauteur d'épaule, hors sol, sans symétrie exigée. Les appuis ne comptent plus. Figures témoins reconnues : humain debout, bras tendus comme un tireur, bras en deux segments, pose en T, un bras tendu et l'autre le long du corps, tête de 32 cm, tourné de 30° ou de 90°, décalé de 0,3 m, sur un socle, torse sur trépied ou sur chenille, centaure, humain volant. Rejetées : sans bras, un seul bras, sans tête, coupole plus large que le tronc, « bras » qui vont au sol (araignée), arceau d'une seule pièce. Aucun robot n'est reconnu ; mesuré : la Brute a un tronc, une tête et un seul bras, l'Éclaireur et le Tireur d'élite un tronc seul, le Soldat rien ; aucun ne se tient sur deux appuis (0, 4, 1 et 3).

**Budget.** 600 triangles au plus par modèle (mesuré : Éclaireur 396, Soldat 352, Brute 328, Tireur d'élite 336) et 218 pour les effets d'un robot (plafond 400) : 12 robots prennent au plus 12 000 triangles, la moitié des 60 000 de la section 4 reste au décor.

**Point faible.** La gemme lumineuse, sur sa propre surface (un impact ne fait briller qu'elle, pas les yeux), est centrée exactement sur la sphère touchable de `Game.Core` (`RobotBody.WeakPointOf`), à son rayon. Rien du robot ne la cache : 13 rayons visent son disque apparent depuis 24 lacets, à 3 et 6 m, yeux à 1,6 m (debout) et 1,3 m (baissé), Éclaireur à ses deux hauteurs de vol ; au moins 5 arrivent sur elle sous chaque angle (mesuré, pire vue : Éclaireur 6, Soldat 8, Brute 8, Tireur d'élite 7). Joueur accroupi (1,1 m) juste devant le Tireur d'élite : son canon passe devant la gemme. Animée, elle ne s'en écarte jamais de plus d'un quart de rayon tant que le robot est touchable (largage après `invulnerable_s`, marche, mise à couvert, visée, tir, sous sept lacets : `WeakPointTrackingTests`).

**Hors du cylindre touchable.** `Game.Core` ne touche que le cylindre du corps (rayon r) et la sphère du point faible. Seuls en sortent les pieds, la chenille et les rotors (jusqu'à 1,47 r, Soldat) et les canons : celui du Tireur d'élite, signe distinctif raccourci à 0,4 de la hauteur, va jusqu'à 2,63 r ; une balle qui ne touche que ces pièces ne compte pas. Tout le reste tient dans 1,15 r (test sommet par sommet).

**Divers.** Le laser part du bout du canon affiché (lacet et recul compris). Les rotors tournent d'au plus 0,4 de leur période de symétrie par image (pas de rotation apparente à l'envers). Les maillages remplacés après un changement de réglages sont détruits dès que la scène n'a plus de robot.

**Sol.** Les pièces de la destruction sont bornées par le sommet le plus bas de chaque pièce tournée, et les éclats par leur demi-diagonale (`Size·√3/2`) : les tests vérifient chaque sommet et chaque coin, à chaque image.

**Branchements dans `Game.App`.** `AppBootstrap` crée `SynthFeedbackOutput` au démarrage, en prépare un clip par image hors partie (scan, menus), le donne au `FeedbackRouter` de la session et ce routeur à `WorldViews.Feedback` (pas, atterrissage). `GameSession.Tick` remet chaque `RobotHit` à `Robots.ObserveHit` (impact placé là où la balle a touché ; testé de bout en bout) et expose `AnimationSeconds`, le temps de jeu de l'image : zéro en pause du joueur ou de sécurité, ce qui fige les robots (`WorldViews.Apply` ne lit plus `Time.deltaTime`).

À vérifier dans l'éditeur (rien n'a été observé) :

1. Compilation de `RobotMeshes.cs`, `RobotView.cs`, `WorldViews.cs` et `SynthFeedbackOutput.cs`, sans avertissement.
2. Mode Play avec XR Simulation : les quatre types apparaissent (forcer chaque type au besoin) ; aucune face inversée (on ne voit pas l'intérieur des volumes), métal sombre, blindage un peu plus clair, yeux et point faible orange lumineux.
3. Lumière par `MaterialPropertyBlock` : le point faible flamboie à l'impact, les yeux s'éteignent à la destruction. Le bloc de propriétés sort ces rendus du SRP Batcher : relever le coût dans le Frame Debugger avec 12 robots.
4. Sons : chaque événement a son son, spatialisé ; le signal de visée s'arrête à la pause, à la destruction et au tir ; pas de craquement au début ni à la fin d'un son. Pas d'à-coup à la synthèse : les 25 clips (15 des robots, 10 du joueur) sont prêts avant le combat (préparés pendant le scan).
5. Profiler : 12 robots, moins de 60 000 triangles affichés, aucune allocation par image dans `WorldViews`.

À vérifier sur appareil, captures d'écran attendues dans `docs/device-tests/` :

1. Une capture de chaque type à 3 m et à 10 m, de face, de trois quarts, de profil et de dos, joueur debout : silhouettes distinctes, **aucune forme humaine** (c'est cette revue qui fait foi, pas `Silhouette`), point faible visible sous chaque angle. À regarder en priorité : le Tireur d'élite de face (tête de capteurs de 52 cm, canon à hauteur d'épaule), la Brute de face (caisson, gemme, montants : le filet lui trouve tronc, tête et un bras), l'Éclaireur en vol à hauteur des yeux.
1. Soldat et Tireur d'élite à couvert : seules les pattes plient, la gemme ne bouge pas.
2. Largage : le robot tombe d'au moins 1,5 m, touche le sol à 0,5 s avec le son d'atterrissage, se tasse sur les genoux.
3. Marche du Soldat et du Tireur d'élite (pattes qui se lèvent, pieds au sol, pas audibles mais discrets), chenille de la Brute, vol incliné de l'Éclaireur.
4. Visée : laser qui s'épaissit, signal qui monte jusqu'au tir ; rafale de trois éclairs du Soldat ; tir de la Brute qui secoue l'engin.
5. Tir du joueur sur le point faible : éclat orange plus gros que sur le blindage, son distinct.
6. Destruction : souffle orange, éclats qui retombent sans passer sous le sol, son d'explosion d'une seconde.
7. Sur haut-parleur, les tirs des robots sont nettement moins forts que l'explosion ; avec des écouteurs (quand `Headphones` sera renseigné), au même niveau.
8. 12 robots à l'écran sur un téléphone milieu de gamme de 2022 : 30 images/s au moins.

### Escouade (M5, issue #22)

Ce qui manquait pour jouer [`docs/device-tests/M5.md`](../docs/device-tests/M5.md) : l'écran Escouade, le lien profond, la simulation des robots par l'hôte, leur affichage chez les autres et la reprise après une migration (section 5, ADR 0008 à 0012 et 0014). La logique est en C# pur testé hors Unity (`tools/check.sh app` et `presentation`) ; les adaptateurs vers `Game.Net` et `Game.AR` sont du C# sans Unity, testés pendant l'écriture par un projet .NET jetable qui liait les assemblies pures de `Game.Net` et `Game.AR` ; le reste est **écrit sans éditeur, jamais compilé par Unity ni exécuté**.

| Chemin | Rôle | État |
|---|---|---|
| `Presentation/Core/SquadScreen*.cs` | Écran Escouade : créer (QR d'entrée, « ne bougez pas »), un jeton par joueur (usage unique, renouvelé 10 s avant expiration, réessayé toutes les 2 s au plus, retiré à l'expiration), code de resynchronisation après chaque entrée (ADR 0015, point 2), rejoindre par lien (`rpc_join_squad` puis le match), refus expliqués (escouade complète, code déjà servi ou expiré, serveur injoignable, entrée déjà en cours, autre escouade, resynchronisation pendant une reprise ou reçue par l'hôte), étapes de l'alignement, resynchroniser, quitter, retour au solo après 30 s sans connexion, saisie du lien en repli ; suit l'hôte du serveur (membre aligné promu : codes avec un jeton de `rpc_create_squad` ; créateur destitué : plus de code) ; membres nommés par leur pseudonyme (ADR 0015, point 1) | Pur, testé (`SquadScreenTests`, `SquadTokenTests`, `SquadJoinTests`, `SquadMigrationTests`) |
| `Presentation/Core/SquadHud.cs`, `HudModel.cs` (`Squad`), `HudView` (`ApplySquadMarkers`) | HUD d'escouade : vie, armes, couverture et série lues sur la session ; à terre, compte à rebours et relève ; marqueurs des coéquipiers (nom, distance, relève) ; la pause reste celle de la sécurité | Modèles purs, testés (`SquadHudTests`) ; vue non compilée |
| `App/Core/Squad/SquadLinks.cs`, `SquadLinkTarget.cs` | Liens `unbot://squad/1/<match>/<jeton>` et `/resync` : décodés à l'arrivée, gardés jusqu'au consentement (ADR 0009), le plus récent seul ; une resynchronisation n'appelle jamais `rpc_join_squad` et n'est acceptée que d'un membre connecté du même match ; un lien d'entrée du match en cours ne consomme pas le jeton | Pur, testé |
| `App/Core/Squad/DeepLinkManifest.cs`, `App/Editor/DeepLinkSetup.cs` | Schéma déclaré : iOS par `PlayerSettings.iOS.iOSUrlSchemes` (appelé par `ProjectSetup.Apply`), Android par un filtre d'intention `VIEW`/`BROWSABLE` ajouté à l'activité de lancement du manifeste de `unityLibrary` | Transformation du manifeste testée ; le rappel Gradle non compilé |
| `App/Core/Squad/SquadSafety.cs`, `SquadHudSource.cs`, `SquadFrameSwitch.cs` | Pendant une escouade : pauses de sécurité (vitesse, suivi, lumière), pause du joueur et rappel de 30 min par une `GameSimulation` dédiée, sans sol ni backend (le `SafetyMonitor` de `Game.Core` est interne) ; HUD lu sur la session ; repère qui change de source (hôte d'origine qui se réaligne) sans perdre un repère juste | Pur, testé (`SquadPlayTests`, `SquadHudSourceTests`) |
| `App/Core/Squad/SquadSession*.cs`, `SquadMatchState.cs`, `FrameGeometry.cs`, `SquadPorts.cs` | Jeu d'un téléphone en escouade, à la place de la simulation solo : état du match d'après le serveur ; l'hôte fait tourner `SquadHostSimulation` sur sa géométrie mise dans le repère de l'escouade, envoie scan, placements, robots (copiés) et tirs, et répond lui-même aux tirs qui le visent ; chaque joueur affiche les robots (ceux de l'hôte, ou interpolés à 150 ms) et ses coéquipiers dans son repère local, répond aux tirs par sa ligne de vue locale (`DamageReport`), déclare ses touches en `ShotClaim` et envoie sa pose avec `in_cover` (règle de la section 4) ; promu par une migration, il reprend les robots de `last_snapshot` avec leur vie. En pause, ou tant que son repère n'est pas aligné, il ne tire pas et sa pose part avec le statut `PAUSED` à la dernière position jouée (le serveur ne lui inflige alors aucun dégât) ; le transport continue d'être vidé et envoyé | Pur, testé contre un faux transport, repère local tourné et décalé (`SquadSessionTests`, `SquadHostTests`, `SquadPauseTests`, `SquadMatchStateTests`, `FrameGeometryTests` contre un quart de tour écrit à la main) |
| `App/Squad/SquadAdapters.cs`, `SquadDeepLinks.cs` | `MatchTransport` et `RemoteEntities` derrière `ISquadMatch` et `ISquadRemote` ; `ColocalizationLink` : `IColocalizationLink`, `IServerClock` et `ISquadHost` sur `ColocChannel` et l'horloge du match (l'« heure du serveur » de `Game.AR` y est l'heure du match en millisecondes, ADR 0012) ; `QrPayloadLinkDecoder` ; `DeepLinkSource` (`Application.absoluteURL` au lancement, `Application.deepLinkActivated` ensuite, lus dans UnityCsReference 6000.3.29f1) | `SquadAdapters.cs` (décodeur des liens compris) testé hors Unity contre les cœurs purs de `Game.Net` et `Game.AR` par `tools/app-squad-tests/` (`Tests/EditMode/Squad/`) ; `SquadDeepLinks.cs` non compilé par Unity |
| `App/Squad/SquadRuntime.cs`, `AppBootstrap.cs`, `Presentation/MenuView.cs` | Composition : socket Protobuf (jeton renouvelé à chaque ouverture : `ProtobufMatchSocket.Connector(serveur, transport.SessionTokens)`), colocalisation (hôte courant, créateur ou membre promu : `HostColocalization` nourrie de la caméra dans le repère de l'escouade, `HostQrDisplay`, accéléromètre ; invité : `ColocalizationSession`, `QrImageTracker` sur `ArRig.TrackedImages`, table des modèles par `DeviceOffsetsLoader`), sécurité et pas de 1/30 s, HUD et marqueurs, robots affichés par `WorldViews` ; liens profonds écoutés dès l'éveil (`DeepLinkSource`, routeur gardé jusqu'au consentement) ; une escouade libérée quand une nouvelle session la remplace ; vue de l'écran Escouade | Non compilés, jamais exécutés |

Choix faits ici, à valider :

- **Code après une entrée (ADR 0015, point 2).** Après chaque entrée, l'hôte affiche le code `…/resync`, que l'entrant sait régénérer pour s'aligner ; **Code pour le joueur suivant** ramène le code d'entrée avec un nouveau jeton.
- **Pseudonymes (ADR 0015, point 1).** Les membres sont nommés par `SeatAssignment.display_name`, « Joueur 2 » sans pseudonyme. Le codec de `Game.Net` ne lit pas encore ce champ (numéro 4) : tant qu'il ne le fait pas, les noms restent vides.
- **Après une migration (ADR 0015, point 3)**, un membre aligné promu simule les robots et affiche les codes ; son jeton vient de `rpc_create_squad`, la pose de son écran est convertie dans le repère de l'escouade par sa colocalisation. Un membre promu avant d'être aligné **ne simule rien** (des robots placés dans un repère faux seraient vus ailleurs par tous : `SquadSession.HostAwaitingFrame`, aucun `RobotSnapshot` ni `PlacementReport`), n'affiche aucun code, et l'écran lui dit de quitter l'escouade puis d'y revenir avec le code du nouvel hôte (`TextKey.SquadHostUnaligned`) ; s'il s'aligne quand même (échantillons déjà reçus), il reprend les robots du dernier instantané. Changement serveur proposé, non écrit (zone `backend`) : à la migration, désigner le plus ancien membre connecté dont le dernier `PlayerState` n'est pas `PAUSED` (un invité non aligné envoie `PAUSED`), le plus ancien connecté sinon ; et, en `ENCOUNTER`, passer l'hôte au suivant quand il n'envoie aucun `RobotSnapshot` pendant 20 s (comme `hostReportTimeout` en `SCANNING`), ce qui débloque l'escouade sans attendre qu'il parte.
- **Tirs reçus en pause.** Un joueur qui ne joue pas (pause, repère non aligné) ne répond pas aux `RobotFireIntent` qui le visent : le serveur n'inflige aucun dégât à un joueur `PAUSED`, et le tir est oublié (ni réponse à la reprise, ni son, ni flèche).
- **Sécurité pendant l'escouade.** Une `GameSimulation` dédiée, toujours au scan, sert de moniteur : c'est une composition, pas une copie des règles. API souhaitée dans `Game.Core` pour s'en passer : un `SafetyMonitor` public et le décompte du rappel de pause hors de `GameSimulation`.
- **Tirs reçus et flèches en escouade** (`App/Core/Squad/SquadFeedback.cs`). Même `FeedbackRouter` et mêmes `ThreatIndicators` qu'en solo, donc mêmes règles : tir de robot joué moins fort sur haut-parleur (ADR 0009), fort au dégât, double impulsion à la mise à terre, son de visée coupé à la pause, chaque son de visée doublé d'une flèche rouge du même robot. Seuls les robots qui visent ce joueur (`target_seat`) sonnent et ont leur flèche ; le dégât est celui du serveur (vie en baisse dans `ScoreUpdate`), sa flèche blanche part du canon du dernier tir reçu non bloqué (aucune flèche sans un tel tir) ; en pause, aucune visée ni flèche, et les blanches ne s'effacent pas.
- **Objets en escouade.** Affichés (marqueurs du HUD et objets 3D) d'après `WaveState.pickups`, moins ceux déjà donnés (`PickupGranted`, que le serveur ne fait pas suivre d'un `WaveState`) ; un objet sans position (pas encore placé par l'hôte : champ absent, lu comme l'origine exacte) n'est ni affiché ni réclamé. Un joueur qui joue, en vie, à `pickup_radius_m` au sol d'un objet qui lui servirait (trousse blessé, caisse de munitions avec une réserve incomplète, caisse d'une arme non débloquée) envoie `PickupClaim`, au plus une fois par seconde (`SquadSession.ClaimRetrySeconds`, constante technique). Donné à lui : réserves remplies ou arme prêtée, comme sur le serveur. Limite signalée à `core-sim` : `SquadHostSimulation` ne place pas encore les objets du groupe (`PlacementReport.pickups`) et ne propose ni trousse ni caisse de munitions ; tant qu'elle ne le fait pas, le serveur n'a aucun objet placé et rien ne s'affiche.
- **HUD de combat en escouade.** `CombatHud` lit une `ICombatHudSource` : la simulation solo, ou `SquadHudSource` sur la session (sélecteur d'armes, munitions, changement d'arme, rechargement de `SquadSession.Arsenal` ; groupe, robots restants et entracte d'après `WaveState` et les kills, décompté localement entre deux `WaveState`). L'arsenal local est plus strict que celui du serveur : il compte chaque balle partie quand le serveur ne compte que les `ShotClaim`, sa cadence et son changement d'arme sont ceux de `Game.Core` (le serveur tolère 0,3 s), et un rechargement local dure le temps de rechargement, après lequel le serveur tient le chargeur pour rechargé ; à la mort sans relève, les armes prêtées sont retirées des deux côtés. Non suivis : les armes débloquées par l'expérience gagnée pendant l'escouade et les armes prêtées que le serveur charge à l'entrée (`LoanedWeapons`) n'arrivent pas au client (aucun message ne les porte) : le joueur ne peut pas s'en servir, ce qui reste sûr. Messages brefs et meilleurs kills du solo : absents en escouade.

Manques signalés aux autres zones (non corrigés ici, hors périmètre) :

- `Game.Net` : le codec de match ne lit pas `SeatAssignment.display_name` (ADR 0015), que le serveur remplit (#533) : confié à un autre lot.
- `Game.Core` : `SquadHostSimulation.Resume` ne retient pas un robot `DESTROYED` dans l'instantané sans kill connu ; l'hôte repris le replace alors comme un robot jamais placé.

À vérifier dans l'éditeur, puis par `docs/device-tests/M5.md` (rien n'a été observé) :

1. Compilation de `App/Squad/`, `DeepLinkSetup.cs`, `AppBootstrap.cs`, `MenuView.cs` et `HudView` ; tests EditMode de `App/Tests/EditMode/Squad/`.
2. `Info.plist` du build iOS : `CFBundleURLTypes` contient `unbot`. `AndroidManifest.xml` fusionné : le filtre `unbot://squad` est sur l'activité de lancement (rappel `IPostGenerateGradleAndroidProject` et chemin `unityLibrary/src/main/AndroidManifest.xml` non confirmés aux sources).
3. Étapes 1 à 3 de M5 : QR à taille fixe, « ne bougez pas », appareil photo du système qui ouvre Unbot, un code par joueur, saisie du lien.
4. Étapes 4 à 7 : alignement sur le code de resynchronisation, robots au même endroit à 10 cm près, resynchronisation sans jeton.
5. Étapes 8 à 15 : tirs bloqués par la couverture réelle de chacun, kills, à terre et relève (HUD d'escouade), pause de sécurité pendant l'escouade, coupures, migration (codes affichés par le nouvel hôte) et reprise sans saut.

### Ce que fait ProjectSetup

`Game.App.Editor.ProjectSetup.Apply` est idempotent et applique ce qui ne s'écrit pas raisonnablement à la main :

- réglages joueur : nom, identifiant `dev.unbot.app`, portrait, IL2CPP, ARM64, Android API 29, Vulkan puis OpenGLES3, iOS 16.0, textes d'usage de la caméra et de la localisation (brouillon en anglais, à valider par l'humain, version française à ajouter) ;
- assets URP dans `Assets/Game/App/Rendering/` avec `ARBackgroundRendererFeature` et `ARCommandBufferSupportRendererFeature` (exigé par ARCore sous Vulkan), assignés comme pipeline par défaut. Les features sont ajoutées par la liste publique `rendererFeatures` ; la table interne `m_RendererFeatureMap` du renderer, sans API publique, n'est pas renseignée ;
- loaders XR : ARCore (Android), ARKit (iOS), XR Simulation (éditeur), dans `Assets/XR/` ;
- scène `Main` dans les scènes du build ;
- schéma `unbot` des liens d'escouade pour iOS (`DeepLinkSetup.ApplyIos`).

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

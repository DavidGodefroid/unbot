# Banc de mesure hors Unity

Mesure, sans éditeur ni téléphone, le coût du code pur qui tourne à chaque image ou à chaque pas (issue #16, jalon M3). Le budget à tenir est celui de la spec, section 4 : 30 images/s au minimum sur un téléphone milieu de gamme de 2022 (60 visées au niveau A), 12 robots, et la grille d'occupation mise à jour **en moins de 4 ms par image, hors du thread principal**.

Ce banc ne remplace pas le profileur Unity : il ne voit ni le rendu, ni UI Toolkit, ni IL2CPP, ni un téléphone. Ce qui reste à mesurer sur appareil est listé dans [`docs/device-tests/M3.md`](../../docs/device-tests/M3.md).

## Lancer

```sh
dotnet run -c Release --project tools/perf/Bench                       # passage complet, environ 5 min
dotnet run -c Release --project tools/perf/Bench -- --quick            # 5 fois moins d'échantillons, 1 min
dotnet run -c Release --project tools/perf/Bench -- --only C --out c.md
```

`--only` garde les suites dont le nom contient le texte : `A`, `B`, `C` (grille aux trois niveaux), `requêtes` (requêtes et navigation, sur la grille du niveau A), `simulation` (simulation et présentation). Les tableaux sortent en Markdown sur la sortie standard (et dans le fichier de `--out`), la progression sur la sortie d'erreur. Le programme refuse de mesurer si une des assemblies mesurées n'est pas optimisée (sans `-c Release`). Les sorties de build vont dans `tools/perf/.build/`, ignoré par Git. Aucune dépendance nouvelle : le banc lie les projets de `tools/ar-pure-tests/Lib`, `tools/presentation-pure-tests/Lib` et `core/`, donc les sources de `client/` et de `core/` telles quelles.

Comparer deux versions du client : extraire l'ancienne dans un autre dossier (`git worktree add ../ref <commit>`), y copier `tools/perf/`, lancer le banc dans chacun des deux dossiers, l'un juste après l'autre. Contre un client antérieur à cette pile (`c090223` ou plus ancien), retirer d'abord de `GridBench.cs` le bloc « calcul complet étalé » et la méthode `Forced`, qui utilisent `PlaneVolumes.OperationBudget`.

## Méthode

- **Échantillon** : un appel (une image intégrée, une tâche du niveau C, un pas de simulation, un groupe de requêtes), chronométré par `Stopwatch`, avec les octets alloués par le thread appelant pendant l'appel (`GC.GetAllocatedBytesForCurrentThread`).
- **Trois passages**, chacun depuis le même état de départ (grille vide pour le scan, grille scannée pour le jeu, même graine pour la simulation) ; chaque échantillon garde son meilleur temps et son plus petit nombre d'octets. La machine est partagée : un passage seul mêle au coût du code les pauses imposées par les autres processus (un premier essai à un passage donnait des p95 de 13 à 18 ms et des maximums de 60 ms pour des intégrations de 2 ms). Le minimum par échantillon garde la variation d'une image à l'autre et retire une grande part de ce bruit, mais il rend le p95 et le maximum optimistes (chaque échantillon garde sa meilleure chance) : le p95 et le maximum du **pire passage pris seul** sont donc publiés à côté, dans les tableaux comme dans le verdict.
- **Statistiques** sur les échantillons : médiane, p95 (rang le plus proche, sans interpolation), maximum. Les premiers appels de chaque suite servent d'échauffement (caches, réserves), sauf pour le scan et le jeu des niveaux A et B, mesurés dès la première image ; la tâche du niveau C s'échauffe pendant au moins un cycle complet de tâches.
- **Compilation complète au premier appel**, sans compilation par paliers ni PGO dynamique (`TieredCompilation` et `TieredPGO` à faux dans le projet). Avec les paliers, la première scène mesurée tournait en partie sur du code peu optimisé : la pièce paraissait 1,5 fois plus lente après l'optimisation du niveau C qu'avant, et 2 fois plus rapide une fois les paliers coupés. Ce réglage est aussi plus proche d'IL2CPP, compilé d'avance sans PGO.
- **Scènes synthétiques**, boîtes décalées de 3 et 7 cm hors des limites de voxel ([`Scenes.cs`](Bench/Scenes.cs)) :
  - pièce de 6 × 5 m (canapé, table basse, bibliothèque, fauteuil, buffet) ;
  - salle de 15 × 15 m : la pièce de `PlaneVolumesTests.Room` (quatre murs, huit tables, un lit, six cloisons, obliques au niveau C, droites pour la profondeur) et quatre poteaux ;
  - extérieur de 30 × 30 m : rue bordée de dix voitures, deux façades de 8 m à 9 m du milieu, poteaux, abri de bus ; sol infini au-delà.
- **Images de profondeur** 80 × 60 rendues par lancer de rayons dans les boîtes (`FakeWorldGeometry`), champ de 67° × 53°. Niveau A : portée 8 m, bruit gaussien σ = 0,5 cm. Niveau B : portée 5 m, σ = 1,5 cm. Hypothèses du banc, pas des mesures d'appareil. Le scan fait un tour (8 caps, 3 inclinaisons) tous les 3 m ; le jeu, 240 images où le joueur tourne sur lui-même et se déplace de 50 cm.
- **Niveau C** : les plans que la détection donnerait (faces verticales d'au moins 50 cm, dessus à plus de 30 cm du sol, sol). « Calcul complet » : ce que fait `OccupancyGridRunner` au changement de source. « Croissance » : deux plans reçoivent un contour neuf à chaque mise à jour (ARCore agrandit les plans pendant le scan).
- **Simulation** : `GameSimulation` sur la géométrie AR de la scène scannée au niveau A, rencontres de 12 robots (4 Soldats, 3 Éclaireurs, 3 Brutes, 2 Tireurs d'élite), joueur qui ne tire pas ; seuls les pas de combat comptent (au moins 10 robots vivants sur plus de 100 m², au moins 1 sinon : la pièce n'en reçoit que 2 à la fois, `balance/spawn.json`). Présentation dans l'ordre de `GameSession.Tick`, plus `RobotAnimator` et `RobotEffects` pour chaque robot (le calcul de `RobotView.Apply`), deux images par pas.

## Résultats

Mesuré le 2 décembre 2026 sur la même machine, passage complet :

- Processeur : Intel Xeon @ 2,30 GHz, 4 cœurs logiques virtualisés, x64 ; machine partagée avec d'autres processus
- Système : Ubuntu 24.04.5 LTS ; .NET 10.0.15, ramasse-miettes poste de travail, compilation complète au premier appel
- Niveaux A et B, thread principal, simulation : un passage de toutes les suites sur le sommet de cette pile, charge au départ (1, 5, 15 min) 5,50 6,13 5,31.
- Niveau C : « avant » (client de `qa/16-perf-9`, avant les correctifs de relecture : retrait des anciens volumes hors budget) puis « après » (sommet de cette pile), `--only C`, l'un juste après l'autre, charge 5,39 6,09 5,31 puis 5,16 6,02 5,29. Le gain de la pile sur `main` (propriétaires par bloc, cache de bloc : 2,1 à 2,6 fois moins de temps par calcul complet du niveau C) a été mesuré au premier passage de la pile ; il n'est pas remesuré ici.

Les tableaux complets (une ligne par mesure et par scène, octets alloués, remarques) sortent de la commande ci-dessus ; ci-dessous, l'essentiel, en millisecondes : **médiane / p95 / maximum du meilleur des trois passages**, puis, après le point-virgule, **p95 / maximum du pire passage pris seul**. Les premiers sont optimistes par construction (meilleur temps de chaque échantillon) ; les seconds contiennent le bruit de la machine partagée, et sont donc pessimistes pour le code seul. La vérité sur appareil n'est donnée que par le profileur.

### Grille d'occupation, travail de fond (budget : 4 ms par image)

| Mesure | | Pièce 6 × 5 m | Salle 15 × 15 m | Extérieur 30 × 30 m |
|---|---|---:|---:|---:|
| A, scan : une image intégrée | | 1,55 / 2,65 / 2,96 ; 4,16 / 20,4 | 2,06 / 3,50 / 4,13 ; 3,75 / 4,44 | 1,67 / 2,41 / 3,22 ; 3,23 / 12,5 |
| A, jeu : une image intégrée | | 1,76 / 2,78 / 2,98 ; 2,82 / 3,40 | 2,21 / 2,68 / 2,81 ; 3,95 / 6,59 | 1,94 / 2,36 / 3,26 ; 3,43 / 6,52 |
| A, jeu, repli : deux images reçues, une intégrée | | 1,79 / 2,79 / 3,02 ; 3,31 / 4,60 | 2,20 / 2,67 / 2,79 ; 4,30 / 6,51 | 1,92 / 2,30 / 2,39 ; 2,78 / 3,22 |
| B, scan : une image intégrée | | 1,66 / 2,56 / 2,73 ; 2,96 / 3,97 | 1,67 / 2,27 / 3,25 ; 3,26 / 4,94 | 1,62 / 2,09 / 3,08 ; 5,13 / 33,2 |
| B, jeu : une image intégrée | | 1,86 / 2,71 / 2,84 ; 3,09 / 4,66 | 2,59 / 3,38 / 3,58 ; 3,61 / 17,2 | 1,69 / 2,16 / 2,24 ; 2,38 / 5,12 |
| B, jeu, repli : deux images reçues, une intégrée | | 1,84 / 2,71 / 2,84 ; 3,70 / 5,65 | 1,81 / 2,40 / 2,51 ; 3,72 / 13,0 | 1,70 / 2,17 / 2,24 ; 3,36 / 3,63 |
| C, calcul complet (changement de source) | avant | 0,33 / 0,41 / 0,47 ; 0,64 / 0,83 | 1,24 / 1,40 / 1,42 ; 1,70 / 2,57 | 5,75 / 6,04 / 6,53 ; 9,82 / 14,9 |
| | après | 0,31 / 0,34 / 0,35 ; 0,37 / 0,42 | 0,83 / 0,85 / 0,85 ; 0,95 / 5,36 | 5,66 / 6,44 / 6,95 ; 8,11 / 9,56 |
| C, une tâche du runner (50 000 opérations) | avant | 0,32 / 0,37 / 0,41 ; 0,61 / 0,79 (1 tâche) | 0,92 / 0,96 / 1,00 ; 1,29 / 2,44 (1 tâche) | 0,68 / 1,83 / 1,91 ; 1,94 / 2,48 (7 tâches) |
| | après | 0,32 / 0,35 / 0,35 ; 0,47 / 0,48 (1 tâche) | 0,83 / 0,85 / 0,86 ; 0,91 / 0,94 (1 tâche) | 0,68 / 1,78 / 1,91 ; 2,17 / 3,10 (7 tâches) |
| C, mise à jour forcée (9ᵉ tâche), tous les plans changés avant chaque tâche | avant | non forcée : 0,66 / 0,81 / 0,84 ; 1,28 / 3,50 | non forcée : 0,99 / 1,06 / 1,12 ; 1,61 / 5,14 | **10,3 / 14,2 / 17,0 ; 23,0 / 29,2** |
| | après | non forcée : 0,61 / 0,65 / 0,67 ; 0,79 / 3,02 | **3,04 / 3,41 / 3,70 ; 5,01 / 12,5** | **10,1 / 11,3 / 13,3 ; 18,2 / 23,6** |
| C, deux plans qui grandissent | avant | 0,018 / 0,068 / 0,081 ; 0,086 / 0,21 | 0,065 / 0,10 / 0,10 ; 0,12 / 0,47 | 0,22 / 0,98 / 1,07 ; 1,09 / 1,69 |
| | après | 0,018 / 0,065 / 0,083 ; 0,094 / 1,57 | 0,063 / 0,10 / 0,10 ; 0,13 / 0,14 | 0,21 / 0,91 / 1,03 ; 1,08 / 1,64 |
| C, plus grand mur changé (6, 15, 30 m) | avant | 0,053 / 0,071 / 0,075 ; 0,10 / 0,12 | 0,067 / 0,069 / 0,069 ; 0,090 / 0,14 | 0,65 / 0,69 / 0,70 ; 0,74 / 0,79 |
| | après | 0,051 / 0,053 / 0,054 ; 0,070 / 8,02 | 0,066 / 0,068 / 0,070 ; 0,085 / 0,10 | 0,65 / 0,68 / 0,71 ; 0,83 / 0,97 |
| Navigation : sol et grille de 20 cm (toutes les 0,25 s au plus) | | 0,41 / 0,42 / 0,43 ; 0,44 / 0,51 | 1,62 / 2,00 / 2,09 ; 5,34 / 8,92 | 1,22 / 1,26 / 1,48 ; 1,61 / 1,80 |

Niveau C, avant/après : les correctifs ne changent pas le coût des chemins ordinaires (calcul complet, tâche, croissance, plus grand mur : écarts dans le bruit de la machine). Ils changent la mise à jour forcée :

- **Mise à jour forcée** (`PlaneVolumes.MaxIncompleteUpdates`) : quand aucune tâche ne finit (ici, pire cas voulu : tous les plans reçoivent un contour neuf avant chaque tâche), la 9ᵉ va au bout sans budget et retire d'un coup les volumes accumulés pendant les 8 précédentes. Son coût n'est **pas borné par le budget** : environ 10 ms en médiane à l'extérieur (1 025 688 opérations, retrait compris ; 10,6 ms au relevé du 3 décembre 2026 ; 0 octet alloué, contre 11 486 336 avant la PR #550, issue #531), 2,8 ms dans la salle (0 octet alloué, contre 1 189 624 avant). Le maximum du pire passage seul varie de 15 à 58 ms d'un lancement à l'autre sur cette machine partagée, avant comme après #550 : il ne permet pas de conclure. Relevé : `dotnet run -c Release --project tools/perf/Bench -- --quick --only C` (un passage rapide, machine peu chargée). Dans la salle, le retrait compté dans le budget (40 020 voxels) fait que la suite n'y tient plus en une tâche : elle devient forcée, à environ 3 ms au lieu de 1 ms en une tâche avant les correctifs. Ce pire cas suppose que tous les plans changent à chaque tâche pendant 9 tâches ; sa fréquence réelle sur appareil est inconnue (M3.md, étape 7).
- **Retrait compté dans le budget** : une tâche qui calcule des plans et retire d'anciens volumes tient dans le budget (plus un plan) ; depuis la PR #550, le retrait est découpé : avec un budget, ce qui reste après les plans sert à rendre les anciens volumes qui y tiennent entiers, un volume n'étant jamais coupé ; quand il n'y a plus de plan à calculer, le reste est rendu d'un bloc. Le vidage des voxels devenus sans plan attend la mise à jour complète, et la suivante s'il ne tient pas dans le budget. Le nombre d'opérations du pire cas de la mise à jour forcée ne change pas (1 025 688) : seule l'allocation disparaît.
- **Échauffement** : la ligne « une tâche du runner » s'échauffe maintenant pendant au moins un cycle complet de tâches. Avant, en `--quick` à l'extérieur, les 3 tâches d'échauffement ne couvraient pas les 7 du cycle : les listes de voxels prêtées grandissaient pendant la mesure (1,5 Mo alloués, relevé par la relecture, non remesuré ici). Après correction, en `--quick` comme en passage complet : 0 octet alloué par tâche, maximum compris.

Repli des niveaux A et B (une image de profondeur sur deux, `OccupancySettings.DepthFrameStep = 2`, désactivé par défaut) : une image intégrée coûte autant qu'avant (ligne « repli » contre ligne « jeu ») ; ramené aux images reçues, le travail de fond est divisé par deux, et la lecture de l'image sautée (`Unbot.AR.ReadDepth`, thread principal, non mesurable ici) disparaît. Effet sur les tests de conformité de la grille, mesuré en relançant toute la suite de `tools/ar-pure-tests` avec `UNBOT_DEPTH_FRAME_STEP=2` (les scans synthétiques sautent alors une image sur deux, par la même porte que `DepthFrameSource`) : **9 tests sur 478 échouent**. Les scans synthétiques font une image par pose (8 caps, 3 inclinaisons) : sauter une image sur deux y retire la moitié des poses, ce qui est plus dur que sur un téléphone, où deux images voisines à 30 Hz se recouvrent presque. Les échecs :

| Test | Seuil | Avec le repli |
|---|---|---|
| `GaussianDepthNoiseThickensTheCorridorWallsOnlyThatMuch`, σ = 2 cm, 5 graines | surface jouable ≥ 0,83 | 0,80 (graine 20261201) ; les 4 autres graines échouent aussi |
| `WalkableCellsAgreeUpToTheCellsThatTouchAnObstacle`, rue décalée | 0 case gagnée | 1 |
| `BDoesNotKnowAFarWallItNeverCameClose` | 24 voxels au moins | 0 (le test compte ce que le niveau B voit d'un mur lointain sur un trajet fixe) |
| `OtherRulesStillLetRaysThroughTheWallThatBarelyBitesItsVoxels`, règles `Literal` et `HitProtects` | rayons passés ≥ 0,4 et 0,05 | 0,18 et 0 : moins d'images, moins de rayons qui vident le mur ; ces deux tests montrent un défaut des AUTRES règles que celle par défaut |

Les autres tests de conformité (requêtes, navigation, couloir sans bruit et à σ = 0,5 et 1 cm, salon, rue) passent avec le repli. Le repli n'est donc pas gratuit pour la grille, surtout avec un bruit de 2 cm ; la décision dépend de la mesure sur appareil (M3.md, étape 1 bis).

### Thread principal et simulation (code inchangé)

Même passage que les niveaux A et B, même convention.

| Mesure | Pièce | Salle | Extérieur |
|---|---:|---:|---:|
| Publication de la grille, une image de jeu (A) | 0,001 / 0,002 / 0,005 ; 0,003 / 0,15 | 0,003 / 0,006 / 0,012 ; 0,015 / 0,050 | 0,004 / 0,006 / 0,015 ; 0,014 / 0,081 |
| Publication après un calcul complet du niveau C | 0,005 / 0,006 / 0,006 ; 0,007 / 0,007 | 0,077 / 0,084 / 0,090 ; 0,13 / 0,15 | 0,22 / 0,24 / 0,25 ; 0,29 / 0,30 |
| Maillage d'occlusion du niveau C | 0,002 / 0,002 / 0,002 ; 0,002 / 0,002 | 0,002 / 0,002 / 0,002 ; 0,003 / 0,003 | 0,003 / 0,003 / 0,003 ; 0,003 / 0,003 |
| Navigation : échange puis zone du joueur | 0,013 / 0,016 / 0,018 ; 0,019 / 0,035 | 0,097 / 0,12 / 0,13 ; 0,15 / 0,25 | 0,22 / 0,24 / 0,24 ; 0,33 / 0,38 |
| 12 `IsLineClear` (robot → caméra) | 0,002 / 0,002 / 0,002 ; 0,002 / 0,052 | 0,002 / 0,002 / 0,002 ; 0,002 / 0,043 | 0,002 / 0,002 / 0,002 ; 0,002 / 0,033 |
| 13 `Raycast` de 15 m | 0,002 / 0,002 / 0,002 ; 0,002 / 0,058 | 0,003 / 0,003 / 0,004 ; 0,004 / 5,44 | 0,005 / 0,005 / 0,006 ; 0,007 / 0,043 |
| `FindCoverPoints` | 0,006 / 0,050 / 0,056 ; 0,056 / 0,098 | 0,034 / 0,047 / 0,052 ; 0,055 / 0,080 | 0,029 / 0,040 / 0,042 ; 0,051 / 0,078 |
| `FindSpawnPoints` (placement d'un groupe) | 0,012 / 0,012 / 0,012 ; 0,012 / 0,054 | 0,33 / 0,35 / 0,35 ; 0,43 / 2,39 | 0,60 / 0,66 / 0,70 ; 0,73 / 0,79 |
| `GameSimulation.Step`, 12 robots (2 dans la pièce) | 0,002 / 0,003 / 0,11 ; 0,003 / 8,81 | 0,005 / 0,009 / 0,33 ; 0,011 / 0,37 | 0,004 / 0,008 / 0,26 ; 0,010 / 0,36 |
| Présentation par pas | 0,000 / 0,000 / 0,001 ; 0,001 / 0,11 | 0,000 / 0,001 / 0,002 ; 0,001 / 0,016 | 0,000 / 0,001 / 0,002 ; 0,001 / 0,041 |
| Présentation par image (HUD de combat, 12 animations et effets) | 0,003 / 0,004 / 0,008 ; 0,004 / 0,046 | 0,008 / 0,009 / 0,014 ; 0,013 / 0,18 | 0,008 / 0,009 / 0,011 ; 0,013 / 0,068 |

Les maximums de 5 à 9 ms d'un passage seul sur des appels de quelques microsecondes (`Raycast` de la salle, `GameSimulation.Step` de la pièce) ne se reproduisent pas d'un passage à l'autre : ce sont vraisemblablement des pauses de la machine partagée, sans que le banc puisse le prouver.

Allocations (plus petit nombre d'octets des trois passages par échantillon) : la médiane est de 0 octet partout. Maximums non nuls : intégration et publication pendant le scan (création de blocs : jusqu'à 591 ko pour une image qui découvre une rue), une publication de jeu à l'extérieur (4 ko : un bloc créé), un pas de simulation qui demande ou place un groupe (544 à 1 128 octets), deux plans qui grandissent dans la pièce (12 ko : listes de voxels qui grandissent, voir les limites), la suite de la mise à jour forcée (voir plus haut). Les autres lignes n'allouent rien.

### Verdict sur le PC du banc, puis estimé sur téléphone

Avec le facteur central de × 3 de la section suivante (non mesuré). Les p95 et maximums cités sont ceux du meilleur des trois passages, puis (entre parenthèses) ceux du pire passage pris seul.

| Budget | PC du banc | Téléphone, estimé | Suite |
|---|---|---|---|
| Grille A ou B, 4 ms par image hors du thread principal | Tenu en médiane (1,6 à 2,6 ms) ; p95 de 3,5 ms au plus (4,3 ms) ; maximums de 4,1 ms au plus (passage seul : jusqu'à 33 ms, pauses de la machine comprises) | **Probablement dépassé** : 5 à 8 ms en médiane | Job Burst reporté après la mesure sur appareil (ADR 0003 amendée). Règle : si `Unbot.AR.Integrate` dépasse 4 ms en médiane sur l'appareil de niveau B de référence, activer le repli (`DepthFrameStep = 2`), puis ouvrir un lot « job Burst » (M3.md, étape 1 bis). Le repli fait échouer 9 tests de conformité sur 478 (voir plus haut) |
| Grille C, 4 ms par image hors du thread principal | Tenu par une tâche ordinaire : 1,9 ms au p95 (3,1 ms) ; **pas tenu par la mise à jour forcée** : 10 à 11 ms en médiane à l'extérieur (maximum du pire passage seul : 15 à 58 ms selon le lancement, #550) quand tous les plans changent 9 tâches de suite | Tâche ordinaire : 1 à 6 ms ; mise à jour forcée : 30 ms ou plus | `PlanesOperationBudget` à diviser par le rapport observé ; fréquence et coût de la mise à jour forcée à relever (M3.md, étape 7) |
| Navigation, hors du thread principal | 2,1 ms au plus (8,9 ms), toutes les 0,25 s au plus | 6 ms au plus, toutes les 0,25 s | À mesurer (`Unbot.AR.Navigation`) |
| Thread principal, part du code pur (30 images/s, soit 33 ms) | Moins de 0,05 ms par image ; 0,25 ms après chaque reconstruction de la navigation (extérieur) ; 0,7 ms au placement d'un groupe | Moins de 0,2 ms ; 2 ms au placement d'un groupe | Le reste (rendu, transformations, UI Toolkit, AR Foundation, lecture de la profondeur) ne se mesure qu'au profileur |
| 12 robots, 60 000 triangles, un éclairage | Hors de portée du banc (12 robots : 12 000 triangles au plus d'après `client/README.md`) | — | M3.md, étapes 4 et 6 |

## Du PC au téléphone

**Non mesuré.** Aucun téléphone n'était disponible : le facteur ci-dessous est une estimation, à remplacer par la mesure de [`M3.md`](../../docs/device-tests/M3.md), étape 2 (même travail, marqueur du profileur sur l'appareil divisé par la ligne du banc).

Comment il est estimé, terme à terme, pour un téléphone Android milieu de gamme de 2022 (cœurs rapides de type Cortex-A78 vers 2,2 à 2,6 GHz, petits cœurs de type Cortex-A55) :

| Écart avec le PC du banc | Facteur estimé | Pourquoi |
|---|---|---|
| Cœur rapide contre un cœur de serveur virtualisé à 2,3 GHz | × 1,5 à × 2 | Fréquence proche, caches et mémoire plus lents ; le code mesuré lit surtout des tableaux et des tables de hachage |
| IL2CPP (code C++ compilé d'avance) contre le compilateur optimisant de .NET 10 | × 1 à × 2 | Compilateurs différents ; contrôles de bornes et de `null` gardés par défaut dans IL2CPP |
| Chauffe après quelques minutes | × 1,2 à × 1,7 | Fréquences soutenues plus basses que les fréquences de pointe |
| Tâche placée sur un petit cœur | × 3 à × 5 de plus | Le pool de threads de .NET ne choisit pas son cœur ; le thread principal et celui du rendu occupent les cœurs rapides |

Soit **× 2 à × 6 sur un cœur rapide (× 3 retenu comme valeur centrale), au-delà de × 10 sur un petit cœur**. Ce sont des ordres de grandeur tirés de l'architecture, pas de mesures ni de résultats publiés relus pour ce lot. Un iPhone à LiDAR (niveau A) a des cœurs nettement plus rapides : le facteur y est sans doute plus petit, à mesurer aussi.

Ce qui reste à mesurer sur appareil (détail dans M3.md) : le facteur réel par appareil ; tout ce que le banc ne voit pas (lecture de l'image de profondeur sur le thread principal, transformations et rendu des robots, UI Toolkit, audio, AR Foundation lui-même) ; le placement des tâches sur les cœurs ; la chauffe en 15 minutes.

## Limites

- Niveau C : un plan n'est jamais coupé entre deux tâches ; un très grand plan (façade de 30 m sur 8 m : 0,7 ms ici) passe en entier dans une tâche. Le retrait des anciens volumes est découpé par volume depuis #550 (un volume n'est pas coupé). La mise à jour forcée (9ᵉ tâche incomplète de suite) n'a pas de budget.
- Repli une image sur deux : son effet sur la grille n'est mesuré que sur les scans synthétiques des tests, une image par pose ; sur appareil, il dépend du mouvement de la caméra entre deux images.
- Ni rendu, ni Unity, ni IL2CPP, ni Burst : seul le code pur de `client/Assets/Game/*/Core`, des sous-dossiers de `Game/AR/` et de `core/` est mesuré.
- Machine partagée, charge notée en tête des résultats ; le meilleur de trois passages réduit le bruit sans l'annuler et rend le p95 et le maximum optimistes ; le pire passage seul les rend pessimistes. Comparer deux versions sur la même machine, dans la même heure.
- Scènes et bruit de profondeur synthétiques : le nombre et la taille des plans d'ARCore, le bruit et la confiance réels sont inconnus.
- Simulation : le joueur ne tire pas, ne se déplace pas ; les groupes sont imposés à 12 robots. Les pas avec événements lourds (placement d'un groupe, `FindSpawnPoints`) apparaissent dans le maximum, pas dans la médiane.
- Listes de voxels des plans du niveau C : prêtées d'une réserve commune, elles grandissent quand un grand plan reçoit la liste d'un petit (12 ko au plus dans la ligne des plans qui grandissent de la pièce), puis gardent leur taille. Mémoire bornée par le nombre de plans fois le plus grand plan ; non optimisé dans ce lot.

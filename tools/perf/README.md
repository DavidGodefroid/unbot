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

Comparer deux versions du client : extraire l'ancienne dans un autre dossier (`git worktree add ../ref <commit>`), y copier `tools/perf/`, lancer le banc dans chacun des deux dossiers, l'un juste après l'autre. Contre un client antérieur à cette pile (`c090223` ou plus ancien), retirer d'abord de `GridBench.cs` le bloc « calcul complet étalé », qui utilise `PlaneVolumes.OperationBudget`.

## Méthode

- **Échantillon** : un appel (une image intégrée, une tâche du niveau C, un pas de simulation, un groupe de requêtes), chronométré par `Stopwatch`, avec les octets alloués par le thread appelant pendant l'appel (`GC.GetAllocatedBytesForCurrentThread`).
- **Trois passages**, chacun depuis le même état de départ (grille vide pour le scan, grille scannée pour le jeu, même graine pour la simulation) ; chaque échantillon garde son meilleur temps et son plus petit nombre d'octets. La machine est partagée : un passage seul mêle au coût du code les pauses imposées par les autres processus (un premier essai à un passage donnait des p95 de 13 à 18 ms et des maximums de 60 ms pour des intégrations de 2 ms). Le minimum par échantillon garde la variation d'une image à l'autre et retire l'essentiel de ce bruit.
- **Statistiques** sur les échantillons : médiane, p95 (rang le plus proche, sans interpolation), maximum. Les premiers appels de chaque suite servent d'échauffement (caches, réserves), sauf pour le scan, mesuré dès la première image.
- **Compilation complète au premier appel**, sans compilation par paliers ni PGO dynamique (`TieredCompilation` et `TieredPGO` à faux dans le projet). Avec les paliers, la première scène mesurée tournait en partie sur du code peu optimisé : la pièce paraissait 1,5 fois plus lente après l'optimisation du niveau C qu'avant, et 2 fois plus rapide une fois les paliers coupés. Ce réglage est aussi plus proche d'IL2CPP, compilé d'avance sans PGO.
- **Scènes synthétiques**, boîtes décalées de 3 et 7 cm hors des limites de voxel ([`Scenes.cs`](Bench/Scenes.cs)) :
  - pièce de 6 × 5 m (canapé, table basse, bibliothèque, fauteuil, buffet) ;
  - salle de 15 × 15 m : la pièce de `PlaneVolumesTests.Room` (quatre murs, huit tables, un lit, six cloisons, obliques au niveau C, droites pour la profondeur) et quatre poteaux ;
  - extérieur de 30 × 30 m : rue bordée de dix voitures, deux façades de 8 m à 9 m du milieu, poteaux, abri de bus ; sol infini au-delà.
- **Images de profondeur** 80 × 60 rendues par lancer de rayons dans les boîtes (`FakeWorldGeometry`), champ de 67° × 53°. Niveau A : portée 8 m, bruit gaussien σ = 0,5 cm. Niveau B : portée 5 m, σ = 1,5 cm. Hypothèses du banc, pas des mesures d'appareil. Le scan fait un tour (8 caps, 3 inclinaisons) tous les 3 m ; le jeu, 240 images où le joueur tourne sur lui-même et se déplace de 50 cm.
- **Niveau C** : les plans que la détection donnerait (faces verticales d'au moins 50 cm, dessus à plus de 30 cm du sol, sol). « Calcul complet » : ce que fait `OccupancyGridRunner` au changement de source. « Croissance » : deux plans reçoivent un contour neuf à chaque mise à jour (ARCore agrandit les plans pendant le scan).
- **Simulation** : `GameSimulation` sur la géométrie AR de la scène scannée au niveau A, rencontres de 12 robots (4 Soldats, 3 Éclaireurs, 3 Brutes, 2 Tireurs d'élite), joueur qui ne tire pas ; seuls les pas de combat comptent (au moins 10 robots vivants sur plus de 100 m², au moins 1 sinon : la pièce n'en reçoit que 2 à la fois, `balance/spawn.json`). Présentation dans l'ordre de `GameSession.Tick`, plus `RobotAnimator` et `RobotEffects` pour chaque robot (le calcul de `RobotView.Apply`), deux images par pas.

## Résultats

Mesuré le 2 décembre 2026, passage complet, « avant » (code client de `main`, commit `c090223`, bench de cette pile) puis « après » (sommet de cette pile), l'un juste après l'autre :

- Processeur : Intel Xeon @ 2,30 GHz, 4 cœurs logiques virtualisés, x64 ; machine partagée avec d'autres processus
- Système : Ubuntu 24.04.5 LTS ; .NET 10.0.15, ramasse-miettes poste de travail, compilation complète au premier appel
- Charge au départ (1, 5, 15 min) : 5,61 4,03 3,93 avant ; 4,57 4,30 4,05 après

Les tableaux complets (une ligne par mesure et par scène, octets alloués, remarques) sortent de la commande ci-dessus ; ci-dessous, l'essentiel. Médiane / p95 / maximum, en millisecondes.

### Grille d'occupation, travail de fond (budget : 4 ms par image)

| Mesure | | Pièce 6 × 5 m | Salle 15 × 15 m | Extérieur 30 × 30 m |
|---|---|---:|---:|---:|
| A, scan : une image intégrée | | 1,58 / 2,71 / 3,05 | 1,64 / 2,56 / 3,61 | 1,68 / 2,46 / 3,70 |
| A, jeu : une image intégrée | | 1,79 / 2,82 / 3,73 | 2,21 / 2,74 / 3,45 | 1,91 / 2,31 / 2,39 |
| B, scan : une image intégrée | | 1,67 / 2,62 / 2,90 | 1,62 / 2,11 / 2,78 | 1,61 / 2,07 / 3,19 |
| B, jeu : une image intégrée | | 1,86 / 2,71 / 3,26 | 1,88 / 2,75 / 4,42 | 1,71 / 2,16 / 2,26 |
| C, calcul complet (changement de source) | avant | 0,79 / 0,82 / 0,85 | 2,14 / 2,19 / 2,21 | 15,1 / 15,3 / 15,5 |
| | après | 0,30 / 0,32 / 0,34 | 1,03 / 1,09 / 1,13 | 6,41 / 6,54 / 6,58 |
| C, une tâche du runner (50 000 opérations) | après | 0,32 / 0,35 / 0,37 (1 tâche) | 1,04 / 1,11 / 1,12 (1 tâche) | 0,81 / 2,36 / 2,50 (7 tâches) |
| C, deux plans qui grandissent | avant | 0,035 / 0,15 / 0,21 | 0,14 / 0,22 / 0,22 | 0,53 / 1,96 / 2,19 |
| | après | 0,018 / 0,069 / 0,080 | 0,063 / 0,10 / 0,10 | 0,21 / 0,98 / 1,14 |
| C, plus grand mur changé (6, 15, 30 m) | avant | 0,12 / 0,12 / 0,12 | 0,14 / 0,14 / 0,15 | 1,55 / 1,58 / 1,60 |
| | après | 0,051 / 0,053 / 0,054 | 0,065 / 0,065 / 0,066 | 0,66 / 0,68 / 0,72 |
| Navigation : sol et grille de 20 cm (toutes les 0,25 s au plus) | | 0,28 / 0,30 / 0,31 | 1,20 / 1,40 / 1,64 | 1,26 / 1,29 / 1,31 |

Niveau C : 15 654, 39 940 et 265 868 voxels pleins ; 18, 10 et 50 plans verticaux. La voxélisation seule ne change pas (0,11, 0,21 et 1,5 ms) : le gain vient de l'écriture (propriétaires par bloc, cache de bloc), soit 2,1 à 2,6 fois moins de temps par calcul complet, et le calcul de l'extérieur passe de 15 ms d'un bloc à 7 tâches de 2,5 ms au plus. Le maximum d'une tâche est celle qui vide d'abord la grille, ou celle qui porte un plan entier de plus que le budget.

Niveaux A et B : code inchangé par cette pile (pas d'« avant » distinct, les deux passages donnent les mêmes valeurs au bruit près). 44 à 259 blocs de 16³ voxels.

### Thread principal et simulation (code inchangé)

| Mesure | Pièce | Salle | Extérieur |
|---|---:|---:|---:|
| Publication de la grille, une image de jeu (A) | 0,001 / 0,003 / 0,010 | 0,003 / 0,007 / 0,009 | 0,003 / 0,005 / 0,009 |
| Publication après un calcul complet du niveau C | 0,004 / 0,005 / 0,005 | 0,068 / 0,070 / 0,071 | 0,19 / 0,21 / 0,21 |
| Maillage d'occlusion du niveau C | 0,001 / 0,001 / 0,001 | 0,001 / 0,001 / 0,001 | 0,003 / 0,003 / 0,003 |
| Navigation : échange puis zone du joueur | 0,007 / 0,010 / 0,010 | 0,069 / 0,084 / 0,12 | 0,22 / 0,22 / 0,23 |
| 12 `IsLineClear` (robot → caméra) | 0,001 / 0,001 / 0,001 | 0,002 / 0,002 / 0,002 | 0,002 / 0,002 / 0,002 |
| 13 `Raycast` de 15 m | 0,001 / 0,001 / 0,001 | 0,003 / 0,003 / 0,004 | 0,005 / 0,005 / 0,005 |
| `FindCoverPoints` | 0,005 / 0,042 / 0,043 | 0,044 / 0,065 / 0,071 | 0,033 / 0,050 / 0,055 |
| `FindSpawnPoints` (placement d'un groupe) | 0,009 / 0,009 / 0,009 | 0,35 / 0,43 / 0,51 | 0,60 / 0,61 / 0,62 |
| `GameSimulation.Step`, 12 robots (2 dans la pièce) | 0,001 / 0,002 / 0,074 | 0,006 / 0,012 / 0,45 | 0,004 / 0,008 / 0,25 |
| Présentation par pas | 0,000 / 0,000 / 0,001 | 0,001 / 0,001 / 0,003 | 0,000 / 0,001 / 0,001 |
| Présentation par image (HUD de combat, 12 animations et effets) | 0,002 / 0,002 / 0,007 | 0,009 / 0,014 / 0,028 | 0,008 / 0,009 / 0,009 |

Allocations : la médiane est de 0 octet partout. Maximums non nuls : intégration et publication pendant le scan (création de blocs : jusqu'à 591 ko pour une image qui découvre une rue), un pas de simulation qui demande ou place un groupe (544 à 1 128 octets), deux plans qui grandissent dans la pièce (12 ko : listes de voxels qui grandissent, voir les limites). Aucune allocation par image en jeu ordinaire.

### Verdict sur le PC du banc, puis estimé sur téléphone

Avec le facteur central de × 3 de la section suivante (non mesuré) :

| Budget | PC du banc | Téléphone, estimé | Suite |
|---|---|---|---|
| Grille A ou B, 4 ms par image hors du thread principal | Tenu en médiane (1,6 à 2,2 ms) et au p95 (2,8 ms au plus) ; un maximum à 4,4 ms (B, salle) | **Probablement dépassé** : 5 à 7 ms en médiane | Non optimisé dans ce lot. Le job Burst de l'annexe E est le levier prévu (non mesurable ici) ; à défaut, intégrer une image sur deux (la règle a été mesurée à 15 Hz, `client/README.md`). Décision après M3.md, étapes 1 et 2 |
| Grille C, 4 ms par image hors du thread principal | Tenu : tâche de 2,5 ms au plus (15 ms d'un bloc avant) | Limite : 1 à 3 ms en médiane, 7,5 ms au plus | `PlanesOperationBudget` à diviser par le rapport observé (M3.md, étape 7) |
| Navigation, hors du thread principal | 1,3 ms au plus, toutes les 0,25 s au plus | 4 ms au plus, toutes les 0,25 s | À mesurer (`Unbot.AR.Navigation`) |
| Thread principal, part du code pur (30 images/s, soit 33 ms) | Moins de 0,05 ms par image ; 0,2 ms après chaque reconstruction de la navigation (extérieur) ; 0,6 ms au placement d'un groupe | Moins de 0,2 ms ; 2 ms au placement d'un groupe | Le reste (rendu, transformations, UI Toolkit, AR Foundation, lecture de la profondeur) ne se mesure qu'au profileur |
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

- Niveau C : un plan n'est jamais coupé entre deux tâches ; un très grand plan (façade de 30 m sur 8 m : 0,7 ms ici) passe en entier dans une tâche.
- Ni rendu, ni Unity, ni IL2CPP, ni Burst : seul le code pur de `client/Assets/Game/*/Core`, des sous-dossiers de `Game/AR/` et de `core/` est mesuré.
- Machine partagée, charge notée en tête des résultats ; le meilleur de trois passages réduit le bruit sans l'annuler. Comparer deux versions sur la même machine, dans la même heure.
- Scènes et bruit de profondeur synthétiques : le nombre et la taille des plans d'ARCore, le bruit et la confiance réels sont inconnus.
- Simulation : le joueur ne tire pas, ne se déplace pas ; les groupes sont imposés à 12 robots. Les pas avec événements lourds (placement d'un groupe, `FindSpawnPoints`) apparaissent dans le maximum, pas dans la médiane.
- Listes de voxels des plans du niveau C : prêtées d'une réserve commune, elles grandissent quand un grand plan reçoit la liste d'un petit (12 ko au plus dans la ligne des plans qui grandissent de la pièce), puis gardent leur taille. Mémoire bornée par le nombre de plans fois le plus grand plan ; non optimisé dans ce lot.

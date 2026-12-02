# Banc de mesure hors Unity

Mesure, sans éditeur ni téléphone, le coût du code pur qui tourne à chaque image ou à chaque pas (issue #16, jalon M3). Le budget à tenir est celui de la spec, section 4 : 30 images/s au minimum sur un téléphone milieu de gamme de 2022 (60 visées au niveau A), 12 robots, et la grille d'occupation mise à jour **en moins de 4 ms par image, hors du thread principal**.

Ce banc ne remplace pas le profileur Unity : il ne voit ni le rendu, ni UI Toolkit, ni IL2CPP, ni un téléphone. Ce qui reste à mesurer sur appareil est listé dans [`docs/device-tests/M3.md`](../../docs/device-tests/M3.md).

## Lancer

```sh
dotnet run -c Release --project tools/perf/Bench                       # passage complet, 4 à 6 min
dotnet run -c Release --project tools/perf/Bench -- --quick            # 5 fois moins d'échantillons, 1 min
dotnet run -c Release --project tools/perf/Bench -- --only C --out c.md
```

`--only` garde les suites dont le nom contient le texte : `A`, `B`, `C` (grille aux trois niveaux), `requêtes` (requêtes et navigation, sur la grille du niveau A), `simulation` (simulation et présentation). Les tableaux sortent en Markdown sur la sortie standard (et dans le fichier de `--out`), la progression sur la sortie d'erreur. Le programme refuse de mesurer si une des assemblies mesurées n'est pas optimisée (sans `-c Release`). Les sorties de build vont dans `tools/perf/.build/`, ignoré par Git. Aucune dépendance nouvelle : le banc lie les projets de `tools/ar-pure-tests/Lib`, `tools/presentation-pure-tests/Lib` et `core/`, donc les sources de `client/` et de `core/` telles quelles.

## Méthode

- **Échantillon** : un appel (une image intégrée, une tâche du niveau C, un pas de simulation, un groupe de requêtes), chronométré par `Stopwatch`, avec les octets alloués par le thread appelant pendant l'appel (`GC.GetAllocatedBytesForCurrentThread`).
- **Trois passages**, chacun depuis le même état de départ (grille vide pour le scan, grille scannée pour le jeu, même graine pour la simulation) ; chaque échantillon garde son meilleur temps et son plus petit nombre d'octets. La machine est partagée : un passage seul mêle au coût du code les pauses imposées par les autres processus (un premier essai à un passage donnait des p95 de 13 à 18 ms et des maximums de 60 ms pour des intégrations de 2 ms). Le minimum par échantillon garde la variation d'une image à l'autre et retire l'essentiel de ce bruit.
- **Statistiques** sur les échantillons : médiane, p95 (rang le plus proche, sans interpolation), maximum. Les premiers appels de chaque suite servent d'échauffement (compilation à la volée), sauf pour le scan, mesuré dès la première image.
- **Scènes synthétiques**, boîtes décalées de 3 et 7 cm hors des limites de voxel ([`Scenes.cs`](Bench/Scenes.cs)) :
  - pièce de 6 × 5 m (canapé, table basse, bibliothèque, fauteuil, buffet) ;
  - salle de 15 × 15 m : la pièce de `PlaneVolumesTests.Room` (quatre murs, huit tables, un lit, six cloisons, obliques au niveau C, droites pour la profondeur) et quatre poteaux ;
  - extérieur de 30 × 30 m : rue bordée de dix voitures, deux façades de 8 m à 9 m du milieu, poteaux, abri de bus ; sol infini au-delà.
- **Images de profondeur** 80 × 60 rendues par lancer de rayons dans les boîtes (`FakeWorldGeometry`), champ de 67° × 53°. Niveau A : portée 8 m, bruit gaussien σ = 0,5 cm. Niveau B : portée 5 m, σ = 1,5 cm. Hypothèses du banc, pas des mesures d'appareil. Le scan fait un tour (8 caps, 3 inclinaisons) tous les 3 m ; le jeu, 240 images où le joueur tourne sur lui-même et se déplace de 50 cm.
- **Niveau C** : les plans que la détection donnerait (faces verticales d'au moins 50 cm, dessus à plus de 30 cm du sol, sol). « Calcul complet » : ce que fait `OccupancyGridRunner` au changement de source. « Croissance » : deux plans reçoivent un contour neuf à chaque mise à jour (ARCore agrandit les plans pendant le scan).
- **Simulation** : `GameSimulation` sur la géométrie AR de la scène scannée au niveau A, rencontres de 12 robots (4 Soldats, 3 Éclaireurs, 3 Brutes, 2 Tireurs d'élite), joueur qui ne tire pas ; seuls les pas de combat comptent (au moins 10 robots vivants sur plus de 100 m², au moins 1 sinon : la pièce n'en reçoit que 2 à la fois, `balance/spawn.json`). Présentation dans l'ordre de `GameSession.Tick`, plus `RobotAnimator` et `RobotEffects` pour chaque robot (le calcul de `RobotView.Apply`), deux images par pas.

## Résultats

RESULTATS

## Du PC au téléphone

**Non mesuré.** Aucun téléphone n'était disponible : le facteur ci-dessous est une estimation, à remplacer par la mesure de [`M3.md`](../../docs/device-tests/M3.md), étape 2 (même travail, marqueur du profileur sur l'appareil divisé par la ligne du banc).

Comment il est estimé, terme à terme, pour un téléphone Android milieu de gamme de 2022 (cœurs rapides de type Cortex-A78 vers 2,2 à 2,6 GHz, petits cœurs de type Cortex-A55) :

| Écart avec le PC du banc | Facteur estimé | Pourquoi |
|---|---|---|
| Cœur rapide contre un cœur de serveur virtualisé à 2,3 GHz | × 1,5 à × 2 | Fréquence proche, caches et mémoire plus lents ; le code mesuré lit surtout des tableaux et des tables de hachage |
| IL2CPP (code C++ compilé d'avance) contre .NET 10 avec compilation à la volée et PGO dynamique | × 1 à × 2 | Pas d'optimisation guidée par l'exécution ; contrôles de bornes et de `null` gardés par défaut |
| Chauffe après quelques minutes | × 1,2 à × 1,7 | Fréquences soutenues plus basses que les fréquences de pointe |
| Tâche placée sur un petit cœur | × 3 à × 5 de plus | Le pool de threads de .NET ne choisit pas son cœur ; le thread principal et celui du rendu occupent les cœurs rapides |

Soit **× 2 à × 6 sur un cœur rapide (× 3 retenu comme valeur centrale), au-delà de × 10 sur un petit cœur**. Ce sont des ordres de grandeur tirés de l'architecture, pas de mesures ni de résultats publiés relus pour ce lot. Un iPhone à LiDAR (niveau A) a des cœurs nettement plus rapides : le facteur y est sans doute plus petit, à mesurer aussi.

Ce qui reste à mesurer sur appareil (détail dans M3.md) : le facteur réel par appareil ; tout ce que le banc ne voit pas (lecture de l'image de profondeur sur le thread principal, transformations et rendu des robots, UI Toolkit, audio, AR Foundation lui-même) ; le placement des tâches sur les cœurs ; la chauffe en 15 minutes.

## Limites

- Ni rendu, ni Unity, ni IL2CPP, ni Burst : seul le code pur de `client/Assets/Game/*/Core`, des sous-dossiers de `Game/AR/` et de `core/` est mesuré.
- Machine partagée, charge notée en tête des résultats ; le meilleur de trois passages réduit le bruit sans l'annuler. Comparer deux versions sur la même machine, dans la même heure.
- Scènes et bruit de profondeur synthétiques : le nombre et la taille des plans d'ARCore, le bruit et la confiance réels sont inconnus.
- Simulation : le joueur ne tire pas, ne se déplace pas ; les groupes sont imposés à 12 robots. Les pas avec événements lourds (placement d'un groupe, `FindSpawnPoints`) apparaissent dans le maximum, pas dans la médiane.
- Listes de voxels des plans du niveau C : prêtées d'une réserve commune, elles grandissent quand un grand plan reçoit la liste d'un petit (allocations ponctuelles dans la ligne « croissance » de l'extérieur), puis gardent leur taille. Mémoire bornée par le nombre de plans fois le plus grand plan ; non optimisé dans ce lot.

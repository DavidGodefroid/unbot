# ADR 0001 — Contrats initiaux

- Statut : acceptée
- Date : 2026-12-01
- Décidée par : l'orchestrateur

## Contexte

La spec (section 4, annexe D) fixe les contrats à fusionner avant tout travail parallèle : interfaces de `Game.Core`, `proto/match.proto`, schémas de `balance/`, signatures des RPC, tables SQL. Elle laisse ouverts quelques points qu'il a fallu trancher pour écrire ces fichiers.

## Décisions

1. **Types mathématiques.** Les contrats utilisent `System.Numerics.Vector3` et `Quaternion`, disponibles en netstandard2.1 et dans Unity. `Game.Core` ne définit pas ses propres vecteurs.
2. **C# 9, nullable activé.** Unity 6.3 compile en C# 9 : `core/` fixe `LangVersion` à 9.0. Pas de `record`, pas d'accesseur `init`. Le nullable est activé par `csc.rsp` côté Unity et par `Directory.Build.props` côté .NET.
3. **Tests dans `core/Tests~/`, sorties dans `core/.build/`.** Unity ignore les dossiers terminés par `~` ou commençant par un point : xUnit et les dossiers de compilation ne sont jamais importés par le paquet UPM.
4. **Navigation et repère.** `IWorldGeometry` ajoute `IsWalkable`, `IsOccupied`, `NavCellSize` et `DetectedFloorArea` à la liste de la section 4. Le A* vit dans `Game.Core` (section 4, IA) et interroge la grille de navigation ; l'Éclaireur en vol interroge l'occupation d'un point ; le scan initial a besoin de l'aire de sol détectée. Le repère local du jeu a y = 0 au sol détecté et la grille de navigation est alignée sur son origine. `IPlayerPose` ajoute `IsLightSufficient` pour la pause de la section 7, `IMatchTransport` ajoute l'hôte et la liste des membres.
5. **Messages de match dans `Game.Core`.** Un type C# simple par message de l'annexe D, dans `Contracts/Match.cs`. `Game.Net` convertit vers Protobuf. `Game.Core` ne dépend ainsi d'aucune bibliothèque, comme le veut le tableau des assemblies.
6. **Énumération `OpCode` dans le proto.** Ajout par rapport à l'annexe D, mêmes numéros que ses commentaires, pour une seule définition partagée par Go et C#. Un test de `core/` vérifie l'alignement des énumérations C# sur le proto.
7. **Règles `buf lint` exclues.** `PACKAGE_DIRECTORY_MATCH`, `ENUM_VALUE_PREFIX` et `ENUM_ZERO_VALUE_SUFFIX` sont désactivées : l'annexe D impose le chemin `proto/match.proto` et des valeurs d'énumération sans préfixe.
8. **RPC non détaillés par l'annexe D.** `docs/rpc.md` fixe les entrées et sorties de `rpc_get_profile`, `rpc_enter_cell`, `rpc_create_squad`, `rpc_join_squad` et `rpc_get_leaderboard`, à partir du tableau de la section 6. La graine tient sur 63 bits pour rester exacte en JSON et en `BIGINT`.
9. **Graine sur 63 bits partout.** La limite vaut aussi pour `WaveState.seed` et `Encounter.Seed`, puisque la colonne `encounters.seed` est un `BIGINT`.
10. **Classements paginés par curseur.** La section 6 dit « type, page » ; `rpc_get_leaderboard` prend `kind` et `cursor`, comme les classements Nakama.
11. **Bornes des paliers de surface.** `spawn.json`, `area_tiers[].max_area_m2` : une surface strictement inférieure à 20 m² est au premier palier, une surface inférieure ou égale à 100 m² au deuxième (« moins de 20 », « jusqu'à 100 », « au-delà »). Les objets suivent la règle d'extérieur quand la surface dépasse strictement `outdoor_min_playable_area_m2`.
12. **Interprétations de l'annexe B.** `robots.json` : l'Éclaireur a `repositions: true` (son repositionnement est de tourner autour de sa cible) ; l'arme de la Brute s'appelle `SHOTGUN`, hors de `WeaponId` qui ne liste que les armes du joueur. `max_engage_distance_m` (12) vient de la section 11 : « les robots engagent à 12 m au plus » ; aucun robot n'entre en Visée au-delà.
13. **Constantes réseau de la section 5** (durée du jeton, délai de reconnexion, fréquences, retard d'interpolation) : pas encore dans `balance/`. Elles y seront ajoutées par ADR au jalon M5.
14. **Fichiers `balance/*.json` écrits avec les schémas.** Aucun agent n'a `balance/` dans son périmètre ; les valeurs de la section 2 et de l'annexe A sont donc posées par l'orchestrateur avec les schémas.

## Valeurs que la spec ne chiffre pas

Posées par défaut dans `balance/`, à ajuster par l'humain sans ADR :

| Fichier | Clé | Valeur | Pourquoi |
|---|---|---|---|
| `pickups.json` | `placement.outdoor_min_playable_area_m2` | 100 | La spec distingue intérieur et extérieur sans dire comment : le palier de surface « plus de 100 m² » sert de frontière |
| `safety.json` | `speaker_volume_factor` | 0,5 | « Volume des tirs réduit par défaut » sur haut-parleur, sans valeur |
| `robots.json` | `burst_interval_s` | 0,15 | Intervalle entre les balles d'une rafale du Soldat, non chiffré |
| `robots.json` | `robots.*.body`, `weak_point`, `muzzle_height_m` | Voir le fichier | Volumes de touche (cylindre vertical posé au sol, ou centré sur l'Éclaireur), sphère du point faible et hauteur du canon : la spec ne donne aucune dimension |
| `robots.json` | `robots.BRUTE.combat_distance_m.min`, `robots.MARKSMAN.combat_distance_m.min` | 0 | La spec ne donne qu'une borne haute |

## Conséquences

- Les lots M1, M2 (AR) et M4 peuvent démarrer en parallèle sur ces contrats.
- Tout changement ultérieur d'un de ces fichiers passe par une nouvelle ADR, et n'ajoute que des champs.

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
4. **Navigation.** `IWorldGeometry` ajoute `IsWalkable`, `NavCellSize` et `DetectedFloorArea` à la liste de la section 4. Le A* vit dans `Game.Core` (section 4, IA) et a besoin d'interroger la grille de navigation ; le scan initial a besoin de l'aire de sol détectée.
5. **Messages de match dans `Game.Core`.** Un type C# simple par message de l'annexe D, dans `Contracts/Match.cs`. `Game.Net` convertit vers Protobuf. `Game.Core` ne dépend ainsi d'aucune bibliothèque, comme le veut le tableau des assemblies.
6. **Énumération `OpCode` dans le proto.** Ajout par rapport à l'annexe D, mêmes numéros que ses commentaires, pour une seule définition partagée par Go et C#. Un test de `core/` vérifie l'alignement des énumérations C# sur le proto.
7. **Règles `buf lint` exclues.** `PACKAGE_DIRECTORY_MATCH`, `ENUM_VALUE_PREFIX` et `ENUM_ZERO_VALUE_SUFFIX` sont désactivées : l'annexe D impose le chemin `proto/match.proto` et des valeurs d'énumération sans préfixe.
8. **RPC non détaillés par l'annexe D.** `docs/rpc.md` fixe les entrées et sorties de `rpc_get_profile`, `rpc_enter_cell`, `rpc_create_squad`, `rpc_join_squad` et `rpc_get_leaderboard`, à partir du tableau de la section 6. La graine tient sur 63 bits pour rester exacte en JSON et en `BIGINT`.
9. **Fichiers `balance/*.json` écrits avec les schémas.** Aucun agent n'a `balance/` dans son périmètre ; les valeurs de la section 2 et de l'annexe A sont donc posées par l'orchestrateur avec les schémas.

## Valeurs que la spec ne chiffre pas

Posées par défaut dans `balance/`, à ajuster par l'humain sans ADR :

| Fichier | Clé | Valeur | Pourquoi |
|---|---|---|---|
| `pickups.json` | `placement.outdoor_min_playable_area_m2` | 100 | La spec distingue intérieur et extérieur sans dire comment : le palier de surface « plus de 100 m² » sert de frontière |
| `safety.json` | `speaker_volume_factor` | 0,5 | « Volume des tirs réduit par défaut » sur haut-parleur, sans valeur |
| `robots.json` | `robots.BRUTE.combat_distance_m.min`, `robots.MARKSMAN.combat_distance_m.min` | 0 | La spec ne donne qu'une borne haute |

## Conséquences

- Les lots M1, M2 (AR) et M4 peuvent démarrer en parallèle sur ces contrats.
- Tout changement ultérieur d'un de ces fichiers passe par une nouvelle ADR, et n'ajoute que des champs.

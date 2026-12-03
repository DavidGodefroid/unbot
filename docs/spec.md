# Unbot — Spécification technique v1

1 déc. 2026 · @David Godefroid

## 1. Vision et périmètre

Un shooter en réalité augmentée pour iOS et Android : le joueur ouvre l'appli n'importe où, des robots armés apparaissent dans son environnement réel, il vise en orientant le téléphone et se met à couvert derrière de vrais objets.

Ce document est la source de vérité pour Claude Code. Toute décision qui s'en écarte passe par une ADR dans `docs/adr/` validée par l'orchestrateur (section 9). Le jeu s'appelle Unbot. Nom du repo et du projet : `unbot`.

### Piliers

- **Le téléphone est l'arme.** La visée vient de la pose 6DoF du téléphone, le tir d'un appui à l'écran.
- **La couverture est réelle.** Un mur, une voiture ou un passant bloquent les tirs des robots, dans les deux sens.
- **Monde permanent.** Pas de menu de partie : il y a toujours des robots autour du joueur.
- **Solo ou escouade.** Deux joueurs au même endroit ont chacun leurs robots, sauf s'ils forment une escouade.
- **Rien ne sort du téléphone.** Aucune image caméra n'est enregistrée ni envoyée.

### Périmètre

| Dans la v1 | Hors v1 |
|---|---|
| Solo en monde permanent | PvP entre joueurs |
| Coop en escouade de 2 à 4 joueurs colocalisés | Ennemis d'apparence humaine |
| 4 types de robots armés, 3 armes pour le joueur | Corps à corps |
| Couverture par occlusion réelle | Monétisation, boutique |
| Trousses de soin, caisses de munitions et d'armes | Carte du monde, raids planifiés |
| Progression permanente, classements | Lunettes AR, tablettes |
| Garde-fous de sécurité et écran d'avertissement | Ancres persistantes dans le cloud |

## 2. Game design de référence

La boucle tient en quatre temps : ouvrir l'appli, repérer les robots, tirer depuis une couverture, se déplacer pour ramasser soin et munitions. Toutes les valeurs chiffrées ci-dessous sont des valeurs de départ, stockées dans des fichiers de réglage (`balance/*.json`) et jamais écrites en dur.

### Visée et tir

- Le réticule est fixe au centre de l'écran. Le joueur vise en bougeant le téléphone.
- La pose vient du suivi 6DoF d'ARKit et d'ARCore, qui fusionne déjà caméra, gyroscope et accéléromètre. Ne pas lire le gyroscope brut.
- Appui sur le bouton de tir : rayon lancé depuis le centre de la caméra. Il touche le premier obstacle : robot, géométrie réelle ou rien.
- Les tirs du joueur sont instantanés (hitscan). Un mur réel entre le joueur et le robot bloque le tir.

### Armes du joueur

| Arme | Dégâts par balle | Cadence | Chargeur | Portée utile | Déblocage |
|---|---|---|---|---|---|
| Pistolet | 20 | 3 tirs/s, semi-auto | 12 | 15 m | Départ |
| Fusil d'assaut | 14 | 9 tirs/s, auto | 30 | 30 m | Niveau 3 ou caisse |
| Fusil de précision | 120 | 0,7 tir/s, zoom ×3 | 5 | 80 m | Niveau 8 ou caisse |

Le pistolet a des munitions illimitées en réserve. Les deux autres consomment des munitions ramassées dans les caisses.

### Robots

| Robot | Rôle | Vie | Arme | Dégâts par tir | Temps de visée avant tir | Points |
|---|---|---|---|---|---|---|
| Éclaireur | Drone léger, cible facile | 40 | Pistolet | 8 | 1,2 s | 10 |
| Soldat | Ennemi standard, cherche une couverture | 100 | Fusil d'assaut, rafales de 3 | 6 par balle | 1,0 s | 25 |
| Brute | Lent, avance sur le joueur | 250 | Fusil à pompe, portée 6 m | 30 | 0,8 s | 60 |
| Tireur d'élite | Loin, statique, rare | 80 | Fusil de précision | 45 | 2,0 s, laser visible | 100 |

- Chaque robot annonce son tir : laser de visée et signal sonore pendant le temps de visée. C'est la fenêtre pour se mettre à couvert.
- Les tirs des robots sont instantanés à la fin du temps de visée. Ils touchent si la ligne entre le canon et le téléphone est dégagée à cet instant.
- Un robot détruit rapporte ses points, multipliés par la série en cours (+10 % par robot détruit sans mourir, plafond ×3).

### Vie, soin, mort

- 100 points de vie. Après 4 s sans dégât et à couvert, la vie remonte de 5 par seconde, plafonnée à 50.
- Une trousse de soin rend toute la vie. Elle apparaît sur le sol détecté, à 3–8 m du joueur en intérieur et à 15–50 m en extérieur. Il faut marcher jusqu'à 1,5 m d'elle.
- Les caisses de munitions et d'armes suivent la même règle. Les caisses d'armes sont gardées par au moins un Soldat.
- Mort en solo : la série retombe à zéro, score de la série enregistré, 60 s de récupération avant de rejouer. L'expérience et les armes débloquées sont conservées.
- Mort en coop : le joueur est « à terre » 45 s. Un coéquipier le relève en restant 3 s à moins de 2 m de lui. Sans relève, même règle qu'en solo.

### Monde permanent

- Le monde est découpé en cellules géographiques d'environ 150 m de côté. Chaque cellule a un niveau de menace qui change toutes les 30 minutes, calculé côté serveur.
- À l'ouverture, le client scanne l'espace 3 à 5 s, mesure la surface jouable, puis demande un groupe de robots adapté : 2 à 3 en dessous de 20 m², 4 à 6 jusqu'à 100 m², 6 à 12 au-delà.
- Une fois le groupe détruit, un nouveau arrive après 20 à 40 s, un peu plus fort. Il n'y a pas d'écran de fin.
- Les passants sont de la géométrie comme le reste : ils cachent les robots et bloquent les tirs. L'appli ne les identifie pas et ne les traite jamais comme cibles.

### Solo et escouade

- Solo : l'instance est privée. Deux joueurs solo côte à côte ne voient pas les mêmes robots.
- Escouade : 2 à 4 joueurs partagent une instance. Mêmes robots, mêmes objets, points de kill au tireur, bonus d'assistance de 30 % aux autres.
- On rejoint une escouade en scannant le QR code affiché par l'hôte. Ce scan sert aussi à aligner les repères AR (section 5).

## 3. Stack technique

Un seul client Unity pour iOS et Android, une logique de jeu en C# pur testable sans Unity, et un backend Nakama auto-hébergeable. Chaque brique est open source ou gratuite à cette échelle, sauf le moteur Unity lui-même.

| Couche | Choix | Raison |
|---|---|---|
| Moteur | Unity 6.3 LTS (6000.3), URP, IL2CPP, C# | Une base de code pour les deux plateformes, écosystème AR mobile le plus mûr, version LTS |
| AR | AR Foundation 6.x + plug-ins ARKit et ARCore | Occlusion, profondeur, plans, maillage, suivi d'images, et XR Simulation pour tester dans l'éditeur |
| Logique de jeu | Assembly `Game.Core` en C# pur (netstandard2.1), sans dépendance à UnityEngine | Tests rapides avec `dotnet test`, exécutable par les agents et la CI sans licence Unity |
| Architecture client | VContainer (injection), UniTask (asynchrone), Unity Input System, UI Toolkit | Bibliothèques MIT, standards actuels des studios Unity |
| Backend | Nakama (Apache-2.0), modules en Go, PostgreSQL 16 | Comptes, stockage, classements, matchs temps réel autoritaires dans un seul serveur auto-hébergeable |
| Temps réel coop | Matchs autoritaires Nakama sur WebSocket, messages Protobuf | Pas de second service réseau, schéma partagé entre Go et C# |
| Colocalisation | QR code affiché par l'hôte, lu par le suivi d'images AR Foundation, derrière `IColocalizationProvider` | Aucun service tiers, aucune donnée visuelle envoyée |
| Cellules géographiques | Index H3, résolution 9 (cellules de 150 à 200 m) | Standard ouvert, bibliothèques Go et C# |
| Infra | Docker Compose (Nakama + PostgreSQL + Prometheus + Grafana) sur une VM | Reproductible par tout contributeur en une commande |
| CI/CD | GitHub Actions, GameCI pour Unity, fastlane pour TestFlight et Play Console | Chaîne standard, gratuite pour un repo public |
| Fichiers lourds | Git LFS | Modèles, textures, sons |

Les numéros de version exacts sont figés au jalon M0 dans `docs/versions.md` : dernière version corrective de Unity 6.3 LTS, version d'AR Foundation publiée pour cet éditeur, dernière version stable de Nakama et de son SDK Unity.

### Options écartées

- **Deux applis natives Swift et Kotlin** : tout le jeu serait écrit deux fois. Unity donne le même accès à ARKit et ARCore.
- **Unreal, Godot** : Unreal est lourd pour de l'AR mobile, le support AR de Godot est trop limité.
- **Shared AR de Niantic** : le service ne fonctionne plus depuis le 1er mai 2026.
- **Cloud Anchors d'ARCore en v1** : fonctionne sur iOS et Android, mais envoie des données visuelles à Google, ce qui contredit le pilier « rien ne sort du téléphone ». Possible plus tard comme second fournisseur de colocalisation, sur consentement.
- **Netcode for GameObjects + Unity Relay** : bon produit, mais dépendance à un service Unity payant à l'usage que les contributeurs ne peuvent pas auto-héberger.

## 4. Architecture client

Toute la règle du jeu vit dans `Game.Core`, qui ne connaît ni Unity ni l'AR. Les autres assemblies l'alimentent en géométrie et en entrées, puis affichent son état. Les dépendances vont toujours vers `Game.Core`, jamais l'inverse.

Les assemblies AR, Presentation et Net dépendent de Core. Seul Net parle au serveur. L'assembly App, non dessiné, assemble le tout au démarrage.

### Assemblies

| Assembly | Contenu | Dépend de |
|---|---|---|
| `Game.Core` | Simulation à pas fixe de 30 Hz : robots, armes, vie, score, directeur d'apparition, IA, messages réseau, interfaces | Rien |
| `Game.AR` | Adaptateurs AR Foundation : pose du joueur, grille d'occupation, plans, occlusion, suivi du QR code | `Game.Core`, AR Foundation |
| `Game.Net` | Client Nakama : session, appels RPC, socket de match, sérialisation Protobuf | `Game.Core`, SDK Nakama |
| `Game.Presentation` | Modèles et animations des robots, effets, son, HUD, menus | `Game.Core`, URP, UI Toolkit |
| `Game.App` | Point de composition, scènes, cycle de vie, permissions, réglages | Tout |

### Interfaces définies dans Game.Core

- `IWorldGeometry` : `Raycast(origin, dir, maxDist)`, `IsLineClear(a, b)`, `FindSpawnPoints(...)`, `FindCoverPoints(...)`, `PlayableArea`.
- `IPlayerPose` : position et orientation de la caméra, vitesse estimée.
- `IClock`, `IRandom` : temps et hasard injectés, pour une simulation reproductible à partir d'une graine.
- `IBackend` : profil, cellule courante, groupes de robots, envoi des résultats.
- `IMatchTransport` : envoi et réception des messages d'escouade.
- `IColocalizationProvider` : transformation entre le repère local et le repère de l'escouade.

### Géométrie du monde réel

`Game.AR` construit une grille d'occupation creuse : voxels de 10 cm, rayon de 15 m autour du joueur, mise à jour à chaque image de profondeur. Un voxel est marqué plein quand une surface y est mesurée, et vidé quand la profondeur mesurée passe derrière lui. C'est ce qui permet aux passants et aux portes qui s'ouvrent d'être pris en compte.

`IWorldGeometry` interroge cette grille. Le rendu, lui, utilise la profondeur par pixel de `AROcclusionManager` pour masquer les robots derrière le décor.

| Niveau | Appareils | Source de la grille | Expérience |
|---|---|---|---|
| A | iPhone et iPad avec LiDAR | Profondeur LiDAR et maillage ARKit | Complète |
| B | Android compatibles Depth API | Profondeur ARCore | Complète, portée de profondeur plus courte |
| C | Autres appareils compatibles AR | Plans horizontaux et verticaux extrudés | Dégradée : couverture derrière murs et grands meubles seulement, message affiché au premier lancement |

### Règle de couverture

À la fin de son temps de visée, un robot touche le joueur si `IsLineClear(canon, caméra)` est vrai. Le joueur est « à couvert » quand aucun robot vivant n'a de ligne dégagée vers la caméra. S'accroupir derrière une voiture déplace réellement le téléphone, donc la règle n'a besoin d'aucun bouton.

### IA des robots

- Machine à états par robot : Arrivée, Avance, Mise à couvert, Visée, Tir, Repositionnement, Détruit.
- Déplacement au sol par A* sur une grille 2D de 20 cm tirée des voxels libres au-dessus d'un sol détecté. L'Éclaireur vole et ignore le sol.
- Les robots apparaissent hors de la ligne de vue du joueur ou à plus de 4 m, avec un effet de largage qui justifie leur arrivée.
- Le directeur d'apparition compose chaque groupe avec un budget de points fixé par la surface jouable, le niveau de menace de la cellule et le niveau du joueur.

### États de l'application

1. Démarrage.
2. Avertissement de sécurité et permissions (caméra, localisation approximative). Aucun appel réseau avant la fin de cet état (ADR 0009).
3. Connexion, ou mode hors connexion.
4. Scan de l'espace, 3 à 5 s.
5. Combat, avec passage en Pause si la vitesse dépasse le seuil ou si le suivi AR est perdu.
6. À terre ou Récupération, puis retour au scan.

### Budget de performance

- 30 images par seconde au minimum sur un téléphone milieu de gamme de 2022, 60 visées au niveau A.
- 12 robots au maximum à l'écran, 60 000 triangles visibles, un seul éclairage directionnel estimé par l'AR.
- Mise à jour de la grille d'occupation en moins de 4 ms par image, hors du thread principal.
- 15 minutes de jeu sans baisse de fréquence d'image due à la chauffe.

### Tester sans appareil

- `Game.Core` se teste avec un `FakeWorldGeometry` décrivant des pièces synthétiques (salon, rue, couloir).
- Les scènes se testent dans l'éditeur avec XR Simulation d'AR Foundation.
- Les builds de développement peuvent enregistrer poses et profondeur dans un fichier rejouable. Jamais l'image couleur, jamais dans un build de production.

## 5. Multijoueur

Le serveur détient la vérité sur la vie, les kills, le score et le butin. Les téléphones détiennent la vérité sur la géométrie, parce qu'eux seuls la voient. Cette répartition est la décision centrale du mode coop.

### Solo

- La simulation tourne en local. Le serveur fournit la graine et la composition du groupe de robots (`rpc_request_encounter`).
- À la fin de chaque groupe, le client envoie un résumé (`rpc_complete_encounter`) : durée, tirs, kills, dégâts subis. Le serveur vérifie la vraisemblance avant de créditer score et expérience (section 6).
- Hors connexion : le jeu reste jouable avec des groupes générés localement, sans score ni progression.

### Escouade : qui décide quoi

| Rôle | Tenu par | Décide de |
|---|---|---|
| Serveur de match | Match autoritaire Nakama, 15 Hz | Vie des robots et des joueurs, kills, score, butin, à terre et relève, enchaînement des groupes |
| Hôte de géométrie | Le téléphone du créateur de l'escouade | Déplacement et choix de cible des robots, à partir de sa grille d'occupation |
| Chaque client | Son propre téléphone | Si un tir de robot qui le vise est bloqué par son décor, et si ses propres tirs touchent |

- Tir d'un robot : l'hôte envoie « le robot R tire sur le joueur P depuis la position X ». Le téléphone de P teste sa ligne de vue locale et déclare touché ou bloqué. Le serveur applique les dégâts.
- Tir d'un joueur : le client teste son rayon contre sa grille locale et les positions des robots, puis envoie une déclaration de touche. Le serveur vérifie cadence, munitions et distance.
- Si l'hôte se déconnecte, ou s'il n'envoie plus de robots pendant 20 s en combat, le serveur désigne le membre connecté le plus ancien qui n'est pas en pause (ADR 0008, amendement). Il reprend depuis le dernier instantané des robots.
- Limite assumée en v1 : les robots naviguent dans la zone connue de l'hôte. L'escouade doit rester dans un rayon d'environ 15 m.

### Colocalisation par QR code

1. L'hôte crée l'escouade. Le serveur renvoie un identifiant de match et un jeton d'entrée valable 2 minutes.
2. Le téléphone de l'hôte affiche un QR code contenant ces deux valeurs, à une taille physique connue calculée depuis la densité de l'écran.
3. L'hôte tient son téléphone immobile. L'appli le vérifie avec l'accéléromètre et affiche « ne bougez pas ».
4. Le nouveau joueur vise le QR code. Le suivi d'images d'AR Foundation donne la pose du code dans son repère.
5. L'hôte envoie la pose de son écran dans son propre repère au même instant.
6. Le client calcule la transformation entre les deux repères. Le repère de l'escouade est celui de l'hôte.
7. Un bouton « resynchroniser » dans le menu d'escouade refait les étapes 2 à 6 en cas de dérive.

Cible de précision : moins de 10 cm d'écart à 5 m juste après la synchronisation.

### Messages de match

Tous définis dans `proto/match.proto`, générés pour Go et C#.

| Message | Émetteur | Fréquence |
|---|---|---|
| `PlayerState` (pose, arme, état) | Chaque client | 10 Hz |
| `RobotSnapshot` (positions, états IA) | Hôte | 10 Hz |
| `RobotFireIntent` | Hôte | À l'événement |
| `DamageReport` (touché ou bloqué) | Client visé | À l'événement |
| `ShotClaim` | Client tireur | À l'événement |
| `KillConfirmed`, `ScoreUpdate`, `WaveState` | Serveur | À l'événement |
| `PickupClaim`, `PickupGranted` | Client, puis serveur | À l'événement |
| `DownedState`, `ReviveProgress` | Serveur | 5 Hz pendant la relève |
| `HostMigration` | Serveur | À l'événement |

### Budget réseau

- Moins de 20 kbit/s par client en 4G.
- Jouable jusqu'à 200 ms de latence. Les robots distants sont interpolés avec 150 ms de retard.
- Une déconnexion de moins de 30 s conserve la place dans l'escouade.

## 6. Backend et données

Un seul serveur Nakama, étendu par un module Go dans `server/`, porte les comptes, le monde permanent, la progression, les classements et les matchs d'escouade. Le score est toujours recalculé côté serveur.

### Appels RPC

| RPC | Entrée | Sortie |
|---|---|---|
| `rpc_get_profile` | Aucune | Niveau, expérience, armes débloquées, records |
| `rpc_enter_cell` | Index H3 | Niveau de menace, fin de la période en cours |
| `rpc_request_encounter` | Index H3, surface jouable, niveau d'appareil | Identifiant de rencontre, graine, composition du groupe, objets à placer |
| `rpc_complete_encounter` | Identifiant, résumé de combat | Score et expérience crédités, déblocages |
| `rpc_create_squad` | Index H3 | Identifiant de match, jeton d'entrée |
| `rpc_join_squad` | Jeton d'entrée | Identifiant de match |
| `rpc_get_leaderboard` | Type, page | Classement |

Les RPC échangent du JSON, les matchs du Protobuf. Chaque réponse porte un champ `api_version`. Le client refuse de jouer en ligne si la version majeure diffère et propose la mise à jour.

### Modèle de données

| Objet | Stockage | Champs principaux |
|---|---|---|
| Profil | Stockage Nakama, par utilisateur | `xp`, `level`, `unlocked_weapons`, `best_streak`, `total_kills`, `settings` |
| Rencontre | Table SQL `encounters` | `id`, `user_id` ou `match_id`, `cell`, `seed`, `composition`, `issued_at`, `status`, `result` |
| État de cellule | Table SQL `cell_state` | `cell`, `period_start`, `threat_level`, `kills_in_period` |
| Classements | Classements Nakama | Score hebdomadaire mondial, meilleure série de tous les temps |
| Escouade | État en mémoire du match | Membres, hôte, robots, butin, repère partagé |

### Niveau de menace

Un entier de 1 à 5 par cellule et par période de 30 minutes. Il vaut un tirage déterministe sur `hash(sel, cell, period)`, où le sel est un secret du serveur (ADR 0013), augmenté de 1 quand plus de 50 robots ont été détruits dans la cellule pendant la période précédente. Deux joueurs dans la même cellule voient donc la même menace.

### Comptes

- Connexion anonyme par identifiant d'appareil au premier lancement, sans formulaire.
- Liaison facultative à un compte Apple ou Google pour retrouver sa progression sur un autre téléphone.
- Pseudonyme choisi par le joueur, filtré contre une liste de termes interdits.

### Contrôles de vraisemblance

- Une rencontre ne peut être terminée qu'une fois, par celui à qui elle a été délivrée, et dans l'heure.
- Durée minimale : somme des points de vie des robots divisée par les dégâts par seconde maximaux de l'arme la plus forte du joueur.
- Nombre de kills inférieur ou égal à la composition délivrée. Nombre de tirs cohérent avec les kills.
- Limite de 30 demandes de rencontre par heure et par compte.
- Un compte qui échoue 3 contrôles en 24 h est exclu des classements et signalé dans la console Nakama. Pas de bannissement automatique en v1.

### Localisation

- Le client n'envoie que l'index H3 de résolution 9, jamais de coordonnées.
- La cellule d'une rencontre est effacée de la table `encounters` après 24 h. Aucun historique de déplacement n'est conservé.

### Exploitation

- `docker compose up` lance Nakama, PostgreSQL, Prometheus et Grafana en local.
- Trois environnements : local, staging, production. Secrets en variables d'environnement, modèle dans `.env.example`.
- Migrations SQL versionnées dans `server/migrations/`, sauvegarde quotidienne de la base.
- Cible de charge v1 : 1 000 joueurs simultanés sur une VM de 4 vCPU, vérifiée par des joueurs simulés en Go (`server/loadtest/`).

## 7. Sécurité, vie privée, stores

Le jeu se joue dans des lieux réels, au milieu de vraies personnes : les garde-fous ci-dessous font partie du produit et bloquent la sortie s'ils manquent.

### Sécurité des joueurs et de l'entourage

- Écran d'avertissement au premier lancement et après chaque mise à jour : regarder où l'on marche, ne pas jouer en conduisant ni à vélo, ne pas viser des inconnus avec insistance, ne pas entrer sur une propriété privée.
- Pause automatique au-dessus de 15 km/h pendant 3 s. Reprise manuelle.
- Pause automatique si le suivi AR est perdu ou si la luminosité est trop faible pour la profondeur.
- Aucun objet à ramasser n'est placé hors du sol détecté ou à plus de 50 m.
- Les robots ne ressemblent jamais à des humains : silhouettes mécaniques, matériaux métalliques, lumière émissive.
- Sur haut-parleur, le volume de tous les tirs, du joueur et des robots, est réduit par défaut. Volume plein avec des écouteurs (ADR 0009).
- Rappel de pause après 30 minutes de jeu continu.

### Vie privée

- Images caméra et profondeur sont traitées sur l'appareil. Rien n'est enregistré ni transmis, y compris pendant la colocalisation.
- Localisation : permission approximative uniquement, convertie en index H3 sur l'appareil.
- Données stockées côté serveur : identifiant d'appareil, pseudonyme, progression, scores. Rien d'autre.
- Aucun SDK publicitaire ni d'analyse tiers en v1. Rapports de plantage sur consentement, sans image.
- Suppression du compte et export des données depuis les réglages de l'appli.
- Politique de confidentialité rédigée dans `docs/privacy.md` et publiée. À faire relire par un juriste avant la sortie.

### Conformité stores

- iOS : textes `NSCameraUsageDescription` et `NSLocationWhenInUseUsageDescription` clairs, fiche de confidentialité de l'App Store remplie.
- Android : permissions `CAMERA` et `ACCESS_COARSE_LOCATION` seulement, ARCore déclaré requis, formulaire « Sécurité des données » rempli.
- Classification d'âge : répondre aux questionnaires Apple et Google sur la violence avec armes réalistes contre des robots. Le résultat attendu est autour de 12 ans, à confirmer par les questionnaires.
- Versions minimales d'iOS et d'Android fixées à M0 selon les exigences d'AR Foundation, consignées dans `docs/versions.md`.

### Accessibilité

- Chaque signal sonore de visée est doublé d'un indicateur visuel directionnel au bord de l'écran.
- Jouable à une main, retour haptique sur les tirs et les dégâts.
- Couleurs du laser et de la barre de vie lisibles pour les daltoniens. Textes en français et en anglais dès la v1.

## 8. Repo, qualité, CI/CD, open source

Un seul repo GitHub public contient le client, le cœur, le serveur et la documentation. `main` est toujours vert et livrable.

### Arborescence

```
/
├── CLAUDE.md            règles pour les agents (reprend la section 9)
├── README.md  LICENSE  CONTRIBUTING.md  CODE_OF_CONDUCT.md  SECURITY.md
├── docs/                spec.md (ce document), adr/, versions.md, privacy.md,
│                        device-tests/, assets-licenses.md
├── core/                Game.Core : paquet UPM + csproj, et Game.Core.Tests (xUnit)
├── client/              projet Unity : Assets/Game/{AR,Net,Presentation,App}
├── proto/               fichiers .proto et script de génération Go + C#
├── balance/             réglages JSON lus par core/ et server/
├── server/              module Go Nakama, migrations/, loadtest/, docker-compose.yml
├── tools/               scripts de build et de vérification
└── .github/workflows/   core.yml, server.yml, proto.yml, client.yml, release.yml
```

`core/` est à la fois un paquet Unity (asmdef avec `noEngineReferences`) référencé par le client, et un projet .NET classique pour `dotnet test`. Les mêmes fichiers source servent aux deux.

### Règles de qualité

| Zone | Outils | Seuil |
|---|---|---|
| `core/` | `dotnet format`, analyseurs .NET, nullable activé, xUnit | 80 % de couverture de lignes, zéro avertissement |
| `server/` | `gofmt`, `golangci-lint`, `go test -race`, tests d'intégration contre Nakama en conteneur | 70 % de couverture |
| `proto/` | `buf lint`, `buf breaking` contre `main` | Aucune rupture sans changement de version majeure |
| `client/` | Unity Test Framework en EditMode et PlayMode avec XR Simulation | Tous les tests verts, build Android et iOS réussis |
| Tout le repo | `gitleaks`, vérification des licences d'assets | Aucun secret, aucun asset sans licence consignée |

### Flux Git

- Développement sur tronc : branches courtes, PR obligatoire vers `main`, fusion par squash.
- Commits au format Conventional Commits. `CODEOWNERS` par dossier.
- Une PR change un seul dossier de premier niveau, sauf les PR d'intégration de l'orchestrateur.

### CI/CD

- `core.yml`, `server.yml`, `proto.yml` : à chaque PR, en quelques minutes.
- `client.yml` : tests Unity via GameCI à chaque PR touchant `client/` ou `core/`, builds Android et iOS sur `main`.
- `release.yml` : sur un tag `v*`, fastlane envoie vers TestFlight et la piste interne de Play Console.
- La licence Unity et les certificats de signature sont des secrets GitHub. Sans eux, les jobs Unity d'un fork sont ignorés, pas en échec.

### Open source

- Licence proposée : Apache-2.0 pour le code, CC BY 4.0 pour les assets originaux. Décision à confirmer (section 11).
- Aucun asset payant ou non redistribuable dans le repo. Chaque asset tiers a une ligne dans `docs/assets-licenses.md`.
- Les modèles de départ sont des formes simples ou des assets CC0, licence vérifiée un par un.
- Unity reste un moteur propriétaire : chaque contributeur a besoin de sa propre licence Unity pour ouvrir `client/`. `core/` et `server/` n'en ont pas besoin.
- Aucune clé d'API, aucun certificat, aucun fichier `.env` dans l'historique Git.

## 9. Orchestration par Claude Code

La session principale de Claude Code est l'orchestrateur : elle découpe, délègue à autant de sous-agents que nécessaire, valide chaque livraison et fusionne. Elle n'écrit pas elle-même les fonctionnalités, seulement les contrats et l'intégration.

### Rôle de l'orchestrateur

- Lire ce document en entier, puis créer le backlog en issues GitHub, une par lot, étiquetées par jalon (M0 à M6) et par zone (`area:core`, `area:server`, etc.).
- Écrire et posséder les contrats : interfaces de `Game.Core`, fichiers `proto/`, schémas de `balance/`, signatures des RPC. Un contrat est fusionné avant tout travail parallèle qui en dépend.
- Lancer un sous-agent par lot indépendant, chacun dans son propre worktree Git et sa propre branche. Plusieurs agents du même type peuvent tourner en parallèle s'ils ne touchent pas les mêmes fichiers.
- Être le seul à fusionner dans `main` et le seul à modifier `CLAUDE.md`, `docs/spec.md` et les contrats.
- Tenir `docs/status.md` à jour : état de chaque lot, blocages, décisions attendues de l'humain.

### Agents

| Agent | Périmètre d'écriture | Mission |
|---|---|---|
| `core-sim` | `core/` | Simulation, IA des robots, armes, score, directeur d'apparition, et leurs tests |
| `ar-client` | `client/Assets/Game/AR/` | Grille d'occupation, pose, occlusion, niveaux d'appareil, suivi du QR code |
| `presentation` | `client/Assets/Game/Presentation/` | Robots, effets, son, HUD, menus, avertissements |
| `net-client` | `client/Assets/Game/Net/` | Client Nakama, transport de match, reconnexion |
| `backend` | `server/` | RPC, match d'escouade, migrations, contrôles de vraisemblance, tests de charge |
| `devops` | `.github/`, `tools/`, fichiers Docker | CI, builds, signatures, releases |
| `qa` | Dossiers de tests, `docs/device-tests/` | Tests de bout en bout, joueurs simulés, check-lists de test sur appareil |
| `docs` | `README.md`, `CONTRIBUTING.md`, `docs/` hors spec | Documentation contributeur, politique de confidentialité, mise en forme des ADR |
| `reviewer` | Lecture seule | Relire chaque PR avec un contexte neuf, sans avoir vu le travail se faire |

### Contenu obligatoire d'un brief

Un sous-agent démarre sans aucun contexte. Chaque brief contient donc :

1. L'objectif en une phrase et le numéro de l'issue.
2. Les sections de ce document à lire.
3. Les fichiers de contrat à respecter, sans les modifier.
4. Le dossier où il a le droit d'écrire.
5. Les critères d'acceptation, sous forme de tests à faire passer.
6. Les commandes à lancer avant de rendre la main (`tools/check.sh <zone>`).
7. Ce qu'il doit rendre : lien de la PR, résumé en cinq lignes, questions ouvertes.

### Validation d'une PR

Une PR est fusionnée quand les sept points sont vrais :

1. `tools/check.sh` passe en local : format, lint, tests de la zone touchée.
2. La CI est verte.
3. Des tests couvrent chaque critère d'acceptation, et les seuils de couverture de la section 8 tiennent.
4. L'agent `reviewer` a relu le diff contre ce document et ses remarques bloquantes sont traitées.
5. Aucun fichier modifié hors du périmètre du brief, aucun contrat changé sans ADR.
6. L'orchestrateur a relancé lui-même les critères d'acceptation. Il ne se fie pas au compte rendu de l'agent.
7. `docs/status.md` est à jour.

### Quand s'arrêter et demander à l'humain

- Comptes et secrets : Apple Developer, Google Play Console, licence Unity, hébergement du serveur.
- Tests sur appareil réel. Aucun agent ne peut lancer l'AR sur un téléphone : l'orchestrateur livre un build et une check-list dans `docs/device-tests/Mx.md`, l'humain teste et rapporte. Un jalon ne se ferme pas sans ce rapport.
- Licence, nom du jeu, identité visuelle, textes légaux.
- Toute dépense et tout ajout de service tiers.
- Tout écart avec un pilier de la section 1.
- Toute opération irréversible : publication sur un store, réécriture de l'historique Git, suppression de données.

Une demande en attente ne bloque que les lots qui en dépendent. L'orchestrateur la note dans `docs/status.md`, applique la valeur par défaut de l'annexe F quand il y en a une, et continue tout le reste.

### Règles de conduite

- Ne jamais désactiver, ignorer ou affaiblir un test pour rendre la CI verte.
- Ne jamais déclarer vérifié un comportement sur appareil sans rapport humain.
- Ne jamais supposer une API : lire la documentation de la version figée dans `docs/versions.md` avant d'utiliser AR Foundation, Nakama ou H3. En cas de doute, écrire un prototype jetable.
- PR de moins de 400 lignes modifiées, hors code généré.
- Un agent bloqué par un contrat le signale. Il ne le contourne pas.
- Si l'éditeur Unity n'est pas disponible dans l'environnement de l'agent, la compilation et les tests Unity passent par la CI. Le travail sur `core/` et `server/` se vérifie toujours en local.

## 10. Jalons et critères d'acceptation

Sept jalons, du repo vide à la bêta publique. Le plus risqué, la couverture réelle en AR, est testé sur téléphone dès M2. M1 et la partie AR de M2 démarrent en parallèle.

| Jalon | Contenu | Critère de sortie automatique | Test humain sur appareil |
|---|---|---|---|
| M0 Fondations | Repo, CI, contrats, versions figées, Docker Compose, scène AR vide | Les cinq workflows sont verts, builds iOS et Android produits, Nakama répond au contrôle de santé | Le build s'installe et affiche la caméra sur un iPhone et un Android |
| M1 Cœur de combat | Toute la simulation dans `Game.Core` avec `FakeWorldGeometry` | Un joueur simulé termine une rencontre. Même graine et mêmes entrées donnent le même résultat. Couverture de 80 % | Aucun |
| M2 AR solo, prototype | Grille d'occupation, visée, tir, un Soldat en formes simples, règle de couverture | Tests PlayMode en XR Simulation : un robot derrière un mur n'est ni visible ni touchable | Un tir de robot est bloqué quand on se cache derrière un canapé ou une voiture. Décision de continuer ou d'ajuster |
| M3 Solo complet | 4 robots, 3 armes, soin et caisses, vie, mort, série, HUD, son, niveaux A, B, C, pauses de sécurité | Chaque règle de la section 2 a un test. Budget de performance tenu dans le profileur | 15 minutes de jeu en intérieur et en extérieur sur un appareil de chaque niveau |
| M4 Monde permanent | Comptes, cellules, rencontres, progression, classements, contrôles de vraisemblance, mode hors connexion | Tests d'intégration contre Nakama. Un résumé de combat falsifié est rejeté | La progression survit à une réinstallation avec compte lié |
| M5 Escouade | Match autoritaire, colocalisation par QR, relève, migration d'hôte, reconnexion | Quatre clients simulés terminent une rencontre, y compris avec perte de l'hôte | 2 à 4 téléphones, iOS et Android mélangés : les robots sont au même endroit pour tous, à 10 cm près |
| M6 Bêta | Finitions, accessibilité, confidentialité, fiches stores, test de charge, documentation contributeur | 1 000 joueurs simulés tenus, gitleaks propre, check-list de la section 7 complète | Build TestFlight et piste interne Play validés par l'humain avant toute publication |

Un jalon est fermé quand ses deux colonnes de critères sont satisfaites et que `docs/status.md` le consigne.

## 11. Risques et décisions ouvertes

Le risque qui peut remettre le concept en cause est la qualité de la profondeur : c'est elle qui rend la couverture crédible. Il est levé ou non à M2.

| Risque | Conséquence | Parade |
|---|---|---|
| Profondeur courte et bruitée, surtout en extérieur | Couverture peu fiable au-delà de quelques mètres | Les robots engagent à 12 m au plus, la grille accumule les mesures dans le temps, validation sur appareil à M2 |
| iPhone sans LiDAR classés au niveau C | Une part importante des iPhone a une expérience dégradée | Message clair au lancement. Étude d'une profondeur estimée par modèle embarqué après la v1, par ADR |
| Dérive de la colocalisation | Les robots ne sont plus au même endroit pour chaque joueur | Bouton de resynchronisation, rayon d'escouade de 15 m |
| Dégâts et touches déclarés par les clients en coop | Triche possible entre amis | Acceptable en coop contre des robots. Contrôles serveur sur cadence, munitions, distance |
| Armes réalistes dans des lieux publics | Refus en revue de store, mauvaise perception par les passants | Robots non humains, avertissement, volume réduit, réponses exactes aux questionnaires d'âge |
| Chauffe et batterie | Chute de fréquence d'image après quelques minutes | Budget de performance de la section 4, test de 15 minutes à M3 |
| Les agents ne peuvent pas tester l'AR réelle | Régressions invisibles en CI | XR Simulation, sessions rejouables, test humain obligatoire à chaque jalon |

### Décisions attendues de l'humain

Aucune ne bloque le démarrage : l'annexe F fixe une valeur par défaut pour chacune. Seuls les comptes, les secrets et les tests sur téléphone exigent vraiment l'humain.

- [ ] URL du repo GitHub et droits d'accès pour Claude Code
- [ ] Recherche d'antériorité de marque pour le nom Unbot (INPI, EUIPO, USPTO, Japon) et choix de l'identifiant d'application
- [ ] Licence : Apache-2.0 pour le code et CC BY 4.0 pour les assets, ou autre
- [ ] Comptes Apple Developer et Google Play Console, licence Unity pour la CI
- [ ] Hébergeur du serveur de staging et de production
- [ ] Direction artistique des robots
- [ ] Téléphones disponibles pour les tests, au moins un par niveau A, B et C

### Sources

- Unity 6.3 LTS, documentation des paquets
- AR Foundation, journal des versions 6.x
- AR Foundation, maillage et appareils LiDAR
- Niantic Spatial SDK, fin de Shared AR
- ARCore Cloud Anchors, fonctionnement
- Nakama, versions du serveur et SDK Unity

## Annexe A. Équilibrage complet

Ces valeurs complètent la section 2 et suffisent à écrire tous les fichiers `balance/*.json`. En cas de conflit, la section 2 prime.

### Joueur et armes

| Paramètre | Pistolet | Fusil d'assaut | Fusil de précision |
|---|---|---|---|
| Temps de rechargement | 1,2 s | 2,0 s | 2,8 s |
| Dispersion | 1° | 2° puis +0,3° par balle en rafale, plafond 5° | 0,1° en zoom, 3° sans zoom |
| Réserve maximale | Illimitée | 180 | 30 |
| Apport d'une caisse de munitions | Aucun | 60 | 10 |

- Au-delà de la portée utile, les dégâts baissent linéairement jusqu'à 50 % au double de la portée, puis restent à 50 %.
- Chaque robot a un point faible lumineux (tête ou cœur). Le toucher double les dégâts.
- Changement d'arme : 0,5 s. Le rechargement est automatique chargeur vide, ou manuel par bouton.

### Robots

| Paramètre | Éclaireur | Soldat | Brute | Tireur d'élite |
|---|---|---|---|---|
| Vitesse | 2,5 m/s, vol entre 1,5 et 2,5 m de haut | 1,4 m/s | 0,9 m/s | 1,0 m/s |
| Distance de combat visée | 3 à 8 m | 4 à 12 m | 5 m ou moins | La plus grande disponible, 12 m au plus |
| Pause entre deux tirs | 2,5 s | 3,0 s entre rafales | 2,0 s | 5,0 s |
| Coût dans le budget d'apparition | 1 | 2 | 4 | 4 |
| Niveau minimal du joueur | 1 | 1 | 2 | 4, ou menace 3 et plus |
| Utilise les couvertures | Non, tourne autour du joueur | Oui | Non, avance tout droit | Oui, change de poste après 2 tirs |

- Jetons d'attaque : 2 robots au plus sont en Visée en même temps, 3 quand la menace vaut 4 ou 5. En escouade, la limite s'applique par joueur visé.
- Un robot qui perd 30 % de sa vie maximale pendant sa visée est interrompu 0,5 s et recommence sa visée. La Brute n'est jamais interrompue.

### Budget d'apparition

| Surface jouable | Budget de base | Robots au maximum |
|---|---|---|
| Moins de 20 m² | 3 | 3 |
| 20 à 100 m² | 6 | 6 |
| Plus de 100 m² | 10 | 12 |

```
budget = base
       × (1 + 0,15 × (menace − 1))
       × (1 + 0,05 × min(niveau, 20))
       × (1 + 0,10 × min(groupes détruits dans la série, 10))
       × (1 + 0,60 × (joueurs − 1))
```

Le budget est arrondi à l'entier inférieur. Le directeur tire les robots au hasard parmi ceux autorisés, tant que le budget et le plafond le permettent, avec au moins un Éclaireur ou un Soldat par groupe. S'il manque des points d'apparition valides, il fait apparaître moins de robots plutôt que d'en placer un mal.

### Objets

- Trousse de soin : apparaît quand la vie passe sous 60 et qu'aucune n'est présente. Une seule à la fois, 45 s au moins entre deux.
- Caisse de munitions : apparaît quand la réserve d'une arme équipée passe sous 25 %. Une seule à la fois.
- Caisse d'arme : 10 % de chance par groupe à partir du niveau 2. Elle prête une arme non débloquée avec 60 ou 10 munitions, jusqu'à la mort du joueur.
- Un objet non ramassé disparaît après 120 s.

### Progression et classements

- L'expérience gagnée est égale aux points marqués, multiplicateur compris.
- Passer du niveau n au niveau n+1 demande 300 × n points d'expérience. Niveau maximal : 30.
- Classement hebdomadaire : somme des points de la semaine, remise à zéro le lundi à 00:00 UTC.
- Classement de la meilleure série : plus haut score atteint en une seule série, sans remise à zéro.
- Seules les rencontres en solo et en escouade validées par le serveur comptent.

### Scan initial

Le scan se termine dès que 4 m² de sol sont détectés et que 3 s sont passées. Après 15 s sans y arriver, l'appli affiche « bougez lentement le téléphone vers le sol et les murs » et continue de scanner.

## Annexe B. IA des robots, état par état

Chaque robot suit la même machine à états, réglée par son type. La simulation est en pause quand l'appli l'est : aucun robot n'agit pendant une perte de suivi.

| État | Ce que fait le robot | Il en sort quand |
|---|---|---|
| Arrivée | Effet de largage de 1,5 s. Vulnérable après 0,5 s | L'effet est terminé : passe en Avance |
| Avance | Se déplace vers sa distance de combat par le chemin A* | Un point de couverture est à moins de 4 m et son type en utilise : Mise à couvert. Sinon, il a un jeton, une ligne dégagée et la bonne distance : Visée |
| Mise à couvert | Rejoint le point et attend, caché du joueur | Il obtient un jeton d'attaque : sort de 0,6 m sur le côté et passe en Visée |
| Visée | Immobile, laser et signal sonore pendant son temps de visée | Le temps est écoulé : Tir. La ligne est coupée plus de 0,5 s, ou il est interrompu : rend son jeton et passe en Repositionnement |
| Tir | Tire. Les dégâts s'appliquent si la ligne est dégagée à cet instant | Toujours : rend son jeton, attend sa pause entre deux tirs, puis Repositionnement |
| Repositionnement | Choisit un nouveau point à 2 m au moins de l'ancien | Il y est : Avance. Sans ligne dégagée depuis 6 s, il contourne par le côté le plus court |
| Détruit | Explosion de 1 s, puis retrait. Les points sont attribués à l'entrée dans l'état | Fin |

- Point de couverture : case de sol libre, voisine d'un obstacle, d'où la ligne vers le joueur est coupée à 1 m de haut.
- Sans chemin possible, le robot reste sur place et tire de là s'il a une ligne dégagée.
- Choix de cible en escouade : le joueur debout le plus proche avec une ligne dégagée. Changement de cible au plus toutes les 4 s. Un joueur à terre n'est jamais visé.
- L'Éclaireur ne passe jamais par Mise à couvert : entre deux tirs, il tourne autour de sa cible à sa distance de combat.
- La Brute ne passe jamais par Mise à couvert ni Repositionnement : elle avance, vise, tire, recommence.

## Annexe C. Écrans, HUD, son, direction artistique

L'appli est verrouillée en portrait et jouable d'une seule main. Les commandes se placent côté pouce et s'inversent pour les gauchers dans les réglages.

### Écrans

| Écran | Contenu | Cas particuliers |
|---|---|---|
| Démarrage | Logo, connexion au serveur | Sans réseau après 5 s : proposer le mode hors connexion |
| Avertissement | Les quatre règles de sécurité, bouton « J'ai compris » | Au premier lancement et après chaque mise à jour |
| Permissions | Explication, puis demande système | Caméra refusée : écran bloquant avec lien vers les réglages. Localisation refusée : jeu possible avec une menace fixe de 2, sans effet de cellule |
| Scan | Consigne de balayage, progression | Annexe A, scan initial |
| Combat | HUD ci-dessous | |
| Pause | Reprendre, réglages, quitter l'escouade | Affiche la raison si la pause est automatique |
| À terre, Récupération | Compte à rebours, score de la série, meilleurs kills | En escouade : position des coéquipiers |
| Profil | Niveau, expérience, armes, records | |
| Classements | Hebdomadaire et meilleure série, rang du joueur | |
| Escouade | Créer (affiche le QR), rejoindre (scanner), membres, resynchroniser, quitter | |
| Réglages | Volume, haptique, langue, main dominante, compte (lier, exporter, supprimer), confidentialité, licences | |

### HUD de combat

- Réticule central, qui s'élargit avec la dispersion.
- Barre de vie et icône « à couvert » en haut à gauche. Score et multiplicateur de série en haut à droite.
- Bouton de tir en bas côté pouce, rechargement et changement d'arme au-dessus, zoom pour le fusil de précision.
- Munitions du chargeur et de la réserve près du bouton de tir.
- Flèches au bord de l'écran : rouges pour un robot en Visée hors champ, blanches pour la direction des dégâts reçus.
- Marqueurs des objets avec leur distance en mètres. En escouade, marqueurs des coéquipiers et jauge de relève.
- Bouton pause en haut au centre.

### Son et haptique

- Un son distinct par événement : tir de chaque arme, rechargement, visée de robot (montée en hauteur sur le temps de visée), tir de robot, impact sur décor, impact sur robot, destruction, dégât reçu, soin, ramassage, montée de niveau, relève.
- Sons spatialisés selon la position du robot. Pas de musique en combat en v1.
- Haptique : léger au tir, fort au dégât reçu, double impulsion à la mort.

### Direction artistique par défaut

- Robots en volumes simples, métal sombre, yeux et point faible orange lumineux. Aucune forme humaine réaliste.
- Armes visibles en bas de l'écran, modèles simples et crédibles.
- Interface sobre, police Inter (licence OFL), une couleur d'accent orange, textes blancs sur fond sombre translucide.
- Tous les textes passent par des tables de traduction, en français et en anglais.

## Annexe D. Schémas de données

Ces schémas sont les contrats de départ que l'orchestrateur fusionne à M0. Il peut ajouter des champs, pas en retirer ni en renommer sans ADR.

### Messages de match (proto/match.proto)

Positions en mètres dans le repère de l'escouade, axe Y vers le haut. Le code d'opération Nakama de chaque message est le numéro en commentaire.

```proto
syntax = "proto3";
package unbot.match.v1;

message Vec3 { float x = 1; float y = 2; float z = 3; }
message Quat { float x = 1; float y = 2; float z = 3; float w = 4; }

enum WeaponId { PISTOL = 0; ASSAULT_RIFLE = 1; SNIPER_RIFLE = 2; }
enum RobotType { SCOUT = 0; SOLDIER = 1; BRUTE = 2; MARKSMAN = 3; }
enum RobotState { ARRIVING = 0; ADVANCING = 1; IN_COVER = 2; AIMING = 3;
                  FIRING = 4; REPOSITIONING = 5; DESTROYED = 6; }
enum PlayerStatus { ALIVE = 0; DOWNED = 1; RECOVERING = 2; PAUSED = 3; }
enum PickupType { MEDKIT = 0; AMMO_CRATE = 1; WEAPON_CRATE = 2; }
enum MatchPhase { LOBBY = 0; SCANNING = 1; ENCOUNTER = 2; INTERMISSION = 3; }

// 1  client -> serveur -> tous, 10 Hz
message PlayerState { uint32 tick = 1; Vec3 position = 2; Quat rotation = 3;
                      WeaponId weapon = 4; PlayerStatus status = 5; }

// 2  hote -> serveur -> tous, 10 Hz
message RobotSnapshot { uint32 tick = 1; repeated RobotPose robots = 2; }
message RobotPose { uint32 robot_id = 1; Vec3 position = 2; float yaw = 3;
                    RobotState state = 4; string target_user_id = 5;
                    float aim_progress = 6; }

// 3  hote -> serveur -> tous
message RobotFireIntent { uint32 robot_id = 1; string target_user_id = 2;
                          Vec3 muzzle = 3; uint32 shot_seq = 4; }

// 4  client vise -> serveur
message DamageReport { uint32 robot_id = 1; uint32 shot_seq = 2; bool blocked = 3; }

// 5  client tireur -> serveur
message ShotClaim { uint32 shot_seq = 1; WeaponId weapon = 2; Vec3 origin = 3;
                    Vec3 direction = 4; uint32 robot_id = 5; bool weak_point = 6;
                    float distance = 7; }

// 6  serveur -> tous
message RobotDamaged { uint32 robot_id = 1; int32 health = 2; string by_user_id = 3; }

// 7  serveur -> tous
message KillConfirmed { uint32 robot_id = 1; string by_user_id = 2;
                        int32 points = 3; repeated string assist_user_ids = 4; }

// 8  serveur -> tous
message ScoreUpdate { string user_id = 1; int64 streak_score = 2;
                      float multiplier = 3; int32 health = 4; }

// 9  serveur -> tous
message WaveState { MatchPhase phase = 1; uint32 wave = 2; uint64 seed = 3;
                    repeated RobotSpawn spawns = 4; repeated Pickup pickups = 5;
                    uint32 next_wave_in_ms = 6; }
message RobotSpawn { uint32 robot_id = 1; RobotType type = 2; }
message Pickup { uint32 pickup_id = 1; PickupType type = 2; Vec3 position = 3;
                 WeaponId weapon = 4; }

// 10 hote -> serveur : position choisie pour un robot ou un objet
message PlacementReport { repeated RobotPlacement robots = 1; repeated Pickup pickups = 2;
                          float playable_area_m2 = 3; }
message RobotPlacement { uint32 robot_id = 1; Vec3 position = 2; }

// 11 client -> serveur, 12 serveur -> tous
message PickupClaim { uint32 pickup_id = 1; }
message PickupGranted { uint32 pickup_id = 1; string user_id = 2; }

// 13 serveur -> tous, 5 Hz pendant une releve
message DownedState { string user_id = 1; uint32 remaining_ms = 2;
                      string reviver_user_id = 3; float revive_progress = 4; }

// 14 serveur -> tous
message HostMigration { string new_host_user_id = 1; RobotSnapshot last_snapshot = 2; }

// 15 hote <-> nouveau joueur, via le serveur
message ColocSample { string from_user_id = 1; uint64 server_time_ms = 2;
                      Vec3 qr_position = 3; Quat qr_rotation = 4; bool still = 5; }

// 16 serveur -> un client
message MatchError { string code = 1; string detail = 2; }
```

### Cycle de vie d'un match d'escouade

1. `LOBBY` : créé par `rpc_create_squad`. 4 joueurs au plus. Entrée par jeton uniquement.
2. `SCANNING` : l'hôte envoie `PlacementReport` avec la surface jouable. Le serveur compose le groupe avec la même fonction qu'en solo.
3. `ENCOUNTER` : le serveur envoie `WaveState`, l'hôte place les robots et les objets et renvoie leurs positions.
4. `INTERMISSION` : 20 à 40 s après le dernier robot détruit, puis retour à l'étape 2.
5. Le match se ferme après 60 s sans joueur connecté. Le serveur crédite score et expérience à chaque fin de groupe.

Les relèves sont calculées par le serveur à partir des `PlayerState` : distance de moins de 2 m tenue 3 s.

### RPC (JSON)

```
rpc_request_encounter
  entrée  { "cell": "891f1d48a37ffff", "playable_area_m2": 34.5, "device_tier": "A" }
  sortie  { "api_version": "1.0", "encounter_id": "uuid", "seed": 1234567890,
            "threat_level": 3, "wave": 1,
            "robots": [ { "robot_id": 1, "type": "SOLDIER" } ],
            "pickups": [ { "pickup_id": 1, "type": "MEDKIT" } ],
            "expires_at": "2026-12-01T12:00:00Z" }

rpc_complete_encounter
  entrée  { "encounter_id": "uuid", "duration_ms": 48200, "shots_fired": 61,
            "kills": [ { "robot_id": 1, "weapon": "PISTOL", "weak_point": false,
                         "at_ms": 12040 } ],
            "damage_taken": 38, "died": false }
  sortie  { "api_version": "1.0", "points": 55, "xp_total": 1240, "level": 3,
            "streak_score": 310, "multiplier": 1.4, "unlocked": [ "ASSAULT_RIFLE" ] }
```

Erreurs communes à tous les RPC, dans `{ "error": { "code": ..., "message": ... } }` : `UNAUTHENTICATED`, `INVALID_ARGUMENT`, `NOT_FOUND`, `ALREADY_COMPLETED`, `EXPIRED`, `RATE_LIMITED`, `IMPLAUSIBLE`, `VERSION_MISMATCH`, `SQUAD_FULL`.

### Tables SQL

```sql
CREATE TABLE encounters (
  id            UUID PRIMARY KEY,
  user_id       UUID,
  match_id      TEXT,
  cell          TEXT,                      -- vidé après 24 h
  seed          BIGINT NOT NULL,
  wave          INT NOT NULL,
  composition   JSONB NOT NULL,
  issued_at     TIMESTAMPTZ NOT NULL DEFAULT now(),
  expires_at    TIMESTAMPTZ NOT NULL,
  status        TEXT NOT NULL DEFAULT 'issued',   -- issued, completed, expired, rejected
  result        JSONB,
  CHECK (user_id IS NOT NULL OR match_id IS NOT NULL)
);
CREATE INDEX encounters_user_issued ON encounters (user_id, issued_at DESC);

CREATE TABLE cell_state (
  cell            TEXT NOT NULL,
  period_start    TIMESTAMPTZ NOT NULL,
  threat_level    SMALLINT NOT NULL CHECK (threat_level BETWEEN 1 AND 5),
  kills_in_period INT NOT NULL DEFAULT 0,
  PRIMARY KEY (cell, period_start)
);

CREATE TABLE plausibility_flags (
  id         BIGSERIAL PRIMARY KEY,
  user_id    UUID NOT NULL,
  rule       TEXT NOT NULL,
  detail     JSONB,
  created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
```

Les lignes de `cell_state` de plus d'une heure (deux périodes) sont supprimées par une tâche qui tourne toutes les 10 minutes : la menace ne relit que la période précédente (ADR 0013).

### Fichiers de réglage

`balance/` contient `player.json`, `weapons.json`, `robots.json`, `spawn.json`, `pickups.json`, `progression.json` et `safety.json`, chacun validé par un schéma JSON dans `balance/schema/`. `core/` et `server/` chargent les mêmes fichiers. Un test vérifie que chaque valeur de la section 2 et de l'annexe A s'y retrouve.

## Annexe E. Algorithmes AR

Ces algorithmes décrivent le comportement attendu. Les noms exacts des API AR Foundation sont à lire dans la documentation de la version figée, pas à déduire d'ici.

### Grille d'occupation

1. Repère : celui de la session AR, aligné sur la gravité, Y vers le haut. Voxels de 10 cm rangés en blocs creux de 16 × 16 × 16, indexés par table de hachage.
2. À chaque image de profondeur, prendre un échantillon sur une grille de 80 × 60 points.
3. Garder les points dont la confiance est moyenne ou haute et la profondeur entre 0,3 m et 8 m.
4. Reprojeter chaque point dans le repère de la session avec la pose et les paramètres de la caméra de cette image.
5. Augmenter de 1 le compteur du voxel touché, plafond 8.
6. Parcourir le rayon caméra vers point par pas de 10 cm, jusqu'à 15 cm avant le point, et diminuer de 1 le compteur de chaque voxel traversé, plancher 0.
7. Un voxel est plein quand son compteur vaut 3 ou plus.
8. Supprimer les blocs à plus de 15 m du joueur.

Le calcul tourne dans un job Burst hors du thread principal. Les lectures (`Raycast`, `IsLineClear`) se font sur une copie stable échangée une fois par image.

### Requêtes

- `Raycast` : parcours de voxels en 3D par l'algorithme DDA, renvoie le premier voxel plein.
- `IsLineClear(a, b)` : même parcours entre les deux points, en ignorant les 20 premiers et les 20 derniers centimètres.
- Sol : le plus grand plan horizontal détecté sous la caméra. Sa hauteur définit y = 0 du jeu.
- Grille de navigation : cases de 20 cm sur le sol. Une case est libre si aucun voxel n'est plein entre 0,2 m et 1,8 m au-dessus.
- Surface jouable : aire des cases libres reliées à la case du joueur.
- Point d'apparition : case libre à 3 m au moins du joueur, hors de sa ligne de vue si possible, à 0,5 m au moins de tout obstacle.

### Niveau C, sans profondeur

- Chaque plan vertical détecté est transformé en voxels pleins sur toute sa surface, sur 10 cm d'épaisseur.
- Chaque plan horizontal situé à plus de 0,3 m du sol (table, lit) est transformé en volume plein jusqu'au sol.
- Le rendu masque les robots derrière ces volumes. Sur iOS, la segmentation des personnes masque aussi les robots derrière les passants.

### Calcul de la colocalisation

```
P_H = pose du QR code dans le repère de l'hôte H
P_J = pose du QR code dans le repère du nouveau joueur J
T   = P_H × inverse(P_J)          transformation de J vers H
X_H = T × X_J                     pour toute pose X
```

- Les deux repères étant alignés sur la gravité, ne garder de T que la translation et la rotation autour de Y.
- Faire la moyenne sur 10 images où le suivi est stable des deux côtés. Rejeter et recommencer si les mesures s'écartent de plus de 3 cm ou de 2°.
- P_H vaut la pose de la caméra de l'hôte, décalée jusqu'au centre de son écran. Le décalage vient d'une table par modèle dans `client/Assets/Game/AR/Resources/DeviceOffsets.json`, avec une valeur générique pour les modèles absents.
- Taille physique du QR code : côté en pixels divisé par la densité de l'écran. La même table corrige les densités mal déclarées.
- Toutes les positions envoyées sur le réseau sont dans le repère H. Chaque client convertit à l'envoi et à la réception.

## Annexe F. Valeurs par défaut des décisions

Claude Code applique ces valeurs sans attendre. L'humain peut les changer à tout moment : chacune tient dans un seul fichier.

| Décision | Valeur par défaut | Où la changer |
|---|---|---|
| Nom du jeu | Unbot | `client/ProjectSettings` et `README.md` |
| Identifiant d'application | `dev.unbot.app` | `tools/app-config.json` |
| Licence | Apache-2.0 pour le code, CC BY 4.0 pour les assets originaux | `LICENSE`, `docs/assets-licenses.md` |
| Versions minimales | iOS 16 et Android 10, relevées si AR Foundation l'exige | `docs/versions.md` |
| Hébergement | Aucun fournisseur imposé : tout tourne par Docker Compose sur n'importe quelle VM Linux | `server/docker-compose.yml` |
| Direction artistique | Annexe C | `docs/art-direction.md` |
| Langues | Français et anglais, anglais par défaut hors France | Tables de traduction |
| Adresse du serveur | `localhost` en développement, variable `NAKAMA_HOST` ailleurs | `.env` |

### Ce qui exige vraiment l'humain

| Besoin | Bloque | En attendant |
|---|---|---|
| Accès en écriture au repo GitHub | Tout | Rien ne démarre sans lui |
| Licence Unity pour la CI | Les tests et builds Unity en CI | `core/` et `server/` avancent, le code client est écrit et relu sans être compilé en CI |
| Comptes Apple et Google, certificats | Les builds installables et les tests sur téléphone | Tous les lots continuent, la fermeture des jalons M0, M2, M3, M4, M5 et M6 attend |
| Tests sur téléphone | La fermeture de ces mêmes jalons | L'orchestrateur prépare les check-lists et passe au jalon suivant en marquant le précédent « en attente de test » |
| Serveur de staging | Le test de charge de M6 | Tests contre Docker Compose en local |
| Relecture juridique de la politique de confidentialité | La publication sur les stores | Brouillon rédigé |

## Annexe G. Backlog initial et prompt de démarrage

Le backlog ci-dessous est le découpage de départ. L'orchestrateur le transforme en issues et peut le redécouper, sans retirer de lot.

### Lots par jalon

| Jalon | Lot | Agent | Dépend de |
|---|---|---|---|
| M0 | Structure du repo, fichiers communautaires, `CLAUDE.md`, `tools/check.sh` | docs, devops | Rien |
| M0 | Contrats : interfaces `Game.Core`, `proto/`, schémas `balance/`, signatures RPC | Orchestrateur | Rien |
| M0 | Workflows CI, Docker Compose, `docs/versions.md` | devops | Structure |
| M0 | Projet Unity vide avec AR Foundation, scène caméra, builds iOS et Android | ar-client | Structure |
| M1 | Armes, tir, dispersion, dégâts, rechargement | core-sim | Contrats |
| M1 | Vie, régénération, mort, série, score | core-sim | Contrats |
| M1 | Machine à états des robots, jetons d'attaque, A* | core-sim | Contrats |
| M1 | Directeur d'apparition, objets, chargement de `balance/` | core-sim | Contrats |
| M1 | `FakeWorldGeometry`, joueur simulé, test de reproductibilité | core-sim, qa | Lots M1 |
| M2 | Grille d'occupation, requêtes, détection du niveau d'appareil | ar-client | Contrats |
| M2 | Occlusion du rendu, pose du joueur, sol et navigation | ar-client | Grille |
| M2 | Boucle de jeu minimale : scan, un Soldat, tir, couverture, HUD brut | presentation | M1 partiel, grille |
| M3 | Quatre robots : modèles, animations, effets, sons | presentation | M2 |
| M3 | HUD complet, écrans de l'annexe C, traductions | presentation | M2 |
| M3 | Niveau C, pauses de sécurité, avertissement, accessibilité | ar-client, presentation | M2 |
| M3 | Mesures de performance et optimisation | qa, ar-client | Lots M3 |
| M4 | Module Go : comptes, profil, cellules, menace | backend | Contrats |
| M4 | Rencontres, contrôles de vraisemblance, classements, migrations | backend | Module |
| M4 | Client Nakama, mode hors connexion, liaison de compte, suppression et export | net-client | Module |
| M5 | Match autoritaire, cycle de vie, relève, migration d'hôte | backend | M4 |
| M5 | Transport de match, interpolation, conversion de repère | net-client | Match |
| M5 | Colocalisation par QR, écran Escouade | ar-client, presentation | Transport |
| M5 | Clients simulés à quatre, tests de perte d'hôte | qa | Lots M5 |
| M6 | Test de charge, tableaux de bord, sauvegardes | backend, devops | M5 |
| M6 | Fiches stores, politique de confidentialité, documentation contributeur | docs | M5 |
| M6 | Chaîne de release, signatures, builds de bêta | devops | Comptes |

### Tests obligatoires

- Chaque ligne des tableaux de la section 2 et de l'annexe A a un test unitaire dans `core/` qui porte sa valeur.
- Chaque transition de l'annexe B a un test.
- Chaque RPC a un test nominal et un test par code d'erreur possible.
- Chaque message de l'annexe D a un test d'aller-retour Go vers C# et C# vers Go.
- La grille d'occupation a des tests sur des images de profondeur synthétiques : mur, obstacle qui apparaît, obstacle qui disparaît.
- La colocalisation a un test avec deux repères décalés d'une transformation connue.

### Prompt de démarrage

À coller dans Claude Code, à la racine du repo, après avoir exporté ce document en Markdown dans `docs/spec.md`.

```
Tu es l'orchestrateur du projet décrit dans docs/spec.md. Lis ce fichier en entier
avant toute action. Il est la source de vérité.

Ton rôle est défini en section 9 : tu découpes, tu délègues à autant de sous-agents
que nécessaire, tu valides chaque livraison toi-même et tu es le seul à fusionner
dans main. Tu n'écris toi-même que les contrats et l'intégration.

Commence par le jalon M0 :
1. Crée CLAUDE.md à partir de la section 9 et la structure de la section 8.
2. Crée les issues GitHub à partir de l'annexe G.
3. Écris et fusionne les contrats (section 4, annexe D).
4. Lance les sous-agents des lots M0, puis M1 et la partie AR de M2 en parallèle.

Enchaîne ensuite les jalons jusqu'à M6 sans attendre de confirmation entre eux.
Applique les valeurs par défaut de l'annexe F pour toute décision non tranchée.
Ne t'arrête que pour les besoins listés dans « Ce qui exige vraiment l'humain » :
note-les dans docs/status.md, continue tous les lots qui n'en dépendent pas, et
résume en fin de session ce qui attend une action humaine.

Ne déclare jamais vérifié un comportement que tu n'as pas observé. Ne désactive
jamais un test pour faire passer la CI. Avant d'utiliser une API d'AR Foundation,
de Nakama ou de H3, lis la documentation de la version figée dans docs/versions.md.
```

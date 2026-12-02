# Check-list de sortie (section 7)

> **Brouillon, à valider par le mainteneur.** La section 7 de la spec dit que ses garde-fous « font partie du produit et bloquent la sortie s'ils manquent ». Le critère automatique de M6 demande cette check-list complète. Chaque point dit où il est satisfait dans le code, ou pourquoi il ne l'est pas encore.

État relevé sur `main` au commit `8d249b0` (issue #25). Légende :

- **Testé** : le code existe et des tests automatiques le vérifient (`tools/check.sh <zone>`).
- **Écrit** : le code existe mais dépend d'Unity, jamais compilé faute de licence (voir `client/README.md`).
- **Absent** : rien dans le code.
- **Humain** : attend une décision, un compte ou un test sur appareil.

Aucun point ne peut être déclaré tenu sur appareil sans rapport humain dans [`device-tests/`](device-tests/README.md).

## Sécurité des joueurs et de l'entourage

| Point de la spec | État | Où | Reste à faire |
|---|---|---|---|
| Écran d'avertissement au premier lancement et après chaque mise à jour | Testé hors Unity ; affichage écrit | `client/Assets/Game/App/Core/AppFlow.cs` (version acceptée gardée sous `unbot.warning.accepted_version`, comparée à la version de l'appli), tests `client/Assets/Game/App/Tests/EditMode/Core/AppFlowTests.cs` ; textes dans `client/Assets/Game/Presentation/Core/TextTable.cs` | Humain : valider les textes (recopiés dans [`store/in-app-texts.md`](store/in-app-texts.md)). Constater l'affichage sur appareil |
| Pause automatique au-dessus de 15 km/h pendant 3 s, reprise manuelle | Testé hors Unity | `core/Runtime/Simulation/SafetyMonitor.cs`, réglages `balance/safety.json`, tests `core/Tests~/Simulation/SafetyMonitorTests.cs` ; vitesse mesurée par `client/Assets/Game/AR/Tracking/VelocityEstimator.cs`, tests `client/Assets/Game/AR/Tests/EditMode/Tracking/` | Humain : comportement du suivi AR au-delà de 15 km/h (`docs/status.md`, « Points de conception à juger sur appareil ») |
| Pause automatique si le suivi AR est perdu ou si la lumière est trop faible | Testé hors Unity ; adaptateur écrit | `core/Runtime/Simulation/SafetyMonitor.cs` ; `client/Assets/Game/AR/ArPlayerPose.cs` et `client/Assets/Game/AR/Tracking/LightGate.cs` | Humain : seuil de lumière à régler sur appareil |
| Aucun objet hors du sol détecté ni à plus de 50 m | Testé hors Unity | `core/Runtime/Spawning/PickupPlacement.cs` (case praticable du sol, distance bornée par `max_distance_m` de `balance/pickups.json`) ; tests `core/Tests~/Spawning/` | Humain : la grille d'occupation couvre 15 m, la spec place les objets à 15–50 m en extérieur (`docs/status.md`) |
| Robots jamais d'apparence humaine | Écrit | `client/Assets/Game/Presentation/RobotView.cs` (formes simples : ni bras, ni jambes, ni tête), [`art-direction.md`](art-direction.md) | Humain : direction artistique des robots, apparence du Soldat |
| Volume des tirs réduit sur haut-parleur, plein avec écouteurs | **Absent** | Le facteur est lu (`speaker_volume_factor` de `balance/safety.json`, `core/Runtime/Balance/PlayerConfig.cs`) mais aucun son n'est joué : `SilentFeedback` (`client/Assets/Game/App/Core/GameEventListeners.cs`) | Lot son (M3) : appliquer le facteur et détecter les écouteurs |
| Rappel de pause après 30 minutes de jeu continu | Testé hors Unity ; affichage écrit | `core/Runtime/Simulation/GameSimulation.cs` (événement `BreakReminder`), `client/Assets/Game/Presentation/Core/HudModel.cs`, `HudView.cs` | — |

## Vie privée

| Point de la spec | État | Où | Reste à faire |
|---|---|---|---|
| Caméra et profondeur traitées sur l'appareil, rien d'enregistré ni de transmis, y compris en colocalisation | Écrit ; vérifié par lecture | La profondeur est copiée en mémoire dans la grille d'occupation (`client/Assets/Game/AR/DepthFrameSource.cs`, `Occupancy/`). Aucun appel d'écriture de fichier, de capture d'écran ou d'encodage d'image dans `client/Assets/Game` ni `core/Runtime` (recherche de `ReadPixels`, `EncodeToPNG`, `EncodeToJPG`, `ScreenCapture`, `File.Write`, `WebCamTexture`) | Refaire cette recherche à chaque sortie ; la colocalisation (#22) n'est pas encore fusionnée |
| Localisation approximative seulement, convertie en index H3 sur l'appareil | Écrit, non branché | `client/Assets/Game/Net/Core/Cells/ICellIndexer.cs` (résolution 9), `H3CellIndexer.cs` ; « Low Accuracy Location » dans `client/ProjectSettings/ProjectSettings.asset` ; le serveur refuse toute autre résolution (`server/internal/cell/cell.go`) | Le client ne lit pas encore la position (`AppBootstrap.StartBackend` : pas de cellule) ; DLL H3 à déposer (`docs/status.md`) |
| Données serveur : identifiant d'appareil, pseudonyme, progression, scores, rien d'autre | **Écart** | Le serveur garde aussi l'historique des rencontres avec leur résumé de combat et les signalements de vraisemblance jusqu'à la suppression du compte (`server/migrations/0001_init.sql`, `0003_player_state.sql`), et la cellule 24 h, retrouvable ensuite 7 à 8 jours par `encounters.cell_kills_applied` recoupé avec `cell_state` (#275). La liaison Apple ou Google, telle qu'écrite, importerait l'adresse électronique (voir ci-dessous, #272). Les API client standard de Nakama exposent aux autres joueurs des champs du compte et des classements (#276) ; aucun filtre serveur des pseudonymes (#277) | Humain : accepter ces données dans la politique ([`privacy.md`](privacy.md) les décrit) ou demander une durée de conservation plus courte |
| Aucun SDK publicitaire ni d'analyse ; rapports de plantage sur consentement, sans image | **Non tenu** en l'état ; contrôle statique partiel | Satori (client d'analyse embarqué par le paquet Nakama, `client/Packages/manifest.json`) et `com.unity.modules.unityanalytics` sont dans le projet. `tools/check.sh client` vérifie seulement qu'aucun fichier `.cs`, `.asmdef` ou `.asmref` de `client/Assets/` ne contient le mot « satori » : il ne regarde ni les paquets, ni le module Unity Analytics, ni le build. Aucun rapport de plantage dans le code | Humain : accepter ou retirer Satori (code mort) ; neutraliser le module `com.unity.modules.unityanalytics` (`client/README.md`, « Première ouverture », point 13) |
| Suppression du compte et export des données depuis les réglages | Serveur testé, export incomplet (#273) ; client partiel | Serveur : `rpc_export_data` (`server/internal/encounter/export.go`), effacement à la suppression (`server/internal/encounter/purge.go`, `server/internal/module/storage.go`, tâche des joueurs sans compte toutes les 10 min), tests d'intégration `server/internal/itest/export_test.go`, `deletion_test.go`. Client : `DeleteAccountAsync` (`client/Assets/Game/Net/NakamaRpcTransport.Account.cs`) | Écran Réglages (#14) ; ajout de l'export à `IBackend` (`docs/rpc.md`) ; export complet (#273) |
| Politique de confidentialité rédigée, publiée, relue par un juriste | Brouillon | [`privacy.md`](privacy.md), [`privacy.en.md`](privacy.en.md) | Humain : responsable de traitement, hébergeur, relecture juridique, publication |

Point à régler avant publication : `client/Assets/Game/Net/NakamaConfig.cs` a pour valeurs par défaut `http`, `localhost` et la clé de développement. `NetBuildCheck` (`client/Assets/Game/Net/Editor/NetBuildCheck.cs`) refuse un build de release dont l'asset a un hôte vide, une clé vide ou de développement, ou un schéma autre que `https` hors `localhost` et `127.0.0.1` (écrit, jamais compilé) : l'asset de production doit être rempli en `https`, sans être commité.

Point à trancher, suivi par #272 : le SDK Nakama 3.23.0 appelle la liaison Apple et Google avec `importEmail` à vrai par défaut, et Nakama 3.42.0 enregistre alors l'adresse électronique du compte lié, ainsi que le nom et l'avatar Google si le pseudonyme est vide. Les appels de `NakamaRpcTransport.Account.cs` ne passent pas ce paramètre.

## Conformité stores

| Point de la spec | État | Où | Reste à faire |
|---|---|---|---|
| iOS : `NSCameraUsageDescription` et `NSLocationWhenInUseUsageDescription` clairs | Écrit, anglais seulement | `client/Assets/Game/App/Editor/ProjectSetup.cs`, `client/ProjectSettings/ProjectSettings.asset` | Humain : valider les textes ; version française proposée dans [`store/in-app-texts.md`](store/in-app-texts.md) |
| Fiche de confidentialité App Store remplie | Brouillon | [`store/app-store.md`](store/app-store.md) | Humain : compte Apple Developer, saisie |
| Android : `CAMERA` et `ACCESS_COARSE_LOCATION` seulement, ARCore requis | Écrit, jamais construit | Permission caméra demandée par `client/Assets/Game/App/UnityAppServices.cs` ; localisation approximative réglée dans `ProjectSettings.asset` | Vérifier le manifeste fusionné du premier build (`client/README.md`, point 14) |
| Formulaire « Sécurité des données » rempli | Brouillon | [`store/google-play.md`](store/google-play.md) | Humain : compte Play Console, page web de demande de suppression |
| Classification d'âge par les questionnaires Apple et Google | Brouillon | [`store/app-store.md`](store/app-store.md), [`store/google-play.md`](store/google-play.md) | Humain : répondre aux questionnaires |
| Versions minimales d'iOS et d'Android consignées | Fait | `docs/versions.md`, `tools/app-config.json` (iOS 16.0, Android API 29), `ProjectSetup.cs` | Confirmer les minimums réels à la première ouverture de Unity |

## Accessibilité

| Point de la spec | État | Où | Reste à faire |
|---|---|---|---|
| Chaque signal sonore de visée doublé d'un indicateur visuel directionnel | Testé hors Unity (indicateur) | `client/Assets/Game/Presentation/Core/ThreatIndicators.cs`, tests `ThreatIndicatorsTests.cs` | Le son de visée n'existe pas encore (M3) |
| Jouable à une main | Humain | Boutons de tir et de rechargement dans le HUD (`client/Assets/Game/Presentation/HudView.cs`) | Constater sur appareil |
| Retour haptique sur les tirs et les dégâts | **Absent** | `SilentFeedback` ne fait rien | Lot son et haptique (M3) |
| Laser et barre de vie lisibles pour les daltoniens | Écrit | Laser jaune (`client/Assets/Game/Presentation/SceneShapes.cs`), barre de vie cyan (`HudView.cs`) | Humain : valider les couleurs ; aucun test de contraste automatique |
| Textes en français et en anglais dès la v1 | Testé hors Unity | `client/Assets/Game/Presentation/Core/TextTable.cs` (deux langues par clé), `TextTableTests.cs` | Écrans de l'annexe C en cours (#14) |

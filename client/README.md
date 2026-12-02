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
| `Assets/Game/AR/` | `Game.AR` : adaptateurs AR Foundation. `ArRig.Create()` construit la session, l'origine XR et la caméra (avec `AROcclusionManager`). Grille d'occupation dans `Occupancy/`, niveau d'appareil dans `Tiers/` : voir [Grille d'occupation](#grille-doccupation). |
| `Assets/Game/Net/` | `Game.Net` : client Nakama, `IBackend` sur les RPC : voir [Game.Net](#gamenet). |
| `Assets/Game/Presentation/` | `Game.Presentation` : HUD, flèches, modèles d'affichage des robots, entrées ; vues UI Toolkit et formes simples : voir [Boucle de jeu M2](#boucle-de-jeu-m2). |
| `Assets/Game/App/` | `Game.App` : scène `Main`, `AppBootstrap` (point de composition), `ArWorldSource`, `Core/` (`AppFlow`, `AppRuntime`, `GameSession`, `M2TestBackend`), `Editor/ProjectSetup.cs` et `Editor/BalanceSync.cs`. |
| `Assets/Game/*/Tests/{EditMode,PlayMode}/` | Une assembly de tests par assembly et par mode. |

Dépendances entre assemblies (spec, section 4) : `Game.AR`, `Game.Net` et `Game.Presentation` référencent `Game.Core` et ne se référencent pas entre elles ; `Game.App` référence tout.

### La scène Main

La scène ne contient qu'un objet `App` portant `AppBootstrap`. Les objets AR (`AR Session`, `XR Origin` > `Camera Offset` > `Main Camera`) sont créés par code dans `ArRig.Create()`, appelé par `AppBootstrap` seulement après l'avertissement accepté et la caméra accordée, selon la hiérarchie décrite par la documentation d'AR Foundation 6.3.5. Raison : une scène YAML écrite à la main devrait reproduire les champs sérialisés de six composants de paquets sans pouvoir les valider ; le code passe par leur API publique, relue dans les sources au tag. La caméra n'a pas d'`AudioListener` : il viendra avec le son, dans `Game.Presentation`.

### Grille d'occupation

La caméra créée par `ArRig.Create()` porte un `AROcclusionManager` : il demande la profondeur d'environnement, qui sert à l'occlusion au rendu et à la grille d'occupation (spec, section 4 et annexe E). Sur un appareil sans profondeur, il ne fait rien.

| Chemin | Rôle | État |
|---|---|---|
| `Assets/Game/AR/Occupancy/` | `OccupancyGrid` (écriture), `OccupancySnapshot` (lecture : `Raycast`, `IsLineClear`, `IsOccupied`, voxels pleins d'une tranche de hauteur), `DepthFrame` (image de profondeur neutre), `OccupancySettings`, `DepthSourceSettings`, `DepthFrameGate` | C# pur, sans `UnityEngine` ni AR Foundation. Compilé et testé hors Unity, pas encore par Unity. |
| `Assets/Game/AR/Tiers/` | `DeviceTierRules` : niveau A, B ou C d'après les capacités rapportées | Idem. |
| `Assets/Game/AR/DepthFrameSource.cs` | Lit la profondeur brute et sa confiance, les réduit à 80 × 60 | Écrit sans éditeur, non compilé. |
| `Assets/Game/AR/OccupancyGridRunner.cs` | `Tick()` par image : lecture sur le thread principal, intégration dans un `Task`, publication de l'instantané | Écrit sans éditeur, non compilé. Pas encore branché dans `Game.App` (lot de `IWorldGeometry`). |
| `Assets/Game/AR/DeviceTierDetector.cs` | Interroge les sous-systèmes pour `DeviceTierRules` | Écrit sans éditeur, non compilé. |

Les tests de `Assets/Game/AR/Tests/EditMode/Occupancy/` et `Tiers/` n'utilisent que NUnit et `System.Numerics` : ils tournent dans le Test Runner de Unity et sous `dotnet test`, à partir d'un projet qui inclut ces fichiers par lien.

La grille est dans le repère de la session AR. Le décalage vers le repère du jeu (y = 0 au sol détecté) et l'implémentation de `IWorldGeometry` viennent avec le lot suivant.

Aucune image couleur n'est lue. La profondeur et sa confiance sont traitées sur l'appareil, dans deux tableaux réutilisés d'une image à l'autre ; rien n'est enregistré ni transmis.

#### Hypothèses à confirmer sur appareil

Aucune n'a été observée. Les valeurs réglables sont dans `DepthSourceSettings`.

- **Format de la profondeur.** ARKit : `DepthFloat32`, en mètres. ARCore : `DepthUint16`, en millimètres. Lu dans les sources des deux plug-ins au tag 6.3.5.
- **Format de la confiance.** `OneComponent8` sur les deux plateformes. ARKit : 0, 1 ou 2. ARCore : de 0 à 255, donnée pour la profondeur brute. La coupure ARCore en trois niveaux (moyenne à partir de 85, haute à partir de 170) n'est fixée par aucune spec.
- **Orientation en portrait.** L'image du capteur doit tourner d'un quart de tour horaire pour être droite à l'écran (la droite de l'image est le bas de l'écran), sur ARKit comme sur ARCore.
- **Ordre des lignes.** La ligne 0 de l'image CPU est le haut de l'image.
- **Image de référence des paramètres intrinsèques.** `ARCameraManager.TryGetIntrinsics` décrit l'image de la caméra ; on suppose que l'image de profondeur couvre le même champ, à une mise à l'échelle près. Sur ARCore, l'image de profondeur peut ne pas avoir le même rapport largeur sur hauteur que l'image caméra : à vérifier en premier.
- **Pose.** La pose associée à une image de profondeur est celle de la caméra au moment de la lecture, pas celle de la prise de vue.
- **Horodatage.** Une image de profondeur n'est intégrée qu'une fois, d'après `XRCpuImage.timestamp`. Si un appareil rendait un horodatage constant, la grille ne recevrait plus rien après la première image.
- **Niveau d'appareil.** ARKit ne rapporte la profondeur d'environnement que sur LiDAR ; ARCore ne connaît la prise en charge qu'une fois la session démarrée, donc le détecteur peut répondre C puis B.
- **Temps d'intégration.** Budget de la spec : 4 ms hors du thread principal. Mesuré sur un serveur x86, pas sur téléphone ; le pire cas mesuré (mur à 7,5 m) est déjà autour de 4 ms. La spec prévoit un job Burst : à faire si la mesure sur appareil dépasse le budget.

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
| `Assets/Game/Net/NakamaRpcTransport*.cs` | Transport sur le SDK Nakama : session par identifiant d'appareil, RPC, liaison Apple et Google, suppression du compte, lecture du compte | Écrit sans éditeur, non compilé par Unity. Compilé et joué hors Unity contre le client .NET Nakama 3.23.0, avec l'adaptateur HTTP .NET à la place de `UnityWebRequestAdapter`. |
| `Assets/Game/Net/NakamaConfig.cs` | Asset d'adresse du serveur, `PlayerPrefsStore` | Écrit sans éditeur, non compilé. |
| `Assets/Game/Net/Editor/NetBuildCheck.cs` | Fait échouer un build de release si un asset `NakamaConfig` ne passe pas `NakamaReleaseCheck` | Écrit sans éditeur, non compilé, jamais exécuté. |

Branchement attendu dans `Game.App` (pas encore fait) : `new RpcBackend(NakamaRpcTransport.Create(config.ToEndpoint(), new PlayerPrefsStore()))`, créé sur le thread principal ; pour la cellule, `CellIndexers.Create(Debug.LogWarning)`. Les appels s'exécutent sur le pool de threads et les événements (`OnlineChanged`, `CompletionSettled`, `CompletionAbandoned`) sont levés depuis un thread quelconque, jamais sous verrou : un gestionnaire peut rappeler le backend, mais doit revenir lui-même sur le thread principal avant de toucher à Unity. `IsOnline` est faux tant que le serveur n'a pas répondu : appeler `GetProfileAsync` au démarrage (écran Démarrage, 5 s) puis de temps en temps pour revenir en ligne. Ne jamais bloquer le thread principal sur une tâche de ce client. Si le joueur choisit le mode hors connexion : `new OfflineBackend()`.

À savoir :

- **Rejeu.** Tous les RPC sont rejoués une fois après un échec réseau, sauf `rpc_create_squad` et `rpc_join_squad`. Les appels passent un par un : la complétion d'une rencontre est répondue avant la demande de la suivante. Un jeton d'annulation déjà annulé n'atteint pas le transport.
- **File des résumés.** La boucle de simulation doit remettre à `CompleteEncounterAsync` le résumé de chaque rencontre créditée, que `IsOnline` soit vrai ou non : c'est ce client qui le garde. Cette correction de `GameSimulation` est portée par un autre lot, dans `core/` ; tant qu'elle n'est pas fusionnée, une rencontre finie alors que `IsOnline` est faux n'arrive pas jusqu'ici. Un résumé ne quitte la file que sur une réponse du contrat : succès, `ALREADY_COMPLETED`, `EXPIRED`, `NOT_FOUND`, `IMPLAUSIBLE` ou `INVALID_ARGUMENT`. Sans réseau, session refusée, refus d'un intermédiaire (4xx d'un proxy) ou corps illisible : il est gardé en mémoire (8 au plus) et rejoué avant l'appel suivant ; après une réponse hors contrat, le rejeu attend 2 s, puis le double à chaque essai, 60 s au plus. Son sort arrive par l'événement `CompletionSettled`. Si la file est pleine, le plus ancien est abandonné et annoncé par `CompletionAbandoned` (identifiant de la rencontre, motif `QueueFull`) : le serveur ne l'a jamais reçu, la rencontre arrivera à échéance. Rien n'est écrit sur disque : la file est perdue si l'appli est fermée.
- **ADR 0005.** Le rejeu d'une complétion qui rend la sortie d'origine est un succès normal, avec sa récompense. `ALREADY_COMPLETED` reste le repli : en réponse à un rejeu, il signifie « déjà réglée, récompense inconnue » (`RpcBackend.SettledWithoutReward`) ; relire le profil. Si une demande de rencontre rend une rencontre dont le résumé est encore en file, elle n'est pas rendue à l'appelant : le résumé est rejoué tout de suite, puis la demande refaite ; s'il ne peut pas être réglé, l'appel rend l'erreur du rejeu.
- **Session.** Après un 401, le client se ré-authentifie une fois. Si la session reste refusée, l'appel rend `Unauthenticated`, `IsOnline` passe à faux et un résumé en cours reste en file. Le serveur de développement émet des jetons de session de 60 s (défaut de Nakama) : le SDK rafraîchit donc la session avant chaque RPC. La durée se règle côté serveur (`session.token_expiry_sec`), pas dans le client. Les deux jetons sont gardés sous une seule clé (`SessionVault`) : une écriture, donc un `PlayerPrefs.Save()`, par rafraîchissement.
- **Stockage en clair.** Les jetons de session et l'identifiant d'appareil sont dans `PlayerPrefs`, en clair. Le passage au Keychain (iOS) et au Keystore (Android) est une décision ultérieure.
- **Serveur de développement.** `localhost:7350` et la clé `dev-only-server-key` de `server/docker-compose.yml`, publique par nature. Aucune autre clé n'entre dans le dépôt. Un build de release est refusé par `NetBuildCheck` si un asset `NakamaConfig` a un hôte vide, un schéma autre que `https` (sauf vers `localhost` ou `127.0.0.1`) ou la clé de développement.
- **Vie privée.** Les coordonnées ne quittent pas l'appareil : `ICellIndexer` rend l'index, seul transmis. Rien n'est journalisé par ce dossier, sauf un message, une fois, quand H3 est absent ; il ne contient aucune coordonnée.
- **Satori.** Le paquet `com.heroiclabs.nakama-unity` embarque aussi le client de Satori, le service d'analyse de Heroic Labs. Ce projet ne l'instancie jamais et `tools/check.sh client` refuse toute mention de Satori dans `Assets/`. Garder ou retirer ce code du build (il viole au moins l'esprit de la règle « aucun SDK d'analyse ») : décision humaine en attente.
- **Export des données.** L'API client de Nakama ne sait rendre que le compte (`ReadAccountAsync`) ; l'export complet n'existe que dans l'API de la console. Il faut un RPC serveur, qui n'est pas dans `docs/rpc.md`.

#### H3 : ce qu'il reste à déposer

`H3CellIndexer` s'appuie sur `pocketken.H3` 4.5.0.1 (`docs/versions.md`). Les DLL ne sont pas dans le dépôt : leur compatibilité IL2CPP n'a pas pu être vérifiée ici. En attendant, `CellIndexers.Create` rend `NoCellIndexer` : la cellule est vide, le client l'omet et le serveur applique la menace 2, comme quand la localisation est refusée. Pour activer H3, déposer dans `Assets/Plugins/H3/` les assemblies `netstandard2.1` des paquets NuGet, ajouter leurs lignes dans `docs/assets-licenses.md` et définir le symbole `UNBOT_H3` (Player Settings > Scripting Define Symbols, iOS et Android) :

| Fichier | Paquet | Licence | SHA-256 |
|---|---|---|---|
| `pocketken.H3.dll` | `pocketken.H3` 4.5.0.1, `lib/netstandard2.1/` | Apache-2.0 | `ebb543fc0f28b22e03c006b697953b861d7542bf7f9f8fae70de49d5318f4e66` |
| `NetTopologySuite.dll` | `NetTopologySuite` 2.6.0, `lib/netstandard2.1/` | BSD-3-Clause | `98fa6bae8b75b5f9445236679883fa27750d990aec11e985b85b57a30c37a858` |

Puis vérifier un build IL2CPP iOS et Android avec stripping, et relancer `CellIndexerTests` dans le Test Runner. En cas d'échec, le repli de `docs/versions.md` s'applique : porter la seule conversion derrière `ICellIndexer`.

#### Tester Game.Net hors Unity

Les tests de `Assets/Game/Net/Tests/EditMode/*/` n'utilisent que NUnit et `Game.Core` : ils tournent dans le Test Runner et, sans éditeur, par `tools/check.sh net` (projets de `tools/net-pure-tests/`, qui lient ces fichiers ; job `check.sh net` de la CI). Seul le projet de tests y définit `UNBOT_H3` et référence `pocketken.H3`.

Ceux de `EndToEnd/` appellent un vrai serveur. Ils sont ignorés sans la variable `UNBOT_E2E_URL`, donc toujours par `tools/check.sh net`, qui ne la transmet pas. Ils lisent `balance/` : les lancer depuis le dépôt, ou définir `UNBOT_ROOT`. Le serveur doit porter les sept RPC de `docs/rpc.md` : tant que `server/` n'enregistre que `rpc_get_profile` et `rpc_enter_cell`, cinq de ces tests échouent sur « RPC function not found ».

```sh
cd server && docker compose --profile module up -d --wait && cd ..
UNBOT_E2E_URL=http://127.0.0.1:7350 dotnet test tools/net-pure-tests/Tests/Game.Net.Pure.Tests.csproj   # la partie simulée est jouée en temps réel, environ 90 s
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
- **Silhouette.** Engin à chenilles : coque basse et large, caisson d'un bloc, bandeau capteur encastré, canon central, cœur orange du point faible (un cube sur arête) entre deux montants sous un toit plat. Ni tête, ni bras, ni jambes (section 7, `docs/art-direction.md`). Les volumes suivent l'emprise de `balance/robots.json`, qui place le point faible du Soldat à 1,55 m.
- **Son et haptique.** Interface `IGameEventListener` en place, implémentation vide (`SilentFeedback`) : jalon M3.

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
8. Pause (bouton du haut) : tout s'arrête ; **Reprendre** en un appui. Marcher vite ou masquer la caméra : pause de sécurité avec sa raison ; une fois la cause disparue, **Reprendre** en un appui.
9. Fluidité : 60 images/s visées, aucun à-coup des robots.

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
16. **Profondeur.** Vérifier une à une les [hypothèses à confirmer sur appareil](#hypothèses-à-confirmer-sur-appareil) de la grille d'occupation, sur un appareil de niveau A et un de niveau B, et consigner le résultat dans `docs/device-tests/`.

## Règles

- Aucune image caméra enregistrée ni transmise. Aucun SDK publicitaire ou d'analyse. Aucun service tiers sans décision humaine.
- Aucune valeur d'équilibrage en dur : tout vient de `balance/*.json`.
- Pas de binaire dans ce dossier pour l'instant, donc pas de Git LFS configuré. Il le sera avec les premiers modèles, textures ou sons.

# Textes affichés par l'appli

> **Brouillon, à valider par le mainteneur.** Les textes de l'avertissement de sécurité et des permissions sont des textes légaux (`docs/status.md`, « En attente d'une action humaine »). Ce fichier les recopie tels que le code les contient ; le changer ne change pas l'appli.

Sources : `client/Assets/Game/Presentation/Core/TextTable.cs` (textes du jeu, français et anglais) et `client/Assets/Game/App/Editor/ProjectSetup.cs` (textes d'usage iOS, aussi écrits dans `client/ProjectSettings/ProjectSettings.asset`). Le client n'a jamais été compilé : l'affichage n'a pas été observé.

## Textes d'usage iOS (Info.plist)

Texte actuel, en anglais seulement :

| Clé | Texte |
|---|---|
| `NSCameraUsageDescription` | Unbot shows robots in your surroundings through the camera. Images are processed on your device and are never recorded or sent. |
| `NSLocationWhenInUseUsageDescription` | Unbot uses your approximate location to pick the game area you are in. Your precise position is never sent. |

Proposition française, **pas encore dans le projet** : Unity n'écrit qu'un texte par clé ; la traduction passe par un fichier `fr.lproj/InfoPlist.strings` ajouté au projet Xcode, à faire par le lot client.

| Clé | Texte proposé |
|---|---|
| `NSCameraUsageDescription` | Unbot affiche les robots dans votre environnement grâce à la caméra. Les images sont traitées sur votre téléphone et ne sont jamais enregistrées ni envoyées. |
| `NSLocationWhenInUseUsageDescription` | Unbot utilise votre position approximative pour savoir dans quelle zone de jeu vous êtes. Votre position précise n'est jamais envoyée. |

Android n'a pas de texte d'usage dans le manifeste : l'explication est affichée par l'appli avant la demande système (ci-dessous).

## Écran d'avertissement de sécurité

Affiché au premier lancement et après chaque mise à jour (la version acceptée est gardée sur l'appareil, `AppFlow`).

| Clé | Français | English |
|---|---|---|
| `warning.title` | Avant de jouer | Before you play |
| `warning.rule.step` | Regardez où vous marchez. | Watch where you walk. |
| `warning.rule.driving` | Ne jouez ni en conduisant ni à vélo. | Do not play while driving or cycling. |
| `warning.rule.people` | Ne visez pas des inconnus avec insistance. | Do not keep pointing your phone at strangers. |
| `warning.rule.property` | N'entrez pas sur une propriété privée. | Do not enter private property. |
| `warning.accept` | J'ai compris | I understand |

## Écran de permission de la caméra

| Clé | Français | English |
|---|---|---|
| `permission.title` | Caméra | Camera |
| `permission.camera.explain` | Unbot a besoin de la caméra pour placer les robots dans votre environnement. Aucune image n'est enregistrée ni envoyée. | Unbot needs the camera to place robots in your surroundings. No image is recorded or sent. |
| `permission.continue` | Continuer | Continue |
| `permission.camera.denied` | Sans la caméra, le jeu ne peut pas démarrer. Autorisez-la dans les réglages. | The game cannot start without the camera. Allow it in the settings. |
| `permission.settings` | Ouvrir les réglages | Open settings |

Explication de la localisation : **aucun texte dans le client**, la permission n'étant pas encore demandée. Proposition, à ajouter par le lot client avec la demande :

| Français | English |
|---|---|
| Unbot peut utiliser votre position approximative pour régler le niveau de menace de votre zone. Seule une zone d'environ 0,1 km² est envoyée, jamais votre position précise. Sans elle, le jeu fonctionne avec un niveau de menace par défaut. | Unbot can use your approximate location to set the threat level of your area. Only an area of about 0.1 km² is sent, never your precise position. Without it, the game runs at a default threat level. |

## Pauses de sécurité et rappels

| Clé | Quand | Français | English |
|---|---|---|---|
| `pause.reason.speed` | Plus de 15 km/h pendant 3 s (`balance/safety.json`) | Vous vous déplacez trop vite pour jouer. | You are moving too fast to play. |
| `pause.reason.tracking` | Suivi AR perdu | Suivi perdu : montrez le sol et les murs au téléphone. | Tracking lost: point the phone at the floor and the walls. |
| `pause.reason.light` | Lumière trop faible | Il fait trop sombre pour jouer ici. | It is too dark to play here. |
| `pause.reason.manual` | Pause demandée par le joueur | Jeu en pause. | Game paused. |
| `pause.resume` | Reprise, toujours manuelle | Reprendre | Resume |
| `hud.break` | Après 30 minutes de jeu continu (`balance/safety.json`) | Vous jouez depuis {0} minutes : pensez à faire une pause. | You have been playing for {0} minutes: take a break. |
| `hud.unrecorded` | Hors connexion | Hors connexion : score non enregistré | Offline: score not recorded |

`{0}` est remplacé par le nombre de minutes.

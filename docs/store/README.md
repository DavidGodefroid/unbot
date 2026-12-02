# Fiches des stores

> **Brouillon, à valider par le mainteneur.** Nom, textes commerciaux, classification d'âge et réponses aux questionnaires de confidentialité sont des décisions humaines (spec, sections 7 et 11). Rien ici n'a été saisi dans App Store Connect ni dans la Play Console.

| Fichier | Contenu |
|---|---|
| [`app-store.md`](app-store.md) | Fiche App Store en français et en anglais, catégorie, classification d'âge proposée, réponses proposées à « App Privacy » |
| [`google-play.md`](google-play.md) | Fiche Google Play en français et en anglais, catégorie, classification IARC proposée, réponses proposées à « Data safety » |
| [`in-app-texts.md`](in-app-texts.md) | Textes d'usage de la caméra et de la localisation, avertissements de sécurité et messages de pause, tels que le client les affiche |

## Règle de cohérence

Les réponses aux questionnaires décrivent ce que fait le **build soumis**, pas la v1 rêvée. Elles sont rédigées pour la v1 de la spec, puis chaque écart avec le code actuel est signalé par **[À RECALER]**. Avant chaque soumission, relire la politique de confidentialité ([`../privacy.md`](../privacy.md)) et ces réponses contre le build : une seule divergence suffit à un refus ou à un retrait.

## État du code au moment de la rédaction

- Le client n'a jamais été compilé (pas de licence Unity en CI) : aucun build n'existe à soumettre.
- La permission de localisation n'est pas encore demandée : sans elle, la cellule H3 n'est pas calculée et le serveur applique la menace par défaut. Un build sans localisation ne déclare aucune donnée de localisation collectée. Attention : `client/Assets/Game/App/Editor/ProjectSetup.cs` écrit toujours le texte d'usage de la localisation (`PlayerSettings.iOS.locationUsageDescription`), même si la position n'est pas lue ; sa présence dans l'`Info.plist` du build n'est pas vérifiée (aucun build). Décider avant la soumission s'il faut le retirer tant que la localisation n'est pas lue.
- L'écran Réglages (export, suppression du compte, liaison Apple ou Google) et le mode escouade ne sont pas encore dans l'appli.
- Aucun rapport de plantage n'est envoyé.

## Décisions attendues du mainteneur

- Nom définitif (titre provisoire « Unbot », recherche d'antériorité de marque en attente) et identifiant d'application (`dev.unbot.app` par défaut, dans `tools/app-config.json`).
- Textes de la fiche, captures d'écran, vidéo, icône.
- Adresses à publier : politique de confidentialité, assistance, page web de demande de suppression de compte (exigée par Google Play).
- Classification d'âge : réponses finales aux questionnaires Apple et IARC.
- Réponses finales à « App Privacy » et « Data safety », après relecture juridique de la politique de confidentialité.
- Comptes Apple Developer et Google Play Console.

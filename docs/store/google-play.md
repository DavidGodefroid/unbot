# Fiche Google Play

> **Brouillon, à valider par le mainteneur.** Titre provisoire « Unbot » : à valider après la recherche d'antériorité de marque. Les limites de longueur indiquées sont celles de la Play Console au moment de la rédaction ; elles se revérifient à la saisie.

## Informations générales

| Champ | Valeur proposée |
|---|---|
| Nom de l'application (30 caractères) | Unbot **[à valider]** |
| Nom du paquet | `dev.unbot.app` (valeur par défaut de l'annexe F, `tools/app-config.json`) |
| Type et catégorie | Jeu, catégorie Action |
| Prix | Gratuit, sans achat intégré ni publicité |
| Android minimal | Android 10, API 29 (`docs/versions.md`) |
| Appareils | Téléphones compatibles ARCore (ARCore déclaré requis) |
| Politique de confidentialité | [À COMPLÉTER : publication de `docs/privacy.md`] |
| Adresse de contact | [À COMPLÉTER] |

## Français

**Description courte** (80 caractères) : Des robots surgissent autour de vous : visez, tirez, mettez-vous à couvert.

**Description complète** : celle de la fiche App Store ([`app-store.md`](app-store.md), section « Français »), en remplaçant « Sur les iPhone équipés du LiDAR, la scène est mesurée en profondeur » par « Sur les téléphones qui mesurent la profondeur, la scène est mesurée en profondeur ».

## English

**Short description** (80 characters): Robots appear around you: aim, shoot and take cover behind real things.

**Full description**: the App Store one ([`app-store.md`](app-store.md), "English" section), replacing "On iPhones with LiDAR, the scene is measured in depth" with "On phones that measure depth, the scene is measured in depth".

**[À RECALER]** Comme pour l'App Store, retirer de la description ce que le build soumis ne fait pas encore.

## Autorisations du manifeste

| Autorisation | Pourquoi | État |
|---|---|---|
| `android.permission.CAMERA` | Réalité augmentée | Demandée par le client avant de démarrer la session AR (`Game.App`) |
| `android.permission.ACCESS_COARSE_LOCATION` | Cellule H3 de résolution 9, calculée sur l'appareil | **[À RECALER]** pas encore demandée : le client ne lit pas la position. Le projet est réglé en localisation approximative (« Low Accuracy Location ») |
| `android.permission.ACCESS_FINE_LOCATION` | — | Jamais : à vérifier dans le manifeste fusionné du premier build |
| ARCore | Déclaré requis (`com.google.ar.core`) | « Required » est la valeur par défaut d'après les sources du paquet ARCore 6.3.5, non fixée par `ProjectSetup` : à vérifier dans le manifeste fusionné (`client/README.md`, « Première ouverture ») |

## Classification du contenu (IARC, proposition)

La spec vise environ 12 ans (section 7), « à confirmer par les questionnaires ». Le questionnaire IARC de la Play Console attribue les classifications régionales (PEGI, ESRB, USK…) ; réponses proposées :

| Question | Réponse proposée | Justification |
|---|---|---|
| Violence | Oui | Le joueur tire sur des robots en continu |
| Victimes de la violence | Personnages non humains, de fantaisie (robots) | Les robots ne ressemblent jamais à des humains (section 1) |
| Aspect de la violence | Non réaliste pour les victimes ; armes à feu d'aspect réaliste | Pistolet, fusil d'assaut, fusil de précision ; robots en formes mécaniques, explosion puis disparition (annexe B) |
| Sang, mutilation | Non | — |
| Peur, horreur, langage grossier, sexualité, drogues, jeux d'argent | Non | — |
| Interaction entre utilisateurs | Non : ni messagerie ni échange de contenu ; seuls les pseudonymes des classements sont visibles | **[À RECALER : #277]** le serveur ne filtre pas les pseudonymes, que tout client peut changer par l'API de compte standard de Nakama ; le choix du pseudonyme n'existe pas encore dans l'appli |
| Partage de la position physique avec d'autres utilisateurs | Non | La cellule n'est jamais montrée aux autres joueurs ; en escouade, seule une position relative dans le repère de l'escouade est échangée |
| Achats numériques | Non | — |

Résultat attendu : celui que calcule l'IARC. **Décision humaine.**

## Sécurité des données (« Data safety », proposition)

| Question générale | Réponse proposée |
|---|---|
| L'appli collecte-t-elle des données ? | Oui |
| L'appli partage-t-elle des données avec des tiers ? | Non. L'hébergeur du serveur agit pour le compte de l'éditeur |
| Données chiffrées en transit ? | [À COMPLÉTER] : seulement si le serveur de production est servi en TLS. La configuration Docker Compose du dépôt est locale, sans TLS |
| Les utilisateurs peuvent-ils demander la suppression de leurs données ? | Oui, depuis l'appli (**[À RECALER]** écran Réglages pas encore livré). Google Play exige aussi une page web de demande de suppression : [À COMPLÉTER] |

| Catégorie Google | Type | Collectée | Facultative | Finalités | Traitement |
|---|---|---|---|---|---|
| Localisation | Position approximative | Oui **[À RECALER : pas encore lue par le client]** | Oui : le jeu fonctionne sans | Fonctionnalité de l'appli | Cellule H3 de résolution 9 ; retirée de la rencontre après 24 h, mais retrouvable 7 à 8 jours en recoupant avec les compteurs par cellule **[À RECALER : #275]** |
| Informations personnelles | Nom | Oui, quand le joueur choisit un pseudonyme **[À RECALER : choix absent de l'appli ; filtre serveur absent, #277]** | Oui | Fonctionnalité de l'appli | Pseudonyme visible dans les classements |
| Informations personnelles | Adresse e-mail | Non **[À RECALER : #272]** | — | — | La liaison Apple ou Google, telle qu'écrite, la ferait enregistrer |
| Informations personnelles | ID utilisateur | Oui | Non | Fonctionnalité de l'appli, gestion du compte | Identifiant de joueur et nom d'utilisateur générés par le serveur |
| Appareil ou autres ID | Appareil ou autres ID | Oui | Non | Fonctionnalité de l'appli, gestion du compte | UUID aléatoire créé par l'appli pour la connexion anonyme ; ni identifiant publicitaire, ni identifiant matériel |
| Activité dans l'appli | Autres actions | Oui | Non | Fonctionnalité de l'appli, prévention de la fraude | Résumés de combat, scores, progression, signalements anti-triche |
| Infos et performances de l'appli | Journaux de plantage, diagnostics | Non | — | — | Aucun rapport de plantage dans cette version |
| Photos et vidéos, audio, contacts, messages, fichiers, agenda, santé, finances, historique web, applis installées | — | Non | — | — | Les images de la caméra sont traitées sur l'appareil et ne sont pas collectées |

Aucune donnée n'est utilisée pour la publicité ou la personnalisation. **[À VÉRIFIER]** « ni pour l'analyse » : le code n'appelle aucun outil d'analyse, mais l'appli embarque le client Satori (paquet Nakama) et le module `com.unity.modules.unityanalytics` ; décision humaine en attente ([`../release-checklist.md`](../release-checklist.md), « Vie privée »).

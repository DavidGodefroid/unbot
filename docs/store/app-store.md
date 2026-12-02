# Fiche App Store

> **Brouillon, à valider par le mainteneur.** Titre provisoire « Unbot » : à valider après la recherche d'antériorité de marque. Les limites de longueur indiquées sont celles d'App Store Connect au moment de la rédaction ; elles se revérifient à la saisie.

## Informations générales

| Champ | Valeur proposée |
|---|---|
| Nom (30 caractères) | Unbot **[à valider]** |
| Identifiant de lot | `dev.unbot.app` (valeur par défaut de l'annexe F, `tools/app-config.json`) |
| Catégorie principale | Jeux, sous-catégorie Action |
| Catégorie secondaire | Jeux, sous-catégorie Arcade |
| Prix | Gratuit, sans achat intégré (la monétisation est hors v1) |
| iOS minimal | 16.0 (`docs/versions.md`) |
| Appareils | iPhone seulement (tablettes hors v1). ARKit requis. **[À RECALER]** ni la restriction à l'iPhone ni l'exigence d'ARKit (`UIRequiredDevices`) ne sont fixées dans le projet (`ProjectSetup.cs` ne règle que la version minimale) ; aucune issue ouverte |
| URL de la politique de confidentialité | [À COMPLÉTER : publication de `docs/privacy.md`] |
| URL d'assistance | [À COMPLÉTER] |
| Copyright | [À COMPLÉTER] |

## Français

**Sous-titre** (30 caractères) : Robots armés dans votre monde

**Texte promotionnel** (170 caractères) : Des robots surgissent autour de vous. Visez en orientant le téléphone, tirez d'un appui, cachez-vous derrière un vrai mur. Seul ou en escouade.

**Mots-clés** (100 caractères) : `réalité augmentée,AR,robots,tir,shooter,action,coop,escouade,couverture,FPS,arcade`

**Description**

> Unbot transforme l'endroit où vous êtes en terrain de jeu. Ouvrez l'appli : des robots armés apparaissent dans votre salon, votre jardin ou votre rue.
>
> LE TÉLÉPHONE EST L'ARME
> Visez en orientant votre téléphone, tirez d'un appui sur l'écran. Pistolet, fusil d'assaut, fusil de précision : chaque arme a son rythme.
>
> LA COUVERTURE EST RÉELLE
> Un mur, un canapé, une voiture vous protègent vraiment : les robots ne vous touchent pas à travers, et vous ne les touchez pas non plus. Sur les iPhone équipés du LiDAR, la scène est mesurée en profondeur pour une couverture précise.
>
> UN MONDE PERMANENT
> Pas de menu de partie : il y a toujours des robots autour de vous. Éclaireurs, soldats, brutes et tireurs d'élite arrivent par groupes, plus nombreux quand la menace monte dans votre zone. Trousses de soin, caisses de munitions et d'armes vous aident à tenir la série.
>
> SEUL OU EN ESCOUADE
> Jouez seul, ou formez une escouade de 2 à 4 joueurs au même endroit : un code QR suffit pour partager les mêmes robots.
>
> PROGRESSION ET CLASSEMENTS
> Gagnez de l'expérience, débloquez des armes, battez votre meilleure série et grimpez au classement de la semaine.
>
> JOUEZ EN SÉCURITÉ
> Regardez où vous marchez, ne jouez ni en conduisant ni à vélo, ne visez pas des inconnus avec insistance et n'entrez pas sur une propriété privée. Le jeu se met en pause si vous allez trop vite et vous rappelle de faire une pause après 30 minutes.
>
> VOTRE VIE PRIVÉE
> Les images de la caméra restent sur votre téléphone : rien n'est enregistré ni envoyé. Votre position précise ne quitte jamais l'appareil. Aucune publicité, aucun outil d'analyse. **[À VÉRIFIER, voir plus bas]**
>
> Les robots ne ressemblent jamais à des humains.

## English

**Subtitle** (30 characters): Armed robots in your world

**Promotional text** (170 characters): Robots appear all around you. Aim by moving your phone, fire with a tap, hide behind a real wall. Play solo or as a squad.

**Keywords** (100 characters): `augmented reality,AR,robots,shooter,FPS,action,co-op,squad,cover,arcade,shooting`

**Description**

> Unbot turns wherever you are into a battlefield. Open the app and armed robots show up in your living room, your garden or your street.
>
> YOUR PHONE IS THE WEAPON
> Aim by moving your phone, fire with a tap on the screen. Pistol, assault rifle, sniper rifle: each weapon has its own rhythm.
>
> COVER IS REAL
> A wall, a sofa or a car really protects you: robots cannot hit you through it, and you cannot hit them either. On iPhones with LiDAR, the scene is measured in depth for accurate cover.
>
> A PERSISTENT WORLD
> No match menu: there are always robots around you. Scouts, soldiers, brutes and marksmen arrive in groups, more of them when the threat rises in your area. Medkits, ammo crates and weapon crates help you keep your streak alive.
>
> SOLO OR SQUAD
> Play alone, or form a squad of 2 to 4 players in the same place: one QR code is enough to share the same robots.
>
> PROGRESS AND LEADERBOARDS
> Earn experience, unlock weapons, beat your best streak and climb the weekly leaderboard.
>
> PLAY SAFELY
> Watch where you walk, do not play while driving or cycling, do not keep pointing your phone at strangers and do not enter private property. The game pauses if you move too fast and reminds you to take a break after 30 minutes.
>
> YOUR PRIVACY
> Camera images stay on your phone: nothing is recorded or sent. Your precise location never leaves the device. No ads, no analytics. **[À VÉRIFIER, voir plus bas]**
>
> Robots never look like humans.

**[À RECALER]** La description annonce la v1 complète. À la date de rédaction, l'escouade, les quatre types de robots, les caisses, la progression visible et les classements ne sont pas tous dans le client : retirer de la fiche ce que le build soumis ne fait pas (règle 2.3 des App Review Guidelines, fiche exacte).

**[À VÉRIFIER]** « aucun outil d'analyse » : le code n'en appelle aucun, mais l'appli embarque le client Satori (paquet Nakama) et le module `com.unity.modules.unityanalytics` ; la décision humaine de les neutraliser ou de les retirer est en attente ([`../release-checklist.md`](../release-checklist.md), « Vie privée »). Retirer ces mots de la fiche tant qu'elle n'est pas prise et constatée sur le build.

## Classification d'âge (proposition)

La spec vise environ 12 ans (section 7), « à confirmer par les questionnaires ». Le questionnaire d'Apple a changé en 2025 ; relire chaque question dans App Store Connect avant de répondre. Réponses proposées sur le contenu :

| Thème | Réponse proposée | Justification |
|---|---|---|
| Violence de dessin animé ou fantastique | Fréquente ou intense | Le joueur tire en continu sur des robots ; aucun ennemi n'a d'apparence humaine (section 1, hors v1) |
| Violence réaliste | Aucune | Aucun personnage humain ni animal n'est visé ou blessé |
| Violence réaliste prolongée, sadique ou crue | Aucune | Pas de sang ni de mutilation : un robot détruit explose en 1 s puis disparaît (annexe B) |
| Armes | Armes à feu d'aspect réaliste, utilisées contre des robots | Pistolet, fusil d'assaut, fusil de précision (section 2) |
| Grossièretés, thèmes adultes, horreur, drogue, alcool, tabac, nudité, contenu sexuel | Aucun | — |
| Jeux d'argent, simulation de jeux d'argent, concours | Aucun | Pas de monétisation en v1 |
| Accès web non restreint | Non | — |
| Contenu généré par les utilisateurs, messagerie | Pseudonymes visibles dans les classements ; aucune messagerie | La spec prévoit un filtre de termes interdits sur les pseudonymes. **[À RECALER : #277]** le serveur n'en applique aucun, alors que l'API de compte standard de Nakama laisse tout client changer son pseudonyme ; le choix du pseudonyme n'existe pas encore dans l'appli |

Résultat attendu : celui que calcule App Store Connect à partir de ces réponses. **Décision humaine.**

## App Privacy (proposition)

Suivi (« tracking ») : **Non**. Aucune donnée n'est partagée avec des tiers à des fins publicitaires, aucun SDK publicitaire. **[À VÉRIFIER]** aucun SDK d'analyse : voir la décision en attente sur Satori et `com.unity.modules.unityanalytics` ci-dessus.

| Type de donnée Apple | Collectée ? | Liée à l'utilisateur | Finalité | Ce que c'est dans Unbot |
|---|---|---|---|---|
| Localisation approximative | Oui, si le joueur l'autorise **[À RECALER : pas encore demandée par le client]** | Oui : retirée de la rencontre après 24 h, mais retrouvable 7 à 8 jours en recoupant avec les compteurs par cellule **[À RECALER : #275]** | Fonctionnalité de l'appli | Cellule H3 de résolution 9 (environ 0,1 km²), calculée sur l'appareil ; jamais de coordonnées. En escouade, l'hôte l'envoie aussi à la création |
| Localisation précise | Non | — | — | La position précise ne quitte pas l'appareil |
| Identifiants : identifiant d'utilisateur | Oui | Oui | Fonctionnalité de l'appli | Identifiant de joueur attribué par le serveur, nom d'utilisateur généré. Lisibles par les autres joueurs par les API standard de Nakama **[À RECALER : #276]** |
| Identifiants : identifiant d'appareil | Oui | Oui | Fonctionnalité de l'appli | UUID aléatoire créé par l'appli au premier lancement pour la connexion anonyme ; ni IDFA, ni IDFV, ni identifiant matériel. À déclarer par prudence : à trancher avec le juriste |
| Contenu utilisateur : contenu de jeu | Oui | Oui | Fonctionnalité de l'appli | Progression, résumés de combat, scores, pseudonyme |
| Coordonnées : adresse électronique | Non **[À RECALER : #272]** | — | — | La liaison Apple ou Google, telle qu'écrite, la ferait enregistrer : à corriger avant de proposer la liaison |
| Diagnostics (plantages, performances) | Non | — | — | Aucun rapport de plantage dans cette version |
| Photos ou vidéos, audio, contacts, santé, finances, historique de navigation, données sensibles | Non | — | — | Les images de la caméra sont traitées sur l'appareil et ne sont pas collectées |

## Textes d'usage (Info.plist)

Voir [`in-app-texts.md`](in-app-texts.md). Seuls `NSCameraUsageDescription` et `NSLocationWhenInUseUsageDescription` sont prévus (section 7).

## Autres réponses à préparer

- Chiffrement à l'export : l'appli n'utilise que le chiffrement des connexions HTTPS du système (à confirmer quand le client parlera au serveur en TLS). **Décision humaine.**
- Notes pour l'équipe de revue : l'appli exige ARKit ; expliquer comment voir des robots sans se déplacer (balayage du sol, une pièce de quelques mètres carrés suffit) et que l'avertissement de sécurité s'affiche au premier lancement.

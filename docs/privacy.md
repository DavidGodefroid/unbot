# Politique de confidentialité d'Unbot

> **Brouillon, à valider par le mainteneur.** Ce texte n'a pas été relu par un juriste (section 7 de la spec : relecture obligatoire avant la sortie). Les passages entre crochets `[À COMPLÉTER]` attendent une décision humaine ; les passages `[À VÉRIFIER]` décrivent un point que le code actuel ne permet pas encore d'affirmer ; les passages `[À RECALER]` signalent un écart entre ce texte et le code, suivi par l'issue citée. English version: [`privacy.en.md`](privacy.en.md). En cas de divergence, la version française fait foi [À COMPLÉTER : à confirmer par le mainteneur].

Dernière mise à jour : [À COMPLÉTER : date de publication].

## Qui est responsable

- Responsable du traitement : [À COMPLÉTER : nom ou raison sociale, adresse].
- Contact pour toute question sur vos données : [À COMPLÉTER : adresse électronique].
- Hébergeur du serveur de jeu : [À COMPLÉTER : nom, pays où sont stockées les données].

## En bref

- La caméra et la profondeur servent à placer les robots dans votre environnement. Les images restent sur votre téléphone : elles ne sont ni enregistrées ni envoyées.
- Votre position précise ne quitte jamais votre téléphone. Au plus, une zone d'environ 0,1 km² (une cellule H3 de résolution 9) est envoyée au serveur pour fixer le niveau de menace de la zone. Elle est retirée de votre historique de rencontres dans les 24 heures, mais reste aujourd'hui retrouvable pendant 7 à 8 jours (voir plus bas). [À RECALER : #275]
- Pas de formulaire d'inscription : votre compte est créé avec un identifiant aléatoire généré par l'appli, sans nom, sans adresse électronique, sans numéro de téléphone. [À VÉRIFIER : la liaison à un compte Apple ou Google, telle qu'elle est écrite, ferait enregistrer l'adresse électronique de ce compte ; voir « Liaison à un compte Apple ou Google », #272.]
- Aucune publicité, aucune revente de données. [À VÉRIFIER : « aucun outil d'analyse » attend une décision humaine, voir « Ce que nous ne faisons pas ».]
- Vous pouvez exporter une partie de vos données (voir « Vos droits ») et supprimer votre compte depuis l'appli.

## Ce qui reste sur votre téléphone

| Donnée | Usage | Quitte le téléphone ? |
|---|---|---|
| Images de la caméra | Afficher votre environnement et y placer les robots | Non. Elles ne sont ni enregistrées ni transmises, y compris en escouade. |
| Profondeur de la scène (appareils compatibles) | Calculer ce qui cache les robots et ce qui vous protège de leurs tirs, dans une grille de cases de 10 cm gardée en mémoire | Non. La grille est effacée à la fermeture de l'appli. |
| Position et orientation du téléphone dans la pièce | Viser, se déplacer, détecter une vitesse excessive (pause automatique au-dessus de 15 km/h) | Non en solo. En escouade, voir plus bas. |
| Position approximative (si vous l'autorisez) | Calculer, sur le téléphone, la cellule H3 de résolution 9 où vous jouez | Seule la cellule est envoyée, jamais les coordonnées. |
| Identifiant d'appareil du jeu | Vous reconnecter à votre compte. C'est un identifiant aléatoire créé au premier lancement : ce n'est ni un identifiant matériel ni un identifiant publicitaire | Oui, au serveur, à chaque connexion. |
| Jetons de session | Éviter de vous reconnecter à chaque appel | Oui, au serveur. |
| Version de l'avertissement de sécurité acceptée | Remontrer l'avertissement après chaque mise à jour | Non. |

L'identifiant d'appareil du jeu et les jetons de session sont gardés en clair dans les préférences de l'appli. Selon les réglages du système, ces préférences peuvent être incluses dans les sauvegardes du téléphone (iCloud, sauvegarde Android) et restaurées sur un autre appareil [À VÉRIFIER : comportement réel sur iOS et Android]. Désinstaller l'appli efface ces données du téléphone : si votre compte n'est lié à aucun autre compte, il peut alors être perdu. Votre progression reste sur le serveur jusqu'à la suppression du compte (voir « Vos droits »).

[À VÉRIFIER : la demande d'autorisation de localisation n'est pas encore branchée dans l'appli. Tant qu'elle ne l'est pas, aucune position n'est lue et aucune cellule n'est envoyée.]

## Ce qui est envoyé au serveur et conservé

Le serveur de jeu ne reçoit que ce qui suit. Il ne reçoit ni image, ni son, ni coordonnées, ni carnet d'adresses, ni identifiant publicitaire.

| Donnée | Pourquoi | Combien de temps |
|---|---|---|
| Identifiant de joueur (aléatoire, attribué par le serveur), nom d'utilisateur généré, pseudonyme, date de création du compte | Tenir votre compte | Jusqu'à la suppression du compte |
| Identifiant d'appareil du jeu (voir ci-dessus) | Vous reconnecter | Jusqu'à la suppression du compte |
| Progression : expérience, niveau, armes débloquées, meilleure série, total de robots détruits, série en cours (robots détruits, score et nombre de groupes détruits de la série, armes prêtées jusqu'à sa fin), exclusion des classements ou non | Faire vivre votre progression d'une partie à l'autre | Jusqu'à la suppression du compte |
| Rencontres : identifiant, dates d'émission, d'échéance et de fin, état, graine et rang du groupe, résumé du combat (durée, tirs, robots détruits, dégâts subis, mort ou non) et son empreinte (pour reconnaître un renvoi du même résumé), points obtenus, nombre de robots détruits ajoutés au compteur de la cellule | Calculer votre score côté serveur et vérifier qu'il est vraisemblable | Jusqu'à la suppression du compte, sauf la cellule et la composition du groupe (ci-dessous) |
| Cellule H3 de la rencontre et composition du groupe de robots | Fixer le niveau de menace de la zone | Retirées de la rencontre dans les 24 heures (au plus 24 h et 10 min après sa délivrance). La cellule reste toutefois retrouvable plus longtemps (ci-dessous) |
| Surface jouable estimée (en m²) et niveau de l'appareil (A, B ou C) | Choisir la taille du groupe de robots | Non conservés tels quels : ils ne servent qu'à composer le groupe |
| Indication « série terminée » : l'appli signale que vous êtes mort pendant un groupe joué hors connexion | Terminer votre série en cours | Non conservée telle quelle : elle remet la série à zéro |
| Signalements de vraisemblance : règle enfreinte, date, détail chiffré du contrôle | Lutter contre la triche aux classements | Jusqu'à la suppression du compte |
| Lignes de classement : score de la semaine, meilleure série | Afficher les classements | Le classement hebdomadaire repart à zéro chaque lundi à 00:00 UTC ; les lignes sont effacées avec le compte |

Le serveur garde aussi, par cellule et par période de 30 minutes, le niveau de menace et le nombre de robots détruits. Ce compteur ne porte aucun identifiant de joueur. Il est effacé quand il a plus de 7 jours, par une purge quotidienne : il peut donc rester jusqu'à 8 jours.

Le niveau de menace n'est pas conservé avec la rencontre, pour qu'il ne permette pas de retrouver la cellule. En revanche, la rencontre garde sa date et le nombre de robots qu'elle a ajoutés au compteur de sa cellule : en recoupant ces deux informations avec les compteurs par cellule, on peut aujourd'hui retrouver la cellule d'une rencontre tant que ces compteurs existent, soit 7 à 8 jours. [À RECALER : #275]

### Contrôles anti-triche

Le serveur recalcule votre score à partir du groupe qu'il vous a délivré et vérifie la vraisemblance du résumé de combat (durée minimale, nombre de tirs, armes débloquées, etc.). Un résumé invraisemblable n'est pas crédité et ajoute un signalement. Un compte qui échoue à 3 contrôles en 24 heures est exclu des classements et signalé à l'équipe d'exploitation. Il n'y a pas de bannissement automatique.

### Adresse IP et journaux techniques

Comme pour toute connexion Internet, le serveur voit l'adresse IP de votre téléphone pendant l'échange. Le code du jeu ne l'enregistre pas. Les journaux du jeu peuvent contenir votre identifiant de joueur (par exemple quand un compte est exclu des classements), jamais votre position.

[À COMPLÉTER : journaux tenus par le serveur Nakama, le proxy et l'hébergeur, adresses IP comprises, et leur durée de conservation.]

### Sauvegardes

[À COMPLÉTER : sauvegarde de la base (fréquence, durée de conservation, lieu). Une donnée effacée peut subsister dans une sauvegarde jusqu'à son expiration.]

## Ce que voient les autres joueurs

- **Classements** : votre pseudonyme, votre identifiant de joueur, votre score et votre rang. Tant que vous n'avez pas choisi de pseudonyme, c'est le nom d'utilisateur généré qui s'affiche. [À RECALER : #277] Le serveur n'applique encore aucun filtre de termes interdits au pseudonyme.
- **Interfaces standard du serveur de jeu** : le serveur (Nakama) offre aussi à tout joueur connecté des interfaces de base, que l'appli n'utilise pas mais qu'un programme peut appeler. À partir de votre identifiant de joueur, elles rendent votre nom d'utilisateur, votre pseudonyme, les champs de langue et de métadonnées du compte, ses dates de création et de mise à jour, si vous êtes en ligne et, après une liaison, l'identifiant de votre compte Apple ou Google. Les lignes de classement y sont lisibles avec votre identifiant de joueur, votre nom d'utilisateur, votre score, votre rang et leurs dates. [À RECALER : #276]
- **Escouade** (2 à 4 joueurs réunis au même endroit) : à la création de l'escouade, l'hôte envoie au serveur la cellule H3 où il joue. Pendant le match, les autres membres reçoivent, par le serveur, votre identifiant de joueur, votre place dans l'escouade (1 à 4), la position et l'orientation de votre téléphone dans le repère commun de l'escouade (en mètres, par rapport au téléphone de l'hôte, jamais en coordonnées géographiques), votre arme, votre état et si vous êtes à couvert. Les messages de score, de tirs, de mise à terre et de changement d'hôte portent aussi les identifiants des joueurs concernés. Le code QR affiché pour rejoindre l'escouade ne contient qu'un identifiant de match et un jeton d'entrée valable 2 minutes. [À VÉRIFIER : le mode escouade n'est pas encore dans l'appli ; ce paragraphe décrit le protocole prévu.]

## Ce que nous ne faisons pas

- Aucun SDK publicitaire, aucun pistage entre applications.
- Le code du jeu n'appelle aucun outil d'analyse ou de mesure d'audience. [À VÉRIFIER : l'appli embarque deux composants d'analyse qu'elle n'utilise pas : le client Satori livré avec le paquet Nakama, et le module Unity Analytics déclaré par AR Foundation et ARCore. Les neutraliser ou les retirer attend une décision humaine ; tant qu'elle n'est pas prise et constatée sur un build, « aucun outil d'analyse » ne peut pas être promis.]
- Aucune vente ni location de données.
- Aucun rapport de plantage n'est envoyé dans cette version. [À COMPLÉTER si des rapports de plantage sont ajoutés : ils ne le seront que sur consentement et sans image.]
- Aucune utilisation de votre position précise, de votre micro, de vos contacts ou de vos photos.

## Mode hors connexion

Sans réseau, l'appli continue : les groupes de robots sont générés sur le téléphone, sans score ni progression, et rien n'est envoyé pendant ce temps. L'appli ne propose pas encore de choisir de jouer hors connexion. À la reconnexion, elle renvoie les résumés de combat qui n'avaient pas pu être transmis (gardés en mémoire seulement, perdus si l'appli est fermée) et, si vous êtes mort pendant un groupe joué hors connexion, l'indication « série terminée ».

## Liaison à un compte Apple ou Google

[À COMPLÉTER : la liaison facultative à un compte Apple ou Google, qui permet de retrouver sa progression sur un autre téléphone, n'est pas encore proposée par l'appli. Ce paragraphe sera rédigé avec elle, en listant ce que le serveur reçoit alors d'Apple ou de Google.]

[À RECALER : #272] Telle qu'elle est écrite aujourd'hui, la liaison ferait enregistrer par le serveur l'adresse électronique du compte Apple ou Google et, pour Google, le nom et la photo du compte si vous n'avez pas de pseudonyme.

## Vos droits

- **Exporter vos données** : depuis les réglages de l'appli, vous obtenez une partie de ce que le serveur détient sur vous : votre compte (identifiant de joueur, pseudonyme, date de création, moyens de connexion sans leurs identifiants) ; votre progression (niveau, expérience, armes débloquées, meilleure série, total de robots détruits, exclusion des classements ou non) ; la liste de vos rencontres (identifiant, date d'émission, état, cellule si elle n'a pas encore été retirée, points si la rencontre est terminée) ; vos signalements de vraisemblance (règle et date). [À RECALER : #273] L'export ne rend pas encore : votre nom d'utilisateur, l'identifiant d'appareil du jeu, la série en cours (robots, score, groupes, armes prêtées), les dates d'échéance et de fin des rencontres, leur graine, leur rang, leur résumé de combat, son empreinte, le nombre de robots ajoutés au compteur de la cellule, le détail chiffré des signalements, vos lignes de classement. [À VÉRIFIER : l'écran Réglages n'est pas encore livré.]
- **Supprimer votre compte** : depuis les réglages de l'appli, après confirmation. Le serveur efface alors votre compte, votre progression, vos rencontres, vos signalements et vos lignes de classement. L'appli oublie aussi son identifiant d'appareil et votre session. La suppression est définitive. Seuls restent les compteurs de robots détruits par cellule, qui ne portent aucun identifiant de joueur, effacés au plus tard 8 jours après leur période. [À VÉRIFIER : l'écran Réglages n'est pas encore livré.]
- Pour exercer vos autres droits (accès, rectification, opposition, limitation, réclamation auprès d'une autorité de contrôle) : [À COMPLÉTER : contact et autorité compétente].

## Âge minimum

[À COMPLÉTER : âge minimum et règles applicables aux mineurs, selon la classification d'âge obtenue sur les stores.]

## Bases légales

[À COMPLÉTER par un juriste : base légale de chaque traitement, transferts hors de l'Union européenne éventuels.]

## Modifications

Toute modification de cette politique est publiée ici, avec sa date. [À COMPLÉTER : comment les joueurs en sont informés.]

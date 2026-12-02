# Politique de confidentialité d'Unbot

> **Brouillon, à valider par le mainteneur.** Ce texte n'a pas été relu par un juriste (section 7 de la spec : relecture obligatoire avant la sortie). Les passages entre crochets `[À COMPLÉTER]` attendent une décision humaine ; les passages `[À VÉRIFIER]` décrivent un point que le code actuel ne permet pas encore d'affirmer. English version: [`privacy.en.md`](privacy.en.md).

Dernière mise à jour : [À COMPLÉTER : date de publication].

## Qui est responsable

- Responsable du traitement : [À COMPLÉTER : nom ou raison sociale, adresse].
- Contact pour toute question sur vos données : [À COMPLÉTER : adresse électronique].
- Hébergeur du serveur de jeu : [À COMPLÉTER : nom, pays où sont stockées les données].

## En bref

- La caméra et la profondeur servent à placer les robots dans votre environnement. Les images restent sur votre téléphone : elles ne sont ni enregistrées ni envoyées.
- Votre position précise ne quitte jamais votre téléphone. Au plus, une zone d'environ 0,1 km² (une cellule H3 de résolution 9) est envoyée au serveur pour fixer le niveau de menace de la zone. Elle est effacée de votre historique de rencontres dans les 24 heures.
- Pas de formulaire d'inscription : votre compte est créé avec un identifiant aléatoire généré par l'appli, sans nom, sans adresse électronique, sans numéro de téléphone.
- Aucune publicité, aucun outil d'analyse ou de mesure d'audience, aucune revente de données.
- Vous pouvez exporter vos données et supprimer votre compte depuis l'appli.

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

Désinstaller l'appli efface ces données du téléphone. Si votre compte n'est lié à aucun autre compte, il n'est alors plus accessible : votre progression reste sur le serveur jusqu'à sa suppression (voir « Vos droits »).

[À VÉRIFIER : la demande d'autorisation de localisation n'est pas encore branchée dans l'appli. Tant qu'elle ne l'est pas, aucune position n'est lue et aucune cellule n'est envoyée.]

## Ce qui est envoyé au serveur et conservé

Le serveur de jeu ne reçoit que ce qui suit. Il ne reçoit ni image, ni son, ni coordonnées, ni carnet d'adresses, ni identifiant publicitaire.

| Donnée | Pourquoi | Combien de temps |
|---|---|---|
| Identifiant de joueur (aléatoire, attribué par le serveur), nom d'utilisateur généré, pseudonyme, date de création du compte | Tenir votre compte | Jusqu'à la suppression du compte |
| Identifiant d'appareil du jeu (voir ci-dessus) | Vous reconnecter | Jusqu'à la suppression du compte |
| Progression : expérience, niveau, armes débloquées, meilleure série, total de robots détruits, série en cours | Faire vivre votre progression d'une partie à l'autre | Jusqu'à la suppression du compte |
| Rencontres : identifiant, dates d'émission, d'échéance et de fin, état, graine et rang du groupe, résumé du combat (durée, tirs, robots détruits, dégâts subis, mort ou non), points obtenus | Calculer votre score côté serveur et vérifier qu'il est vraisemblable | Jusqu'à la suppression du compte, sauf la cellule et la composition du groupe (ci-dessous) |
| Cellule H3 de la rencontre et composition du groupe de robots | Fixer le niveau de menace de la zone | Effacées dans les 24 heures (au plus 24 h et 10 min après la délivrance de la rencontre) |
| Surface jouable estimée (en m²) et niveau de l'appareil (A, B ou C) | Choisir la taille du groupe de robots | Non conservés tels quels : ils ne servent qu'à composer le groupe |
| Signalements de vraisemblance : règle enfreinte, date, détail chiffré du contrôle | Lutter contre la triche aux classements | Jusqu'à la suppression du compte |
| Lignes de classement : score de la semaine, meilleure série | Afficher les classements | Le classement hebdomadaire repart à zéro chaque lundi à 00:00 UTC ; les lignes sont effacées avec le compte |

Le serveur garde aussi, par cellule et par période de 30 minutes, le niveau de menace et le nombre de robots détruits. Ce compteur n'est rattaché à aucun joueur. Il est effacé après 7 jours.

Pour empêcher qu'on retrouve la cellule d'une rencontre une fois effacée, le niveau de menace n'est pas conservé avec la rencontre.

### Contrôles anti-triche

Le serveur recalcule votre score à partir du groupe qu'il vous a délivré et vérifie la vraisemblance du résumé de combat (durée minimale, nombre de tirs, armes débloquées, etc.). Un résumé invraisemblable n'est pas crédité et ajoute un signalement. Un compte qui échoue à 3 contrôles en 24 heures est exclu des classements et signalé à l'équipe d'exploitation. Il n'y a pas de bannissement automatique.

### Adresse IP et journaux techniques

Comme pour toute connexion Internet, le serveur voit l'adresse IP de votre téléphone pendant l'échange. Le code du jeu ne l'enregistre pas. Les journaux du jeu peuvent contenir votre identifiant de joueur (par exemple quand un compte est exclu des classements), jamais votre position.

[À COMPLÉTER : journaux tenus par le serveur Nakama, le proxy et l'hébergeur, adresses IP comprises, et leur durée de conservation.]

### Sauvegardes

[À COMPLÉTER : sauvegarde de la base (fréquence, durée de conservation, lieu). Une donnée effacée peut subsister dans une sauvegarde jusqu'à son expiration.]

## Ce que voient les autres joueurs

- **Classements** : votre pseudonyme, votre identifiant de joueur, votre score et votre rang. Tant que vous n'avez pas choisi de pseudonyme, c'est le nom d'utilisateur généré qui s'affiche.
- **Escouade** (2 à 4 joueurs réunis au même endroit) : pendant le match, les autres membres reçoivent, par le serveur, la position et l'orientation de votre téléphone dans le repère commun de l'escouade (en mètres, par rapport au téléphone de l'hôte, jamais en coordonnées géographiques), votre arme et votre état. Le code QR affiché pour rejoindre l'escouade ne contient qu'un identifiant de match et un jeton d'entrée valable 2 minutes. [À VÉRIFIER : le mode escouade n'est pas encore dans l'appli ; ce paragraphe décrit le protocole prévu.]

## Ce que nous ne faisons pas

- Aucun SDK publicitaire, aucun outil d'analyse ou de mesure d'audience, aucun pistage entre applications.
- Aucune vente ni location de données.
- Aucun rapport de plantage n'est envoyé dans cette version. [À COMPLÉTER si des rapports de plantage sont ajoutés : ils ne le seront que sur consentement et sans image.]
- Aucune utilisation de votre position précise, de votre micro, de vos contacts ou de vos photos.

## Mode hors connexion

Sans réseau, ou si vous choisissez de jouer hors connexion, l'appli n'envoie rien : les groupes de robots sont générés sur le téléphone, sans score ni progression.

## Liaison à un compte Apple ou Google

[À COMPLÉTER : la liaison facultative à un compte Apple ou Google, qui permet de retrouver sa progression sur un autre téléphone, n'est pas encore proposée par l'appli. Ce paragraphe sera rédigé avec elle, en listant ce que le serveur reçoit alors d'Apple ou de Google.]

## Vos droits

- **Exporter vos données** : depuis les réglages de l'appli, vous obtenez ce que le serveur détient sur vous : votre compte (identifiant, pseudonyme, date de création, moyens de connexion), votre progression, la liste de vos rencontres (date, état, cellule si elle n'est pas encore effacée, points) et vos signalements de vraisemblance (règle et date). [À VÉRIFIER : l'écran Réglages n'est pas encore livré.]
- **Supprimer votre compte** : depuis les réglages de l'appli, après confirmation. Le serveur efface alors votre compte, votre progression, vos rencontres, vos signalements et vos lignes de classement. L'appli oublie aussi son identifiant d'appareil et votre session. La suppression est définitive. Seuls restent les compteurs anonymes de robots détruits par cellule, effacés après 7 jours. [À VÉRIFIER : l'écran Réglages n'est pas encore livré.]
- Pour exercer vos autres droits (accès, rectification, opposition, limitation, réclamation auprès d'une autorité de contrôle) : [À COMPLÉTER : contact et autorité compétente].

## Âge minimum

[À COMPLÉTER : âge minimum et règles applicables aux mineurs, selon la classification d'âge obtenue sur les stores.]

## Bases légales

[À COMPLÉTER par un juriste : base légale de chaque traitement, transferts hors de l'Union européenne éventuels.]

## Modifications

Toute modification de cette politique est publiée ici, avec sa date. [À COMPLÉTER : comment les joueurs en sont informés.]

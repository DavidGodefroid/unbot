# Politique de sécurité

## Signaler une faille

**N'ouvrez pas d'issue publique pour une faille de sécurité.**

Le canal prévu est le signalement privé de GitHub (GitHub Security Advisories) : onglet **Security** du dépôt, puis **Report a vulnerability**. Le rapport n'est alors visible que par le mainteneur et par vous.

> **TODO(humain)** : activer « Private vulnerability reporting » dans les réglages du dépôt et indiquer ici une adresse de contact de secours.

**Tant que ce TODO n'est pas levé, aucun canal privé n'est opérationnel.** Si le bouton « Report a vulnerability » n'apparaît pas, le signalement privé n'est pas encore activé : ouvrez une issue qui demande seulement son activation, sans aucun détail sur la faille, et attendez qu'il soit disponible.

Indiquez dans le rapport :

- la zone touchée (`server/`, `client/`, `core/`, `proto/`, CI) et le commit ou la version ;
- les étapes pour reproduire et l'impact constaté ;
- une proposition de correction si vous en avez une.

Le projet est en développement (jalon M0) : aucun délai de réponse n'est garanti. Merci de laisser un temps raisonnable pour corriger avant toute divulgation publique.

## Versions concernées

Aucune version n'est publiée pour l'instant. Seule la branche `main` est suivie.

## Périmètre

Dans le périmètre :

- le code de ce dépôt : module serveur et RPC, protocole de match, client, cœur de simulation ;
- la CI et les scripts de `tools/` ;
- la triche qui contourne les contrôles de vraisemblance du serveur (scores, progression, classements) ;
- toute fuite de données personnelles, et tout comportement contraire au pilier « rien ne sort du téléphone » : image caméra ou profondeur enregistrée ou transmise, localisation plus précise que prévu ;
- un secret présent dans le dépôt ou son historique.

Hors périmètre :

- les failles de Unity, AR Foundation, ARKit, ARCore, Nakama ou d'autres dépendances : signalez-les à leurs éditeurs, et ici seulement si notre usage les aggrave ;
- les serveurs que des tiers hébergent à partir de ce code ;
- l'ingénierie sociale et les attaques physiques.

## Secrets

Le dépôt ne contient aucun secret : pas de clé d'API, de certificat, de mot de passe ni de fichier `.env`. Les secrets de CI (licence Unity, certificats de signature) seront des secrets GitHub, jamais des fichiers du dépôt. Une vérification `gitleaks` de tout le dépôt est prévue dans la CI ; elle n'est pas encore en place.

Si vous trouvez un secret dans le dépôt ou son historique, signalez-le par le canal privé ci-dessus : il sera traité comme compromis et révoqué.

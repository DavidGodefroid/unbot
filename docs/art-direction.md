# Direction artistique

Ce fichier est l'endroit où le mainteneur fixe la direction artistique du jeu (annexe F de [`spec.md`](spec.md)). Tant qu'il ne l'a pas modifié, il reprend la **direction par défaut de l'annexe C**, que les agents appliquent sans attendre.

> État : valeurs par défaut de la spec, non encore confirmées par le mainteneur. L'identité visuelle fait partie des décisions réservées à l'humain.

## Règle non négociable

**Les robots ne ressemblent jamais à des humains** : silhouettes mécaniques, matériaux métalliques, lumière émissive. C'est un garde-fou de sécurité (section 7 de la spec), pas un choix de style : il ne se change pas dans ce fichier.

## Direction par défaut

### Robots

- Volumes simples, métal sombre.
- Yeux et point faible orange lumineux.
- Aucune forme humaine réaliste.

### Armes

- Visibles en bas de l'écran.
- Modèles simples et crédibles.

### Interface

- Sobre.
- Police Inter (licence OFL).
- Une seule couleur d'accent : orange.
- Textes blancs sur fond sombre translucide.

### Textes

- Tous les textes passent par des tables de traduction, en français et en anglais.

## Contraintes liées

Elles viennent d'autres sections de la spec et s'imposent à toute direction artistique :

- Appli verrouillée en portrait, jouable d'une seule main, commandes côté pouce et inversables pour les gauchers (annexe C).
- Couleurs du laser et de la barre de vie lisibles pour les daltoniens ; chaque signal sonore de visée doublé d'un indicateur visuel (section 7, accessibilité).
- Modèles de départ en formes simples ou assets CC0 ; aucun asset payant ou non redistribuable ; chaque asset a sa ligne dans [`assets-licenses.md`](assets-licenses.md) (section 8).

## Modifier la direction

Le mainteneur modifie directement les sections « Direction par défaut » ci-dessus et note le changement ci-dessous. Un changement qui contredit une autre section de la spec passe par une ADR ([`adr/`](adr/README.md)).

| Date | Changement | Décidé par |
|---|---|---|
| — | Aucun : valeurs par défaut de l'annexe C | — |

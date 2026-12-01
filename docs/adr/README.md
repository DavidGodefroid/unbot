# Décisions d'architecture (ADR)

Une ADR (*Architecture Decision Record*) consigne une décision qui engage le projet : ce qui la motive, ce qui est décidé, ce que cela entraîne. [`docs/spec.md`](../spec.md) reste la source de vérité ; les ADR enregistrent ce qui s'en écarte ou la précise.

## Quand une ADR est obligatoire

- **Pour changer un contrat** : interfaces de `core/Runtime/Contracts/`, fichiers de `proto/`, schémas de `balance/schema/`, signatures de `docs/rpc.md`, migrations déjà fusionnées.
- **Pour s'écarter de la spec**, quelle que soit la section.

Une ADR est aussi utile pour un choix structurant que la spec laisse ouvert (bibliothèque, format, algorithme difficile à remplacer).

Deux limites :

- Dans un contrat, on peut ajouter des champs, pas en retirer ni en renommer.
- Un écart avec un pilier de la section 1 de la spec, une dépense ou l'ajout d'un service tiers demande en plus une décision du mainteneur : l'ADR seule ne suffit pas.

## Procédure

1. Copier [`0000-modele.md`](0000-modele.md) vers `NNNN-sujet-court.md`, avec le numéro suivant sur quatre chiffres.
2. Remplir les quatre parties : **contexte**, **décision**, **conséquences**, **statut**. Statut de départ : `Proposée`.
3. Ouvrir une PR qui ne contient que l'ADR, liée à l'issue concernée.
4. **L'orchestrateur valide** : il passe le statut à `Acceptée` (ou `Refusée`) et fusionne. Lui seul modifie ensuite la spec et les contrats en conséquence.
5. Le travail qui dépend de la décision ne commence qu'une fois l'ADR acceptée.

Un contributeur bloqué par un contrat le signale et propose une ADR ; il ne contourne pas le contrat.

## Statuts

| Statut | Sens |
|---|---|
| Proposée | En discussion, rien ne doit en dépendre |
| Acceptée | Validée par l'orchestrateur, applicable |
| Refusée | Écartée ; conservée pour mémoire |
| Remplacée par NNNN | Une ADR plus récente la remplace |

Une ADR acceptée ne se réécrit pas : pour revenir sur une décision, on écrit une nouvelle ADR qui remplace l'ancienne, et l'on met à jour le statut de l'ancienne.

## Index

| N° | Titre | Statut |
|---|---|---|
| — | Aucune ADR pour l'instant | — |

`0000-modele.md` est le modèle, pas une décision.

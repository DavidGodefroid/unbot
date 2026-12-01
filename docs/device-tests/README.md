# Tests sur appareil réel

Aucun agent ni aucune CI ne peut lancer la réalité augmentée sur un téléphone. Ce qui dépend d'un vrai appareil (suivi, profondeur, occlusion, performance, confort de jeu) n'est donc vérifié que par un humain, téléphone en main.

**Règle : un jalon ne se ferme pas sans rapport.** Tant que le rapport humain d'un jalon qui exige un test sur appareil n'est pas déposé ici, le jalon reste « en attente de test » dans [`../status.md`](../status.md), même si tous ses tests automatiques sont verts. Les jalons concernés sont M0, M2, M3, M4, M5 et M6. Les lots du jalon suivant peuvent avancer entre-temps.

Corollaire : personne ne déclare vérifié un comportement sur appareil sans ce rapport.

## Contenu du dossier

Aucune check-list n'existe encore ; les fichiers ci-dessous sont prévus.

| Fichier | Rôle | Écrit par |
|---|---|---|
| `Mx.md` (`M0.md`, `M2.md`…) | Check-list du jalon : ce que l'humain doit faire et observer | Orchestrateur, agent `qa` |
| `rapports/Mx-AAAA-MM-JJ-appareil.md` | Rapport d'une séance de test | L'humain qui a testé |

## Check-lists `Mx.md`

Pour chaque jalon, l'orchestrateur livre un build et une check-list. Une check-list contient :

- le build à installer (commit ou tag, plateforme) et comment l'obtenir ;
- les appareils attendus : un par niveau d'appareil A, B et C quand le jalon le demande ;
- les conditions de test (intérieur ou extérieur, luminosité, seul ou à plusieurs) ;
- une liste d'étapes numérotées, chacune avec le résultat attendu, observable sans outil ;
- les critères d'acceptation du jalon que ces étapes couvrent.

Une étape décrit un geste et une observation, pas une impression : « se placer derrière un mur, le robot en Visée ne touche pas le joueur pendant 10 s », et non « la couverture marche bien ».

## Format d'un rapport humain

Un rapport par séance et par appareil, dans un fichier Markdown à part. La check-list n'est pas modifiée.

```markdown
# Rapport de test — Mx

- Date : AAAA-MM-JJ
- Build : commit ou tag, plateforme (iOS ou Android)
- Appareil : modèle, version du système, niveau d'appareil (A, B ou C)
- Lieu et conditions : intérieur ou extérieur, luminosité, nombre de joueurs
- Durée de la séance :

## Résultats

| Étape | Résultat | Observation |
|---|---|---|
| 1 | OK / KO / Non testé | Ce qui a été vu, chiffré si possible |
| 2 | | |

## Problèmes rencontrés

Pour chacun : étape, ce qui était attendu, ce qui s'est passé, reproductible ou non, issue ouverte (#N).

## Mesures

Images par seconde, chauffe, batterie consommée, si la check-list les demande.

## Verdict

Jalon validé sur cet appareil : oui / non / partiel. Ce qui reste à retester.
```

Règles du rapport :

- Écrit par la personne qui a tenu le téléphone, à partir de ce qu'elle a observé.
- Une étape non faite est notée « Non testé », jamais « OK ».
- Aucune capture ni vidéo contenant des personnes identifiables ou un lieu privé. Aucune image caméra n'est ajoutée au dépôt.
- Aucune donnée personnelle : pas de nom, pas d'adresse, pas de position précise.
- Chaque « KO » donne lieu à une issue, liée dans le rapport.

## Fermeture d'un jalon

Un jalon est fermé quand ses deux colonnes de critères sont satisfaites (section 10 de la spec) : le critère de sortie automatique et le test humain sur appareil. Pour ce dernier, la check-list a un rapport pour chaque appareil demandé et chaque étape y est « OK ». Une étape « KO » ou « Non testé » laisse le jalon ouvert : elle est corrigée puis retestée, et un nouveau rapport est déposé. L'orchestrateur consigne ensuite la fermeture dans [`../status.md`](../status.md).

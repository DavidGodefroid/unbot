<!-- Une PR change un seul dossier de premier niveau et fait moins de 400 lignes modifiées, hors code généré. -->

Closes #

## Résumé

<!-- Cinq lignes au plus : ce qui change et pourquoi. -->

## Vérifications lancées

<!-- Commande exacte et résultat observé. Ne coche que ce que tu as réellement lancé. -->

- [ ] `tools/check.sh <zone>` :
- [ ] `tools/check.sh repo` :
- [ ] Des tests couvrent chaque critère d'acceptation de l'issue

## Non vérifié

<!-- Ce qui n'a pas pu être observé : compilation et tests Unity sans licence en CI,
     comportement sur appareil réel, hôtes injoignables… Écris « rien » si c'est le cas. -->

## Périmètre

- [ ] Aucun fichier hors du périmètre du lot
- [ ] Aucun contrat modifié sans ADR (`core/Runtime/Contracts/`, `proto/`, `balance/schema/`, `docs/rpc.md`, migrations fusionnées)
- [ ] Aucun secret, aucun asset sans ligne dans `docs/assets-licenses.md`

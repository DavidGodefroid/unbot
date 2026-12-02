# Licences des assets

**Règle : aucun asset sans ligne.** Tout fichier qui n'est pas du code (modèle 3D, texture, image, son, police, animation, shader repris d'un tiers) a une ligne dans le tableau ci-dessous avant d'entrer dans le dépôt. La ligne est ajoutée dans la même série de changements que l'asset. `tools/check.sh repo`, lancé aussi par la CI, échoue si un fichier d'asset de `client/Assets/` n'est cité ni par son chemin ni par un dossier qui le contient (chemin terminé par `/`).

## Licences par défaut

- Code : Apache-2.0 (voir [`LICENSE`](../LICENSE)).
- Assets originaux créés pour le projet : CC BY 4.0.

Ce sont les valeurs par défaut de la spec (annexe F), à confirmer par le mainteneur. La licence des assets originaux se change ici.

## Ce qui est accepté

- Assets originaux créés pour le projet, sous la licence par défaut.
- Assets tiers sous licence libre et redistribuable : CC0, CC BY, OFL, MIT, Apache-2.0 ou équivalent. La licence est vérifiée à la source, asset par asset.
- Aucun asset payant, non redistribuable, ou dont l'origine ou la licence ne peut pas être établie.
- Aucun asset réservé à un usage non commercial (NC) ou interdisant les modifications (ND) sans décision du mainteneur.

## Remplir une ligne

| Colonne | Contenu |
|---|---|
| Asset | Nom court |
| Chemin | Chemin du fichier ou du dossier dans le dépôt |
| Auteur | Auteur ou ayant droit, tel qu'indiqué par la source |
| Source | URL d'origine, ou « original » pour un asset créé pour le projet |
| Licence | Identifiant SPDX quand il existe (`CC0-1.0`, `CC-BY-4.0`, `OFL-1.1`…) |
| Date de vérification | Date à laquelle la licence a été lue à la source, au format AAAA-MM-JJ |

Si la licence impose une mention (CC BY, OFL), elle devra aussi apparaître dans l'appli. Aucun écran de licences ou de crédits n'existe encore (à prévoir avec l'écran Réglages, #14).

## Registre

| Asset | Chemin | Auteur | Source | Licence | Date de vérification |
|---|---|---|---|---|---|
| — | Aucun asset dans le dépôt pour l'instant | — | — | — | — |

Le registre ne liste que ce qui est dans le dépôt. La police Inter (licence OFL) est prévue pour l'interface : elle aura sa ligne, licence vérifiée à la source, quand elle sera ajoutée.

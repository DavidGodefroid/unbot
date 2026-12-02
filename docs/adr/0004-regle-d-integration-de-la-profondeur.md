# ADR 0004 — Règle d'intégration de la profondeur : écart à l'annexe E

- Statut : acceptée, sous réserve du test sur appareil de M2
- Date : 2026-12-02
- Décidée par : l'orchestrateur
- Remplace : les points 10 et 11 de l'ADR 0003

## Contexte

L'annexe E, étapes 5 et 6, remplit le voxel touché par chaque mesure et vide les voxels traversés par chaque rayon. Appliquée à la lettre, cette règle troue les murs que la caméra longe : les rayons qui vont plus loin sur le mur traversent ses voxels et les vident. Deux bancs de mesure indépendants, sur un couloir scanné avec un décalage de quelques centimètres par rapport à la grille, donnent 42 à 85 % de rayons traversant le mur longé selon le trajet de scan. Un robot ou un joueur tirerait à travers un mur réel : cela contredit le pilier « la couverture est réelle ».

Les chiffres de l'ADR 0003 étaient optimistes : « un passant coupe la ligne 46 images sur 47 à 15 Hz » ne vaut que pour une phase de départ ; sur dix phases, c'est environ 78 % pour toutes les règles.

## Décision

La règle par défaut de la grille d'occupation devient `SurfaceAware` (`OccupancySettings.Rule`) :

1. Un voxel touché par une mesure dans une image n'est pas vidé par les rayons de cette même image.
2. La marge d'arrêt de 15 cm avant le point mesuré est comptée depuis le plan de la surface touchée, estimé sur les mesures voisines, et non le long du rayon.
3. La mesure est enfoncée de 2 cm dans cette surface (`HitInset`).
4. Sur une discontinuité de profondeur (bord d'objet), aucune correction de surface n'est appliquée.

Le reste de l'annexe E est inchangé : voxels de 10 cm, blocs de 16³, 80 × 60 échantillons, confiance moyenne ou haute, 0,3 à 8 m, compteur de 0 à 8, plein à 3, rayon de 15 m. La lecture littérale reste disponible par le même réglage et reste couverte par des tests.

## Ce que disent les mesures (images de profondeur synthétiques)

| Mesure | À la lettre | `SurfaceAware` |
|---|---|---|
| Rayons traversant le mur longé du couloir décalé, selon le trajet de scan | 42 à 85 % | 0 à 4,6 % |
| Lignes de vue dégagées à tort, salon décalé | 0,43 % | 0,25 % |
| Passant de face à 15 Hz, part des images où il coupe la ligne (moyenne sur dix phases) | 78 % | 79 % |
| Poteau de 5 cm à 2 m détecté | 27 % | 100 % |
| Images pour dégager la ligne après le départ d'un obstacle, à 30 Hz | 3 | 4 |

## Risques ouverts, à lever sur appareil

- **Épaississement des murs sous bruit de profondeur.** Avec un bruit gaussien d'un écart-type de 1 cm, les murs proches d'une limite de voxel gagnent un voxel : le couloir de test de 1,2 m de large garde 73 % de sa surface jouable et n'a plus de point d'apparition. À la lettre, le couloir garde 89 % de sa surface, mais ses murs sont troués. Le bruit réel des capteurs (LiDAR, Depth API) n'est pas connu d'ici.
- **Fantômes derrière les bords d'objet** quand la profondeur d'un pixel de bord est intermédiaire entre l'objet et le fond. Le point 4 les réduit ; le filtrage par la confiance du capteur n'est pas modélisé.
- **Budget de 4 ms** sans marge sur poste de travail, pour toutes les règles.

Ces trois points entrent dans la check-list `docs/device-tests/M2.md`. Le test humain de M2 décide de continuer ou d'ajuster (section 10).

## Conséquences

- Les seuils des tests de scène et de conformité ont été refaits d'après les mesures de la nouvelle règle. Chaque seuil abaissé est justifié dans la PR qui le change et a été recontrôlé par un relecteur indépendant ; les cas de la lecture littérale restent testés.
- `ArWorldGeometry.Raycast` ne rend jamais un point situé derrière un obstacle traversé, y compris au pied d'un mur.

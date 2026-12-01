using System.Collections.Generic;
using System.Numerics;

namespace Game.Core.Contracts
{
    /// <summary>Position et orientation, en mètres, axe Y vers le haut, y = 0 au sol détecté.</summary>
    public readonly struct Pose
    {
        public Pose(Vector3 position, Quaternion rotation)
        {
            Position = position;
            Rotation = rotation;
        }

        public Vector3 Position { get; }

        public Quaternion Rotation { get; }

        /// <summary>Direction vers l'avant : l'axe +Z local, comme la caméra Unity.</summary>
        public Vector3 Forward => Vector3.Transform(Vector3.UnitZ, Rotation);
    }

    /// <summary>Résultat d'un lancer de rayon contre la géométrie réelle.</summary>
    public readonly struct GeometryHit
    {
        public GeometryHit(Vector3 point, float distance)
        {
            Point = point;
            Distance = distance;
        }

        /// <summary>Point d'impact, dans le repère local.</summary>
        public Vector3 Point { get; }

        /// <summary>Distance depuis l'origine du rayon, en mètres.</summary>
        public float Distance { get; }
    }

    /// <summary>Recherche de points d'apparition au sol (robots et objets).</summary>
    public readonly struct SpawnQuery
    {
        public SpawnQuery(
            Vector3 around,
            float minDistance,
            float maxDistance,
            float obstacleClearance,
            bool preferOutOfSight,
            int maxResults)
        {
            Around = around;
            MinDistance = minDistance;
            MaxDistance = maxDistance;
            ObstacleClearance = obstacleClearance;
            PreferOutOfSight = preferOutOfSight;
            MaxResults = maxResults;
        }

        /// <summary>Position de référence, en général celle du joueur.</summary>
        public Vector3 Around { get; }

        /// <summary>Distance horizontale minimale à <see cref="Around"/>, en mètres.</summary>
        public float MinDistance { get; }

        /// <summary>Distance horizontale maximale à <see cref="Around"/>, en mètres.</summary>
        public float MaxDistance { get; }

        /// <summary>Distance minimale à tout obstacle, en mètres.</summary>
        public float ObstacleClearance { get; }

        /// <summary>Vrai : les points sans ligne dégagée vers <see cref="Around"/> sont rendus en premier.</summary>
        public bool PreferOutOfSight { get; }

        public int MaxResults { get; }
    }

    /// <summary>Recherche de points de couverture (annexe B).</summary>
    public readonly struct CoverQuery
    {
        public CoverQuery(Vector3 around, float radius, Vector3 threat, float probeHeight, int maxResults)
        {
            ProbeHeight = probeHeight;
            Around = around;
            Radius = radius;
            Threat = threat;
            MaxResults = maxResults;
        }

        /// <summary>Position du robot qui cherche une couverture.</summary>
        public Vector3 Around { get; }

        /// <summary>Rayon de recherche autour de <see cref="Around"/>, en mètres.</summary>
        public float Radius { get; }

        /// <summary>Position dont il faut se cacher, en général la caméra du joueur.</summary>
        public Vector3 Threat { get; }

        /// <summary>Hauteur au-dessus du sol à laquelle la ligne vers <see cref="Threat"/> doit être coupée, en mètres.</summary>
        public float ProbeHeight { get; }

        public int MaxResults { get; }
    }

    /// <summary>
    /// Géométrie du monde réel vue par la simulation. Implémentée par la grille d'occupation
    /// de <c>Game.AR</c> et par <c>FakeWorldGeometry</c> dans les tests. Toutes les positions
    /// sont dans le repère local du jeu, en mètres : aligné sur la gravité, Y vers le haut,
    /// y = 0 à la hauteur du sol détecté (annexe E). L'adaptateur AR fait le décalage depuis
    /// le repère de la session AR. La grille de navigation est alignée sur l'origine de ce
    /// repère : la case (i, j) couvre [i, i+1) × [j, j+1) fois <see cref="NavCellSize"/> en X et Z.
    /// </summary>
    public interface IWorldGeometry
    {
        /// <summary>Aire des cases de navigation libres reliées à la case du joueur, en m².</summary>
        float PlayableArea { get; }

        /// <summary>Aire de sol détectée, en m². Sert à terminer le scan initial.</summary>
        float DetectedFloorArea { get; }

        /// <summary>Côté d'une case de la grille de navigation, en mètres.</summary>
        float NavCellSize { get; }

        /// <summary>Lance un rayon et renvoie le premier obstacle réel.</summary>
        /// <param name="origin">Origine du rayon.</param>
        /// <param name="direction">Direction, normalisée.</param>
        /// <param name="maxDistance">Portée, en mètres.</param>
        /// <param name="hit">Impact, si la méthode renvoie vrai.</param>
        bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out GeometryHit hit);

        /// <summary>Vrai si aucun obstacle réel ne coupe le segment. Les extrémités sont
        /// ignorées sur une courte marge (annexe E).</summary>
        bool IsLineClear(Vector3 a, Vector3 b);

        /// <summary>Vrai si un obstacle réel occupe ce point. Sert aux robots volants et aux
        /// segments trop courts pour <see cref="IsLineClear"/>.</summary>
        bool IsOccupied(Vector3 position);

        /// <summary>Vrai si la case de navigation contenant <paramref name="position"/> est
        /// un sol détecté sans obstacle au-dessus. Sert au A* de la simulation.</summary>
        bool IsWalkable(Vector3 position);

        /// <summary>Ajoute à <paramref name="results"/> des points d'apparition valides, les
        /// meilleurs d'abord. Renvoie le nombre de points ajoutés, qui peut être nul.</summary>
        int FindSpawnPoints(in SpawnQuery query, IList<Vector3> results);

        /// <summary>Ajoute à <paramref name="results"/> des points de couverture, les plus
        /// proches d'abord. Renvoie le nombre de points ajoutés, qui peut être nul.</summary>
        int FindCoverPoints(in CoverQuery query, IList<Vector3> results);
    }

    /// <summary>Pose de la caméra du joueur, issue du suivi 6DoF, dans le même repère local
    /// que <see cref="IWorldGeometry"/> (y = 0 au sol détecté).</summary>
    public interface IPlayerPose
    {
        /// <summary>Faux quand le suivi AR est perdu : la simulation se met en pause.</summary>
        bool IsTracking { get; }

        /// <summary>Faux quand la luminosité est trop faible pour la profondeur : pause de sécurité.</summary>
        bool IsLightSufficient { get; }

        /// <summary>Position de la caméra, repère local.</summary>
        Vector3 Position { get; }

        /// <summary>Orientation de la caméra, repère local.</summary>
        Quaternion Rotation { get; }

        /// <summary>Vitesse estimée, en mètres par seconde.</summary>
        Vector3 Velocity { get; }
    }
}

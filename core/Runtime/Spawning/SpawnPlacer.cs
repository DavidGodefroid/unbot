using System;
using System.Collections.Generic;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;
using Game.Core.Robots;

namespace Game.Core.Spawning
{
    /// <summary>Position d'apparition retenue pour un robot.</summary>
    public readonly struct RobotPlacement
    {
        public RobotPlacement(uint robotId, RobotType type, Vector3 position)
        {
            RobotId = robotId;
            Type = type;
            Position = position;
        }

        public uint RobotId { get; }

        public RobotType Type { get; }

        /// <summary>Position du robot au sens de <see cref="RobotBody"/> : point au sol, ou centre du
        /// corps en vol pour un robot volant.</summary>
        public Vector3 Position { get; }
    }

    /// <summary>Tampons de <see cref="SpawnPlacer.Place"/>, à garder d'un groupe à l'autre pour que le
    /// placement n'alloue rien : listes de candidats et verdicts déjà calculés.</summary>
    public sealed class SpawnPlacerScratch
    {
        // Les deux listes ont d'emblée la taille par défaut d'une liste de candidats : la seconde ne sert
        // que si un robot ne trouve aucun point caché, et grandirait sinon au milieu d'une partie.
        internal List<Vector3> HiddenFirst { get; } = new List<Vector3>(SpawnPlacer.DefaultMaxCandidates);

        internal List<Vector3> FarEnough { get; } = new List<Vector3>(SpawnPlacer.DefaultMaxCandidates);

        internal byte[] HiddenFirstVerdicts { get; private set; } = Array.Empty<byte>();

        internal byte[] FarEnoughVerdicts { get; private set; } = Array.Empty<byte>();

        /// <summary>Verdicts remis à zéro pour <paramref name="count"/> cases, sans réallouer si la place suffit.</summary>
        internal byte[] ClearedVerdicts(bool farEnough, int count)
        {
            byte[] verdicts = farEnough ? FarEnoughVerdicts : HiddenFirstVerdicts;
            if (verdicts.Length < count)
            {
                verdicts = new byte[count];
                if (farEnough)
                {
                    FarEnoughVerdicts = verdicts;
                }
                else
                {
                    HiddenFirstVerdicts = verdicts;
                }
            }
            else
            {
                Array.Clear(verdicts, 0, count);
            }

            return verdicts;
        }
    }

    /// <summary>
    /// Place les robots d'un groupe (section 4, « IA des robots », et annexe E, « Point d'apparition »).
    /// S'il manque des points valides, il place moins de robots plutôt que d'en placer un mal.
    /// </summary>
    /// <remarks>
    /// Règles vérifiées ici pour chaque point, envers CHAQUE caméra de joueur debout :
    /// <list type="bullet">
    /// <item>case praticable, à la distance horizontale minimale (3 m) au moins ;</item>
    /// <item>hors de vue, ou à strictement plus de 4 m. Un robot est hors de vue d'une caméra si ni son
    /// canon ni le sommet de son corps n'ont de ligne dégagée vers elle ;</item>
    /// <item>deux robots ne se chevauchent pas : écart d'au moins la somme de leurs rayons ;</item>
    /// <item>robot volant : le corps (bas, centre, sommet) est libre et la colonne entre le sol et
    /// lui est dégagée, échantillonnée tous les demi-côtés de case. La hauteur est tirée dans
    /// l'intervalle de vol (un <see cref="IRandom.NextFloat"/> par robot volant) ; si elle ne convient
    /// pas à un point, le bas de l'intervalle est essayé.</item>
    /// </list>
    /// Recherche : les points viennent de <see cref="IWorldGeometry.FindSpawnPoints"/> autour de la
    /// première caméra (l'hôte), jusqu'à la distance d'engagement maximale des robots, en deux listes
    /// bornées. La première demande les points hors de vue d'abord ; chaque robot, dans l'ordre du
    /// groupe, y prend le premier point caché valide. La seconde, demandée seulement si un robot n'a
    /// rien trouvé, part de la distance minimale d'un point visible : sans elle, en terrain dégagé,
    /// une liste bornée ne contiendrait que des points visibles de trop près. Elle est centrée sur le
    /// barycentre des caméras et élargie de leur écart à ce barycentre, pour que ses points soient loin
    /// de chaque joueur et pas seulement de l'hôte ; en solo, c'est l'anneau de la caméra seule.
    /// </remarks>
    public static class SpawnPlacer
    {
        /// <summary>Taille par défaut de chaque liste de candidats : borne technique du coût, pas un réglage de jeu.</summary>
        public const int DefaultMaxCandidates = 256;

        private const byte Unknown = 0;
        private const byte Invalid = 1;
        private const byte VisibleFarEnough = 2;
        private const byte Hidden = 3;

        /// <summary>Remplit <paramref name="placed"/> et <paramref name="unplaced"/> ; tout robot du groupe finit dans l'une des deux listes.</summary>
        /// <param name="config">Réglages.</param>
        /// <param name="robots">Groupe à placer.</param>
        /// <param name="cameraPositions">Caméras de tous les joueurs debout ; la première est celle de l'hôte.</param>
        /// <param name="geometry">Géométrie du monde réel.</param>
        /// <param name="random">Hasard de la rencontre.</param>
        /// <param name="placed">Reçoit les robots placés, à la suite de ceux qu'elle contient déjà : ce sont
        /// des robots déjà apparus, qu'aucun nouveau robot ne chevauche.</param>
        /// <param name="unplaced">Reçoit les robots sans point valide.</param>
        /// <param name="maxCandidates">Points demandés par liste à la géométrie.</param>
        /// <param name="scratch">Tampons à réutiliser ; <c>null</c> pour en allouer le temps de l'appel.</param>
        public static void Place(
            BalanceConfig config,
            IReadOnlyList<EncounterRobot> robots,
            IReadOnlyList<Vector3> cameraPositions,
            IWorldGeometry geometry,
            IRandom random,
            IList<RobotPlacement> placed,
            IList<EncounterRobot> unplaced,
            int maxCandidates = DefaultMaxCandidates,
            SpawnPlacerScratch? scratch = null)
        {
            _ = config ?? throw new ArgumentNullException(nameof(config));
            _ = robots ?? throw new ArgumentNullException(nameof(robots));
            _ = cameraPositions ?? throw new ArgumentNullException(nameof(cameraPositions));
            _ = geometry ?? throw new ArgumentNullException(nameof(geometry));
            _ = random ?? throw new ArgumentNullException(nameof(random));
            _ = placed ?? throw new ArgumentNullException(nameof(placed));
            _ = unplaced ?? throw new ArgumentNullException(nameof(unplaced));
            if (cameraPositions.Count == 0)
            {
                throw new ArgumentException("Il faut au moins une caméra de joueur.", nameof(cameraPositions));
            }

            var search = new Search(config, cameraPositions, geometry, placed, maxCandidates, scratch ?? new SpawnPlacerScratch());
            for (int r = 0; r < robots.Count; r++)
            {
                RobotConfig robot = config.Robots[robots[r].Type];
                FloatRange? flight = robot.Flies ? robot.FlightHeightMeters : null;
                float height = flight == null ? 0f : flight.Min + (random.NextFloat() * (flight.Max - flight.Min));
                if (search.TryPlace(robot, height, out Vector3 position))
                {
                    placed.Add(new RobotPlacement(robots[r].RobotId, robot.Type, position));
                }
                else
                {
                    unplaced.Add(robots[r]);
                }
            }
        }

        private static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X;
            float dz = a.Z - b.Z;
            return MathF.Sqrt((dx * dx) + (dz * dz));
        }

        /// <summary>État d'un appel à <see cref="Place"/> : listes de candidats et verdicts déjà calculés.</summary>
        private sealed class Search
        {
            private readonly BalanceConfig _config;
            private readonly IReadOnlyList<Vector3> _cameras;
            private readonly IWorldGeometry _geometry;
            private readonly IList<RobotPlacement> _placed;
            private readonly int _maxCandidates;
            private readonly int _typeCount;
            private readonly SpawnPlacerScratch _scratch;
            private readonly List<Vector3> _hiddenFirst;
            private readonly List<Vector3> _farEnough;
            private readonly byte[] _hiddenFirstVerdicts;
            private byte[]? _farEnoughVerdicts;

            public Search(
                BalanceConfig config, IReadOnlyList<Vector3> cameras, IWorldGeometry geometry, IList<RobotPlacement> placed, int maxCandidates, SpawnPlacerScratch scratch)
            {
                _scratch = scratch;
                _hiddenFirst = scratch.HiddenFirst;
                _farEnough = scratch.FarEnough;
                _hiddenFirst.Clear();
                _farEnough.Clear();
                _config = config;
                _cameras = cameras;
                _geometry = geometry;
                _placed = placed;
                _maxCandidates = maxCandidates;
                _typeCount = config.Robots.All.Count;
                Query(config.Spawn.SpawnMinDistanceMeters, preferOutOfSight: true, _hiddenFirst);
                _hiddenFirstVerdicts = scratch.ClearedVerdicts(farEnough: false, _hiddenFirst.Count * _typeCount);
            }

            public bool TryPlace(RobotConfig robot, float height, out Vector3 position)
            {
                // Première liste : un point caché de tous, sinon on retient le premier point visible d'assez loin.
                if (Scan(_hiddenFirst, _hiddenFirstVerdicts, robot, height, Hidden, out position, out Vector3 fallback, out bool hasFallback))
                {
                    return true;
                }

                if (hasFallback)
                {
                    position = fallback;
                    return true;
                }

                if (_farEnoughVerdicts == null)
                {
                    QueryAwayFromEveryone();
                    _farEnoughVerdicts = _scratch.ClearedVerdicts(farEnough: true, _farEnough.Count * _typeCount);
                }

                return Scan(_farEnough, _farEnoughVerdicts, robot, height, VisibleFarEnough, out position, out _, out _);
            }

            private void Query(float minDistance, bool preferOutOfSight, List<Vector3> results)
            {
                var query = new SpawnQuery(
                    _cameras[0],
                    minDistance,
                    _config.Robots.MaxEngageDistanceMeters,
                    _config.Spawn.SpawnObstacleClearanceMeters,
                    preferOutOfSight,
                    _maxCandidates);
                _geometry.FindSpawnPoints(in query, results);
            }

            /// <summary>
            /// Seconde liste : un anneau centré sur le barycentre des caméras, de rayon intérieur la distance
            /// minimale d'un point visible plus l'écart du barycentre à la caméra la plus éloignée. Chacun de ses
            /// points est donc à cette distance minimale au moins de CHAQUE caméra (inégalité triangulaire) : en
            /// escouade, une liste bornée autour de la seule caméra de l'hôte ne contenait que des points trop
            /// proches d'un coéquipier. Même largeur d'anneau qu'en solo, où l'anneau est celui de l'hôte.
            /// </summary>
            private void QueryAwayFromEveryone()
            {
                Vector3 center = Vector3.Zero;
                for (int i = 0; i < _cameras.Count; i++)
                {
                    center += _cameras[i];
                }

                center /= _cameras.Count;
                float spread = 0f;
                for (int i = 0; i < _cameras.Count; i++)
                {
                    spread = MathF.Max(spread, HorizontalDistance(center, _cameras[i]));
                }

                var query = new SpawnQuery(
                    center,
                    _config.Spawn.SpawnMinDistanceIfVisibleMeters + spread,
                    _config.Robots.MaxEngageDistanceMeters + spread,
                    _config.Spawn.SpawnObstacleClearanceMeters,
                    preferOutOfSight: false,
                    _maxCandidates);
                _geometry.FindSpawnPoints(in query, _farEnough);
            }

            /// <summary>Rend le premier point dont le verdict atteint <paramref name="wanted"/> ; à défaut,
            /// <paramref name="fallback"/> est le premier point valide rencontré.</summary>
            private bool Scan(
                List<Vector3> points, byte[] verdicts, RobotConfig robot, float height, byte wanted, out Vector3 position, out Vector3 fallback, out bool hasFallback)
            {
                fallback = default;
                hasFallback = false;
                for (int c = 0; c < points.Count; c++)
                {
                    if (Overlaps(robot, points[c]))
                    {
                        continue;
                    }

                    // Le verdict d'un robot au sol ne dépend que du point et du type : il est gardé.
                    // Celui d'un robot volant dépend de sa hauteur tirée : il est recalculé.
                    int slot = (c * _typeCount) + (int)robot.Type;
                    byte verdict = robot.Flies ? Unknown : verdicts[slot];
                    Vector3 candidate = points[c];
                    if (verdict == Unknown)
                    {
                        verdict = Judge(robot, points[c], height, out candidate);
                        verdicts[slot] = robot.Flies ? Unknown : verdict;
                    }

                    if (verdict >= wanted)
                    {
                        position = candidate;
                        return true;
                    }

                    if (verdict == VisibleFarEnough && !hasFallback)
                    {
                        fallback = candidate;
                        hasFallback = true;
                    }
                }

                position = default;
                return false;
            }

            private bool Overlaps(RobotConfig robot, Vector3 point)
            {
                for (int i = 0; i < _placed.Count; i++)
                {
                    float apart = robot.BodyRadiusMeters + _config.Robots[_placed[i].Type].BodyRadiusMeters;
                    if (HorizontalDistance(point, _placed[i].Position) < apart)
                    {
                        return true;
                    }
                }

                return false;
            }

            private byte Judge(RobotConfig robot, Vector3 point, float height, out Vector3 position)
            {
                position = point;
                SpawnConfig spawn = _config.Spawn;
                for (int i = 0; i < _cameras.Count; i++)
                {
                    if (HorizontalDistance(point, _cameras[i]) < spawn.SpawnMinDistanceMeters)
                    {
                        return Invalid;
                    }
                }

                if (!_geometry.IsWalkable(point))
                {
                    return Invalid;
                }

                if (robot.Flies)
                {
                    // Corps centré sur la position de vol (RobotBody) : hauteur tirée, sinon bas de l'intervalle.
                    float half = robot.BodyHeightMeters / 2f;
                    float low = robot.FlightHeightMeters!.Min;
                    if (!IsFlightClear(point, height, half))
                    {
                        if (!IsFlightClear(point, low, half))
                        {
                            return Invalid;
                        }

                        height = low;
                    }

                    position = point + new Vector3(0f, height, 0f);
                }

                // Mêmes points que le robot une fois apparu : son canon et le sommet de son corps.
                Vector3 muzzle = RobotBody.MuzzleOf(robot, position);
                Vector3 top = RobotBody.TopOf(robot, position);

                byte verdict = Hidden;
                for (int i = 0; i < _cameras.Count; i++)
                {
                    if (!_geometry.IsLineClear(muzzle, _cameras[i]) && !_geometry.IsLineClear(top, _cameras[i]))
                    {
                        continue;
                    }

                    if (HorizontalDistance(point, _cameras[i]) <= spawn.SpawnMinDistanceIfVisibleMeters)
                    {
                        return Invalid;
                    }

                    verdict = VisibleFarEnough;
                }

                return verdict;
            }

            private bool IsFlightClear(Vector3 point, float height, float halfBody)
            {
                float bottom = height - halfBody;
                float top = height + halfBody;
                if (_geometry.IsOccupied(point + new Vector3(0f, bottom, 0f))
                    || _geometry.IsOccupied(point + new Vector3(0f, height, 0f))
                    || _geometry.IsOccupied(point + new Vector3(0f, top, 0f)))
                {
                    return false;
                }

                // Colonne du sol au sommet du corps. Le premier échantillon est un côté de case
                // au-dessus du sol : le sol lui-même est une surface pleine dans la grille réelle.
                float step = _geometry.NavCellSize / 2f;
                for (float y = _geometry.NavCellSize; y < top; y += step)
                {
                    if (_geometry.IsOccupied(point + new Vector3(0f, y, 0f)))
                    {
                        return false;
                    }
                }

                return true;
            }
        }
    }
}

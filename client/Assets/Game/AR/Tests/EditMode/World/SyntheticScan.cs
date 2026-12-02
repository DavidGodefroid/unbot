using System;
using System.Collections.Generic;
using System.Numerics;
using Game.AR.Occupancy;
using Game.AR.World;
using Game.Core.Contracts;
using Game.Core.Testing;

namespace Game.AR.Tests
{
    /// <summary>
    /// Une pièce de test et son « scan » : la pièce est un <see cref="FakeWorldGeometry"/>,
    /// dans le repère du jeu ; le scan remplit une grille d'occupation, dans le repère de la
    /// session, avec des images de profondeur 80 × 60 rendues depuis la pièce à plusieurs poses.
    /// La session a son sol à <see cref="FloorHeight"/> : ses hauteurs sont celles du jeu plus
    /// cette valeur.
    /// </summary>
    internal sealed class SyntheticScan
    {
        public const int Columns = 80;
        public const int Rows = 60;

        /// <summary>Focale en pixels : champ de 67° × 53°, proche de celui d'un téléphone.</summary>
        public const float Focal = 60f;

        /// <summary>Décalage en X et Z qui sort les faces des boîtes des limites de voxel.</summary>
        public static readonly Vector3 OffLattice = new Vector3(0.03f, 0f, 0.07f);

        static readonly float[] Pitches = { -0.15f, 0.35f, 0.9f };

        /// <summary>Second motif de scan (pas de 1,1 m, 10 caps, 4 inclinaisons) : les
        /// régressions ne doivent pas dépendre du trajet de scan.</summary>
        public static readonly float[] OtherPitches = { -0.3f, 0.1f, 0.5f, 0.9f };

        /// <summary>Mesure du repli des niveaux A et B (docs/device-tests/M3.md) : avec
        /// <c>UNBOT_DEPTH_FRAME_STEP=2</c> dans l'environnement de <c>dotnet test</c>, chaque scan
        /// saute une image sur deux, par la même porte que <c>DepthFrameSource</c>. Sans la
        /// variable (cas de <c>tools/check.sh</c>, qui ne la transmet pas) : toutes les images.</summary>
        static readonly int DepthFrameStep =
            int.TryParse(Environment.GetEnvironmentVariable("UNBOT_DEPTH_FRAME_STEP"), out int step) && step > 1 ? step : 1;

        readonly DepthFrameGate _turns = new DepthFrameGate(DepthFrameStep);
        int _offered;
        readonly float[] _depth = new float[Columns * Rows];
        uint _noiseState = 20261201u;

        SyntheticScan(
            float minX, float minZ, float maxX, float maxZ, Vector3 offset, float floorHeight, bool shiftFloor, OccupancySettings settings = null)
        {
            Vector3 floorOffset = shiftFloor ? offset : Vector3.Zero;
            MinX = minX + floorOffset.X;
            MinZ = minZ + floorOffset.Z;
            MaxX = maxX + floorOffset.X;
            MaxZ = maxZ + floorOffset.Z;
            Offset = offset;
            FloorHeight = floorHeight;
            Fake = new FakeWorldGeometry(MinX, MinZ, MaxX, MaxZ);
            Grid = new OccupancyGrid(settings);
        }

        public FakeWorldGeometry Fake { get; }

        public OccupancyGrid Grid { get; }

        public float MinX { get; }

        public float MinZ { get; }

        public float MaxX { get; }

        public float MaxZ { get; }

        public Vector3 Offset { get; }

        /// <summary>Amplitude d'un bruit uniforme ajouté à chaque profondeur, en mètres : 0 par
        /// défaut. Tiré d'un générateur congruentiel local, le même sous .NET et sous Unity.</summary>
        public float Noise { get; set; }

        /// <summary>Écart type d'un bruit gaussien ajouté à chaque profondeur, en mètres : 0 par
        /// défaut. Tiré par Box-Muller du même générateur ; s'ajoute à <see cref="Noise"/>.</summary>
        public float GaussianNoise { get; set; }

        /// <summary>Graine du générateur de bruit, à fixer avant la première image.</summary>
        public uint NoiseSeed
        {
            get => _noiseState;
            set => _noiseState = value;
        }

        /// <summary>Arrêts de scan ajoutés à la grille régulière de <see cref="ScanEverywhere"/>,
        /// repère du jeu.</summary>
        public List<Vector3> ExtraStops { get; } = new List<Vector3>();

        /// <summary>Hauteur du sol dans le repère de la session.</summary>
        public float FloorHeight { get; }

        /// <summary>Nombre d'images intégrées.</summary>
        public int Images { get; private set; }

        /// <summary>Position de la caméra du joueur, repère du jeu.</summary>
        public Vector3 Player => Fake.PlayerPosition;

        public Vector3 PlayerInSession => ToSession(Player);

        /// <summary>Le sol de la pièce, tel que la détection de plans le rendrait.</summary>
        public HorizontalPlane FloorPlane => HorizontalPlane.FromBounds(FloorHeight, MinX, MinZ, MaxX, MaxZ);

        // Les trois pièces de FakeWorldGeometry (LivingRoom, Street, Corridor), reconstruites
        // boîte par boîte pour pouvoir les décaler. Un test vérifie qu'elles sont identiques.
        public static SyntheticScan LivingRoom(Vector3 offset = default, float floorHeight = 0f)
        {
            var room = new SyntheticScan(-2.4f, -2.6f, 2.4f, 2.6f, offset, floorHeight, true);
            room.Fake.AddWalls(2.5f);
            room.AddBox(new Vector3(-1f, 0f, 1.6f), new Vector3(1f, 0.8f, 2.6f));
            room.AddBox(new Vector3(-0.6f, 0f, -0.4f), new Vector3(0.6f, 0.75f, 0.4f));
            room.AddBox(new Vector3(-2.4f, 0f, 0.8f), new Vector3(-1.2f, 2f, 1.2f));
            room.Fake.PlayerPosition = new Vector3(0f, 1.6f, -2f) + offset;

            // Le coin entre la bibliothèque, le canapé et le mur du fond : aucun arrêt de la
            // grille de scan n'y tombe, et lui seul voit le dos de la bibliothèque et le flanc
            // gauche du canapé.
            room.ExtraStops.Add(new Vector3(-1.8f, 1.5f, 1.9f) + offset);
            return room;
        }

        public static SyntheticScan Street(Vector3 offset = default, float floorHeight = 0f)
        {
            // La rue fait 24 m, plus que le rayon de 15 m gardé autour de la caméra : scannée
            // d'un bout à l'autre avec le réglage par défaut, elle perdrait à chaque aller-retour
            // les faces qui ne se voient que d'un bout (l'arrière d'une voiture). Le scan de
            // test garde tout ; la suppression au-delà du rayon a ses propres tests.
            var street = new SyntheticScan(-4f, -12f, 4f, 12f, offset, floorHeight, false, new OccupancySettings { KeepRadius = 30f });
            street.AddBox(new Vector3(-3.8f, 0f, -9f), new Vector3(-2f, 1.5f, -4.6f));
            street.AddBox(new Vector3(-3.8f, 0f, 2f), new Vector3(-2f, 1.5f, 6.4f));
            street.AddBox(new Vector3(2f, 0f, -3f), new Vector3(3.8f, 1.5f, 1.4f));
            street.Fake.PlayerPosition = new Vector3(0f, 1.6f, 0f) + offset;
            return street;
        }

        /// <summary>Sol nu, sans mur ni décalage, à <paramref name="floorHeight"/> dans le repère
        /// de la session.</summary>
        public static SyntheticScan Floor(float minX, float minZ, float maxX, float maxZ, float floorHeight, OccupancySettings settings = null)
        {
            return new SyntheticScan(minX, minZ, maxX, maxZ, Vector3.Zero, floorHeight, false, settings);
        }

        public static SyntheticScan Corridor(Vector3 offset = default, float floorHeight = 0f, OccupancySettings settings = null)
        {
            var corridor = new SyntheticScan(-0.6f, -4f, 0.6f, 4f, offset, floorHeight, true, settings);
            corridor.Fake.AddWalls(2.5f);
            corridor.Fake.PlayerPosition = new Vector3(0f, 1.6f, -3.5f) + offset;
            return corridor;
        }

        /// <summary>Ajoute une boîte, décalée comme la pièce. Renvoie son identifiant.</summary>
        public int AddBox(Vector3 min, Vector3 max)
        {
            return Fake.AddBox(min + Offset, max + Offset);
        }

        public Vector3 ToSession(Vector3 game)
        {
            return new Vector3(game.X, game.Y + FloorHeight, game.Z);
        }

        /// <summary>Intègre l'image de profondeur vue depuis cette pose du repère du jeu.
        /// <paramref name="pitch"/> positif regarde vers le bas. Ne publie pas.</summary>
        public void Capture(Vector3 position, float yaw, float pitch)
        {
            if (!_turns.TakeTurn(_offered++))
            {
                return;
            }

            Quaternion rotation = Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0f);
            for (int v = 0; v < Rows; v++)
            {
                for (int u = 0; u < Columns; u++)
                {
                    var ray = new Vector3((u + 0.5f - (Columns / 2f)) / Focal, -(v + 0.5f - (Rows / 2f)) / Focal, 1f);
                    float scale = ray.Length();
                    bool hit = Fake.Raycast(position, Vector3.Transform(ray / scale, rotation), 12f, out GeometryHit found);
                    _depth[(v * Columns) + u] = hit ? (found.Distance / scale) + NextNoise() : 0f;
                }
            }

            var pose = new Pose(ToSession(position), rotation);
            Grid.Integrate(new DepthFrame(_depth, null, Columns, Rows, Focal, Focal, Columns / 2f, Rows / 2f, pose));
            Images++;
        }

        float NextNoise()
        {
            float noise = 0f;
            if (Noise != 0f)
            {
                noise = Noise * ((NextBits() / 8388608f) - 1f);
            }

            if (GaussianNoise != 0f)
            {
                float u1 = (NextBits() + 1f) / 16777217f;
                float u2 = NextBits() / 16777216f;
                noise += GaussianNoise * MathF.Sqrt(-2f * MathF.Log(u1)) * MathF.Cos(2f * MathF.PI * u2);
            }

            return noise;
        }

        uint NextBits()
        {
            _noiseState = unchecked((_noiseState * 1664525u) + 1013904223u);
            return _noiseState >> 8;
        }

        /// <summary>Tour complet sur place, à trois inclinaisons (un peu vers le haut, vers le
        /// bas, vers le sol) ou à celles de <paramref name="pitches"/>, puis publication.</summary>
        public void Sweep(Vector3 position, int headings = 8, float[] pitches = null)
        {
            foreach (float pitch in pitches ?? Pitches)
            {
                for (int n = 0; n < headings; n++)
                {
                    Capture(position, n * 2f * MathF.PI / headings, pitch);
                }
            }

            Grid.Publish();
        }

        /// <summary>Scan complet : un tour à hauteur d'yeux tous les <paramref name="step"/>
        /// mètres sur les cases praticables, puis un tour bras levé (2 m), qui voit le dessus
        /// des obstacles plus bas. Renvoie les positions visitées, repère du jeu.</summary>
        public List<Vector3> ScanEverywhere(float step = 1.6f, bool raised = true, int headings = 8, float[] pitches = null)
        {
            var stops = new List<Vector3>();
            for (float z = MinZ + 0.5f; z < MaxZ; z += step)
            {
                for (float x = MinX + 0.5f; x < MaxX; x += step)
                {
                    if (Fake.IsWalkable(new Vector3(x, 0f, z)))
                    {
                        stops.Add(new Vector3(x, 1.5f, z));
                    }
                }
            }

            stops.AddRange(ExtraStops);

            // Le scan finit près du joueur : la grille ne garde que 15 m autour de la caméra.
            Vector3 player = Player;
            stops.Sort((a, b) => Vector3.DistanceSquared(b, player).CompareTo(Vector3.DistanceSquared(a, player)));
            foreach (Vector3 stop in stops)
            {
                Sweep(stop, headings, pitches);
                if (raised)
                {
                    Sweep(new Vector3(stop.X, 2f, stop.Z), headings, pitches);
                }
            }

            return stops;
        }

        /// <summary>Géométrie AR construite sur ce scan, avec le sol de la pièce pour seul plan
        /// et le joueur à sa place.</summary>
        public ArWorldGeometry BuildWorld(WorldSettings settings = null, bool withPlane = true)
        {
            var world = new ArWorldGeometry(Grid.Snapshot, settings);
            world.SetPlayer(PlayerInSession);
            world.Rebuild(withPlane ? new[] { FloorPlane } : Array.Empty<HorizontalPlane>());
            return world;
        }
    }
}

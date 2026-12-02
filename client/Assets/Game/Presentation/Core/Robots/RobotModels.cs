using System;
using System.Numerics;
using Game.Core.Balance;
using Game.Core.Contracts;

namespace Game.Presentation
{
    /// <summary>
    /// Les quatre robots en volumes simples (annexe C, <c>docs/art-direction.md</c>) : métal sombre,
    /// yeux et point faible orange lumineux, silhouettes distinctes, JAMAIS de forme humaine
    /// (section 7). Toutes les cotes découlent de <c>balance/robots.json</c> : rayon et hauteur du
    /// corps, hauteur et rayon du point faible, hauteur du canon. Le point faible est une gemme
    /// lumineuse centrée exactement sur la sphère touchable de <c>Game.Core</c>, rien ne la masque
    /// de tout le tour (<c>WeakPointVisibilityTests</c>).
    /// <list type="bullet">
    /// <item>Éclaireur : drone plat à quatre rotors, gemme posée au-dessus de l'anneau, barre de capteur devant.</item>
    /// <item>Soldat : marcheur à quatre pattes d'insecte (genou plus haut que la hanche), mât central,
    /// cage à quatre montants du point faible au sommet, fusil sous la cage.</item>
    /// <item>Brute : engin à chenille unique et large, caisson bas, baie du point faible ouverte entre
    /// quatre montants sous le toit, fusil à deux canons, cheminées.</item>
    /// <item>Tireur d'élite : trépied haut et grêle à genoux, canon très long, tête de capteurs large
    /// (boîtiers, parabole, lunette, antenne) derrière le point faible.</item>
    /// </list>
    /// </summary>
    public static class RobotModels
    {
        private const float Pi = MathF.PI;
        private static readonly Quaternion AlongZ = Quaternion.CreateFromAxisAngle(Vector3.UnitX, Pi / 2f);
        private static readonly Quaternion AlongX = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, Pi / 2f);

        public static RobotModel Build(RobotConfig config)
        {
            _ = config ?? throw new ArgumentNullException(nameof(config));
            var model = new RobotModel(config);
            switch (config.Type)
            {
                case RobotType.Scout:
                    Scout(model, config);
                    break;
                case RobotType.Soldier:
                    Soldier(model, config);
                    break;
                case RobotType.Brute:
                    Brute(model, config);
                    break;
                default:
                    Marksman(model, config);
                    break;
            }

            return model;
        }

        /// <summary>Une cote qui reste valable si les réglages rapprochent deux hauteurs.</summary>
        private static float Positive(float length) => MathF.Max(length, 0.01f);

        private static Vector3 Up(float y) => new Vector3(0f, y, 0f);

        private static Vector3 Radial(float angle, float distance, float y) => new Vector3(MathF.Sin(angle) * distance, y, MathF.Cos(angle) * distance);

        private static void Scout(RobotModel m, RobotConfig c)
        {
            float r = c.BodyRadiusMeters, h = c.BodyHeightMeters, mid = h / 2f, wr = c.WeakPointRadiusMeters;
            // Anneau octogonal SOUS la gemme : vue de côté, rien ne passe devant elle.
            float bar = 0.15f * h, ring = MathF.Max(0.5f * r, wr + 0.05f), front = ring * MathF.Cos(Pi / 8f);
            float deck = MathF.Max(bar / 2f, c.WeakPointHeightMeters - wr - (bar / 2f) - 0.01f);
            int hull = m.Segment(SegmentKind.Root, -1, Up(mid));
            m.HipHeight = mid;
            for (int i = 0; i < 8; i++)
            {
                m.Strut(PartRole.Chassis, Radial((i + 0.5f) * Pi / 4f, ring, deck), Radial((i + 1.5f) * Pi / 4f, ring, deck), bar, Surface.Plate);
            }

            // La gemme flotte au-dessus du centre ouvert de l'anneau : rien ne la porte, rien ne la cache.
            m.Gem(PartRole.WeakPoint, m.WeakPoint, wr, Surface.Weak);
            m.Box(PartRole.Eye, new Vector3(0f, deck, front + (bar / 2f)), new Vector3(0.6f * ring, 0.5f * bar, 0.03f), Surface.Glow);
            float rotor = h - 0.006f;
            for (int k = 0; k < 4; k++)
            {
                float angle = (Pi / 4f) + (k * Pi / 2f);
                // Bras qui montent de l'anneau au moyeu du rotor : rien de haut près de la gemme.
                m.Strut(PartRole.Chassis, Radial(angle, ring, deck), Radial(angle, 0.85f * r, rotor - 0.03f), 0.08f * r, Surface.Metal);
                m.Strut(PartRole.Chassis, Radial(angle, 0.85f * r, 0f), Radial(angle, 0.85f * r, deck), 0.04f, Surface.Metal);
            }

            // Canon sous l'axe de la gemme, porté par une console depuis l'avant de l'anneau.
            m.Segment(SegmentKind.Gun, hull, new Vector3(0f, c.MuzzleHeightMeters, front));
            m.Box(PartRole.Weapon, new Vector3(0f, (deck + c.MuzzleHeightMeters) / 2f, front + (0.05f * r)), new Vector3(0.05f * r, Positive(c.MuzzleHeightMeters - deck), 0.05f * r), Surface.Metal);
            m.Box(PartRole.Weapon, new Vector3(0f, c.MuzzleHeightMeters, front + (0.2f * r)), new Vector3(0.07f * r, 0.07f * r, 0.4f * r), Surface.Plate);
            m.MuzzleTip = new Vector3(0f, c.MuzzleHeightMeters, front + (0.4f * r));
            for (int k = 0; k < 4; k++)
            {
                Vector3 pivot = Radial((Pi / 4f) + (k * Pi / 2f), 0.85f * r, rotor);
                m.Segment(SegmentKind.Rotor, hull, pivot, k);
                m.Prism(PartRole.Rotor, pivot, 0.3f * r, 0.3f * r, 0.012f, RobotAnimator.RotorSides, Surface.Metal);
                m.Prism(PartRole.Rotor, pivot - Up(0.02f), 0.06f * r, 0.06f * r, 0.04f, 6, Surface.Plate);
            }
        }

        /// <summary>Cage du point faible : plancher, toit et quatre montants d'angle ; ouverte sur les
        /// quatre faces, la gemme se voit de tout le tour.</summary>
        private static float Cage(RobotModel m, RobotConfig c, float bottom, float margin)
        {
            float wr = c.WeakPointRadiusMeters, gap = wr + 0.02f, plate = 0.025f, depth = (2f * wr) + 0.12f;
            float top = MathF.Max(c.BodyHeightMeters, c.WeakPointHeightMeters + wr + margin);
            for (int corner = 0; corner < 4; corner++)
            {
                float x = (corner % 2 == 0 ? -1f : 1f) * (gap + (plate / 2f)), z = (corner < 2 ? -1f : 1f) * ((depth - plate) / 2f);
                m.Box(PartRole.Housing, new Vector3(x, (bottom + top) / 2f, z), new Vector3(plate, Positive(top - bottom), plate), Surface.Metal);
            }

            m.Box(PartRole.Housing, Up(top - (plate / 2f)), new Vector3(2f * (gap + plate), plate, depth), Surface.Plate);
            m.Box(PartRole.Housing, Up(bottom + (plate / 2f)), new Vector3(2f * (gap + plate), plate, depth), Surface.Plate);
            m.Gem(PartRole.WeakPoint, m.WeakPoint, wr, Surface.Weak);
            return top;
        }

        /// <summary>Patte en deux segments : la cuisse (<see cref="SegmentKind.Leg"/>, de la hanche au
        /// genou) et le tibia (<see cref="SegmentKind.Shin"/>, du genou au patin posé au sol), pour que
        /// la patte plie au genou sans que le corps bouge.</summary>
        private static void Leg(RobotModel m, int root, int k, float angle, float hip, float hipOut, float knee, float kneeOut, float footOut, float thickness)
        {
            float pad = 0.05f;
            Vector3 hipPoint = Radial(angle, hipOut, hip);
            Vector3 kneePoint = Radial(angle, kneeOut, knee);
            Vector3 foot = Radial(angle, footOut, pad + (thickness / 2f));
            int thigh = m.Segment(SegmentKind.Leg, root, hipPoint, k);
            m.Strut(PartRole.Leg, hipPoint, kneePoint, thickness, Surface.Metal);
            m.Segment(SegmentKind.Shin, thigh, kneePoint, k);
            m.Strut(PartRole.Leg, kneePoint, foot, thickness, Surface.Plate);
            m.Prism(PartRole.Leg, Radial(angle, footOut, pad / 2f), 2f * thickness, 1.5f * thickness, pad, 6, Surface.Metal);
        }

        private static void Soldier(RobotModel m, RobotConfig c)
        {
            float r = c.BodyRadiusMeters, h = c.BodyHeightMeters, mz = c.MuzzleHeightMeters;
            float hip = 0.4f * h, cageBottom = c.WeakPointHeightMeters - c.WeakPointRadiusMeters - 0.03f;
            int root = m.Segment(SegmentKind.Root, -1, Up(hip));
            m.HipHeight = hip;
            m.Prism(PartRole.Chassis, Up(hip), 0.62f * r, 0.5f * r, 0.1f * h, 8, Surface.Plate);
            m.Prism(PartRole.Mast, Up((hip + cageBottom) / 2f), 0.12f * r, 0.1f * r, Positive(cageBottom - hip), 6, Surface.Metal);
            float top = Cage(m, c, cageBottom, 0.03f);
            float depth = (2f * c.WeakPointRadiusMeters) + 0.12f;
            m.Box(PartRole.Eye, new Vector3(0f, top - 0.0375f, (depth / 2f) + 0.01f), new Vector3(1.4f * c.WeakPointRadiusMeters, 0.025f, 0.02f), Surface.Glow);
            for (int k = 0; k < 4; k++)
            {
                Leg(m, root, k, (Pi / 4f) + (k * Pi / 2f), hip, 0.45f * r, hip + (0.12f * h), 0.95f * r, 1.2f * r, 0.14f * r);
            }

            m.Segment(SegmentKind.Gun, root, Up(mz));
            m.Box(PartRole.Weapon, new Vector3(0f, mz, 0.05f), new Vector3(0.12f, 0.1f, 0.32f), Surface.Plate);
            m.Box(PartRole.Weapon, new Vector3(0f, mz - 0.08f, 0.08f), new Vector3(0.05f, 0.08f, 0.06f), Surface.Metal);
            m.Box(PartRole.Weapon, new Vector3(0f, mz, 0.21f + (0.4f * r)), new Vector3(0.035f, 0.035f, 0.8f * r), Surface.Metal);
            m.MuzzleTip = new Vector3(0f, mz, 0.21f + (0.8f * r));
        }

        private static void Brute(RobotModel m, RobotConfig c)
        {
            float r = c.BodyRadiusMeters, h = c.BodyHeightMeters, mz = c.MuzzleHeightMeters, wr = c.WeakPointRadiusMeters;
            float tread = 0.22f * h, bottom = tread + (0.08f * h);
            float roof = MathF.Max(c.WeakPointHeightMeters + wr + (0.1f * h), 0.82f * h), roofThickness = 0.06f * h;
            int root = m.Segment(SegmentKind.Root, -1, Up(0.3f * h));
            m.HipHeight = 0.3f * h;
            m.Box(PartRole.Track, Up(tread / 2f), new Vector3(1.5f * r, tread, 1.6f * r), Surface.Metal);
            for (int side = -1; side <= 1; side += 2)
            {
                m.Prism(PartRole.Track, new Vector3(0f, tread / 2f, side * 0.8f * r), tread / 2f, tread / 2f, 1.55f * r, 8, Surface.Plate, AlongX);
            }

            m.Box(PartRole.Chassis, Up(tread + (0.04f * h)), new Vector3(1.9f * r, 0.08f * h, 1.8f * r), Surface.Plate);
            int upper = m.Segment(SegmentKind.Turret, root, Up(bottom));
            // Caisson bas plein sous le canon ; au-dessus, la baie du point faible n'a que quatre
            // montants d'angle sous le toit : on la voit de tout le tour.
            float deck = mz - 0.06f;
            for (int side = -1; side <= 1; side += 2)
            {
                m.Box(PartRole.Housing, new Vector3(side * 0.575f * r, (bottom + deck) / 2f, 0f), new Vector3(0.45f * r, Positive(deck - bottom), 1.3f * r), Surface.Metal);
                for (int end = -1; end <= 1; end += 2)
                {
                    m.Box(PartRole.Housing, new Vector3(side * 0.7f * r, (deck + roof) / 2f, end * 0.25f * r), new Vector3(0.08f * r, Positive(roof - deck), 0.08f * r), Surface.Metal);
                }

                float stack = h - roof - roofThickness;
                if (stack > 0.02f)
                {
                    m.Prism(PartRole.Exhaust, new Vector3(side * 0.33f * r, h - (stack / 2f), -0.5f * r), 0.09f * r, 0.07f * r, stack, 6, Surface.Metal);
                }
            }

            m.Box(PartRole.Housing, Up((bottom + deck) / 2f), new Vector3(0.7f * r, Positive(deck - bottom), 1.3f * r), Surface.Plate);
            m.Box(PartRole.Housing, new Vector3(0f, roof + (roofThickness / 2f), -0.05f * r), new Vector3(1.8f * r, roofThickness, 1.5f * r), Surface.Plate);
            for (int i = -1; i <= 1; i++)
            {
                m.Box(PartRole.Eye, new Vector3(i * 0.35f * r, roof + (roofThickness / 2f), (0.7f * r) + 0.01f), new Vector3(0.2f * r, roofThickness / 2f, 0.03f), Surface.Glow);
            }

            m.Gem(PartRole.WeakPoint, m.WeakPoint, wr, Surface.Weak);
            m.Segment(SegmentKind.Gun, upper, Up(mz));
            m.Box(PartRole.Weapon, new Vector3(0f, mz, 0.1f * r), new Vector3(0.4f * r, 0.08f, 0.5f * r), Surface.Plate);
            for (int side = -1; side <= 1; side += 2)
            {
                m.Prism(PartRole.Weapon, new Vector3(side * 0.07f, mz, 0.8f * r), 0.035f, 0.035f, 0.9f * r, 8, Surface.Metal, AlongZ);
            }

            m.MuzzleTip = new Vector3(0f, mz, 1.25f * r);
        }

        /// <summary>Tête de capteurs du Tireur d'élite, nettement plus large qu'une tête humaine
        /// (0,52 m) et sans rien d'un visage : plateau sous la gemme, deux boîtiers suspendus sous ses
        /// bouts, une parabole couchée d'un côté, une lunette et une antenne de l'autre. Les hauteurs
        /// restent celles de <c>balance/robots.json</c>.</summary>
        private static void Head(RobotModel m, RobotConfig c, float deck)
        {
            float wr = c.WeakPointRadiusMeters, half = 0.26f, box = 0.1f, back = -wr - 0.01f, high = c.WeakPointHeightMeters + wr;
            float top = MathF.Max(0.97f * c.BodyHeightMeters, high + 0.06f);
            m.Box(PartRole.Housing, new Vector3(0f, deck, (back - 0.2f + wr + 0.03f) / 2f), new Vector3(2f * half, 0.02f, wr + 0.23f - back), Surface.Plate);
            // Boîtiers SOUS le plateau, aux deux bouts : rien au-dessus du plateau ne cache la gemme.
            for (int side = -1; side <= 1; side += 2)
            {
                m.Box(PartRole.Housing, new Vector3(side * (half - (box / 2f)), deck - 0.07f, -0.08f), new Vector3(box, 0.12f, 0.3f), Surface.Metal);
            }

            m.Prism(PartRole.Housing, new Vector3(-(half - 0.07f), deck + 0.02f, back - 0.1f), 0.07f, 0.05f, 0.02f, 8, Surface.Metal);
            m.Prism(PartRole.Housing, new Vector3(half - (box / 2f), deck + 0.04f, back + 0.05f), 0.025f, 0.025f, 0.3f, 6, Surface.Plate, AlongZ);
            m.Strut(PartRole.Housing, new Vector3(half - 0.02f, deck, back - 0.18f), new Vector3(half - 0.02f, top, back - 0.18f), 0.012f, Surface.Metal);
            m.Box(PartRole.Eye, new Vector3(-(half - (box / 2f)), deck - 0.07f, 0.08f), new Vector3(0.06f, 0.04f, 0.02f), Surface.Glow);
            m.Gem(PartRole.WeakPoint, m.WeakPoint, wr, Surface.Weak);
        }

        private static void Marksman(RobotModel m, RobotConfig c)
        {
            float r = c.BodyRadiusMeters, h = c.BodyHeightMeters, mz = c.MuzzleHeightMeters;
            float hub = 0.5f * h, barrel = 0.65f * h;
            int root = m.Segment(SegmentKind.Root, -1, Up(hub));
            m.HipHeight = hub;
            m.Prism(PartRole.Chassis, Up(hub), 0.4f * r, 0.3f * r, 0.07f * h, 6, Surface.Plate);
            m.Prism(PartRole.Mast, Up((hub + mz) / 2f), 0.1f * r, 0.08f * r, Positive(mz - hub), 4, Surface.Metal);
            Head(m, c, mz + 0.05f);
            for (int k = 0; k < 3; k++)
            {
                // Genou plié vers l'extérieur aux deux tiers de la descente : la patte d'araignée peut se replier.
                Leg(m, root, k, Pi + (k * 2f * Pi / 3f), hub, 0.35f * r, 0.55f * hub, 1.2f * r, 1.3f * r, 0.1f * r);
            }

            m.Segment(SegmentKind.Gun, root, Up(mz));
            m.Box(PartRole.Weapon, Up(mz), new Vector3(0.08f, 0.08f, 0.4f), Surface.Plate);
            m.Box(PartRole.Weapon, new Vector3(0f, mz - 0.03f, -0.3f), new Vector3(0.05f, 0.1f, 0.2f), Surface.Metal);
            m.Prism(PartRole.Weapon, new Vector3(0f, mz, 0.2f + (barrel / 2f)), 0.02f, 0.02f, barrel, 6, Surface.Metal, AlongZ);
            m.Box(PartRole.Weapon, new Vector3(0f, mz, 0.2f + barrel), new Vector3(0.05f, 0.05f, 0.08f), Surface.Plate);
            m.MuzzleTip = new Vector3(0f, mz, 0.24f + barrel);
        }
    }
}

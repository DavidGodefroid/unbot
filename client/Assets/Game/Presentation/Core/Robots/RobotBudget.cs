namespace Game.Presentation
{
    /// <summary>
    /// Budget de triangles (section 4, « Budget de performance » : 12 robots au plus à l'écran,
    /// 60 000 triangles visibles en tout). Ce sont des limites de rendu, pas de l'équilibrage :
    /// le nombre de robots à l'écran, lui, vient de <c>balance/safety.json</c>.
    /// </summary>
    public static class RobotBudget
    {
        /// <summary>Triangles visibles en tout, robots, effets et décor compris (section 4).</summary>
        public const int SceneTriangles = 60000;

        /// <summary>Plafond d'un modèle de robot, tous segments compris.</summary>
        public const int MaxRobotTriangles = 600;

        /// <summary>Plafond des effets d'un robot à un instant : laser, éclair de bouche, éclats, impact.</summary>
        public const int MaxEffectTriangles = 400;

        /// <summary>Part gardée pour tout le reste : arme du joueur en bas de l'écran, objets au sol,
        /// marqueurs. La moitié du budget.</summary>
        public const int DecorReserveTriangles = SceneTriangles / 2;
    }
}

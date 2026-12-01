namespace Game.Core.Robots
{
    /// <summary>Bornes techniques de <see cref="RobotSystem"/> : cadences de calcul, pas des
    /// règles de jeu. Les règles de jeu viennent toutes de <c>balance/robots.json</c>.</summary>
    public sealed class RobotSystemOptions
    {
        /// <summary>Délai minimal, par robot, entre deux A* vers une destination qui a bougé
        /// ou qui était inaccessible.</summary>
        public float ReplanIntervalSeconds { get; set; } = 0.5f;

        /// <summary>Nombre maximal de A* par pas, tous robots confondus.</summary>
        public int MaxPathSearchesPerTick { get; set; } = 2;

        public int PathMaxExploredNodes { get; set; } = 10000;

        public float PathMaxRadiusMeters { get; set; } = 30f;

        /// <summary>Délai, par robot, entre deux recherches de couverture et entre deux
        /// réévaluations de la cible.</summary>
        public float DecisionIntervalSeconds { get; set; } = 0.5f;

        /// <summary>Points de couverture demandés à la géométrie par recherche.</summary>
        public int CoverCandidates { get; set; } = 64;

        /// <summary>Essais pour trouver un nouveau poste.</summary>
        public int RepositionSamples { get; set; } = 8;
    }
}

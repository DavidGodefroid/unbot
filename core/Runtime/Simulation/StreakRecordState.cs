namespace Game.Core.Simulation
{
    /// <summary>Record de la dernière série terminée par une mort, tel que le serveur l'a jugé
    /// (<c>GameSimulation.LastStreakRecord</c>).</summary>
    public enum StreakRecordState
    {
        /// <summary>Pas de record, ou record prédit que le serveur n'a pas validé.</summary>
        None = 0,

        /// <summary>Record prédit, dont une réponse du serveur est encore attendue : « à confirmer ».</summary>
        Pending = 1,

        /// <summary>Record fait de scores que le serveur a acceptés.</summary>
        Confirmed = 2,
    }
}

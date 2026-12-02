using Game.Core.Contracts;

namespace Game.Net.Match
{
    /// <summary>
    /// Robots et coéquipiers distants d'un match d'escouade, nourris par les messages reçus :
    /// l'intégration passe ici chaque message de <c>MatchTransport.TryReceive</c>, puis lit
    /// <see cref="Robots"/> et <see cref="Teammates"/> à chaque image. Une migration d'hôte
    /// remet l'horloge des robots à zéro (<see cref="RobotInterpolator.HostChanged"/>). Un seul thread.
    /// </summary>
    public sealed class RemoteEntities
    {
        public RobotInterpolator Robots { get; } = new RobotInterpolator();

        public TeammateInterpolator Teammates { get; } = new TeammateInterpolator();

        /// <summary>Prend en compte un message reçu à la date locale <paramref name="localSeconds"/>. Les autres messages sont ignorés.</summary>
        public void Receive(IMatchMessage message, double localSeconds)
        {
            switch (message)
            {
                case ServerFrameMessage frame:
                    foreach (SeatedPlayerState player in frame.Players)
                    {
                        Teammates.Add(player, localSeconds);
                    }

                    if (frame.Robots != null)
                    {
                        Robots.Add(frame.Robots, localSeconds);
                    }

                    break;
                case SeatedHostMigration _:
                case HostMigrationMessage _:
                    Robots.HostChanged(localSeconds);
                    break;
            }
        }
    }
}

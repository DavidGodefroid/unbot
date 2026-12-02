using System.Numerics;
using Game.AR;
using Game.AR.World;
using Game.Core.Contracts;

namespace Game.App
{
    /// <summary>
    /// <see cref="IArWorldSource"/> sur <c>Game.AR.ArWorld</c> (pile #11), écrit contre son API
    /// publique telle qu'elle est sur <c>client/11-monde-23b</c> : <c>Geometry</c>, <c>PlayerPose</c>,
    /// <c>Frame</c> (<c>FloorFrame.ToSession</c>), <c>TryGetDeviceTier</c>. Ce fichier ne compile
    /// qu'une fois la pile #11 fusionnée : elle doit l'être AVANT la pile #12.
    /// Prêt dès que la géométrie et la pose existent (après <c>ArWorld.Initialize</c>) et que le
    /// niveau d'appareil est connu (au plus 5 s, <c>TierTracker</c>) : la session de jeu, qui
    /// l'envoie au serveur avec chaque rencontre, ne part pas avec un niveau provisoire. Le scan
    /// commence alors, sol détecté ou non. ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    public sealed class ArWorldSource : IArWorldSource
    {
        private readonly ArWorld _world;

        public ArWorldSource(ArWorld world)
        {
            _world = world ? world : throw new System.ArgumentNullException(nameof(world));
        }

        public bool IsReady => _world.Geometry != null && _world.PlayerPose != null && _world.TryGetDeviceTier(out _);

        public IWorldGeometry Geometry => _world.Geometry;

        public IPlayerPose Pose => _world.PlayerPose;

        /// <summary>C tant que le niveau n'est pas connu (ARCore le connaît après le démarrage) ;
        /// la session ne démarre qu'une fois qu'il l'est (<see cref="IsReady"/>).</summary>
        public DeviceTier Tier => _world.TryGetDeviceTier(out DeviceTier tier) ? tier : DeviceTier.C;

        public void HoldTier(bool hold) => _world.HoldTier = hold;

        public Vector3 ToScene(Vector3 game)
        {
            FloorFrame frame = _world.Frame;
            return frame == null ? game : frame.ToSession(game);
        }
    }
}

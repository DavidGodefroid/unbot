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
    /// Prêt dès que la géométrie et la pose existent (après <c>ArWorld.Initialize</c>) : le scan
    /// commence alors, sol détecté ou non. ÉCRIT SANS ÉDITEUR, NON COMPILÉ.
    /// </summary>
    public sealed class ArWorldSource : IArWorldSource
    {
        private readonly ArWorld _world;

        public ArWorldSource(ArWorld world)
        {
            _world = world ? world : throw new System.ArgumentNullException(nameof(world));
        }

        public bool IsReady => _world.Geometry != null && _world.PlayerPose != null;

        public IWorldGeometry Geometry => _world.Geometry;

        public IPlayerPose Pose => _world.PlayerPose;

        /// <summary>C tant que le niveau n'est pas connu (ARCore le connaît après le démarrage).</summary>
        public DeviceTier Tier => _world.TryGetDeviceTier(out DeviceTier tier) ? tier : DeviceTier.C;

        public Vector3 ToScene(Vector3 game)
        {
            FloorFrame frame = _world.Frame;
            return frame == null ? game : frame.ToSession(game);
        }
    }
}

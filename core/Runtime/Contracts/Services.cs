using System.Numerics;

namespace Game.Core.Contracts
{
    /// <summary>Temps injecté. La simulation n'appelle jamais l'horloge système.</summary>
    public interface IClock
    {
        /// <summary>Secondes écoulées depuis un instant arbitraire, monotone.</summary>
        double ElapsedSeconds { get; }
    }

    /// <summary>Hasard injecté. Une même graine donne toujours la même suite.</summary>
    public interface IRandom
    {
        /// <summary>Entier non signé uniforme sur 32 bits.</summary>
        uint NextUInt();

        /// <summary>Entier uniforme dans [minInclusive, maxExclusive).</summary>
        int NextInt(int minInclusive, int maxExclusive);

        /// <summary>Réel uniforme dans [0, 1).</summary>
        float NextFloat();
    }

    /// <summary>État de l'alignement entre le repère local et celui de l'escouade.</summary>
    public enum ColocalizationState
    {
        NotAligned = 0,
        Aligning = 1,
        Aligned = 2,
    }

    /// <summary>
    /// Transformation entre le repère local du téléphone et le repère de l'escouade, qui est
    /// celui de l'hôte (section 5 et annexe E). En solo, l'implémentation est l'identité.
    /// </summary>
    public interface IColocalizationProvider
    {
        ColocalizationState State { get; }

        Vector3 LocalToSquad(Vector3 localPosition);

        Vector3 SquadToLocal(Vector3 squadPosition);

        Pose LocalToSquad(Pose localPose);

        Pose SquadToLocal(Pose squadPose);
    }
}

using System.Numerics;
using Game.Core.Contracts;

namespace Game.AR.World
{
    /// <summary>
    /// Passage entre le repère de la session AR et le repère du jeu (annexe E, ADR 0001) : mêmes
    /// axes, même origine en X et Z, et y = 0 du jeu à la hauteur du sol détecté. C'est la seule
    /// classe qui fait ce décalage : la géométrie, la pose du joueur et l'affichage passent par
    /// elle. Tant qu'aucun sol n'est connu, les deux repères sont confondus.
    /// </summary>
    public sealed class FloorFrame
    {
        /// <summary>Hauteur du sol dans le repère de la session, en mètres.</summary>
        public float FloorHeight { get; private set; }

        /// <summary>Vrai dès qu'un sol a été estimé.</summary>
        public bool HasFloor { get; private set; }

        /// <summary>Fixe la hauteur du sol. Toutes les positions du jeu se décalent d'autant.</summary>
        public void SetFloor(float sessionHeight)
        {
            FloorHeight = sessionHeight;
            HasFloor = true;
        }

        public Vector3 ToGame(Vector3 session)
        {
            return new Vector3(session.X, session.Y - FloorHeight, session.Z);
        }

        public Vector3 ToSession(Vector3 game)
        {
            return new Vector3(game.X, game.Y + FloorHeight, game.Z);
        }

        public Pose ToGame(Pose session)
        {
            return new Pose(ToGame(session.Position), session.Rotation);
        }

        public Pose ToSession(Pose game)
        {
            return new Pose(ToSession(game.Position), game.Rotation);
        }
    }
}

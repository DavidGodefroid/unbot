using System;
using System.Numerics;
using Game.Core.Contracts;

namespace Game.App
{
    /// <summary>
    /// Le repère d'escouade d'un téléphone, qui peut changer de source sans que la session d'escouade
    /// le sache : l'hôte d'origine a l'identité (son repère EST celui de l'escouade) ; un invité, sa
    /// colocalisation ; l'hôte d'origine revenu après une migration qui se réaligne passe à une
    /// colocalisation, mais garde l'identité tant qu'elle n'est pas alignée (elle reste juste).
    /// Le repère de l'escouade, lui, ne change jamais (ADR 0015, point 3).
    /// </summary>
    public sealed class SquadFrameSwitch : IColocalizationProvider
    {
        private IColocalizationProvider _current;
        private IColocalizationProvider _fallback;

        /// <param name="initial">Source du repère au départ (identité de l'hôte, ou colocalisation de l'invité).</param>
        public SquadFrameSwitch(IColocalizationProvider initial)
        {
            _current = initial ?? throw new ArgumentNullException(nameof(initial));
        }

        /// <summary>Source en usage maintenant.</summary>
        public IColocalizationProvider Current
        {
            get
            {
                if (_fallback != null && _current.State == ColocalizationState.Aligned)
                {
                    _fallback = null; // la nouvelle source a calculé son repère : l'ancienne ne sert plus
                }

                return _fallback ?? _current;
            }
        }

        public ColocalizationState State => Current.State;

        /// <summary>Passe à <paramref name="next"/> ; tant qu'il n'est pas aligné, l'ancienne source reste
        /// en usage si elle l'était (un repère juste n'est jamais remplacé par un repère pas encore calculé).</summary>
        public void SwitchTo(IColocalizationProvider next)
        {
            _ = next ?? throw new ArgumentNullException(nameof(next));
            IColocalizationProvider previous = Current;
            _fallback = previous.State == ColocalizationState.Aligned ? previous : null;
            _current = next;
        }

        public Vector3 LocalToSquad(Vector3 localPosition) => Current.LocalToSquad(localPosition);

        public Vector3 SquadToLocal(Vector3 squadPosition) => Current.SquadToLocal(squadPosition);

        public Pose LocalToSquad(Pose localPose) => Current.LocalToSquad(localPose);

        public Pose SquadToLocal(Pose squadPose) => Current.SquadToLocal(squadPose);
    }
}

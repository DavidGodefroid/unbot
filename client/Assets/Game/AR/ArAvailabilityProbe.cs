using System;
using System.Collections;
using Game.AR.TierD;
using UnityEngine;
using UnityEngine.XR.ARFoundation;

namespace Game.AR
{
    /// <summary>
    /// Alimente <see cref="ArAvailabilityDecider"/> avec <c>ARSession.state</c> et lance
    /// <c>ARSession.CheckAvailability</c> et <c>ARSession.Install</c> (ADR 0016, point 1). À créer
    /// après le consentement de l'état 2, jamais avant : c'est la vérification qui interroge
    /// ARCore.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Lu dans les sources 6.3.5 d'AR Foundation
    /// (<c>ARSession.cs</c>) et d'ARCore (<c>ARCoreSessionSubsystem.cs</c>) :
    /// <c>CheckAvailability</c> et <c>Install</c> sont des coroutines statiques ; sans chargeur XR
    /// actif, la vérification rend <c>Unsupported</c> tout de suite ; ARCore répond par
    /// <c>ArPresto_checkApkAvailability</c>, dont les réponses « inconnue » et « délai dépassé »
    /// deviennent aussi <c>Unsupported</c> ; <c>Install</c> lève <c>InvalidOperationException</c>
    /// si l'état est <c>None</c> ou <c>Unsupported</c>. L'état est statique : il survit à la
    /// création du rig AR, dont l'<c>ARSession</c> démarre alors sans nouvelle vérification.</para>
    /// </summary>
    public sealed class ArAvailabilityProbe
    {
        readonly MonoBehaviour _host;
        bool _started;
        bool _installStarted;

        /// <param name="host">Composant actif qui porte les coroutines.</param>
        /// <param name="tierDAllowed">Vrai sur Android seulement (ADR 0016, point 3).</param>
        public ArAvailabilityProbe(MonoBehaviour host, bool tierDAllowed)
        {
            _host = host;
            Decider = new ArAvailabilityDecider(tierDAllowed);
        }

        public ArAvailabilityDecider Decider { get; }

        /// <summary>À appeler une fois par image tant que <see cref="ArAvailabilityDecider.IsFinal"/>
        /// est faux.</summary>
        /// <param name="time">Temps réel, par exemple <c>Time.realtimeSinceStartupAsDouble</c>.</param>
        public ArRoute Tick(double time)
        {
            if (!_started)
            {
                _started = true;
                _host.StartCoroutine(Guarded(ARSession.CheckAvailability(), null));
            }

            return Decider.Update(Map(ARSession.state), time);
        }

        /// <summary>Lance l'installation d'ARCore, quand le parcours vaut
        /// <see cref="ArRoute.InstallArCore"/>. ARCore affiche sa propre demande au joueur.</summary>
        public void Install(double time)
        {
            if (_installStarted || Decider.Route != ArRoute.InstallArCore)
            {
                return;
            }

            _installStarted = true;
            Decider.InstallRequested(time);
            _host.StartCoroutine(Guarded(ARSession.Install(), Decider.InstallFailed));
        }

        static ArSessionStatus Map(ARSessionState state)
        {
            switch (state)
            {
                case ARSessionState.None: return ArSessionStatus.None;
                case ARSessionState.Unsupported: return ArSessionStatus.Unsupported;
                case ARSessionState.CheckingAvailability: return ArSessionStatus.CheckingAvailability;
                case ARSessionState.NeedsInstall: return ArSessionStatus.NeedsInstall;
                case ARSessionState.Installing: return ArSessionStatus.Installing;
                case ARSessionState.Ready: return ArSessionStatus.Ready;
                case ARSessionState.SessionInitializing: return ArSessionStatus.SessionInitializing;
                case ARSessionState.SessionTracking: return ArSessionStatus.SessionTracking;
                default: return ArSessionStatus.Unsupported;
            }
        }

        /// <summary>Relaie une coroutine d'AR Foundation sans laisser une exception tuer le
        /// parcours : elle est journalisée et signalée.</summary>
        static IEnumerator Guarded(IEnumerator inner, Action onFailure)
        {
            while (true)
            {
                object current;
                try
                {
                    if (!inner.MoveNext())
                    {
                        yield break;
                    }

                    current = inner.Current;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    onFailure?.Invoke();
                    yield break;
                }

                yield return current;
            }
        }
    }
}

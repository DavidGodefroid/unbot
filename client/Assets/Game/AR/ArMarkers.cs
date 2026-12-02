using Unity.Profiling;

namespace Game.AR
{
    /// <summary>
    /// Marqueurs du profileur Unity pour le budget de la section 4 (grille d'occupation en moins de
    /// 4 ms par image, hors du thread principal) : la liste des mesures à faire sur appareil est
    /// dans docs/device-tests/M3.md, les chiffres hors Unity dans tools/perf/README.md.
    /// <para>Les marqueurs des tâches (<see cref="Integrate"/>, <see cref="Planes"/>,
    /// <see cref="Navigation"/>) tournent sur le pool de threads de .NET : à vérifier qu'ils
    /// apparaissent dans la vue Timeline ; sinon, voir M3.md (<c>Profiler.BeginThreadProfiling</c>).</para>
    /// <para>Usage : <c>Begin()</c> puis <c>End()</c> dans un <c>finally</c>, et non
    /// <c>Auto()</c>. API lue dans les sources C# de Unity au tag <c>6000.3.29f1</c>
    /// (UnityCsReference, <c>Runtime/Profiler/ScriptBindings/ProfilerMarker.bindings.cs</c>) :
    /// <c>Begin()</c> et <c>End()</c> portent <c>[Conditional("ENABLE_PROFILER")]</c>, leurs
    /// appels disparaissent donc à la compilation sans profileur (build de production) ;
    /// <c>Auto()</c> n'en porte pas et appelle le natif dans tous les builds.</para>
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Que Unity ne définisse <c>ENABLE_PROFILER</c> que dans
    /// l'éditeur et les builds de développement n'est pas dans ces sources : à vérifier sur le
    /// build de production (docs/device-tests/M3.md).
    /// </summary>
    internal static class ArMarkers
    {
        /// <summary>Thread principal : tout <c>ArWorld.Update</c>.</summary>
        public static readonly ProfilerMarker World = new ProfilerMarker("Unbot.AR.World");

        /// <summary>Thread principal : lecture et réduction de l'image de profondeur à 80 × 60.</summary>
        public static readonly ProfilerMarker ReadDepth = new ProfilerMarker("Unbot.AR.ReadDepth");

        /// <summary>Thread principal : recopie des blocs changés dans l'instantané.</summary>
        public static readonly ProfilerMarker Publish = new ProfilerMarker("Unbot.AR.Publish");

        /// <summary>Tâche : intégration d'une image de profondeur (niveaux A et B).</summary>
        public static readonly ProfilerMarker Integrate = new ProfilerMarker("Unbot.AR.Integrate");

        /// <summary>Tâche : volumes des plans (niveau C), une tranche du budget.</summary>
        public static readonly ProfilerMarker Planes = new ProfilerMarker("Unbot.AR.Planes");

        /// <summary>Tâche : sol et grille de navigation.</summary>
        public static readonly ProfilerMarker Navigation = new ProfilerMarker("Unbot.AR.Navigation");

        /// <summary>Thread principal : maillage d'occlusion du niveau C.</summary>
        public static readonly ProfilerMarker Occluder = new ProfilerMarker("Unbot.AR.Occluder");
    }
}

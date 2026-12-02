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
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ. API lue dans les sources C# de Unity (UnityCsReference,
    /// branche master : <c>ProfilerMarker(string)</c>, <c>Auto()</c>), pas à la version figée.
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

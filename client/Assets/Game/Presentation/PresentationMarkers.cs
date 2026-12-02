using Unity.Profiling;

namespace Game.Presentation
{
    /// <summary>
    /// Marqueurs du profileur Unity des vues (section 4 : 30 images/s au moins, 12 robots ; liste
    /// des mesures dans docs/device-tests/M3.md). Les noms sont ici et pas dans les vues : ce ne
    /// sont pas des textes affichés, et <c>HardcodedTextTests</c> lit les vues UI Toolkit.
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
    internal static class PresentationMarkers
    {
        /// <summary>Robots et objets : <c>WorldViews.Apply</c>, animations et effets compris.</summary>
        public static readonly ProfilerMarker WorldViews = new ProfilerMarker("Unbot.Presentation.WorldViews");

        /// <summary>HUD de base : <c>HudView.Apply</c>.</summary>
        public static readonly ProfilerMarker Hud = new ProfilerMarker("Unbot.Presentation.Hud");

        /// <summary>HUD de combat : <c>HudView.ApplyCombat</c>.</summary>
        public static readonly ProfilerMarker CombatHud = new ProfilerMarker("Unbot.Presentation.CombatHud");

        /// <summary>Synthèse d'un clip pendant le scan : <c>SynthFeedbackOutput.PrepareNext</c>.</summary>
        public static readonly ProfilerMarker PrepareSound = new ProfilerMarker("Unbot.Presentation.PrepareSound");
    }
}

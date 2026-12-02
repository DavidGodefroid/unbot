using Unity.Profiling;

namespace Game.Presentation
{
    /// <summary>
    /// Marqueurs du profileur Unity des vues (section 4 : 30 images/s au moins, 12 robots ; liste
    /// des mesures dans docs/device-tests/M3.md). Les noms sont ici et pas dans les vues : ce ne
    /// sont pas des textes affichés, et <c>HardcodedTextTests</c> lit les vues UI Toolkit.
    /// ÉCRIT SANS ÉDITEUR, NON COMPILÉ. API lue dans les sources C# de Unity (UnityCsReference,
    /// branche master : <c>ProfilerMarker(string)</c>, <c>Auto()</c>), pas à la version figée.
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

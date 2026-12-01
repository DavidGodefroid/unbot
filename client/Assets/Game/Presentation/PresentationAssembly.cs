namespace Game.Presentation
{
    /// <summary>
    /// Repère d'assembly : robots, effets et HUD arrivent avec les lots presentation.
    /// Il garantit que l'assembly existe et voit Game.Core tant qu'elle n'a pas d'autre code.
    /// </summary>
    public static class PresentationAssembly
    {
        public static string CoreAssemblyName => typeof(Game.Core.Contracts.WeaponId).Assembly.GetName().Name;
    }
}
